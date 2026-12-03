#!/usr/bin/env python3
"""Build unified radio host intro/outro links from local transcripts."""

from __future__ import annotations

import argparse
import re
import sys
from collections import Counter, defaultdict
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Iterable

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

import correlate_radio_transcripts as corr  # noqa: E402

FORMAT_VERSION = "crabforge-radio-host-links-v1"
MIN_CONFIDENCE = 0.85
FUZZY_ARTIST_THRESHOLD = 0.80
MAX_LINK_TITLE = 48

DEFAULT_DJ_TRANSCRIPTS = corr.DATA_DIR / "radio_dj_transcripts.json"
DEFAULT_SINGLE_TRANSCRIPTS = corr.DATA_DIR / "radio_transcripts.json"
DEFAULT_CATALOG = corr.DATA_DIR / "radio_catalog.json"
DEFAULT_OUTPUT = corr.DATA_DIR / "radio_host_links.json"
DEFAULT_REPORT = corr.DATA_DIR / "radio_host_links_report.txt"

DJ_FILE_RE = re.compile(
    r"^(?P<bank>[0-9a-fA-F]+)_s(?P<stream>\d+)_id(?P<id>[0-9a-fA-F]+)\.wav$",
    re.IGNORECASE,
)


@dataclass(frozen=True)
class CueSpec:
    direction: str
    words: tuple[str, ...]
    text: str
    weak: bool = False
    both_only: bool = False
    title_only_ok: bool = True


@dataclass(frozen=True)
class CueOccurrence:
    spec: CueSpec
    start: int
    end: int


@dataclass(frozen=True)
class CueChoice:
    position: str
    spec: CueSpec
    start: int
    end: int
    gap: int


@dataclass(frozen=True)
class DjClip:
    clip: corr.ClipInput
    bank: int
    bank_key: str
    stream_index: int
    stream_id: int | None


@dataclass(frozen=True)
class HostLinkCandidate:
    entry: corr.SongEntry
    position: str
    confidence: float
    evidence: str
    both: bool
    fuzzy_artist: bool
    station_relation: str
    matched_station: str | None
    cue_text: str


@dataclass
class BankInference:
    bank: int
    bank_key: str
    station: str | None
    callout_votes: Counter[str]
    song_votes: Counter[str]
    clips: list[DjClip]


def cue_specs() -> tuple[CueSpec, ...]:
    raw = (
        ("intro", "up next", False, False, True),
        ("intro", "coming up", False, False, True),
        ("intro", "next up", False, False, True),
        ("intro", "here is", False, False, True),
        ("intro", "here's", False, False, True),
        ("intro", "right now", False, False, False),
        ("intro", "exclusive", False, False, True),
        ("intro", "with", True, True, False),
        ("intro", "by", True, True, False),
        ("intro", "let's hear", False, False, True),
        ("intro", "kick off with", False, False, True),
        ("intro", "playing", False, False, True),
        ("intro", "proxima cancion", False, False, True),
        ("intro", "aqui esta", False, False, True),
        ("intro", "lo proximo", False, False, True),
        ("intro", "viene", False, False, True),
        ("intro", "ahora escuchamos", False, False, True),
        ("intro", "con su", False, False, True),
        ("intro", "les traigo", False, False, True),
        ("intro", "vamos con", False, False, True),
        ("outro", "that was", False, False, True),
        ("outro", "this was", False, False, True),
        ("outro", "you just heard", False, False, True),
        ("outro", "we just heard", False, False, True),
        ("outro", "just played", False, False, True),
        ("outro", "coming off", False, False, True),
        ("outro", "right before that", False, False, True),
        ("outro", "before that", False, False, True),
        ("outro", "you heard", False, False, True),
        ("outro", "that has been", False, False, True),
        ("outro", "this has been", False, False, True),
        ("outro", "straight off", False, False, True),
        ("outro", "eso fue", False, False, True),
        ("outro", "acabas de escuchar", False, False, True),
        ("outro", "acabamos de escuchar", False, False, True),
        ("outro", "escuchamos a", False, False, True),
    )
    specs: list[CueSpec] = []
    seen: set[tuple[str, tuple[str, ...], bool, bool, bool]] = set()
    for direction, text, weak, both_only, title_only_ok in raw:
        words = corr.normalize_phrase(text)
        if not words:
            continue
        key = (direction, words, weak, both_only, title_only_ok)
        if key in seen:
            continue
        seen.add(key)
        specs.append(
            CueSpec(
                direction=direction,
                words=words,
                text=text,
                weak=weak,
                both_only=both_only,
                title_only_ok=title_only_ok,
            )
        )
    return tuple(specs)


CUE_SPECS = cue_specs()


def find_cues(text: corr.TextData) -> list[CueOccurrence]:
    cues: list[CueOccurrence] = []
    seen: set[tuple[int, int, str, str]] = set()
    for spec in CUE_SPECS:
        for start, end in text.find(spec.words):
            key = (start, end, spec.direction, spec.text)
            if key in seen:
                continue
            seen.add(key)
            cues.append(CueOccurrence(spec=spec, start=start, end=end))
    return cues


def _overlaps(span: tuple[int, int], other: tuple[int, int]) -> bool:
    return span[0] < other[1] and span[1] > other[0]


def filter_overlapping_cues(
    cues: Iterable[CueOccurrence],
) -> list[CueOccurrence]:
    ordered = sorted(
        cues,
        key=lambda cue: (
            -(cue.end - cue.start),
            0 if cue.spec.weak else 1,
            cue.start,
            cue.spec.text,
        ),
    )
    selected: list[CueOccurrence] = []
    for cue in ordered:
        if any(
            _overlaps((cue.start, cue.end), (other.start, other.end))
            for other in selected
        ):
            continue
        selected.append(cue)
    return selected


def select_cue(
    text: corr.TextData,
    cues: Iterable[CueOccurrence],
    title_span: tuple[int, int],
    artist_span: tuple[int, int] | None,
    max_gap: int,
) -> CueChoice | None:
    both = artist_span is not None
    cues = filter_overlapping_cues(cues)
    spans = [title_span]
    if artist_span is not None:
        spans.append(artist_span)
    combined_start = min(span[0] for span in spans)
    combined_end = max(span[1] for span in spans)

    strong: list[tuple[int, CueOccurrence]] = []
    weak: list[tuple[int, CueOccurrence]] = []

    for cue in cues:
        if cue.spec.both_only and not both:
            continue
        if not both and not cue.spec.title_only_ok:
            continue
        if any(_overlaps((cue.start, cue.end), span) for span in spans):
            continue
        if not text.same_sentence(title_span[0], cue.start):
            continue

        internal = False
        if artist_span is not None:
            internal_start = min(title_span[1], artist_span[1])
            internal_end = max(title_span[0], artist_span[0])
            if cue.start >= internal_start and cue.end <= internal_end:
                internal = True

        if internal:
            gap = 0
        elif cue.end <= combined_start:
            gap = combined_start - cue.end
        else:
            gap = cue.start - combined_end

        if gap > max_gap:
            continue
        item = (max(0, gap), cue)
        if cue.spec.weak:
            weak.append(item)
        else:
            strong.append(item)

    def choose(items: list[tuple[int, CueOccurrence]]) -> CueChoice | None:
        if not items:
            return None
        items.sort(key=lambda item: (item[0], item[1].start, item[1].spec.text))
        best_gap = items[0][0]
        directions = {
            cue.spec.direction for gap, cue in items
            if gap <= best_gap + 1
        }
        if len(directions) != 1:
            return None
        gap, cue = items[0]
        return CueChoice(
            position=cue.spec.direction,
            spec=cue.spec,
            start=cue.start,
            end=cue.end,
            gap=gap,
        )

    chosen = choose(strong)
    if chosen is not None:
        return chosen

    if not both:
        return None
    return choose(weak)


def _jaro(first: str, second: str) -> float:
    if first == second:
        return 1.0
    first_len = len(first)
    second_len = len(second)
    if first_len == 0 or second_len == 0:
        return 0.0
    match_distance = max(first_len, second_len) // 2 - 1
    first_matches = [False] * first_len
    second_matches = [False] * second_len
    matches = 0
    for index, char in enumerate(first):
        start = max(0, index - match_distance)
        end = min(index + match_distance + 1, second_len)
        for other_index in range(start, end):
            if not second_matches[other_index] and second[other_index] == char:
                first_matches[index] = True
                second_matches[other_index] = True
                matches += 1
                break
    if matches == 0:
        return 0.0
    transpositions = 0
    cursor = 0
    for index, char in enumerate(first):
        if not first_matches[index]:
            continue
        while not second_matches[cursor]:
            cursor += 1
        if char != second[cursor]:
            transpositions += 1
        cursor += 1
    transpositions //= 2
    return (
        matches / first_len
        + matches / second_len
        + (matches - transpositions) / matches
    ) / 3.0


def _jaro_winkler(first: str, second: str) -> float:
    score = _jaro(first, second)
    prefix = 0
    for left, right in zip(first, second):
        if left == right and prefix < 4:
            prefix += 1
        else:
            break
    return score + prefix * 0.1 * (1.0 - score)


def _phonetic_key(word: str) -> str:
    text = word
    text = text.replace("eaux", "o").replace("aux", "o")
    text = text.replace("oe", "o")
    text = text.replace("ph", "f")
    text = text.replace("ck", "k")
    text = text.replace("qu", "k")
    text = text.replace("x", "")
    text = text.replace("y", "i")
    text = re.sub(r"(.)\1+", r"\1", text)
    return text


def _token_similarity(first: str, second: str) -> float:
    raw = _jaro_winkler(first, second)
    folded = _jaro_winkler(_phonetic_key(first), _phonetic_key(second))
    return max(raw, folded)


def _phrase_similarity(
    transcript_words: list[str],
    start: int,
    artist_words: tuple[str, ...],
) -> float:
    size = len(artist_words)
    if size == 0 or start + size > len(transcript_words):
        return 0.0
    similarities = [
        _token_similarity(transcript_words[start + index], artist_words[index])
        for index in range(size)
    ]
    if min(similarities) < 0.60:
        return 0.0
    content = [
        word for word in artist_words
        if word not in corr.STOPWORDS and len(word) >= 3
    ]
    if not content:
        return 0.0
    return sum(similarities) / size


def find_fuzzy_artist(
    text: corr.TextData,
    title_span: tuple[int, int],
    song: corr.SongEntry,
    station_norm: str | None,
) -> tuple[tuple[str, ...], int, int, float] | None:
    if not station_norm or station_norm not in song.station_norms:
        return None
    best: tuple[tuple[str, ...], int, int, float] | None = None
    for variant in song.artist_variants:
        size = len(variant)
        if size == 0:
            continue
        start_min = max(0, title_span[0] - 12)
        start_max = min(len(text.words), title_span[1] + 12) - size
        for start in range(start_min, start_max + 1):
            candidate_span = (start, start + size)
            if _overlaps(candidate_span, title_span):
                continue
            score = _phrase_similarity(text.words, start, variant)
            if score < FUZZY_ARTIST_THRESHOLD:
                continue
            if best is None or score > best[3]:
                best = (variant, start, start + size, score)
    return best


def is_excluded_category(category: str) -> bool:
    return category in ("ad", "news", "weather", "non_speech")


def _title_generic(title_phrase: tuple[str, ...]) -> bool:
    return corr.is_generic_phrase(title_phrase)


def _title_very_distinctive(title_phrase: tuple[str, ...]) -> bool:
    return (
        len(title_phrase) >= 3
        or len("".join(title_phrase)) >= 15
    )


def _candidate_confidence(
    both: bool,
    fuzzy: bool,
    title_generic: bool,
    station_relation: str,
    cue: CueChoice,
    title_phrase: tuple[str, ...],
) -> float:
    if both:
        if fuzzy:
            base = 0.88 if cue.spec.weak else 0.91
        else:
            base = 0.90 if cue.spec.weak else 0.94
        if not title_generic:
            base += 0.01
        if station_relation == "same":
            base += 0.02
        elif station_relation == "cross":
            base -= 0.05
        if cue.gap <= 2:
            base += 0.01
        if fuzzy:
            base -= 0.01
    else:
        base = 0.87 if title_generic else 0.90
        if _title_very_distinctive(title_phrase):
            base += 0.01
        if cue.gap <= 2:
            base += 0.01
    return round(max(0.0, min(0.99, base)), 2)


def _make_candidate(
    entry: corr.SongEntry,
    text: corr.TextData,
    title_span: tuple[int, int],
    artist_span: tuple[int, int] | None,
    title_phrase: tuple[str, ...],
    cue: CueChoice,
    both: bool,
    fuzzy: bool,
    station_display: str | None,
    station_norm: str | None,
) -> HostLinkCandidate | None:
    station_relation, matched_station = corr.song_station_match(
        entry, station_display, station_norm
    )
    if not both and station_relation != "same":
        return None
    if fuzzy and station_relation != "same":
        return None
    if cue.spec.weak and station_relation == "cross":
        return None
    if cue.position not in ("intro", "outro"):
        return None
    if not both and not cue.spec.title_only_ok:
        return None

    title_generic = _title_generic(title_phrase)
    confidence = _candidate_confidence(
        both=both,
        fuzzy=fuzzy,
        title_generic=title_generic,
        station_relation=station_relation,
        cue=cue,
        title_phrase=title_phrase,
    )
    if confidence < MIN_CONFIDENCE:
        return None

    evidence_start = min(
        title_span[0],
        cue.start,
        artist_span[0] if artist_span is not None else title_span[0],
    )
    evidence_end = max(
        title_span[1],
        cue.end,
        artist_span[1] if artist_span is not None else title_span[1],
    )
    evidence = text.extract(evidence_start, evidence_end, extra_words=2)
    return HostLinkCandidate(
        entry=entry,
        position=cue.position,
        confidence=confidence,
        evidence=evidence,
        both=both,
        fuzzy_artist=fuzzy,
        station_relation=station_relation,
        matched_station=matched_station,
        cue_text=cue.spec.text,
    )


def find_link_candidates(
    clip: corr.ClipInput,
    text: corr.TextData,
    category: str,
    catalog: corr.CatalogIndex,
    station_display: str | None,
    station_norm: str | None,
    allow_title_only: bool,
) -> list[HostLinkCandidate]:
    if not clip.has_speech or is_excluded_category(category):
        return []
    cues = find_cues(text)
    candidates: list[HostLinkCandidate] = []
    for song in catalog.songs:
        if not song.title_variants:
            continue
        title_occurrences = corr.find_entry_occurrences(text, song.title_variants)
        if not title_occurrences:
            continue
        artist_occurrences = (
            corr.find_entry_occurrences(text, song.artist_variants)
            if song.artist_variants
            else []
        )
        best_for_song: HostLinkCandidate | None = None

        for title_phrase, title_start, title_end in title_occurrences:
            title_span = (title_start, title_end)
            found_both = False

            for artist_phrase, artist_start, artist_end in artist_occurrences:
                artist_span = (artist_start, artist_end)
                if _overlaps(title_span, artist_span):
                    continue
                gap = max(
                    0,
                    max(title_start, artist_start) - min(title_end, artist_end),
                )
                if gap > 12:
                    continue
                cue = select_cue(
                    text, cues, title_span, artist_span, max_gap=12
                )
                if cue is None:
                    continue
                candidate = _make_candidate(
                    entry=song,
                    text=text,
                    title_span=title_span,
                    artist_span=artist_span,
                    title_phrase=title_phrase,
                    cue=cue,
                    both=True,
                    fuzzy=False,
                    station_display=station_display,
                    station_norm=station_norm,
                )
                if candidate is not None:
                    found_both = True
                    if (
                        best_for_song is None
                        or candidate.confidence > best_for_song.confidence
                    ):
                        best_for_song = candidate

            if not found_both:
                fuzzy = find_fuzzy_artist(text, title_span, song, station_norm)
                if fuzzy is not None:
                    variant, artist_start, artist_end, _score = fuzzy
                    artist_span = (artist_start, artist_end)
                    cue = select_cue(
                        text, cues, title_span, artist_span, max_gap=12
                    )
                    if cue is not None:
                        candidate = _make_candidate(
                            entry=song,
                            text=text,
                            title_span=title_span,
                            artist_span=artist_span,
                            title_phrase=title_phrase,
                            cue=cue,
                            both=True,
                            fuzzy=True,
                            station_display=station_display,
                            station_norm=station_norm,
                        )
                        if candidate is not None:
                            found_both = True
                            if (
                                best_for_song is None
                                or candidate.confidence > best_for_song.confidence
                            ):
                                best_for_song = candidate

            if not found_both and allow_title_only:
                cue = select_cue(
                    text, cues, title_span, None, max_gap=8
                )
                if cue is None:
                    continue
                candidate = _make_candidate(
                    entry=song,
                    text=text,
                    title_span=title_span,
                    artist_span=None,
                    title_phrase=title_phrase,
                    cue=cue,
                    both=False,
                    fuzzy=False,
                    station_display=station_display,
                    station_norm=station_norm,
                )
                if candidate is not None and (
                    best_for_song is None
                    or candidate.confidence > best_for_song.confidence
                ):
                    best_for_song = candidate

        if best_for_song is not None:
            candidates.append(best_for_song)
    return candidates


def choose_best_candidate(
    candidates: Iterable[HostLinkCandidate],
) -> tuple[HostLinkCandidate | None, bool]:
    ordered = sorted(
        candidates,
        key=lambda item: (
            item.confidence,
            1 if item.both else 0,
            item.entry.hash_b,
        ),
        reverse=True,
    )
    if not ordered:
        return None, False
    best = ordered[0]
    if best.confidence < MIN_CONFIDENCE:
        return None, False
    for other in ordered[1:]:
        if other.entry.hash_b == best.entry.hash_b:
            continue
        if normalize_entry_title(other) == normalize_entry_title(best):
            continue
        if best.confidence - other.confidence < 0.04:
            return None, True
        break
    return best, False


def normalize_entry_title(candidate: HostLinkCandidate) -> tuple[str, str]:
    return (
        corr.normalize_string(candidate.entry.title),
        corr.normalize_string(candidate.entry.artist or ""),
    )


def parse_dj_clip(clip: corr.ClipInput) -> DjClip | None:
    name = Path(clip.clip_id).name
    match = DJ_FILE_RE.match(name)
    if match is None:
        return None
    bank = int(match.group("bank"), 16)
    stream_index = int(match.group("stream"))
    stream_id = int(match.group("id"), 16)
    return DjClip(
        clip=clip,
        bank=bank,
        bank_key=f"0x{bank:x}",
        stream_index=stream_index,
        stream_id=stream_id,
    )


def exact_pair_exists(
    text: corr.TextData,
    song: corr.SongEntry,
) -> bool:
    titles = corr.find_entry_occurrences(text, song.title_variants)
    if not titles:
        return False
    artists = (
        corr.find_entry_occurrences(text, song.artist_variants)
        if song.artist_variants
        else []
    )
    if not artists:
        return False
    for _title_phrase, title_start, title_end in titles:
        for _artist_phrase, artist_start, artist_end in artists:
            if _overlaps((title_start, title_end), (artist_start, artist_end)):
                continue
            gap = max(
                0,
                max(title_start, artist_start) - min(title_end, artist_end),
            )
            if gap <= 12:
                return True
    return False


def infer_bank_stations(
    dj_banks: dict[int, list[DjClip]],
    catalog: corr.CatalogIndex,
) -> dict[int, BankInference]:
    results: dict[int, BankInference] = {}
    for bank, clips in sorted(dj_banks.items()):
        callout_votes: Counter[str] = Counter()
        song_votes: Counter[str] = Counter()
        for item in clips:
            clip = item.clip
            text = corr.make_text_data(clip.transcript)
            category, _source = corr.classify_category(clip, text)
            if not clip.has_speech or is_excluded_category(category):
                continue
            callout = corr.detect_station_callout(text, catalog)
            if callout is not None:
                callout_votes[callout.station] += 1
            for song in catalog.songs:
                if not song.stations:
                    continue
                if exact_pair_exists(text, song):
                    share = 3.0 / len(song.stations)
                    for station in song.stations:
                        song_votes[station] += share

        scores: dict[str, float] = defaultdict(float)
        for station, count in callout_votes.items():
            scores[station] += float(count)
        for station, count in song_votes.items():
            scores[station] += count

        station: str | None = None
        if scores:
            station = max(
                scores,
                key=lambda name: (
                    scores[name],
                    song_votes.get(name, 0.0),
                    callout_votes.get(name, 0),
                    name.casefold(),
                ),
            )
        results[bank] = BankInference(
            bank=bank,
            bank_key=f"0x{bank:x}",
            station=station,
            callout_votes=callout_votes,
            song_votes=song_votes,
            clips=clips,
        )
    return results


def common_catalog_archive(catalog_data: dict[str, Any]) -> str | None:
    counts: Counter[str] = Counter()
    for row in catalog_data.get("recordings", []):
        if not isinstance(row, dict):
            continue
        archive = corr.text_value(row.get("archive"))
        if archive:
            counts[archive] += 1
    return counts.most_common(1)[0][0] if counts else None


def archive_by_offset(catalog_data: dict[str, Any]) -> dict[int, str]:
    result: dict[int, str] = {}
    for row in catalog_data.get("recordings", []):
        if not isinstance(row, dict):
            continue
        offset = corr.parse_offset(row.get("offset"))
        archive = corr.text_value(row.get("archive"))
        if offset is not None and archive:
            result.setdefault(offset, archive)
    return result


def short_link_title(candidate: HostLinkCandidate) -> str:
    title = candidate.entry.title
    artist = candidate.entry.artist
    prefix = candidate.position.capitalize()
    if artist:
        return corr.make_short_title(prefix, f"{artist} - {title}")
    return corr.make_short_title(prefix, title)


def build_link(
    clip: corr.ClipInput,
    station: str | None,
    archive: str | None,
    bank_offset: str | None,
    stream_index: int | None,
    stream_id: int | None,
    candidate: HostLinkCandidate,
) -> dict[str, Any]:
    return {
        "archive": archive,
        "bank_offset": bank_offset,
        "stream_index": stream_index,
        "stream_id": (
            f"0x{stream_id:08x}" if stream_id is not None else None
        ),
        "station": station,
        "position": candidate.position,
        "song_hash_b": candidate.entry.hash_text,
        "song_title": candidate.entry.title,
        "song_artist": candidate.entry.artist,
        "duration_sec": round(float(clip.duration_sec), 2),
        "confidence": candidate.confidence,
        "short_title": short_link_title(candidate),
        "evidence": candidate.evidence,
        "transcript": clip.transcript,
    }


def correlate_clips(
    clips: list[corr.ClipInput],
    catalog: corr.CatalogIndex,
    station_for_clip: Any,
    common_archive: str | None,
    archive_lookup: dict[int, str],
    allow_title_only: bool,
) -> tuple[list[dict[str, Any]], int, int]:
    links: list[dict[str, Any]] = []
    ambiguous = 0
    excluded = 0
    for clip in clips:
        text = corr.make_text_data(clip.transcript)
        category, _source = corr.classify_category(clip, text)
        if not clip.has_speech or is_excluded_category(category):
            excluded += 1
            continue
        station, bank_offset, stream_index, stream_id = station_for_clip(clip)
        station_norm = corr.normalize_string(station) if station else None
        candidates = find_link_candidates(
            clip=clip,
            text=text,
            category=category,
            catalog=catalog,
            station_display=station,
            station_norm=station_norm,
            allow_title_only=allow_title_only,
        )
        best, is_ambiguous = choose_best_candidate(candidates)
        if is_ambiguous:
            ambiguous += 1
            continue
        if best is None:
            continue
        archive = common_archive
        if clip.recording_offset is not None:
            archive = archive_lookup.get(clip.recording_offset, archive)
        links.append(
            build_link(
                clip=clip,
                station=station,
                archive=archive,
                bank_offset=bank_offset,
                stream_index=stream_index,
                stream_id=stream_id,
                candidate=best,
            )
        )
    return links, ambiguous, excluded


def build_report_text(
    links: list[dict[str, Any]],
    inferences: list[BankInference],
    summary: dict[str, Any],
    ambiguous: int,
    excluded: int,
    dj_path: Path,
    single_path: Path,
    catalog_path: Path,
    output_path: Path,
    single_links: int,
) -> str:
    lines: list[str] = []
    lines.append("CrabForge radio host link report")
    lines.append("================================")
    lines.append(f"DJ transcripts: {dj_path}")
    lines.append(f"Single transcripts: {single_path}")
    lines.append(f"Catalog: {catalog_path}")
    lines.append(f"Output: {output_path}")
    lines.append("")
    lines.append("Summary")
    lines.append("-------")
    lines.append(f"Total links: {summary['total_links']}")
    lines.append(f"Intros: {summary['intros']}")
    lines.append(f"Outros: {summary['outros']}")
    lines.append(f"Unique songs: {summary['unique_songs_covered']}")
    lines.append(f"Banks mapped: {summary['banks_mapped']}")
    lines.append(f"Single-recording links: {single_links}")
    lines.append(f"Ambiguous clips skipped: {ambiguous}")
    lines.append(f"Excluded clips: {excluded}")
    lines.append("")
    lines.append("Bank station mapping")
    lines.append("--------------------")
    widths = {
        "bank": max([len("Bank")] + [len(item.bank_key) for item in inferences]),
        "station": max(
            [len("Station")] + [len(item.station or "(unresolved)") for item in inferences]
        ),
        "links": len("Links"),
    }
    lines.append(
        f"{'Bank':<{widths['bank']}}  {'Station':<{widths['station']}}  "
        f"{'Clips':>5}  {'Callouts':>8}  {'SongVotes':>9}  {'Links':>5}"
    )
    link_counts = Counter(link["bank_offset"] for link in links if link["bank_offset"])
    for item in inferences:
        station = item.station or "(unresolved)"
        lines.append(
            f"{item.bank_key:<{widths['bank']}}  {station:<{widths['station']}}  "
            f"{len(item.clips):>5}  {sum(item.callout_votes.values()):>8}  "
            f"{sum(item.song_votes.values()):>9.1f}  "
            f"{link_counts.get(item.bank_key, 0):>5}"
        )
    lines.append("")
    lines.append("Top 15 intro/outro examples")
    lines.append("---------------------------")
    lines.extend(top_link_lines(links, 15))
    lines.append("")
    lines.append(
        "Single-recording links use the catalog recording offset as bank_offset "
        "with stream_index 0."
    )
    lines.append("")
    return "\n".join(lines)


def top_link_lines(links: list[dict[str, Any]], limit: int) -> list[str]:
    if not links:
        return ["(none)"]
    ordered = sorted(
        links,
        key=lambda link: (
            link["confidence"],
            link["bank_offset"] or "",
            link["stream_index"] if link["stream_index"] is not None else -1,
        ),
        reverse=True,
    )
    lines: list[str] = []
    for index, link in enumerate(ordered[:limit], start=1):
        stream = (
            f"s{link['stream_index']:03d}"
            if link["stream_index"] is not None
            else "-"
        )
        lines.append(
            f"{index:>2}. {link['confidence']:.2f} {link['position']} | "
            f"{link['bank_offset'] or '-'} {stream} | "
            f"{link['song_artist'] or '-'} - {link['song_title']} | "
            f"{link['station'] or '-'} | \"{display_evidence(link['evidence'])}\""
        )
    return lines


def display_evidence(value: str, limit: int = 180) -> str:
    text = " ".join(value.split())
    if len(text) <= limit:
        return text
    return text[: limit - 3].rstrip() + "..."


def print_summary(
    links: list[dict[str, Any]],
    inferences: list[BankInference],
    summary: dict[str, Any],
    output_path: Path,
    report_path: Path,
) -> None:
    print("Radio host link summary")
    print("=======================")
    print(f"Total links: {summary['total_links']}")
    print(f"Intros: {summary['intros']}")
    print(f"Outros: {summary['outros']}")
    print(f"Unique songs: {summary['unique_songs_covered']}")
    print(f"Banks mapped: {summary['banks_mapped']}")
    print("")
    print("Bank station mapping")
    print("--------------------")
    for item in inferences:
        station = item.station or "(unresolved)"
        print(
            f"{item.bank_key} -> {station} "
            f"({len(item.clips)} clips, "
            f"{sum(item.callout_votes.values())} callout votes, "
            f"{sum(item.song_votes.values()):.1f} song votes)"
        )
    print("")
    print("Top 15 intro/outro examples")
    print("---------------------------")
    for line in top_link_lines(links, 15):
        print(corr.console_text(line))
    print("")
    print(f"Output: {corr.console_text(str(output_path))}")
    print(f"Report: {corr.console_text(str(report_path))}")


def validate_paths(
    dj_path: Path,
    single_path: Path,
    catalog_path: Path,
    output_path: Path,
    report_path: Path,
) -> None:
    for label, path in (
        ("DJ transcript", dj_path),
        ("single transcript", single_path),
        ("catalog", catalog_path),
    ):
        if not path.is_file():
            raise corr.CorrelationInputError(f"{label} file not found: {path}")
    protected = {
        dj_path.resolve(),
        single_path.resolve(),
        catalog_path.resolve(),
    }
    if output_path.resolve() in protected:
        raise corr.CorrelationInputError("output path must not overwrite an input file")
    if report_path.resolve() in protected:
        raise corr.CorrelationInputError("report path must not overwrite an input file")
    if output_path.resolve() == report_path.resolve():
        raise corr.CorrelationInputError("output and report paths must be different")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description=(
            "Build unified radio host intro/outro links from the local single "
            "and multi-stream DJ transcript files."
        ),
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    parser.add_argument(
        "--dj-transcripts",
        type=Path,
        default=DEFAULT_DJ_TRANSCRIPTS,
        help=f"Multi-stream DJ transcript JSON. Default: {DEFAULT_DJ_TRANSCRIPTS}",
    )
    parser.add_argument(
        "--single-transcripts",
        type=Path,
        default=DEFAULT_SINGLE_TRANSCRIPTS,
        help=f"Single-recording transcript JSON. Default: {DEFAULT_SINGLE_TRANSCRIPTS}",
    )
    parser.add_argument(
        "--catalog",
        type=Path,
        default=DEFAULT_CATALOG,
        help=f"Radio catalog JSON. Default: {DEFAULT_CATALOG}",
    )
    parser.add_argument(
        "--output",
        type=Path,
        default=DEFAULT_OUTPUT,
        help=f"Host link JSON output. Default: {DEFAULT_OUTPUT}",
    )
    parser.add_argument(
        "--report",
        type=Path,
        default=DEFAULT_REPORT,
        help=f"Human-readable report. Default: {DEFAULT_REPORT}",
    )
    args = parser.parse_args(argv)

    dj_path = corr.prepare_path(args.dj_transcripts).resolve()
    single_path = corr.prepare_path(args.single_transcripts).resolve()
    catalog_path = corr.prepare_path(args.catalog).resolve()
    output_path = corr.prepare_path(args.output).resolve()
    report_path = corr.prepare_path(args.report).resolve()

    try:
        validate_paths(dj_path, single_path, catalog_path, output_path, report_path)
        dj_clips = corr.load_transcripts(dj_path)
        single_clips = corr.load_transcripts(single_path)
        catalog_data = corr.load_catalog(catalog_path)
        catalog = corr.build_catalog_index(catalog_data)
    except corr.CorrelationInputError as exc:
        print(f"error: {corr.console_text(str(exc))}", file=sys.stderr)
        return 2

    print(
        f"Loaded {len(single_clips)} single clip(s), "
        f"{len(dj_clips)} DJ clip(s), and {len(catalog.songs)} song(s)."
    )

    dj_banks: dict[int, list[DjClip]] = defaultdict(list)
    for clip in dj_clips:
        parsed = parse_dj_clip(clip)
        if parsed is None:
            continue
        dj_banks[parsed.bank].append(parsed)

    inferences = infer_bank_stations(dj_banks, catalog)
    inference_list = [inferences[key] for key in sorted(inferences)]
    bank_stations = {
        item.bank_key: item.station
        for item in inference_list
        if item.station is not None
    }
    common_archive = common_catalog_archive(catalog_data)
    archive_lookup = archive_by_offset(catalog_data)

    dj_clips_all: list[corr.ClipInput] = []
    for inference in inference_list:
        dj_clips_all.extend(item.clip for item in inference.clips)

    def station_for_dj(
        clip: corr.ClipInput,
    ) -> tuple[str | None, str | None, int | None, int | None]:
        parsed = parse_dj_clip(clip)
        if parsed is None:
            return None, None, None, None
        station = bank_stations.get(parsed.bank_key)
        return (
            station,
            parsed.bank_key,
            parsed.stream_index,
            parsed.stream_id,
        )

    dj_links, dj_ambiguous, dj_excluded = correlate_clips(
        clips=dj_clips_all,
        catalog=catalog,
        station_for_clip=station_for_dj,
        common_archive=common_archive,
        archive_lookup=archive_lookup,
        allow_title_only=True,
    )

    def station_for_single(
        clip: corr.ClipInput,
    ) -> tuple[str | None, str | None, int | None, int | None]:
        station = clip.station
        if clip.recording_offset is not None:
            bank_offset = f"0x{clip.recording_offset:x}"
            return station, bank_offset, 0, None
        return station, None, None, None

    single_links, single_ambiguous, single_excluded = correlate_clips(
        clips=single_clips,
        catalog=catalog,
        station_for_clip=station_for_single,
        common_archive=common_archive,
        archive_lookup=archive_lookup,
        allow_title_only=False,
    )

    links = dj_links + single_links
    links.sort(
        key=lambda link: (
            corr.parse_offset(link["bank_offset"])
            if link["bank_offset"] is not None
            else -1,
            link["stream_index"] if link["stream_index"] is not None else -1,
            link["position"],
            -link["confidence"],
        )
    )
    unique_songs = len({link["song_hash_b"] for link in links})
    summary = {
        "total_links": len(links),
        "intros": sum(1 for link in links if link["position"] == "intro"),
        "outros": sum(1 for link in links if link["position"] == "outro"),
        "unique_songs_covered": unique_songs,
        "banks_mapped": len(bank_stations),
    }

    output_document = {
        "format": FORMAT_VERSION,
        "bank_stations": bank_stations,
        "summary": summary,
        "links": links,
    }
    write_errors: list[str] = []
    try:
        corr.save_json_atomic(output_path, output_document)
    except OSError as exc:
        write_errors.append(f"could not write output {output_path}: {exc}")

    report_text = build_report_text(
        links=links,
        inferences=inference_list,
        summary=summary,
        ambiguous=dj_ambiguous + single_ambiguous,
        excluded=dj_excluded + single_excluded,
        dj_path=dj_path,
        single_path=single_path,
        catalog_path=catalog_path,
        output_path=output_path,
        single_links=len(single_links),
    )
    try:
        corr.save_text_atomic(report_path, report_text)
    except OSError as exc:
        write_errors.append(f"could not write report {report_path}: {exc}")

    print_summary(
        links=links,
        inferences=inference_list,
        summary=summary,
        output_path=output_path,
        report_path=report_path,
    )
    for error in write_errors:
        print(f"error: {corr.console_text(error)}", file=sys.stderr)
    return 1 if write_errors else 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except KeyboardInterrupt:
        print("\nInterrupted.", file=sys.stderr)
        raise SystemExit(130)
