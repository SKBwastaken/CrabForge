#!/usr/bin/env python3
"""Transcribe exported radio clips offline and save English transcripts as JSON."""

from __future__ import annotations

import argparse
import json
import math
import os
import re
import sys
import time
import wave
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Iterable

FORMAT_VERSION = "crabforge-radio-transcripts-v1"
LANGUAGE = "en"
DEFAULT_MODEL = "small.en"
DEFAULT_MAX_DURATION = 120.0
DEFAULT_SAVE_EVERY = 25
AUDIO_EXTENSIONS = frozenset({".wav", ".ogg", ".mp3", ".flac"})

_WORD_RE = re.compile(r"[A-Za-z0-9]+(?:['-][A-Za-z0-9]+)*")
_OFFSET_TOKEN_RE = re.compile(
    r"(?i)(?<![0-9a-z])(0x[0-9a-f]{1,16}|[0-9a-f]{8,16})(?![0-9a-z])"
)
_NON_SPEECH_TAG_RE = re.compile(
    r"[\[(]\s*(?:music|applause|laughter|silence|blank_audio|inaudible|noise|"
    r"sound effect|sighs?|clears? throat|background noise)"
    r"(?:\s+(?:playing|continues|fades|in the background))?\s*[\])]",
    re.IGNORECASE,
)
_PHONE_RE = re.compile(
    r"(?<!\d)(?:\+?1[\s.-]?)?(?:\(?\d{3}\)?[\s.-]?)?\d{3}[\s.-]?\d{4}(?!\d)"
)
_PRICE_RE = re.compile(
    r"\$\s*\d|\b\d+(?:\.\d{1,2})?\s*(?:dollars|bucks)\b|"
    r"\b\d+\s*percent\s+off\b",
    re.IGNORECASE,
)

_KIND_CONTENT_TYPES = {
    "ad": "ad",
    "advertisement": "ad",
    "commercial": "ad",
    "host": "host",
    "ident": "ident",
    "jingle": "jingle",
    "music": "music",
    "news": "news",
    "stinger": "stinger",
    "talk": "host",
    "weather": "weather",
}

_KIND_HINT_TERMS: tuple[tuple[str, tuple[str, ...]], ...] = (
    ("stinger", ("stinger", "stingers")),
    ("jingle", ("jingle", "jingles")),
    ("ident", ("ident", "idents", "station id", "station ident")),
    ("ad", ("ad", "ads", "advert", "adverts", "advertisement", "commercial",
            "commercials", "sponsor", "sponsored", "promo")),
    ("weather", ("weather", "forecast")),
    ("news", ("news", "headlines", "bulletin")),
    ("host", ("host", "hosts", "dj", "djs", "chatter", "voice line",
              "voice lines", "banter", "intro", "outro", "talk")),
)


def _local_data_dir() -> Path:
    if os.name == "nt":
        base = os.environ.get("LOCALAPPDATA")
        if base:
            return Path(base)
        return Path.home() / "AppData" / "Local"
    base = os.environ.get("XDG_DATA_HOME")
    if base:
        return Path(base)
    return Path.home() / ".local" / "share"


DEFAULT_CATALOG = _local_data_dir() / "RageForge" / "radio_catalog.json"
DEFAULT_OUTPUT = _local_data_dir() / "RageForge" / "radio_transcripts.json"


class OutputFormatError(Exception):
    """Raised when an existing output file cannot be resumed safely."""


@dataclass(frozen=True)
class CatalogRecord:
    archive: str
    offset: int
    role: str
    native_name: str
    title: str | None
    content_type: str
    stations: tuple[str, ...]
    aliases: tuple[str, ...]


@dataclass(frozen=True)
class ClipCatalogInfo:
    station: str | None = None
    catalog_kind: str | None = None
    recording_offset: str | None = None
    title: str | None = None


@dataclass(frozen=True)
class RadioCatalog:
    records_by_offset: dict[int, tuple[CatalogRecord, ...]]
    records_by_alias: dict[str, tuple[CatalogRecord, ...]]
    station_aliases: tuple[tuple[str, str], ...]
    station_kinds: dict[str, str]

    def enrich(self, relative_path: str) -> ClipCatalogInfo:
        normalized_path = normalize(relative_path)
        normalized_stem = normalize(Path(relative_path).stem)
        station = self._match_station(normalized_path)
        record = self._match_by_offset(normalized_stem, station)
        if record is None:
            record = self._match_by_alias(
                normalized_stem, normalized_path, station
            )

        if record is not None:
            if station is None and len(record.stations) == 1:
                station = record.stations[0]
            return ClipCatalogInfo(
                station=station,
                catalog_kind=infer_catalog_kind(
                    record, station, relative_path, self.station_kinds
                ),
                recording_offset=f"0x{record.offset:x}",
                title=record.title,
            )

        if station is not None:
            return ClipCatalogInfo(station=station)
        return ClipCatalogInfo()

    def _match_station(self, normalized_path: str) -> str | None:
        matches = [
            (len(alias), name)
            for alias, name in self.station_aliases
            if _contains_phrase(normalized_path, alias)
        ]
        if not matches:
            return None
        longest = max(length for length, _name in matches)
        names = {name for length, name in matches if length == longest}
        return next(iter(names)) if len(names) == 1 else None

    def _match_by_offset(
        self, normalized_stem: str, station: str | None
    ) -> CatalogRecord | None:
        records: list[CatalogRecord] = []
        seen: set[tuple[str, int]] = set()
        for value in extract_offsets(normalized_stem):
            for record in self.records_by_offset.get(value, ()):
                key = (record.archive.casefold(), record.offset)
                if key not in seen:
                    seen.add(key)
                    records.append(record)
        return self._pick_record(records, station, normalized_stem)

    def _match_by_alias(
        self,
        normalized_stem: str,
        normalized_path: str,
        station: str | None,
    ) -> CatalogRecord | None:
        for haystack in (normalized_stem, normalized_path):
            hits: dict[int, list[CatalogRecord]] = {}
            for alias, records in self.records_by_alias.items():
                if _contains_phrase(haystack, alias):
                    hits.setdefault(len(alias), []).extend(records)
            if not hits:
                continue
            longest = max(hits)
            record = self._pick_record(hits[longest], station, normalized_stem)
            if record is not None:
                return record
        return None

    @staticmethod
    def _pick_record(
        records: Iterable[CatalogRecord],
        station: str | None,
        normalized_stem: str,
    ) -> CatalogRecord | None:
        unique = list(dict.fromkeys(records))
        if len(unique) == 1:
            return unique[0]
        if len(unique) > 1 and station is not None:
            filtered = [record for record in unique if station in record.stations]
            if len(filtered) == 1:
                return filtered[0]
        if len(unique) > 1:
            filtered = [
                record
                for record in unique
                if any(
                    _contains_phrase(normalized_stem, alias)
                    for alias in record.aliases
                )
            ]
            if len(filtered) == 1:
                return filtered[0]
        return None


@dataclass(frozen=True)
class TranscriptionResult:
    duration_sec: float
    transcript: str
    word_count: int
    has_speech: bool
    too_long: bool = False


@dataclass(frozen=True)
class QueueItem:
    path: Path
    relative_path: str
    known_duration: float | None


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=(
            "Transcribe exported radio clips offline with faster-whisper and "
            "write English transcripts to JSON."
        ),
        epilog=(
            "Examples:\n"
            "  python tools/transcribe_radio_clips.py --input-dir radio_wavs\n"
            "  python tools/transcribe_radio_clips.py --input-dir radio_wavs "
            "--catalog radio_catalog.json --include-long\n"
        ),
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    parser.add_argument(
        "--input-dir",
        type=Path,
        required=True,
        help="Folder scanned recursively for .wav, .ogg, .mp3, and .flac files.",
    )
    parser.add_argument(
        "--catalog",
        type=Path,
        default=None,
        help=(
            "Optional radio_catalog.json used for station, kind, offset, and "
            f"title metadata. Default: auto-detect {DEFAULT_CATALOG} when present."
        ),
    )
    parser.add_argument(
        "--output",
        type=Path,
        default=DEFAULT_OUTPUT,
        help=f"Transcript JSON path. Default: {DEFAULT_OUTPUT}",
    )
    parser.add_argument(
        "--model",
        default=DEFAULT_MODEL,
        help=f"faster-whisper model name or local path. Default: {DEFAULT_MODEL}",
    )
    parser.add_argument(
        "--device",
        choices=("auto", "cuda", "cpu"),
        default="auto",
        help="Inference device. Default: auto (CUDA when available, otherwise CPU).",
    )
    parser.add_argument(
        "--compute-type",
        default=None,
        help=(
            "faster-whisper compute type. Default: float16 on CUDA, int8 on CPU."
        ),
    )
    parser.add_argument(
        "--beam-size",
        type=int,
        default=5,
        help="Beam size passed to faster-whisper. Default: 5",
    )
    parser.add_argument(
        "--max-duration",
        type=float,
        default=DEFAULT_MAX_DURATION,
        help=(
            "Skip clips longer than this many seconds unless --include-long is "
            f"used. Default: {DEFAULT_MAX_DURATION:g}"
        ),
    )
    parser.add_argument(
        "--include-long",
        action="store_true",
        help="Transcribe clips that exceed --max-duration.",
    )
    parser.add_argument(
        "--save-every",
        type=int,
        default=DEFAULT_SAVE_EVERY,
        help="Atomically save after this many completed clips. Default: 25",
    )
    parser.add_argument(
        "--force",
        action="store_true",
        help="Re-transcribe clips that already exist in the output file.",
    )
    return parser.parse_args(argv)


def _prepare_path(value: Path) -> Path:
    return Path(os.path.expandvars(str(value))).expanduser()


def discover_catalog_path(explicit: Path | None) -> Path | None:
    if explicit is not None:
        return _prepare_path(explicit)
    candidates = (
        DEFAULT_CATALOG,
        Path(__file__).resolve().parent.parent / "radio_catalog.json",
    )
    for candidate in candidates:
        if candidate.is_file():
            return candidate
    return None


def parse_hash(value: Any) -> int | None:
    if isinstance(value, bool):
        return None
    if isinstance(value, int):
        return value
    if not isinstance(value, str):
        return None
    text = value.strip()
    if not text:
        return None
    try:
        return int(text, 16)
    except ValueError:
        return None


def parse_offset(value: Any) -> int | None:
    if isinstance(value, bool):
        return None
    if isinstance(value, int):
        return value if value >= 0 else None
    if isinstance(value, float):
        return int(value) if value.is_integer() and value >= 0 else None
    if not isinstance(value, str):
        return None
    text = value.strip()
    if not text:
        return None
    try:
        value = int(text[2:], 16) if text.lower().startswith("0x") else int(text, 10)
        return value if value >= 0 else None
    except ValueError:
        return None


def text_value(value: Any) -> str:
    return value.strip() if isinstance(value, str) else ""


def normalize(value: Any) -> str:
    if not isinstance(value, str):
        return ""
    normalized = re.sub(r"[^a-z0-9]+", " ", value.casefold())
    return " ".join(normalized.split())


def _contains_phrase(haystack: str, phrase: str) -> bool:
    if not phrase or not haystack:
        return False
    return f" {phrase} " in f" {haystack} "


def extract_offsets(text: str) -> list[int]:
    values: list[int] = []
    for match in _OFFSET_TOKEN_RE.finditer(text):
        token = match.group(1)
        candidates: list[int] = []
        if token.lower().startswith("0x"):
            candidates.append(int(token[2:], 16))
        else:
            candidates.append(int(token, 16))
            if token.isdigit():
                decimal = int(token, 10)
                if decimal not in candidates:
                    candidates.append(decimal)
        for value in candidates:
            if value >= 0 and value not in values:
                values.append(value)
    return values


def _choose_name_title(rows: Iterable[dict[str, Any]]) -> str | None:
    best_title: str | None = None
    best_score: tuple[int, int, int, int] | None = None
    for row in rows:
        title = text_value(row.get("title")) or text_value(row.get("text"))
        if not title:
            continue
        score = (
            1 if text_value(row.get("artist")) else 0,
            1 if title != title.upper() else 0,
            1 if " " in title else 0,
            len(title),
        )
        if best_score is None or score > best_score:
            best_title = title
            best_score = score
    return best_title


def _as_dict(value: Any) -> dict[str, Any]:
    return value if isinstance(value, dict) else {}


def load_catalog(path: Path) -> RadioCatalog | None:
    try:
        with path.open("r", encoding="utf-8-sig") as handle:
            data = json.load(handle)
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        print(
            f"warning: could not read catalog {_ascii(str(path))}: "
            f"{_ascii(str(exc))}",
            file=sys.stderr,
        )
        return None

    if not isinstance(data, dict):
        print("warning: catalog root is not a JSON object; ignoring catalog.", file=sys.stderr)
        return None
    for key in ("stations", "recordings", "names"):
        if not isinstance(data.get(key), list):
            print(f"warning: catalog is missing list '{key}'; ignoring catalog.", file=sys.stderr)
            return None

    station_kinds: dict[str, str] = {}
    station_names_by_key: dict[str, str] = {}
    stations_by_offset: dict[int, list[str]] = {}
    station_aliases: list[tuple[str, str]] = []
    seen_station_aliases: set[tuple[str, str]] = set()

    for station in data["stations"]:
        if not isinstance(station, dict):
            continue
        key = text_value(station.get("key"))
        name = text_value(station.get("name")) or key
        if not name:
            continue
        kind = text_value(station.get("kind")).casefold()
        station_kinds[name] = kind
        if key:
            station_names_by_key[key] = name

        alias_values = [name]
        if key:
            alias_values.append(key)
            if key.casefold().startswith("radio_"):
                alias_values.append(key[6:])
        for alias_value in alias_values:
            alias = normalize(alias_value)
            pair = (alias, name)
            if len(alias) >= 4 and pair not in seen_station_aliases:
                seen_station_aliases.add(pair)
                station_aliases.append(pair)

        members = station.get("members")
        if not isinstance(members, list):
            continue
        for member in members:
            offset = parse_offset(member)
            if offset is None:
                continue
            names = stations_by_offset.setdefault(offset, [])
            if name not in names:
                names.append(name)

    names_by_hash: dict[int, list[dict[str, Any]]] = {}
    for row in data["names"]:
        if not isinstance(row, dict):
            continue
        value = parse_hash(row.get("hash32"))
        if value is None:
            continue
        names_by_hash.setdefault(value, []).append(row)

    records: list[CatalogRecord] = []
    for row in data["recordings"]:
        if not isinstance(row, dict):
            continue
        offset = parse_offset(row.get("offset"))
        if offset is None:
            continue
        archive = text_value(row.get("archive"))
        role = text_value(row.get("role")).casefold()
        native_name = text_value(row.get("native_name"))
        hash_b = parse_hash(row.get("hash_b"))
        name_title = _choose_name_title(names_by_hash.get(hash_b, ())) if hash_b else None

        program = _as_dict(row.get("program_credit"))
        program_title = text_value(program.get("title"))
        content_type = text_value(program.get("content_type")).casefold()
        credit = _as_dict(row.get("recording_credit"))
        credit_title = text_value(credit.get("title"))

        title = name_title or credit_title or program_title or native_name or None

        station_names: list[str] = []
        assignment = _as_dict(row.get("station_assignment"))
        assigned_key = text_value(assignment.get("station_key"))
        assigned_name = station_names_by_key.get(assigned_key)
        if assigned_name:
            station_names.append(assigned_name)
        for station_name in stations_by_offset.get(offset, ()):
            if station_name not in station_names:
                station_names.append(station_name)

        alias_set = {
            normalize(alias_value)
            for alias_value in (
                native_name,
                name_title,
                credit_title,
                program_title,
                title,
            )
        }
        aliases = tuple(sorted(alias for alias in alias_set if len(alias) >= 4))
        records.append(
            CatalogRecord(
                archive=archive,
                offset=offset,
                role=role,
                native_name=native_name,
                title=title,
                content_type=content_type,
                stations=tuple(station_names),
                aliases=aliases,
            )
        )

    records_by_offset: dict[int, list[CatalogRecord]] = {}
    records_by_alias: dict[str, list[CatalogRecord]] = {}
    for record in records:
        records_by_offset.setdefault(record.offset, []).append(record)
        for alias in record.aliases:
            records_by_alias.setdefault(alias, []).append(record)

    station_aliases.sort(key=lambda item: (-len(item[0]), item[0], item[1]))
    return RadioCatalog(
        records_by_offset={
            key: tuple(dict.fromkeys(value))
            for key, value in records_by_offset.items()
        },
        records_by_alias={
            key: tuple(dict.fromkeys(value))
            for key, value in records_by_alias.items()
        },
        station_aliases=tuple(station_aliases),
        station_kinds=station_kinds,
    )


def infer_catalog_kind(
    record: CatalogRecord,
    station: str | None,
    relative_path: str,
    station_kinds: dict[str, str],
) -> str | None:
    content_type = _KIND_CONTENT_TYPES.get(record.content_type)
    if content_type is not None:
        return content_type
    if record.role == "music":
        return "music"
    if record.role == "premixed":
        return "premixed"

    hints = normalize(
        " ".join(
            value
            for value in (
                relative_path,
                record.native_name,
                record.title or "",
                station or "",
            )
            if value
        )
    )
    for kind, terms in _KIND_HINT_TERMS:
        if any(_contains_phrase(hints, normalize(term)) for term in terms):
            return kind

    if station_kinds.get(station or "") == "talk" and record.role == "non-song":
        return "host"
    return record.role or None


def load_output_document(
    path: Path, model: str
) -> tuple[dict[str, Any], list[dict[str, Any]]]:
    if not path.exists():
        return {
            "format": FORMAT_VERSION,
            "language": LANGUAGE,
            "model": model,
            "clips": [],
        }, []

    try:
        with path.open("r", encoding="utf-8-sig") as handle:
            data = json.load(handle)
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise OutputFormatError(
            f"could not read existing output {path}: {exc}"
        ) from exc

    if not isinstance(data, dict):
        raise OutputFormatError("existing output root is not a JSON object")
    if data.get("format") != FORMAT_VERSION:
        raise OutputFormatError(
            f"existing output is not {FORMAT_VERSION}; refusing to overwrite it"
        )
    clips = data.get("clips")
    if not isinstance(clips, list):
        raise OutputFormatError("existing output has no clips list")
    for index, clip in enumerate(clips):
        if not isinstance(clip, dict):
            raise OutputFormatError(f"existing output clip {index} is not an object")
        clip_id = clip.get("id")
        if not isinstance(clip_id, str) or not clip_id.strip():
            raise OutputFormatError(f"existing output clip {index} has no id")

    existing_model = data.get("model")
    if isinstance(existing_model, str) and existing_model and existing_model != model:
        print(
            f"warning: existing output used model {_ascii(existing_model)}; "
            f"new clips will use {_ascii(model)}.",
            file=sys.stderr,
        )

    document = {
        "format": FORMAT_VERSION,
        "language": LANGUAGE,
        "model": model,
        "clips": clips,
    }
    return document, clips


def save_document(path: Path, document: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name + ".tmp")
    try:
        with temporary.open("w", encoding="utf-8", newline="\n") as handle:
            json.dump(document, handle, ensure_ascii=False, indent=2)
            handle.write("\n")
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(temporary, path)
    finally:
        if temporary.exists():
            try:
                temporary.unlink()
            except OSError:
                pass


def _clip_key(value: Any) -> str | None:
    if not isinstance(value, str):
        return None
    text = value.strip().replace("\\", "/").strip("/")
    return text.casefold() or None


def _existing_keys(
    clips: Iterable[dict[str, Any]],
) -> tuple[set[str], set[str]]:
    ids: set[str] = set()
    stems: set[str] = set()
    for clip in clips:
        for value in (clip.get("id"), clip.get("relative_path")):
            key = _clip_key(value)
            if key:
                ids.add(key)
        file_name = clip.get("file_name")
        if not isinstance(file_name, str) or not file_name:
            relative_path = clip.get("relative_path") or clip.get("id")
            if isinstance(relative_path, str):
                file_name = Path(relative_path.replace("\\", "/")).name
        if isinstance(file_name, str) and file_name:
            stem = normalize(Path(file_name).stem)
            if stem:
                stems.add(stem)
    return ids, stems


def scan_audio_files(input_dir: Path) -> list[Path]:
    files: list[Path] = []
    errors: list[OSError] = []

    def on_error(exc: OSError) -> None:
        errors.append(exc)

    for root, directories, names in os.walk(input_dir, onerror=on_error):
        directories.sort(key=str.casefold)
        for name in sorted(names, key=str.casefold):
            path = Path(root) / name
            if path.suffix.casefold() not in AUDIO_EXTENSIONS:
                continue
            try:
                if path.is_file():
                    files.append(path)
            except OSError:
                continue

    for error in errors:
        print(
            f"warning: could not scan part of {_ascii(str(input_dir))}: "
            f"{_ascii(str(error))}",
            file=sys.stderr,
        )

    files.sort(
        key=lambda path: _relative_path(path, input_dir).casefold()
    )
    return files


def _relative_path(path: Path, root: Path) -> str:
    try:
        return path.relative_to(root).as_posix()
    except ValueError:
        return path.name


def wav_duration(path: Path) -> float | None:
    try:
        with wave.open(str(path), "rb") as handle:
            frame_rate = handle.getframerate()
            if frame_rate <= 0:
                return None
            return handle.getnframes() / float(frame_rate)
    except (OSError, EOFError, wave.Error):
        return None


def resolve_device(requested: str) -> str:
    if requested == "cpu":
        return "cpu"
    try:
        import ctranslate2  # type: ignore

        has_cuda = ctranslate2.get_cuda_device_count() > 0
    except Exception:
        has_cuda = False
    if requested == "cuda" and not has_cuda:
        print(
            "warning: CUDA was requested but is not available; using CPU.",
            file=sys.stderr,
        )
    return "cuda" if has_cuda else "cpu"


def create_model(
    model_name: str,
    requested_device: str,
    compute_type: str | None,
):
    try:
        from faster_whisper import WhisperModel  # type: ignore
    except ImportError as exc:
        raise RuntimeError(
            "faster-whisper is not installed. Install it with: "
            "python -m pip install faster-whisper"
        ) from exc

    device = resolve_device(requested_device)
    selected_compute = compute_type or (
        "float16" if device == "cuda" else "int8"
    )
    print(
        f"Loading model {_ascii(model_name)} on {device} "
        f"({selected_compute})...",
        flush=True,
    )
    try:
        return WhisperModel(
            model_name,
            device=device,
            compute_type=selected_compute,
        )
    except Exception as exc:
        if requested_device != "auto" or device != "cuda":
            raise
        fallback_compute = compute_type or "int8"
        print(
            "warning: CUDA model initialization failed; trying CPU "
            f"with {fallback_compute}. Reason: {_ascii(str(exc))}",
            file=sys.stderr,
        )
        return WhisperModel(
            model_name,
            device="cpu",
            compute_type=fallback_compute,
        )


def transcribe_clip(
    model: Any,
    path: Path,
    beam_size: int,
    max_duration: float,
    include_long: bool,
    known_duration: float | None,
) -> TranscriptionResult:
    if (
        known_duration is not None
        and known_duration > max_duration
        and not include_long
    ):
        return TranscriptionResult(
            duration_sec=known_duration,
            transcript="",
            word_count=0,
            has_speech=False,
            too_long=True,
        )

    segments = None
    close_segments = None
    try:
        segments, info = model.transcribe(
            str(path),
            language=LANGUAGE,
            beam_size=beam_size,
            vad_filter=True,
        )
        close_segments = getattr(segments, "close", None)
        info_duration = getattr(info, "duration", None)
        if known_duration is not None:
            duration = known_duration
        elif info_duration is not None:
            duration = float(info_duration)
        else:
            duration = 0.0
        if not math.isfinite(duration) or duration < 0:
            duration = 0.0
        if duration > max_duration and not include_long:
            return TranscriptionResult(
                duration_sec=duration,
                transcript="",
                word_count=0,
                has_speech=False,
                too_long=True,
            )

        parts: list[str] = []
        for segment in segments:
            segment_text = str(getattr(segment, "text", "")).strip()
            if segment_text:
                parts.append(segment_text)
    finally:
        if close_segments is not None:
            close_segments()

    raw_transcript = " ".join(parts)
    raw_transcript = _NON_SPEECH_TAG_RE.sub(" ", raw_transcript)
    raw_transcript = " ".join(raw_transcript.split())
    words = _WORD_RE.findall(raw_transcript)
    if not words:
        raw_transcript = ""
    return TranscriptionResult(
        duration_sec=duration,
        transcript=raw_transcript,
        word_count=len(words),
        has_speech=bool(words),
    )


def suggest_category(
    transcript: str,
    duration_sec: float,
    has_speech: bool,
    catalog_kind: str | None,
) -> str:
    normalized = normalize(transcript)
    weather_terms = (
        "weather", "forecast", "temperature", "degrees", "humidity",
        "rain", "storm", "sunny", "cloudy", "winds", "snow",
        "hurricane", "tornado",
    )
    news_terms = (
        "breaking news", "news", "headlines", "bulletin", "reporter",
        "correspondent", "authorities", "police", "investigation",
        "traffic", "city council", "mayor", "election", "news update",
    )
    ad_terms = (
        "call now", "call today", "order now", "buy", "buy now", "limited time",
        "on sale", "for sale", "sale", "price", "prices", "dollars",
        "financing", "promo code", "promotion", "sponsor", "sponsored",
        "commercial", "offer", "deal", "discount", "percent off", "visit us",
        "shop now", "book now", "lease", "test drive",
    )

    if any(_contains_phrase(normalized, term) for term in weather_terms):
        return "weather"
    if any(_contains_phrase(normalized, term) for term in news_terms):
        return "news"
    if (
        any(_contains_phrase(normalized, term) for term in ad_terms)
        or _PHONE_RE.search(transcript)
        or _PRICE_RE.search(transcript)
    ):
        return "ad"

    kind = (catalog_kind or "").casefold()
    if kind in ("ad", "news", "weather"):
        return kind
    if 0 < duration_sec <= 5:
        if not has_speech or duration_sec < 2.5:
            return "stinger"
        return "ident"
    if kind in ("ident", "jingle", "stinger"):
        return "stinger" if kind == "stinger" else "ident"
    if has_speech:
        return "host"
    return "unknown"


def make_clip_entry(
    item: QueueItem,
    result: TranscriptionResult,
    catalog_info: ClipCatalogInfo,
) -> dict[str, Any]:
    duration = float(result.duration_sec)
    if not math.isfinite(duration) or duration < 0:
        duration = 0.0
    return {
        "id": item.relative_path,
        "file_name": item.path.name,
        "relative_path": item.relative_path,
        "duration_sec": round(duration, 2),
        "station": catalog_info.station,
        "catalog_kind": catalog_info.catalog_kind,
        "recording_offset": catalog_info.recording_offset,
        "title": catalog_info.title,
        "has_speech": result.has_speech,
        "transcript": result.transcript,
        "word_count": result.word_count,
        "suggested_category": suggest_category(
            result.transcript,
            result.duration_sec,
            result.has_speech,
            catalog_info.catalog_kind,
        ),
        "short_title": "",
    }


def _ascii(value: str) -> str:
    return value.encode("ascii", "backslashreplace").decode("ascii")


def _format_clock(seconds: float) -> str:
    total = max(0, int(round(seconds)))
    hours, remainder = divmod(total, 3600)
    minutes, secs = divmod(remainder, 60)
    return f"{hours:02d}:{minutes:02d}:{secs:02d}"


def _format_bytes(value: int) -> str:
    size = float(value)
    for suffix in ("B", "KB", "MB", "GB", "TB"):
        if size < 1024.0 or suffix == "TB":
            if suffix == "B":
                return f"{int(size)} B"
            return f"{size:.1f} {suffix}"
        size /= 1024.0
    return f"{int(value)} B"


def _output_size(path: Path) -> int:
    try:
        return path.stat().st_size
    except OSError:
        return 0


def _progress_line(
    position: int,
    total: int,
    path: Path,
    duration: float | None,
    status: str,
    eta: float | None,
) -> str:
    percentage = (100.0 * position / total) if total else 0.0
    line = f"[{position}/{total}] ({percentage:.1f}%) {_ascii(path.name)}"
    if duration is not None and duration > 0:
        line += f" ({duration:.1f}s)"
    line += f" -> {status}"
    if eta is not None:
        line += f" | ETA {_format_clock(eta)}"
    return line


def print_summary(
    speech_count: int,
    non_speech_count: int,
    skipped_existing: int,
    skipped_long: int,
    failed: int,
    output_path: Path,
) -> None:
    skipped = skipped_existing + skipped_long
    print(
        f"Summary: transcribed {speech_count + non_speech_count}, "
        f"non-speech {non_speech_count}, "
        f"skipped {skipped} ({skipped_existing} existing, {skipped_long} too long), "
        f"failed {failed}, output {_format_bytes(_output_size(output_path))}"
    )


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)

    if args.beam_size < 1:
        print("error: --beam-size must be at least 1.", file=sys.stderr)
        return 2
    if not math.isfinite(args.max_duration) or args.max_duration <= 0:
        print("error: --max-duration must be greater than 0.", file=sys.stderr)
        return 2
    if args.save_every < 1:
        print("error: --save-every must be at least 1.", file=sys.stderr)
        return 2

    input_dir = _prepare_path(args.input_dir)
    if not input_dir.is_dir():
        print(
            f"error: input folder not found: {_ascii(str(input_dir))}",
            file=sys.stderr,
        )
        return 2
    input_dir = input_dir.resolve()
    output_path = _prepare_path(args.output).resolve()
    if output_path.exists() and output_path.is_dir():
        print(
            f"error: output path is a directory: {_ascii(str(output_path))}",
            file=sys.stderr,
        )
        return 2

    catalog_path = discover_catalog_path(args.catalog)
    if catalog_path is not None and not catalog_path.is_file():
        print(
            f"warning: catalog not found: {_ascii(str(catalog_path))}; "
            "continuing without catalog metadata.",
            file=sys.stderr,
        )
        catalog_path = None
    catalog = load_catalog(catalog_path) if catalog_path is not None else None

    try:
        document, clips = load_output_document(output_path, args.model)
    except OutputFormatError as exc:
        print(f"error: {_ascii(str(exc))}", file=sys.stderr)
        return 2

    try:
        files = scan_audio_files(input_dir)
    except OSError as exc:
        print(f"error: could not scan input folder: {_ascii(str(exc))}", file=sys.stderr)
        return 2
    if not files:
        print(
            f"error: no .wav, .ogg, .mp3, or .flac files under "
            f"{_ascii(str(input_dir))}.",
            file=sys.stderr,
        )
        return 2

    existing_ids, existing_stems = (
        _existing_keys(clips) if not args.force else (set(), set())
    )
    queue: list[QueueItem] = []
    skipped_existing = 0
    skipped_long = 0
    position = 0

    for path in files:
        relative_path = _relative_path(path, input_dir)
        normalized_stem = normalize(path.stem)
        if (
            not args.force
            and (
                (_clip_key(relative_path) or "") in existing_ids
                or normalized_stem in existing_stems
            )
        ):
            skipped_existing += 1
            position += 1
            continue

        known_duration = wav_duration(path) if path.suffix.casefold() == ".wav" else None
        if (
            known_duration is not None
            and known_duration > args.max_duration
            and not args.include_long
        ):
            skipped_long += 1
            position += 1
            continue
        queue.append(QueueItem(path, relative_path, known_duration))

    total = len(files)
    print(f"Found {total} audio file(s) under {_ascii(str(input_dir))}.")
    if skipped_existing:
        print(f"Skipping {skipped_existing} already transcribed file(s).")
    if skipped_long:
        print(
            f"Skipping {skipped_long} WAV clip(s) longer than "
            f"{args.max_duration:g} seconds."
        )
    print(f"Output: {_ascii(str(output_path))}")

    if not queue:
        print("No new clips to transcribe.")
        if not output_path.exists():
            try:
                save_document(output_path, document)
            except OSError as exc:
                print(
                    f"error: could not write {_ascii(str(output_path))}: "
                    f"{_ascii(str(exc))}",
                    file=sys.stderr,
                )
                print_summary(0, 0, skipped_existing, skipped_long, 0, output_path)
                return 1
        print_summary(0, 0, skipped_existing, skipped_long, 0, output_path)
        return 0

    try:
        model = create_model(args.model, args.device, args.compute_type)
    except KeyboardInterrupt:
        print("\nInterrupted before transcription started.", file=sys.stderr)
        return 130
    except Exception as exc:
        print(f"error: could not load model: {_ascii(str(exc))}", file=sys.stderr)
        return 2

    index_by_id = {
        (_clip_key(clip.get("id")) or ""): index
        for index, clip in enumerate(document["clips"])
        if _clip_key(clip.get("id"))
    }
    speech_count = 0
    non_speech_count = 0
    failed = 0
    completed_since_save = 0
    dirty = False
    save_error: OSError | None = None
    interrupted = False
    loop_started = time.monotonic()
    document["model"] = args.model

    try:
        for queue_index, item in enumerate(queue, start=1):
            position += 1
            try:
                result = transcribe_clip(
                    model=model,
                    path=item.path,
                    beam_size=args.beam_size,
                    max_duration=args.max_duration,
                    include_long=args.include_long,
                    known_duration=item.known_duration,
                )
            except Exception as exc:
                failed += 1
                elapsed = time.monotonic() - loop_started
                remaining = len(queue) - queue_index
                eta = elapsed / queue_index * remaining if queue_index else None
                print(
                    _progress_line(
                        position,
                        total,
                        item.path,
                        item.known_duration,
                        "failed",
                        eta,
                    ),
                    flush=True,
                )
                print(
                    f"warning: failed to transcribe {_ascii(item.relative_path)}: "
                    f"{_ascii(str(exc))}",
                    file=sys.stderr,
                )
                continue

            if result.too_long:
                skipped_long += 1
                elapsed = time.monotonic() - loop_started
                remaining = len(queue) - queue_index
                eta = elapsed / queue_index * remaining if queue_index else None
                print(
                    _progress_line(
                        position,
                        total,
                        item.path,
                        result.duration_sec,
                        f"skipped (longer than {args.max_duration:g}s)",
                        eta,
                    ),
                    flush=True,
                )
                continue

            catalog_info = (
                catalog.enrich(item.relative_path) if catalog else ClipCatalogInfo()
            )
            entry = make_clip_entry(item, result, catalog_info)
            entry_id = _clip_key(entry["id"]) or ""
            if entry_id in index_by_id:
                document["clips"][index_by_id[entry_id]] = entry
            else:
                index_by_id[entry_id] = len(document["clips"])
                document["clips"].append(entry)
            dirty = True
            completed_since_save += 1
            if result.has_speech:
                speech_count += 1
                status = f"{result.word_count} words"
            else:
                non_speech_count += 1
                status = "no speech"

            elapsed = time.monotonic() - loop_started
            remaining = len(queue) - queue_index
            eta = elapsed / queue_index * remaining if queue_index else None
            print(
                _progress_line(
                    position,
                    total,
                    item.path,
                    result.duration_sec,
                    status,
                    eta,
                ),
                flush=True,
            )

            if completed_since_save >= args.save_every:
                try:
                    save_document(output_path, document)
                except OSError as exc:
                    save_error = exc
                    break
                completed_since_save = 0
    except KeyboardInterrupt:
        interrupted = True

    if dirty or not output_path.exists():
        try:
            save_document(output_path, document)
        except OSError as exc:
            save_error = exc
        except KeyboardInterrupt:
            interrupted = True
            print(
                "\nInterrupted while saving; the previous output file is intact.",
                file=sys.stderr,
            )
        else:
            save_error = None

    if save_error is not None:
        print(
            f"error: could not write {_ascii(str(output_path))}: "
            f"{_ascii(str(save_error))}",
            file=sys.stderr,
        )
        print_summary(
            speech_count,
            non_speech_count,
            skipped_existing,
            skipped_long,
            failed,
            output_path,
        )
        return 1

    if interrupted:
        print("Interrupted. Completed transcripts were saved.")
        print_summary(
            speech_count,
            non_speech_count,
            skipped_existing,
            skipped_long,
            failed,
            output_path,
        )
        return 130

    print_summary(
        speech_count,
        non_speech_count,
        skipped_existing,
        skipped_long,
        failed,
        output_path,
    )
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except KeyboardInterrupt:
        print("\nInterrupted.", file=sys.stderr)
        raise SystemExit(130)

