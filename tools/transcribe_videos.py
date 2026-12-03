#!/usr/bin/env python3
"""Extract audio from local game videos and transcribe it offline."""

from __future__ import annotations

import argparse
import json
import math
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import wave
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Iterable

FORMAT_VERSION = "crabforge-video-transcripts-v1"
LANGUAGE = "en"
DEFAULT_MODEL = "small"
DEFAULT_SAVE_EVERY = 20
VIDEO_EXTENSIONS = frozenset(
    {".bk2", ".mp4", ".mov", ".mkv", ".avi", ".wav"}
)
CREATE_NO_WINDOW = 0x08000000 if os.name == "nt" else 0

NON_SPEECH_TAG_RE = re.compile(
    r"[\[(]\s*(?:music|applause|laughter|silence|blank_audio|inaudible|noise|"
    r"sound effect|sighs?|clears? throat|background noise)"
    r"(?:\s+(?:playing|continues|fades|in the background))?\s*[\])]",
    re.IGNORECASE,
)
WORD_RE = re.compile(r"\w+(?:['\-]\w+)*", re.UNICODE)
DURATION_RE = re.compile(
    r"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)"
)
ARCHIVE_OFFSET_RE = re.compile(
    r"(?i)(?P<archive>[a-z0-9_.-]+\.(?:rpf|awc))"
    r"[@._-]+(?P<offset>0x[0-9a-f]+|[0-9a-f]{8,16})"
)
OFFSET_RE = re.compile(r"(?i)(?<![0-9a-f])(0x[0-9a-f]{3,16})(?![0-9a-f])")
ARCHIVE_RE = re.compile(r"(?i)(?<![a-z0-9_.-])([a-z0-9_.-]+\.rpf)(?![a-z0-9_.-])")

STOPWORDS = frozenset(
    """
    a about above after again against all almost also although always am among
    an and another any anyone anything are around as ask asked at away be
    became because become been before being below best better between both
    but by call came can cannot could did do does doing done down during each
    either else enough even ever every everyone everything few find first for
    from further get gets getting give go going good got great had has have
    having he her here hers herself him himself his how however i if in into
    is it its itself just keep know knows last least less let like likely
    little look lot made make makes many may maybe me might more most much
    must my myself near need never new next no nobody none nor not nothing now
    of off often on once one only or other others our ours ourselves out over
    own put quite rather really right said same say says see seem seems she
    should since so some somebody someone something still such sure take than
    thank thanks that the their theirs them themselves then there these they
    thing things think this those though through thus time to too toward try
    two under until up upon us use used using very want wanted was way we well
    went were what whatever when where whether which while who whole whom why
    will with within without would yes yet you your yours yourself yourselves
    okay alright yeah yep nope hey hello hi oh ah um uh huh
    """.split()
)

DEFAULT_OUTPUT = (
    Path(
        os.environ.get(
            "LOCALAPPDATA",
            str(Path.home() / "AppData" / "Local"),
        )
    )
    / "RageForge"
    / "video_transcripts.json"
)
LASTFOLDER_PATH = (
    Path(
        os.environ.get(
            "LOCALAPPDATA",
            str(Path.home() / "AppData" / "Local"),
        )
    )
    / "RageForge"
    / "lastfolder.txt"
)
REPO_ROOT = Path(__file__).resolve().parent.parent
CLI_CANDIDATES = (
    REPO_ROOT / "src" / "RageForge.Cli" / "bin" / "Release" / "net10.0" / "rageforge.exe",
    REPO_ROOT / "src" / "RageForge.Cli" / "bin" / "Release" / "net10.0" / "win-x64" / "rageforge.exe",
)


class InputError(Exception):
    """Raised when local inputs cannot be used safely."""


@dataclass(frozen=True)
class VideoJob:
    path: Path
    relative_path: str
    video_id: str
    archive_hint: str | None


@dataclass
class AudioExtraction:
    path: Path | None
    extractor: str
    has_audio: bool
    duration_sec: float
    error: str | None = None
    failed: bool = False


@dataclass
class TranscriptionResult:
    transcript: str
    transcript_en: str | None
    detected_language: str | None
    has_speech: bool
    word_count: int
    keywords: list[str]
    short_title: str
    duration_sec: float


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=(
            "Extract audio-only tracks from local game videos and transcribe "
            "them offline with faster-whisper."
        ),
        epilog=(
            "Examples:\n"
            "  python tools/transcribe_videos.py --input-dir video_bk2s\n"
            "  python tools/transcribe_videos.py --from-game\n"
            "  python tools/transcribe_videos.py --input-dir clips --auto-title\n"
        ),
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    parser.add_argument(
        "--input-dir",
        type=Path,
        default=None,
        help="Folder scanned recursively for .bk2, .mp4, .mov, .mkv, .avi, and .wav files.",
    )
    parser.add_argument(
        "--from-game",
        action="store_true",
        help=(
            "Read lastfolder.txt and export videos from the game with the local "
            "RageForge CLI. Ignored when --input-dir is supplied."
        ),
    )
    parser.add_argument(
        "--radvideo",
        type=Path,
        default=None,
        help="Optional path to radvideo64.exe for BK2 audio fallback.",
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
        help=f"Local faster-whisper model name. Default: {DEFAULT_MODEL}",
    )
    parser.add_argument(
        "--device",
        choices=("auto", "cuda", "cpu"),
        default="auto",
        help="Inference device. Default: auto (CUDA when available).",
    )
    parser.add_argument(
        "--compute-type",
        default=None,
        help="Compute type. Default: float16 on CUDA, int8 on CPU.",
    )
    parser.add_argument(
        "--beam-size",
        type=int,
        default=5,
        help="Beam size passed to faster-whisper. Default: 5",
    )
    parser.add_argument(
        "--save-every",
        type=int,
        default=DEFAULT_SAVE_EVERY,
        help="Atomically save every N completed videos. Default: 20",
    )
    parser.add_argument(
        "--force",
        action="store_true",
        help="Reprocess videos that already exist in the output file.",
    )
    parser.add_argument(
        "--auto-title",
        action="store_true",
        help="Generate a concise English short_title from the English text.",
    )
    return parser.parse_args(argv)


def prepare_path(value: Path) -> Path:
    return Path(os.path.expandvars(str(value))).expanduser()


def text_safe(value: str) -> str:
    return value.encode("ascii", "backslashreplace").decode("ascii")


def format_clock(seconds: float) -> str:
    total = max(0, int(round(seconds)))
    hours, remainder = divmod(total, 3600)
    minutes, secs = divmod(remainder, 60)
    return f"{hours:02d}:{minutes:02d}:{secs:02d}"


def format_size_kb(value: int) -> str:
    return f"{value / 1024.0:.1f} KB"


def scan_videos(input_dir: Path) -> list[VideoJob]:
    paths: list[Path] = []
    errors: list[OSError] = []

    def on_error(exc: OSError) -> None:
        errors.append(exc)

    for root, directories, names in os.walk(input_dir, onerror=on_error):
        directories.sort(key=str.casefold)
        for name in sorted(names, key=str.casefold):
            path = Path(root) / name
            if path.suffix.casefold() not in VIDEO_EXTENSIONS:
                continue
            try:
                if path.is_file():
                    paths.append(path)
            except OSError:
                continue

    for error in errors:
        print(
            f"warning: could not scan part of {text_safe(str(input_dir))}: "
            f"{text_safe(str(error))}",
            file=sys.stderr,
        )

    paths.sort(key=lambda path: relative_path(path, input_dir).casefold())
    jobs: list[VideoJob] = []
    for path in paths:
        rel = relative_path(path, input_dir)
        video_id = Path(rel).with_suffix("").as_posix()
        jobs.append(
            VideoJob(
                path=path,
                relative_path=rel,
                video_id=video_id,
                archive_hint=parse_archive_hint(rel),
            )
        )
    return jobs


def relative_path(path: Path, root: Path) -> str:
    try:
        return path.relative_to(root).as_posix()
    except ValueError:
        return path.name


def parse_archive_hint(relative: str) -> str | None:
    stem = Path(relative).stem
    match = ARCHIVE_OFFSET_RE.search(stem)
    if match:
        archive = match.group("archive")
        offset_text = match.group("offset")
        offset = int(offset_text[2:], 16) if offset_text.casefold().startswith("0x") else int(offset_text, 16)
        return f"{archive}@0x{offset:x}"
    match = OFFSET_RE.search(stem)
    if match:
        return f"0x{int(match.group(1), 16):x}"
    match = ARCHIVE_RE.search(stem)
    if match:
        return match.group(1)
    return None


def find_ffmpeg() -> str | None:
    return shutil.which("ffmpeg") or shutil.which("ffmpeg.exe")


def find_ffprobe() -> str | None:
    return shutil.which("ffprobe") or shutil.which("ffprobe.exe")


def find_radvideo(explicit: Path | None) -> str | None:
    if explicit is not None:
        path = prepare_path(explicit)
        if path.is_file():
            return str(path)
        print(
            f"warning: radvideo not found at {text_safe(str(path))}; searching.",
            file=sys.stderr,
        )
    for name in ("radvideo64.exe", "radvideo.exe"):
        found = shutil.which(name)
        if found:
            return found
    candidates = (
        REPO_ROOT / "radvideo64.exe",
        REPO_ROOT / "src" / "RageForge.Gui" / "bin" / "Release" / "net10.0" / "radvideo64.exe",
        REPO_ROOT / "src" / "RageForge.Cli" / "bin" / "Release" / "net10.0" / "radvideo64.exe",
        REPO_ROOT / "src" / "RageForge.Gui" / "bin" / "Debug" / "net10.0" / "radvideo64.exe",
        Path(sys.executable).resolve().parent / "radvideo64.exe",
        Path.cwd() / "radvideo64.exe",
        Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "RADVideo" / "radvideo64.exe",
        Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "RADVideo" / "radvideo64.exe",
    )
    for candidate in candidates:
        if candidate.is_file():
            return str(candidate)
    return None


def find_cli() -> Path | None:
    for candidate in CLI_CANDIDATES:
        if candidate.is_file():
            return candidate
    return None


def load_lastfolder() -> Path:
    if not LASTFOLDER_PATH.is_file():
        raise InputError(
            f"lastfolder file not found: {LASTFOLDER_PATH}; use --input-dir."
        )
    try:
        value = LASTFOLDER_PATH.read_text(encoding="utf-8-sig").strip()
    except OSError as exc:
        raise InputError(f"could not read {LASTFOLDER_PATH}: {exc}") from exc
    value = value.strip().strip('"').strip("'")
    if not value:
        raise InputError("lastfolder.txt is empty; use --input-dir.")
    game_root = Path(value)
    if not game_root.is_dir():
        raise InputError(f"game root from lastfolder.txt not found: {game_root}")
    return game_root


def export_videos_from_game() -> tuple[Path, tempfile.TemporaryDirectory[str]]:
    game_root = load_lastfolder()
    cli = find_cli()
    if cli is None:
        raise InputError(
            "RageForge CLI not found at src/RageForge.Cli/bin/Release/net10.0/rageforge.exe"
        )
    temp_dir = tempfile.TemporaryDirectory(prefix="crabforge-video-export-")
    temp_path = Path(temp_dir.name)
    print("Exporting video files from the game to a temporary folder...")
    command = [
        str(cli),
        "export-all",
        str(game_root),
        "Video",
        str(temp_path),
    ]
    try:
        result = subprocess.run(
            command,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            cwd=str(REPO_ROOT),
            creationflags=CREATE_NO_WINDOW,
        )
    except OSError as exc:
        temp_dir.cleanup()
        raise InputError(f"could not start RageForge CLI export: {exc}") from exc
    if result.returncode != 0:
        detail = (result.stderr or result.stdout or "").strip()
        if len(detail) > 1200:
            detail = detail[-1200:]
        temp_dir.cleanup()
        raise InputError(
            f"RageForge CLI export failed with exit code {result.returncode}: {detail}"
        )
    print("Export complete.")
    return temp_path, temp_dir


def run_command(
    command: list[str],
    timeout: float = 1800.0,
) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        command,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
        creationflags=CREATE_NO_WINDOW,
    )


def is_no_audio_message(message: str) -> bool:
    lower = message.casefold()
    patterns = (
        "does not contain any stream",
        "output file #0 does not contain any stream",
        "no audio stream",
        "no audio streams",
        "does not have any audio",
        "doesn't have any audio",
        "no sound",
        "no audio",
        "audio: 0",
    )
    return any(pattern in lower for pattern in patterns)


def wav_duration(path: Path) -> float | None:
    try:
        with wave.open(str(path), "rb") as handle:
            rate = handle.getframerate()
            if rate <= 0:
                return None
            return handle.getnframes() / float(rate)
    except (OSError, EOFError, wave.Error):
        return None


def probe_duration(
    path: Path,
    ffprobe: str | None,
    ffmpeg: str | None,
    known_text: str = "",
) -> float:
    if path.suffix.casefold() == ".wav":
        duration = wav_duration(path)
        if duration is not None and duration >= 0:
            return duration
    if ffprobe:
        try:
            result = run_command(
                [
                    ffprobe,
                    "-v",
                    "error",
                    "-show_entries",
                    "format=duration",
                    "-of",
                    "default=noprint_wrappers=1:nokey=1",
                    str(path),
                ],
                timeout=60.0,
            )
            text = (result.stdout or "").strip()
            if text:
                value = float(text)
                if math.isfinite(value) and value >= 0:
                    return value
        except (OSError, ValueError, subprocess.SubprocessError):
            pass
    for text in (known_text,):
        match = DURATION_RE.search(text)
        if match:
            hours = int(match.group(1))
            minutes = int(match.group(2))
            seconds = float(match.group(3))
            return hours * 3600 + minutes * 60 + seconds
    if ffmpeg:
        try:
            result = run_command(
                [ffmpeg, "-hide_banner", "-i", str(path)],
                timeout=60.0,
            )
            match = DURATION_RE.search((result.stderr or "") + (result.stdout or ""))
            if match:
                hours = int(match.group(1))
                minutes = int(match.group(2))
                seconds = float(match.group(3))
                return hours * 3600 + minutes * 60 + seconds
        except (OSError, subprocess.SubprocessError):
            pass
    return 0.0


def extract_with_ffmpeg(
    source: Path,
    target: Path,
    ffmpeg: str,
) -> tuple[bool, str]:
    try:
        if target.exists():
            target.unlink()
    except OSError:
        pass
    try:
        result = run_command(
            [
                ffmpeg,
                "-y",
                "-v",
                "error",
                "-i",
                str(source),
                "-vn",
                "-ac",
                "1",
                "-ar",
                "16000",
                "-c:a",
                "pcm_s16le",
                str(target),
            ]
        )
    except (OSError, subprocess.SubprocessError) as exc:
        return False, str(exc)
    detail = (result.stderr or result.stdout or "").strip()
    if result.returncode == 0 and target.is_file() and target.stat().st_size > 44:
        return True, detail
    return False, detail


def parse_bk2_header(path: Path) -> tuple[float | None, list[int]] | None:
    try:
        with path.open("rb") as handle:
            data = handle.read(512)
    except OSError:
        return None
    if len(data) < 48 or data[:3] != b"KB2" or not (ord("a") <= data[3] <= ord("z")):
        return None
    frames = struct.unpack_from("<I", data, 8)[0]
    fps_num = struct.unpack_from("<I", data, 28)[0]
    fps_den = struct.unpack_from("<I", data, 32)[0]
    duration: float | None = None
    if frames > 0 and fps_num > 0 and fps_den > 0:
        fps = fps_num / float(fps_den)
        if fps > 0:
            duration = frames / fps
    count = struct.unpack_from("<I", data, 40)[0]
    track_ids: list[int] = []
    if 1 <= count <= 32:
        table_base = 48 if data[3] >= ord("g") else 44
        if table_base + count * 12 <= len(data):
            id_start = table_base + count * 8
            track_ids = [
                struct.unpack_from("<I", data, id_start + i * 4)[0]
                for i in range(count)
            ]
    return duration, track_ids


def extract_with_radvideo(
    source: Path,
    target: Path,
    radvideo: str,
    track_id: int | None = None,
) -> tuple[bool, str]:
    try:
        if target.exists():
            target.unlink()
    except OSError:
        pass
    command = [
        radvideo,
        "BinkConv",
        str(source),
        str(target),
        "/NoVideo",
    ]
    if track_id is not None:
        command.append(f"/InputTrack{track_id}")
    command.extend(["/O", "/#"])
    try:
        result = run_command(command, timeout=120.0)
    except (OSError, subprocess.SubprocessError) as exc:
        return False, str(exc)
    detail = (result.stderr or result.stdout or "").strip()
    if result.returncode == 0 and target.is_file() and target.stat().st_size > 44:
        return True, detail
    return False, detail


def normalize_rad_audio(
    source: Path,
    target: Path,
    ffmpeg: str | None,
) -> Path:
    if ffmpeg is None:
        return source
    try:
        if target.exists():
            target.unlink()
    except OSError:
        pass
    try:
        result = run_command(
            [
                ffmpeg,
                "-y",
                "-v",
                "error",
                "-i",
                str(source),
                "-vn",
                "-ac",
                "1",
                "-ar",
                "16000",
                "-c:a",
                "pcm_s16le",
                str(target),
            ]
        )
    except (OSError, subprocess.SubprocessError):
        return source
    if result.returncode == 0 and target.is_file() and target.stat().st_size > 44:
        return target
    return source


def extract_audio(
    job: VideoJob,
    temp_dir: Path,
    ffmpeg: str | None,
    radvideo: str | None,
    ffprobe: str | None,
) -> AudioExtraction:
    source = job.path
    suffix = source.suffix.casefold()

    if suffix == ".wav":
        try:
            size = source.stat().st_size
        except OSError as exc:
            return AudioExtraction(
                None,
                "none",
                False,
                0.0,
                f"could not read WAV: {exc}",
                True,
            )
        if size <= 0:
            return AudioExtraction(
                None,
                "none",
                False,
                0.0,
                "WAV file is empty",
                True,
            )
        duration = wav_duration(source) or 0.0
        return AudioExtraction(source, "direct_wav", True, duration)

    target = temp_dir / "audio.wav"
    if suffix == ".bk2":
        bk2_header = parse_bk2_header(source)
        bk2_duration = (
            bk2_header[0]
            if bk2_header is not None and bk2_header[0] is not None
            else None
        )
        bk2_tracks = bk2_header[1] if bk2_header is not None else None
        if bk2_tracks is not None and len(bk2_tracks) == 0:
            duration = (
                bk2_duration
                if bk2_duration is not None
                else probe_duration(source, ffprobe, ffmpeg)
            )
            return AudioExtraction(None, "none", False, duration)
        rad_error = ""
        if radvideo is not None:
            rad_target = temp_dir / "rad_audio.wav"
            preferred_track = min(bk2_tracks) if bk2_tracks else None
            ok, rad_error = extract_with_radvideo(
                source, rad_target, radvideo, track_id=preferred_track
            )
            if ok:
                final = normalize_rad_audio(
                    rad_target,
                    temp_dir / "audio_rad_normalized.wav",
                    ffmpeg,
                )
                duration = wav_duration(final) or bk2_duration or 0.0
                return AudioExtraction(final, "radvideo", True, duration)
        ffmpeg_error = ""
        if ffmpeg is not None:
            ok, ffmpeg_error = extract_with_ffmpeg(source, target, ffmpeg)
            if ok:
                duration = wav_duration(target) or bk2_duration or 0.0
                return AudioExtraction(target, "ffmpeg", True, duration)
        if is_no_audio_message(ffmpeg_error) or is_no_audio_message(rad_error):
            duration = (
                bk2_duration
                if bk2_duration is not None
                else probe_duration(
                    source, ffprobe, ffmpeg, ffmpeg_error + "\n" + rad_error
                )
            )
            return AudioExtraction(None, "none", False, duration)
        detail = rad_error or ffmpeg_error or "BK2 audio extraction failed"
        if radvideo is None:
            detail = "ffmpeg could not extract BK2 audio and radvideo was not found"
        return AudioExtraction(
            None,
            "none",
            False,
            bk2_duration
            if bk2_duration is not None
            else probe_duration(source, ffprobe, ffmpeg, ffmpeg_error),
            f"BK2 audio extraction failed: {detail}",
            True,
        )

    ffmpeg_error = ""
    if ffmpeg is not None:
        ok, ffmpeg_error = extract_with_ffmpeg(source, target, ffmpeg)
        if ok:
            duration = wav_duration(target) or 0.0
            return AudioExtraction(target, "ffmpeg", True, duration)

    ffmpeg_no_audio = is_no_audio_message(ffmpeg_error)

    if ffmpeg_no_audio:
        duration = probe_duration(
            source, ffprobe, ffmpeg, ffmpeg_error
        )
        return AudioExtraction(None, "none", False, duration)

    if ffmpeg is None:
        return AudioExtraction(
            None,
            "none",
            False,
            probe_duration(source, ffprobe, ffmpeg),
            "ffmpeg was not found",
            True,
        )
    return AudioExtraction(
        None,
        "none",
        False,
        probe_duration(source, ffprobe, ffmpeg, ffmpeg_error),
        f"ffmpeg audio extraction failed: {ffmpeg_error or 'unknown error'}",
        True,
    )


def clean_transcript(parts: Iterable[str]) -> str:
    text = " ".join(part.strip() for part in parts if part and part.strip())
    text = NON_SPEECH_TAG_RE.sub(" ", text)
    text = " ".join(text.split())
    words = WORD_RE.findall(text)
    return text if words else ""


def count_words(text: str) -> int:
    return len(WORD_RE.findall(text))


def extract_keywords(text: str) -> list[str]:
    if not text.strip():
        return []
    tokens = re.findall(r"[A-Za-z][A-Za-z'\-]*", text)
    counts: dict[str, int] = {}
    first: dict[str, int] = {}
    for index, token in enumerate(tokens):
        word = token.casefold().strip("'-")
        if len(word) < 3 or word in STOPWORDS:
            continue
        counts[word] = counts.get(word, 0) + 1
        first.setdefault(word, index)
    if not counts:
        return []
    ordered = sorted(
        counts,
        key=lambda word: (
            -counts[word],
            -len(word),
            first[word],
            word,
        ),
    )
    return ordered[:6]


def make_short_title(english_text: str, enabled: bool) -> str:
    if not enabled or not english_text.strip():
        return ""
    text = " ".join(english_text.split())
    sentence = re.split(r"(?<=[.!?])\s+", text, maxsplit=1)[0].strip()
    if not sentence:
        return ""
    if len(sentence) <= 48:
        return sentence
    cut = sentence[:45]
    if " " in cut:
        cut = cut.rsplit(" ", 1)[0]
    return cut.rstrip(" ,.;:-") + "..."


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
        f"Loading model {text_safe(model_name)} on {device} "
        f"({selected_compute})...",
        flush=True,
    )
    try:
        return WhisperModel(
            model_name,
            device=device,
            compute_type=selected_compute,
            local_files_only=True,
        )
    except Exception as exc:
        if requested_device != "auto" or device != "cuda":
            raise
        fallback_compute = compute_type or "int8"
        print(
            "warning: CUDA model initialization failed; trying CPU "
            f"with {fallback_compute}. Reason: {text_safe(str(exc))}",
            file=sys.stderr,
        )
        return WhisperModel(
            model_name,
            device="cpu",
            compute_type=fallback_compute,
            local_files_only=True,
        )


def transcribe_audio(
    model: Any,
    audio_path: Path,
    args: argparse.Namespace,
) -> TranscriptionResult:
    segments, info = model.transcribe(
        str(audio_path),
        language=None,
        task="transcribe",
        beam_size=args.beam_size,
        vad_filter=True,
    )
    parts: list[str] = []
    for segment in segments:
        text = str(getattr(segment, "text", "")).strip()
        if text:
            parts.append(text)
    transcript = clean_transcript(parts)
    word_count = count_words(transcript)
    has_speech = word_count > 0

    raw_language = getattr(info, "language", None)
    detected_language = (
        str(raw_language).casefold() if raw_language else None
    )
    info_duration = getattr(info, "duration", None)
    duration = 0.0
    if info_duration is not None:
        try:
            value = float(info_duration)
            if math.isfinite(value) and value >= 0:
                duration = value
        except (TypeError, ValueError):
            pass

    transcript_en: str | None = None
    if has_speech and detected_language != "en":
        try:
            translate_segments, _translate_info = model.transcribe(
                str(audio_path),
                language=detected_language,
                task="translate",
                beam_size=args.beam_size,
                vad_filter=True,
            )
            translated_parts: list[str] = []
            for segment in translate_segments:
                text = str(getattr(segment, "text", "")).strip()
                if text:
                    translated_parts.append(text)
            translated = clean_transcript(translated_parts)
            if translated:
                transcript_en = translated
            else:
                print(
                    "warning: English translation returned no text.",
                    file=sys.stderr,
                )
        except Exception as exc:
            print(
                f"warning: English translation failed: {text_safe(str(exc))}",
                file=sys.stderr,
            )

    if transcript_en is not None:
        english_text = transcript_en
    elif detected_language == "en":
        english_text = transcript
    else:
        english_text = ""

    keywords = extract_keywords(english_text) if has_speech else []
    short_title = make_short_title(english_text, args.auto_title)
    return TranscriptionResult(
        transcript=transcript,
        transcript_en=transcript_en,
        detected_language=detected_language,
        has_speech=has_speech,
        word_count=word_count,
        keywords=keywords,
        short_title=short_title,
        duration_sec=duration,
    )


def load_output(
    path: Path,
    model_name: str,
) -> tuple[dict[str, Any], list[dict[str, Any]]]:
    if not path.exists():
        videos: list[dict[str, Any]] = []
        return {
            "format": FORMAT_VERSION,
            "language": LANGUAGE,
            "model": model_name,
            "summary": {
                "total_videos": 0,
                "with_speech": 0,
                "no_speech": 0,
                "no_audio": 0,
                "failed": 0,
            },
            "videos": videos,
        }, videos
    try:
        with path.open("r", encoding="utf-8-sig") as handle:
            data = json.load(handle)
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise InputError(f"could not read existing output {path}: {exc}") from exc
    if not isinstance(data, dict) or data.get("format") != FORMAT_VERSION:
        raise InputError(
            f"existing output is not {FORMAT_VERSION}; refusing to overwrite it"
        )
    videos = data.get("videos")
    if not isinstance(videos, list):
        raise InputError("existing output has no videos list")
    for index, video in enumerate(videos):
        if not isinstance(video, dict):
            raise InputError(f"existing output video {index} is not an object")
        if not isinstance(video.get("video_id"), str) or not video["video_id"].strip():
            if not isinstance(video.get("relative_path"), str):
                raise InputError(
                    f"existing output video {index} has no video_id or relative_path"
                )
    return {
        "format": FORMAT_VERSION,
        "language": LANGUAGE,
        "model": model_name,
        "summary": {
            "total_videos": 0,
            "with_speech": 0,
            "no_speech": 0,
            "no_audio": 0,
            "failed": 0,
        },
        "videos": videos,
    }, videos


def normalize_key(value: Any) -> str:
    return str(value).strip().replace("\\", "/").casefold() if value is not None else ""


def index_existing(
    videos: list[dict[str, Any]],
) -> tuple[dict[str, int], dict[str, int]]:
    by_id: dict[str, int] = {}
    by_path: dict[str, int] = {}
    for index, video in enumerate(videos):
        video_id = normalize_key(video.get("video_id"))
        relative = normalize_key(video.get("relative_path"))
        if video_id:
            by_id.setdefault(video_id, index)
        if relative:
            by_path.setdefault(relative, index)
    return by_id, by_path


def compute_summary(
    videos: list[dict[str, Any]],
    failed: int,
) -> dict[str, int]:
    with_speech = sum(1 for video in videos if bool(video.get("has_speech")))
    no_audio = sum(1 for video in videos if not bool(video.get("has_audio")))
    no_speech = sum(
        1
        for video in videos
        if bool(video.get("has_audio")) and not bool(video.get("has_speech"))
    )
    return {
        "total_videos": len(videos),
        "with_speech": with_speech,
        "no_speech": no_speech,
        "no_audio": no_audio,
        "failed": failed,
    }


def save_output(
    path: Path,
    document: dict[str, Any],
    failed: int,
) -> None:
    output = {
        "format": FORMAT_VERSION,
        "language": LANGUAGE,
        "model": document.get("model", DEFAULT_MODEL),
        "summary": compute_summary(document["videos"], failed),
        "videos": document["videos"],
    }
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name + ".tmp")
    try:
        with temporary.open("w", encoding="utf-8", newline="\n") as handle:
            json.dump(output, handle, ensure_ascii=False, indent=2)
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


def ensure_entry_index(
    videos: list[dict[str, Any]],
    entry: dict[str, Any],
    by_id: dict[str, int],
    by_path: dict[str, int],
) -> None:
    video_id = normalize_key(entry.get("video_id"))
    relative = normalize_key(entry.get("relative_path"))
    index = by_id.get(video_id)
    if index is None:
        index = by_path.get(relative)
    if index is not None and 0 <= index < len(videos):
        old = videos[index]
        old_id = normalize_key(old.get("video_id"))
        old_path = normalize_key(old.get("relative_path"))
        if old_id and by_id.get(old_id) == index:
            by_id.pop(old_id, None)
        if old_path and by_path.get(old_path) == index:
            by_path.pop(old_path, None)
        videos[index] = entry
    else:
        index = len(videos)
        videos.append(entry)
    if video_id:
        by_id[video_id] = index
    if relative:
        by_path[relative] = index


def format_eta(seconds: float | None) -> str:
    if seconds is None or not math.isfinite(seconds) or seconds < 0:
        return "--:--:--"
    return format_clock(seconds)


def progress_line(
    position: int,
    total: int,
    job: VideoJob,
    duration: float,
    status: str,
    eta: float | None,
) -> str:
    percentage = 100.0 * position / total if total else 0.0
    line = (
        f"[{position}/{total}] ({percentage:.1f}%) "
        f"{text_safe(job.path.name)}"
    )
    if duration > 0:
        line += f" ({duration:.1f}s)"
    line += f" -> {status}"
    line += f" | ETA {format_eta(eta)}"
    return line


def final_summary(
    transcribed: int,
    no_speech: int,
    no_audio: int,
    skipped: int,
    failed: int,
    output_path: Path,
) -> None:
    size = 0
    try:
        size = output_path.stat().st_size
    except OSError:
        pass
    print(
        f"Summary: transcribed {transcribed}, no-speech {no_speech}, "
        f"no-audio {no_audio}, skipped {skipped}, failed {failed}, "
        f"output {format_size_kb(size)}"
    )


def make_no_audio_entry(job: VideoJob, duration: float) -> dict[str, Any]:
    return {
        "video_id": job.video_id,
        "file_name": job.path.name,
        "relative_path": job.relative_path,
        "archive_hint": job.archive_hint,
        "duration_sec": round(float(duration), 2),
        "has_audio": False,
        "has_speech": False,
        "audio_extractor": "none",
        "word_count": 0,
        "keywords": [],
        "short_title": "",
        "transcript": "",
        "detected_language": None,
        "transcript_en": None,
    }


def make_transcript_entry(
    job: VideoJob,
    extraction: AudioExtraction,
    result: TranscriptionResult,
    duration: float,
) -> dict[str, Any]:
    return {
        "video_id": job.video_id,
        "file_name": job.path.name,
        "relative_path": job.relative_path,
        "archive_hint": job.archive_hint,
        "duration_sec": round(float(duration), 2),
        "has_audio": extraction.has_audio,
        "has_speech": result.has_speech,
        "audio_extractor": extraction.extractor,
        "word_count": result.word_count,
        "keywords": result.keywords,
        "short_title": result.short_title,
        "transcript": result.transcript,
        "detected_language": result.detected_language,
        "transcript_en": result.transcript_en,
    }


def validate_args(args: argparse.Namespace) -> None:
    if args.beam_size < 1:
        raise InputError("--beam-size must be at least 1")
    if args.save_every < 1:
        raise InputError("--save-every must be at least 1")
    if args.input_dir is None and not args.from_game:
        raise InputError("either --input-dir or --from-game is required")


def prepare_input(
    args: argparse.Namespace,
) -> tuple[Path, tempfile.TemporaryDirectory[str] | None]:
    if args.input_dir is not None:
        input_dir = prepare_path(args.input_dir)
        if args.from_game:
            print("Using supplied --input-dir; skipping game export.")
        if not input_dir.is_dir():
            raise InputError(f"input folder not found: {input_dir}")
        return input_dir.resolve(), None
    return export_videos_from_game()


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    try:
        validate_args(args)
    except InputError as exc:
        print(f"error: {text_safe(str(exc))}", file=sys.stderr)
        return 2

    output_path = prepare_path(args.output).resolve()
    if output_path.exists() and output_path.is_dir():
        print(
            f"error: output path is a directory: {text_safe(str(output_path))}",
            file=sys.stderr,
        )
        return 2

    export_temp: tempfile.TemporaryDirectory[str] | None = None
    interrupted = False
    try:
        input_dir, export_temp = prepare_input(args)
        jobs = scan_videos(input_dir)
        if not jobs:
            print(
                f"error: no supported video files under {text_safe(str(input_dir))}.",
                file=sys.stderr,
            )
            return 2

        try:
            document, videos = load_output(output_path, args.model)
        except InputError as exc:
            print(f"error: {text_safe(str(exc))}", file=sys.stderr)
            return 2

        by_id, by_path = index_existing(videos)
        skipped = 0
        queue: list[VideoJob] = []
        for job in jobs:
            if not args.force and (
                normalize_key(job.video_id) in by_id
                or normalize_key(job.relative_path) in by_path
            ):
                skipped += 1
                continue
            queue.append(job)

        total = len(jobs)
        print(f"Found {total} video file(s) under {text_safe(str(input_dir))}.")
        if skipped:
            print(f"Skipping {skipped} already processed video(s).")
        print(f"Output: {text_safe(str(output_path))}")

        if not queue:
            print("No new videos to transcribe.")
            try:
                save_output(output_path, document, 0)
            except OSError as exc:
                print(
                    f"error: could not write output: {text_safe(str(exc))}",
                    file=sys.stderr,
                )
                return 1
            final_summary(0, 0, 0, skipped, 0, output_path)
            return 0

        ffmpeg = find_ffmpeg()
        ffprobe = find_ffprobe()
        radvideo = find_radvideo(args.radvideo)
        if ffmpeg is None:
            print(
                "warning: ffmpeg was not found on PATH; non-WAV video audio "
                "extraction may fail.",
                file=sys.stderr,
            )

        try:
            model = create_model(
                args.model, args.device, args.compute_type
            )
        except KeyboardInterrupt:
            print("\nInterrupted before transcription started.", file=sys.stderr)
            return 130
        except Exception as exc:
            print(
                f"error: could not load model: {text_safe(str(exc))}",
                file=sys.stderr,
            )
            return 2

        transcribed = 0
        no_speech = 0
        no_audio = 0
        failed = 0
        completed_since_save = 0
        save_error: OSError | None = None
        loop_started = time.monotonic()
        position = skipped

        try:
            for queue_index, job in enumerate(queue, start=1):
                position += 1
                try:
                    with tempfile.TemporaryDirectory(
                        prefix="crabforge-video-audio-"
                    ) as temp_name:
                        extraction = extract_audio(
                            job,
                            Path(temp_name),
                            ffmpeg,
                            radvideo,
                            ffprobe,
                        )
                        if extraction.failed:
                            failed += 1
                            elapsed = time.monotonic() - loop_started
                            remaining = len(queue) - queue_index
                            eta = (
                                elapsed / queue_index * remaining
                                if queue_index
                                else None
                            )
                            print(
                                progress_line(
                                    position,
                                    total,
                                    job,
                                    extraction.duration_sec,
                                    "failed",
                                    eta,
                                ),
                                flush=True,
                            )
                            print(
                                f"warning: {text_safe(job.relative_path)}: "
                                f"{text_safe(extraction.error or 'extraction failed')}",
                                file=sys.stderr,
                            )
                            continue

                        if not extraction.has_audio or extraction.path is None:
                            duration = extraction.duration_sec
                            if duration <= 0:
                                duration = probe_duration(
                                    job.path, ffprobe, ffmpeg
                                )
                            entry = make_no_audio_entry(job, duration)
                            ensure_entry_index(
                                videos, entry, by_id, by_path
                            )
                            no_audio += 1
                            completed_since_save += 1
                            status = "no audio"
                        else:
                            result = transcribe_audio(
                                model,
                                extraction.path,
                                args,
                            )
                            duration = extraction.duration_sec
                            if duration <= 0:
                                duration = result.duration_sec
                            if duration <= 0:
                                duration = probe_duration(
                                    job.path, ffprobe, ffmpeg
                                )
                            entry = make_transcript_entry(
                                job,
                                extraction,
                                result,
                                duration,
                            )
                            ensure_entry_index(
                                videos, entry, by_id, by_path
                            )
                            completed_since_save += 1
                            if result.has_speech:
                                transcribed += 1
                                keyword_text = ", ".join(result.keywords)
                                status = (
                                    f"{result.word_count} words "
                                    f"[{keyword_text}]"
                                )
                            else:
                                no_speech += 1
                                status = "no speech"

                        elapsed = time.monotonic() - loop_started
                        remaining = len(queue) - queue_index
                        eta = (
                            elapsed / queue_index * remaining
                            if queue_index
                            else None
                        )
                        print(
                            progress_line(
                                position,
                                total,
                                job,
                                duration,
                                status,
                                eta,
                            ),
                            flush=True,
                        )
                except KeyboardInterrupt:
                    raise
                except Exception as exc:
                    failed += 1
                    elapsed = time.monotonic() - loop_started
                    remaining = len(queue) - queue_index
                    eta = (
                        elapsed / queue_index * remaining
                        if queue_index
                        else None
                    )
                    print(
                        progress_line(
                            position,
                            total,
                            job,
                            0.0,
                            "failed",
                            eta,
                        ),
                        flush=True,
                    )
                    print(
                        f"warning: failed to process "
                        f"{text_safe(job.relative_path)}: "
                        f"{text_safe(str(exc))}",
                        file=sys.stderr,
                    )
                    continue

                if completed_since_save >= args.save_every:
                    try:
                        save_output(output_path, document, failed)
                    except OSError as exc:
                        save_error = exc
                        break
                    completed_since_save = 0
        except KeyboardInterrupt:
            interrupted = True

        if queue or not output_path.exists():
            try:
                save_output(output_path, document, failed)
            except OSError as exc:
                save_error = exc
            except KeyboardInterrupt:
                interrupted = True
                print(
                    "\nInterrupted while saving; previous output is intact.",
                    file=sys.stderr,
                )
            else:
                save_error = None

        if save_error is not None:
            print(
                f"error: could not write output: {text_safe(str(save_error))}",
                file=sys.stderr,
            )
            final_summary(
                transcribed,
                no_speech,
                no_audio,
                skipped,
                failed,
                output_path,
            )
            return 1

        if interrupted:
            print("Interrupted. Completed videos were saved.")
            final_summary(
                transcribed,
                no_speech,
                no_audio,
                skipped,
                failed,
                output_path,
            )
            return 130

        final_summary(
            transcribed,
            no_speech,
            no_audio,
            skipped,
            failed,
            output_path,
        )
        return 0
    finally:
        if export_temp is not None:
            export_temp.cleanup()


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except KeyboardInterrupt:
        print("\nInterrupted.", file=sys.stderr)
        raise SystemExit(130)
