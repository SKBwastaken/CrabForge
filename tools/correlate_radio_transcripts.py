#!/usr/bin/env python3
"""Correlate local radio transcripts with the local radio catalog."""

from __future__ import annotations

import argparse
import json
import math
import os
import re
import shutil
import sys
import unicodedata
from dataclasses import dataclass, replace
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Iterable

FORMAT_VERSION = "crabforge-radio-correlations-v1"
DEFAULT_MIN_CONFIDENCE = 0.85
REVIEW_LOW = 0.70
REVIEW_HIGH = 0.85
MAX_TITLE_LENGTH = 48

RELATION_ORDER = (
    "intro",
    "outro",
    "mention",
    "station_callout",
    "ad",
    "news",
    "weather",
    "host_generic",
    "stinger",
)
AD_NEWS_WEATHER = frozenset({"ad", "news", "weather"})

STOPWORDS = frozenset(
    """
    a an and are as at be been being but by can could did do does doing for
    from had has have having he her here hers herself him himself his how i
    if in into is it its itself just let may me might more most must my
    myself no nor not now of off on once one only or other our ours ourselves
    out over own same she should so some such than that the their theirs them
    themselves then there these they this those through to too under until up
    very was we were what when where which while who whom why will with would
    you your yours yourself yourselves
    """.split()
)

GENERIC_ARTIST_NAMES = frozenset(
    {
        "anonymous",
        "cast",
        "ensemble",
        "original soundtrack",
        "soundtrack",
        "traditional",
        "unknown artist",
        "unknown",
        "various artist",
        "various artists",
    }
)

GENERIC_STATION_ALIASES = frozenset(
    {"am", "fm", "music", "news", "radio", "station", "talk", "the station"}
)

CONTRACTIONS: dict[str, tuple[str, ...]] = {
    "ain't": ("is", "not"),
    "aren't": ("are", "not"),
    "can't": ("can", "not"),
    "couldn't": ("could", "not"),
    "didn't": ("did", "not"),
    "doesn't": ("does", "not"),
    "don't": ("do", "not"),
    "gonna": ("going", "to"),
    "gotta": ("got", "to"),
    "hadn't": ("had", "not"),
    "hasn't": ("has", "not"),
    "haven't": ("have", "not"),
    "he's": ("he", "is"),
    "here's": ("here", "is"),
    "how's": ("how", "is"),
    "i'd": ("i", "would"),
    "i'll": ("i", "will"),
    "i'm": ("i", "am"),
    "i've": ("i", "have"),
    "isn't": ("is", "not"),
    "it's": ("it", "is"),
    "let's": ("let", "us"),
    "mustn't": ("must", "not"),
    "she's": ("she", "is"),
    "shouldn't": ("should", "not"),
    "that's": ("that", "is"),
    "there's": ("there", "is"),
    "they'd": ("they", "would"),
    "they'll": ("they", "will"),
    "they're": ("they", "are"),
    "they've": ("they", "have"),
    "wasn't": ("was", "not"),
    "we'd": ("we", "would"),
    "we'll": ("we", "will"),
    "we're": ("we", "are"),
    "we've": ("we", "have"),
    "weren't": ("were", "not"),
    "what's": ("what", "is"),
    "when's": ("when", "is"),
    "where's": ("where", "is"),
    "who's": ("who", "is"),
    "why's": ("why", "is"),
    "won't": ("will", "not"),
    "wouldn't": ("would", "not"),
    "you'd": ("you", "would"),
    "you'll": ("you", "will"),
    "you're": ("you", "are"),
    "you've": ("you", "have"),
}

WORD_FIXES: dict[str, tuple[str, ...]] = {
    "aint": ("is", "not"),
    "arent": ("are", "not"),
    "cant": ("can", "not"),
    "couldnt": ("could", "not"),
    "didnt": ("did", "not"),
    "doesnt": ("does", "not"),
    "dont": ("do", "not"),
    "hadnt": ("had", "not"),
    "hasnt": ("has", "not"),
    "havent": ("have", "not"),
    "heres": ("here", "is"),
    "isnt": ("is", "not"),
    "shouldnt": ("should", "not"),
    "thats": ("that", "is"),
    "theres": ("there", "is"),
    "theyre": ("they", "are"),
    "wasnt": ("was", "not"),
    "werent": ("were", "not"),
    "whats": ("what", "is"),
    "wont": ("will", "not"),
    "wouldnt": ("would", "not"),
    "youre": ("you", "are"),
    "youve": ("you", "have"),
    "youll": ("you", "will"),
    "4": ("for",),
    "2": ("to",),
    "u": ("you",),
    "ur": ("your",),
    "r": ("are",),
    "n": ("and",),
    "'n'": ("and",),
    "n'": ("and",),
    "ol'": ("old",),
    "ol": ("old",),
    "luv": ("love",),
    "nite": ("night",),
    "thru": ("through",),
    "ya": ("you",),
    "cuz": ("because",),
    "til": ("until",),
    "'til": ("until",),
    "pt": ("part",),
    "ft": ("featuring",),
    "feat": ("featuring",),
    "vs": ("versus",),
    "1": ("one",),
    "3": ("three",),
    "5": ("five",),
    "6": ("six",),
    "7": ("seven",),
    "8": ("eight",),
    "9": ("nine",),
}

TOKEN_RE = re.compile(r"[^\W_]+(?:['\u2019][^\W_]+)*|&", re.UNICODE)
PHONE_RE = re.compile(
    r"(?<!\d)(?:\+?1[\s.-]?)?(?:\(?\d{3}\)?[\s.-]?)?\d{3}[\s.-]?\d{4}(?!\d)"
)
PRICE_RE = re.compile(
    r"\$\s*\d|\b\d+(?:\.\d{1,2})?\s*(?:dollars|bucks)\b|"
    r"\b\d+\s*percent\s+off\b",
    re.IGNORECASE,
)
SENTENCE_RE = re.compile(r"[^.!?\n]+[.!?]*")
ANNOTATION_RE = re.compile(r"[\(\[\{]([^)\]\}]*)[\)\]\}]")
FEATURE_RE = re.compile(r"(?i)\b(?:feat\.?|ft\.?|featuring)\b")
CAPITAL_WORD_RE = re.compile(r"^[A-Z][A-Za-z0-9'&-]*$")

WEATHER_TERMS = (
    "weather",
    "forecast",
    "temperature",
    "degrees",
    "humidity",
    "rain",
    "rainy",
    "storm",
    "sunny",
    "cloudy",
    "wind",
    "winds",
    "snow",
    "hurricane",
    "tornado",
)
NEWS_TERMS = (
    "breaking news",
    "news",
    "headlines",
    "bulletin",
    "reporter",
    "correspondent",
    "authorities",
    "police",
    "investigation",
    "traffic",
    "city council",
    "mayor",
    "election",
    "news update",
)
AD_TERMS = (
    "call now",
    "call today",
    "order now",
    "buy",
    "buy now",
    "limited time",
    "on sale",
    "for sale",
    "sale",
    "price",
    "prices",
    "dollars",
    "financing",
    "promo code",
    "promotion",
    "sponsor",
    "sponsored",
    "commercial",
    "offer",
    "deal",
    "discount",
    "percent off",
    "visit us",
    "shop now",
    "book now",
    "lease",
    "test drive",
)

AD_TOPIC_NOISE = frozenset(
    """
    about ask available best buy call commercial customer customers deal
    details discount dollars drive financing for free from get introduce
    introducing lease limited location locations lowest new now offer on
    online only order our percent price prices promo promotion quality
    sale save service shop sponsor sponsored store test the time today
    tonight try us visit week weekend when while with your
    """.split()
)
NEWS_TOPIC_NOISE = frozenset(
    """
    after before breaking bulletin correspondent headlines latest local
    more morning national news report reporter story today tonight update
    updates we world
    """.split()
)
WEATHER_TOPIC_NOISE = frozenset(
    """
    chance chances current currently degrees expect expected expecting
    forecast high humidity low mph temperature today tomorrow tonight
    update weather
    """.split()
)
HOST_TOPIC_NOISE = frozenset(
    """
    afternoon again ahead back break coming everyone folks good got guys
    heard hello hey host dj is just listening morning more music new next
    now played playing radio right show song station stay thanks thank
    that today tonight track tuned up was we welcome you
    """.split()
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


DATA_DIR = _local_data_dir() / "RageForge"
DEFAULT_TRANSCRIPTS = DATA_DIR / "radio_transcripts.json"
DEFAULT_CATALOG = DATA_DIR / "radio_catalog.json"
DEFAULT_OUTPUT = DATA_DIR / "radio_correlations.json"
DEFAULT_REPORT = DATA_DIR / "radio_correlations_report.txt"


class CorrelationInputError(Exception):
    """Raised when an input file cannot be used safely."""


@dataclass(frozen=True)
class Token:
    text: str
    start: int
    end: int


@dataclass
class TextData:
    raw: str
    tokens: list[Token]
    words: list[str]
    word_tokens: list[int]
    word_sentences: list[int]
    word_set: set[str]
    sentence_spans: list[tuple[int, int]]

    def same_sentence(self, first_word: int, second_word: int) -> bool:
        if not self.word_sentences:
            return False
        first_word = max(0, min(first_word, len(self.word_sentences) - 1))
        second_word = max(0, min(second_word, len(self.word_sentences) - 1))
        return (
            self.word_sentences[first_word]
            == self.word_sentences[second_word]
        )

    def find(self, phrase: tuple[str, ...]) -> list[tuple[int, int]]:
        if not phrase or len(phrase) > len(self.words):
            return []
        first = phrase[0]
        if first not in self.word_set:
            return []
        size = len(phrase)
        spans: list[tuple[int, int]] = []
        for index in range(0, len(self.words) - size + 1):
            if self.words[index] != first:
                continue
            if tuple(self.words[index:index + size]) == phrase:
                spans.append((index, index + size))
        return spans

    def extract(self, start_word: int, end_word: int, extra_words: int = 3) -> str:
        if not self.tokens or not self.word_tokens:
            return ""
        start_word = max(0, start_word - extra_words)
        end_word = min(len(self.words), end_word + extra_words)
        if start_word >= end_word:
            return ""
        first_token = self.word_tokens[start_word]
        last_token = self.word_tokens[end_word - 1]
        snippet = self.raw[self.tokens[first_token].start:self.tokens[last_token].end]
        return " ".join(snippet.split())

    def sentence_text(self, span: tuple[int, int]) -> str:
        start, end = span
        snippet = self.raw[start:end]
        return " ".join(snippet.split())

    def best_sentence(self, terms: tuple[str, ...]) -> tuple[str, str]:
        if not self.sentence_spans:
            text = " ".join(self.raw.split())
            return text, text
        best_span = self.sentence_spans[0]
        best_score = -1
        for span in self.sentence_spans:
            text = self.sentence_text(span)
            normalized = normalize_string(text)
            score = sum(1 for term in terms if contains_phrase(normalized, term))
            if score > best_score:
                best_span = span
                best_score = score
        text = self.sentence_text(best_span)
        return text, text


@dataclass(frozen=True)
class StationInfo:
    name: str
    key: str
    kind: str
    aliases: tuple[tuple[str, ...], ...]

    @property
    def normalized_name(self) -> str:
        return normalize_string(self.name)


@dataclass(frozen=True)
class SongEntry:
    hash_b: int
    title: str
    artist: str | None
    title_variants: tuple[tuple[str, ...], ...]
    artist_variants: tuple[tuple[str, ...], ...]
    stations: tuple[str, ...]
    station_norms: frozenset[str]
    artist_distinctive: bool

    @property
    def hash_text(self) -> str:
        return f"0x{self.hash_b:08x}"


@dataclass(frozen=True)
class CueHit:
    direction: str
    start: int
    end: int
    text: str


@dataclass(frozen=True)
class CueSelection:
    cue: CueHit | None
    gap: int | None
    ambiguous: bool


@dataclass(frozen=True)
class CalloutHit:
    station: str
    station_norm: str
    start: int
    end: int
    evidence: str
    confidence: float


@dataclass(frozen=True)
class SongCandidate:
    entry: SongEntry
    relation: str
    confidence: float
    evidence: str
    both: bool
    title_generic: bool
    cue: CueSelection
    station_relation: str
    matched_station: str | None
    reason: str
    ambiguous: bool = False


@dataclass(frozen=True)
class ClipInput:
    clip_id: str
    transcript: str
    station: str | None
    catalog_kind: str | None
    suggested_category: str | None
    recording_offset: int | None
    has_speech: bool
    duration_sec: float


@dataclass
class ClipAnalysis:
    clip: ClipInput
    category: str
    category_source: str
    station: str | None
    station_norm: str | None
    callout: CalloutHit | None
    candidates: tuple[SongCandidate, ...]
    best_candidate: SongCandidate | None
    accepted_candidate: SongCandidate | None
    match: dict[str, Any]
    topic: str
    topic_evidence: str
    station_relation: str


@dataclass(frozen=True)
class ReviewItem:
    clip_id: str
    relation: str
    confidence: float
    title: str | None
    artist: str | None
    reason: str
    evidence: str
    accepted: bool


@dataclass
class ApplyStats:
    requested: bool = False
    updated_records: int = 0
    already_set: int = 0
    conflicts: int = 0
    missing_targets: int = 0
    guarded: int = 0
    backup_path: Path | None = None
    error: str | None = None


@dataclass
class AnalysisResult:
    matches: list[dict[str, Any]]
    summary: dict[str, int]
    analyses: list[ClipAnalysis]
    borderline: list[ReviewItem]
    ambiguous: list[ReviewItem]
    cross_station: list[ClipAnalysis]
    callout_suggestions: list[str]
    callout_conflicts: list[str]
    callouts_count: int
    same_station_count: int = 0
    cross_station_count: int = 0
    unknown_station_count: int = 0


@dataclass
class CatalogIndex:
    stations: tuple[StationInfo, ...]
    songs: tuple[SongEntry, ...]
    title_index: dict[tuple[str, ...], tuple[SongEntry, ...]]
    artist_index: dict[tuple[str, ...], tuple[SongEntry, ...]]
    station_alias_index: tuple[tuple[tuple[str, ...], StationInfo], ...]


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=(
            "Correlate English radio transcripts with the local radio catalog "
            "and optionally tag high-confidence intro/outro host clips."
        ),
        epilog=(
            "Examples:\n"
            "  python tools/correlate_radio_transcripts.py\n"
            "  python tools/correlate_radio_transcripts.py --min-confidence 0.9\n"
            "  python tools/correlate_radio_transcripts.py --apply\n"
        ),
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    parser.add_argument(
        "--transcripts",
        type=Path,
        default=DEFAULT_TRANSCRIPTS,
        help=f"Transcript JSON path. Default: {DEFAULT_TRANSCRIPTS}",
    )
    parser.add_argument(
        "--catalog",
        type=Path,
        default=DEFAULT_CATALOG,
        help=f"Radio catalog JSON path. Default: {DEFAULT_CATALOG}",
    )
    parser.add_argument(
        "--output",
        type=Path,
        default=DEFAULT_OUTPUT,
        help=f"Correlation JSON path. Default: {DEFAULT_OUTPUT}",
    )
    parser.add_argument(
        "--report",
        type=Path,
        default=DEFAULT_REPORT,
        help=f"Human-readable report path. Default: {DEFAULT_REPORT}",
    )
    parser.add_argument(
        "--min-confidence",
        type=float,
        default=DEFAULT_MIN_CONFIDENCE,
        help=f"Minimum confidence for song correlations. Default: {DEFAULT_MIN_CONFIDENCE}",
    )
    parser.add_argument(
        "--apply",
        action="store_true",
        help=(
            "Back up the catalog and write high-confidence intro/outro matches "
            "to forSong and forSongPosition."
        ),
    )
    return parser.parse_args(argv)


def prepare_path(value: Path) -> Path:
    return Path(os.path.expandvars(str(value))).expanduser()


def text_value(value: Any) -> str:
    return value.strip() if isinstance(value, str) else ""


def as_dict(value: Any) -> dict[str, Any]:
    return value if isinstance(value, dict) else {}


def parse_hash(value: Any) -> int | None:
    if isinstance(value, bool):
        return None
    if isinstance(value, int):
        return value if value >= 0 else None
    if not isinstance(value, str):
        return None
    text = value.strip()
    if not text:
        return None
    try:
        parsed = int(text[2:], 16) if text.casefold().startswith("0x") else int(text, 16)
        return parsed if parsed >= 0 else None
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
        parsed = int(text[2:], 16) if text.casefold().startswith("0x") else int(text, 10)
        return parsed if parsed >= 0 else None
    except ValueError:
        return None


def normalize_token(value: str) -> tuple[str, ...]:
    text = value.casefold().replace("\u2019", "'")
    if text == "&":
        return ("and",)
    if text in CONTRACTIONS:
        return CONTRACTIONS[text]
    if text in WORD_FIXES:
        return WORD_FIXES[text]

    if text.endswith("n't") and len(text) > 3:
        root = text[:-3]
        if root == "ca":
            return ("can", "not")
        if root == "wo":
            return ("will", "not")
        if root == "sha":
            return ("shall", "not")
        return (root, "not")

    cleaned = text.replace("'", "")
    cleaned = unicodedata.normalize("NFKD", cleaned)
    cleaned = "".join(char for char in cleaned if not unicodedata.combining(char))
    cleaned = re.sub(r"[^0-9a-z]+", "", cleaned)
    return (cleaned,) if cleaned else ()


def tokenize(value: str) -> list[Token]:
    tokens: list[Token] = []
    for match in TOKEN_RE.finditer(value):
        tokens.append(Token(match.group(0), match.start(), match.end()))
    return tokens


def normalize_phrase(value: str) -> tuple[str, ...]:
    words: list[str] = []
    for token in tokenize(value):
        words.extend(normalize_token(token.text))
    return tuple(words)


def normalize_string(value: Any) -> str:
    if not isinstance(value, str):
        return ""
    return " ".join(normalize_phrase(value))


def make_text_data(value: str) -> TextData:
    tokens = tokenize(value)
    words: list[str] = []
    word_tokens: list[int] = []
    for index, token in enumerate(tokens):
        for word in normalize_token(token.text):
            words.append(word)
            word_tokens.append(index)
    sentence_spans = [
        (match.start(), match.end())
        for match in SENTENCE_RE.finditer(value)
        if match.group(0).strip()
    ]
    word_sentences: list[int] = []
    for token_index in word_tokens:
        token_start = tokens[token_index].start
        sentence_index = 0
        for index, (start, end) in enumerate(sentence_spans):
            if start <= token_start < end:
                sentence_index = index
                break
        word_sentences.append(sentence_index)
    return TextData(
        raw=value,
        tokens=tokens,
        words=words,
        word_tokens=word_tokens,
        word_sentences=word_sentences,
        word_set=set(words),
        sentence_spans=sentence_spans,
    )


def contains_phrase(normalized: str, phrase: str) -> bool:
    if not normalized or not phrase:
        return False
    return f" {phrase} " in f" {normalized} "


def is_generic_phrase(words: tuple[str, ...]) -> bool:
    if len(words) < 2:
        return True
    compact = "".join(words)
    if len(compact) <= 5:
        return True
    stopword_count = sum(1 for word in words if word in STOPWORDS)
    return (stopword_count / len(words)) > 0.5


def is_title_only_distinctive(words: tuple[str, ...]) -> bool:
    content = [
        word for word in words
        if word not in STOPWORDS and len(word) >= 3
    ]
    if len(content) >= 2:
        return True
    return bool(content) and len("".join(words)) >= 12


def is_artist_distinctive(words: tuple[str, ...]) -> bool:
    if not words:
        return False
    normalized = " ".join(words)
    if normalized in GENERIC_ARTIST_NAMES:
        return False
    if is_generic_phrase(words):
        return False
    content = [
        word for word in words
        if word not in STOPWORDS and len(word) >= 3
    ]
    compact = "".join(words)
    if len(words) >= 2:
        return len(content) >= 2 or len(compact) >= 10
    return len(compact) >= 8


def is_artist_bonus_distinctive(words: tuple[str, ...]) -> bool:
    if not words:
        return False
    normalized = " ".join(words)
    if normalized in GENERIC_ARTIST_NAMES:
        return False
    compact = "".join(words)
    return len(words) >= 2 or len(compact) >= 5


def make_short_title(prefix: str, body: str) -> str:
    body = " ".join(body.split()).strip(" -:;,")
    if not body:
        return prefix[:MAX_TITLE_LENGTH]
    text = f"{prefix}: {body}"
    if len(text) <= MAX_TITLE_LENGTH:
        return text
    trimmed = text[: MAX_TITLE_LENGTH - 3].rstrip(" -:;,")
    return trimmed + "..."


def fit_title(text: str) -> str:
    text = " ".join(text.split()).strip()
    if len(text) <= MAX_TITLE_LENGTH:
        return text
    return text[: MAX_TITLE_LENGTH - 3].rstrip(" -:;,") + "..."


def console_text(value: str) -> str:
    encoding = getattr(sys.stdout, "encoding", None) or "utf-8"
    try:
        return value.encode(encoding, "replace").decode(encoding)
    except LookupError:
        return value.encode("ascii", "replace").decode("ascii")


def choose_name(rows: Iterable[dict[str, Any]]) -> tuple[str | None, str | None]:
    best: tuple[str | None, str | None] = (None, None)
    best_score: tuple[int, int, int, int] | None = None
    for row in rows:
        title = text_value(row.get("title")) or text_value(row.get("text"))
        artist = text_value(row.get("artist"))
        if not title:
            continue
        score = (
            1 if artist else 0,
            1 if title != title.upper() else 0,
            1 if " " in title else 0,
            len(title),
        )
        if best_score is None or score > best_score:
            best = (title, artist or None)
            best_score = score
    return best


def strip_annotations(value: str) -> str:
    def replacement(match: re.Match[str]) -> str:
        content = match.group(1)
        if re.search(
            r"(?i)\b(?:feat|ft|featuring|remix|live|version|edit|mix|"
            r"instrumental|bonus|explicit|clean)\b",
            content,
        ):
            return " "
        return f" {content} "

    return ANNOTATION_RE.sub(replacement, value)


def title_variants(value: str) -> tuple[tuple[str, ...], ...]:
    texts = [value, strip_annotations(value)]
    for candidate in list(texts):
        texts.append(FEATURE_RE.split(candidate, maxsplit=1)[0])
    variants: list[tuple[str, ...]] = []
    for candidate in texts:
        candidate = candidate.strip(" -:;,.")
        words = normalize_phrase(candidate)
        if words and words not in variants:
            variants.append(words)
    variants.sort(key=lambda words: (len(words), len("".join(words))), reverse=True)
    return tuple(variants)


def artist_variants(value: str) -> tuple[tuple[str, ...], ...]:
    texts = [value, strip_annotations(value)]
    for candidate in list(texts):
        texts.append(FEATURE_RE.split(candidate, maxsplit=1)[0])
    variants: list[tuple[str, ...]] = []
    for candidate in texts:
        candidate = candidate.strip(" -:;,.")
        words = normalize_phrase(candidate)
        if words and words not in variants:
            variants.append(words)
    variants.sort(key=lambda words: (len(words), len("".join(words))), reverse=True)
    return tuple(variants)


def station_aliases(name: str, key: str) -> tuple[tuple[str, ...], ...]:
    values = [name, key]
    folded_key = key.casefold()
    if folded_key.startswith("radio_"):
        values.append(key[6:])
    folded_name = name.casefold()
    if folded_name.startswith("radio "):
        values.append(name[6:])
    aliases: list[tuple[str, ...]] = []
    for value in values:
        words = normalize_phrase(value)
        if not words:
            continue
        normalized = " ".join(words)
        if normalized in GENERIC_STATION_ALIASES:
            continue
        if len("".join(words)) < 4:
            continue
        if all(word in STOPWORDS for word in words):
            continue
        if words not in aliases:
            aliases.append(words)
    return tuple(aliases)


def build_catalog_index(data: dict[str, Any]) -> CatalogIndex:
    names_by_hash: dict[int, list[dict[str, Any]]] = {}
    for row in data.get("names", []):
        if not isinstance(row, dict):
            continue
        hash_value = parse_hash(row.get("hash32"))
        if hash_value is None:
            hash_value = parse_hash(row.get("hash_b"))
        if hash_value is None:
            continue
        names_by_hash.setdefault(hash_value, []).append(row)

    station_infos: list[StationInfo] = []
    station_name_by_key: dict[str, str] = {}
    stations_by_offset: dict[int, list[str]] = {}
    for row in data.get("stations", []):
        if not isinstance(row, dict):
            continue
        key = text_value(row.get("key"))
        name = text_value(row.get("name")) or key
        if not name:
            continue
        kind = text_value(row.get("kind")).casefold()
        info = StationInfo(
            name=name,
            key=key,
            kind=kind,
            aliases=station_aliases(name, key),
        )
        station_infos.append(info)
        if key:
            station_name_by_key[key] = name
        members = row.get("members")
        if not isinstance(members, list):
            continue
        for member in members:
            offset = parse_offset(member)
            if offset is None:
                continue
            names = stations_by_offset.setdefault(offset, [])
            if name not in names:
                names.append(name)

    song_data: dict[int, dict[str, Any]] = {}
    for row in data.get("recordings", []):
        if not isinstance(row, dict):
            continue
        hash_value = parse_hash(row.get("hash_b"))
        if hash_value is None:
            continue
        title, artist = choose_name(names_by_hash.get(hash_value, ()))
        if not title:
            credit = as_dict(row.get("recording_credit"))
            title = (
                text_value(credit.get("title"))
                or text_value(row.get("native_name"))
                or text_value(row.get("forSong"))
            )
            artist = text_value(credit.get("artist")) or artist
        if not title:
            continue
        record = song_data.setdefault(
            hash_value,
            {
                "title": title,
                "artist": artist,
                "stations": set(),
            },
        )
        if not record.get("artist") and artist:
            record["artist"] = artist

        offset = parse_offset(row.get("offset"))
        if offset is not None:
            for station_name in stations_by_offset.get(offset, ()):
                record["stations"].add(station_name)
        assignment = as_dict(row.get("station_assignment"))
        assignment_key = text_value(assignment.get("station_key"))
        assignment_name = station_name_by_key.get(assignment_key)
        if assignment_name:
            record["stations"].add(assignment_name)

    songs: list[SongEntry] = []
    for hash_value, record in song_data.items():
        display_title = text_value(record.get("title")) or str(hash_value)
        artist = text_value(record.get("artist")) or None
        titles = title_variants(display_title)
        artists = artist_variants(artist) if artist else ()
        stations = tuple(sorted(record.get("stations", set()), key=str.casefold))
        station_norms = frozenset(normalize_string(station) for station in stations)
        primary_artist = artists[0] if artists else ()
        songs.append(
            SongEntry(
                hash_b=hash_value,
                title=display_title,
                artist=artist,
                title_variants=titles,
                artist_variants=artists,
                stations=stations,
                station_norms=station_norms,
                artist_distinctive=is_artist_distinctive(primary_artist),
            )
        )
    songs.sort(key=lambda song: (song.hash_b, song.title.casefold()))

    title_index_lists: dict[tuple[str, ...], list[SongEntry]] = {}
    artist_index_lists: dict[tuple[str, ...], list[SongEntry]] = {}
    for song in songs:
        for words in song.title_variants:
            title_index_lists.setdefault(words, []).append(song)
        for words in song.artist_variants:
            artist_index_lists.setdefault(words, []).append(song)

    station_alias_pairs: list[tuple[tuple[str, ...], StationInfo]] = []
    seen_alias_pairs: set[tuple[tuple[str, ...], str]] = set()
    for station in station_infos:
        for alias in station.aliases:
            key = (alias, station.name)
            if key not in seen_alias_pairs:
                seen_alias_pairs.add(key)
                station_alias_pairs.append((alias, station))
    station_alias_pairs.sort(
        key=lambda item: (len(item[0]), len("".join(item[0])), item[1].name.casefold()),
        reverse=True,
    )

    return CatalogIndex(
        stations=tuple(station_infos),
        songs=tuple(songs),
        title_index={
            key: tuple(dict.fromkeys(value))
            for key, value in title_index_lists.items()
        },
        artist_index={
            key: tuple(dict.fromkeys(value))
            for key, value in artist_index_lists.items()
        },
        station_alias_index=tuple(station_alias_pairs),
    )


def cue_phrase_table() -> tuple[tuple[str, tuple[str, ...]], ...]:
    raw = (
        ("intro", "up next"),
        ("intro", "coming up"),
        ("intro", "next up"),
        ("intro", "here is"),
        ("intro", "here's"),
        ("intro", "right now"),
        ("intro", "let's hear"),
        ("intro", "play some"),
        ("intro", "kick off with"),
        ("intro", "spin"),
        ("intro", "dropping"),
        ("intro", "coming up next"),
        ("intro", "up next on"),
        ("intro", "we've got"),
        ("intro", "get ready for"),
        ("intro", "stay tuned for"),
        ("intro", "coming your way"),
        ("outro", "that was"),
        ("outro", "this was"),
        ("outro", "you just heard"),
        ("outro", "we just heard"),
        ("outro", "just played"),
        ("outro", "coming off"),
        ("outro", "right before that"),
        ("outro", "before that"),
        ("outro", "you heard"),
        ("outro", "that has been"),
        ("outro", "this has been"),
        ("outro", "straight off"),
    )
    result: list[tuple[str, tuple[str, ...]]] = []
    for direction, phrase in raw:
        words = normalize_phrase(phrase)
        if words:
            result.append((direction, words))
    return tuple(result)


CUE_PHRASES = cue_phrase_table()


def mention_cue_phrase_table() -> tuple[tuple[str, ...], ...]:
    raw = (
        "i feel like",
        "feel like",
        "reminds me of",
        "remind me of",
        "makes me think of",
        "sounds like",
        "this is",
        "you know",
        "we have",
        "we got",
        "got some",
        "here comes",
        "something like",
        "talking about",
        "talk about",
    )
    result: list[tuple[str, ...]] = []
    for phrase in raw:
        words = normalize_phrase(phrase)
        if words and words not in result:
            result.append(words)
    return tuple(result)


MENTION_CUES = mention_cue_phrase_table()


def find_cues(text: TextData) -> list[CueHit]:
    cues: list[CueHit] = []
    seen: set[tuple[int, int, str]] = set()
    for direction, phrase in CUE_PHRASES:
        for start, end in text.find(phrase):
            key = (start, end, direction)
            if key in seen:
                continue
            seen.add(key)
            cues.append(CueHit(direction, start, end, " ".join(phrase)))
    return cues


def find_mention_cues(text: TextData) -> list[CueHit]:
    cues: list[CueHit] = []
    seen: set[tuple[int, int]] = set()
    for phrase in MENTION_CUES:
        for start, end in text.find(phrase):
            key = (start, end)
            if key in seen:
                continue
            seen.add(key)
            cues.append(CueHit("mention", start, end, " ".join(phrase)))
    return cues


def nearest_cue(
    cues: Iterable[CueHit],
    span: tuple[int, int],
    max_gap: int,
) -> CueSelection:
    span_start, span_end = span
    close: list[tuple[int, CueHit]] = []
    for cue in cues:
        if cue.start < span_end and cue.end > span_start:
            continue
        if cue.end <= span_start:
            gap = span_start - cue.end
        else:
            gap = cue.start - span_end
        if gap <= max_gap:
            close.append((max(0, gap), cue))
    if not close:
        return CueSelection(None, None, False)
    close.sort(key=lambda item: (item[0], item[1].start))
    best_gap = close[0][0]
    best_directions = {
        cue.direction for gap, cue in close if gap <= best_gap + 1
    }
    chosen = close[0][1]
    return CueSelection(
        cue=chosen,
        gap=best_gap,
        ambiguous=len(best_directions) > 1,
    )


def classify_category(
    clip: ClipInput,
    text: TextData,
) -> tuple[str, str]:
    suggested = (clip.suggested_category or "").casefold()
    catalog_kind = (clip.catalog_kind or "").casefold()
    normalized = normalize_string(clip.transcript)

    if not clip.has_speech or not clip.transcript.strip():
        if catalog_kind in AD_NEWS_WEATHER:
            return catalog_kind, "catalog"
        if suggested in AD_NEWS_WEATHER:
            return suggested, "suggested"
        if catalog_kind in ("ident", "jingle"):
            return "ident", "catalog"
        if suggested in ("ident", "jingle"):
            return "ident", "suggested"
        if catalog_kind == "stinger":
            return "stinger", "catalog"
        if suggested == "stinger":
            return "stinger", "suggested"
        return "non_speech", "non_speech"

    if catalog_kind in AD_NEWS_WEATHER:
        return catalog_kind, "catalog"
    if suggested in AD_NEWS_WEATHER:
        return suggested, "suggested"

    if any(contains_phrase(normalized, term) for term in WEATHER_TERMS):
        return "weather", "heuristic"
    if any(contains_phrase(normalized, term) for term in NEWS_TERMS):
        return "news", "heuristic"
    if (
        any(contains_phrase(normalized, term) for term in AD_TERMS)
        or PHONE_RE.search(clip.transcript)
        or PRICE_RE.search(clip.transcript)
    ):
        return "ad", "heuristic"

    if catalog_kind in ("ident", "jingle"):
        return "ident", "catalog"
    if suggested in ("ident", "jingle"):
        return "ident", "suggested"
    if catalog_kind == "stinger" or suggested == "stinger":
        return "stinger", "catalog" if catalog_kind == "stinger" else "suggested"
    if catalog_kind == "host" or suggested == "host":
        return "host", "catalog" if catalog_kind == "host" else "suggested"
    if 0 < clip.duration_sec <= 5:
        return "stinger", "duration"
    return "host", "default"


def detect_station_callout(
    text: TextData,
    catalog: CatalogIndex,
) -> CalloutHit | None:
    matches: list[tuple[int, int, int, int, int, StationInfo, str]] = []
    for alias, station in catalog.station_alias_index:
        for start, end in text.find(alias):
            compact = len("".join(alias))
            evidence = text.extract(start, end, extra_words=3)
            matches.append(
                (len(alias), compact, start, end, -start, station, evidence)
            )
    if not matches:
        return None

    matches.sort(
        key=lambda item: (
            item[0],
            item[1],
            item[4],
            item[5].name.casefold(),
        ),
        reverse=True,
    )
    best = matches[0]
    same_size = [
        item for item in matches
        if item[0] == best[0] and item[1] == best[1]
    ]
    stations = {item[5].name for item in same_size}
    if len(stations) != 1:
        return None
    station = best[5]
    return CalloutHit(
        station=station.name,
        station_norm=station.normalized_name,
        start=best[2],
        end=best[3],
        evidence=best[6],
        confidence=0.92,
    )


def song_station_match(
    song: SongEntry,
    station_display: str | None,
    station_norm: str | None,
) -> tuple[str, str | None]:
    if station_norm and song.station_norms:
        if station_norm in song.station_norms:
            return "same", station_display or next(iter(song.stations), None)
        if len(song.stations) == 1:
            return "cross", song.stations[0]
        return "cross", None
    if len(song.stations) == 1:
        return "unknown", song.stations[0]
    return "unknown", None


def title_match_is_unique(
    phrase: tuple[str, ...],
    song: SongEntry,
    station_norm: str | None,
    catalog: CatalogIndex,
) -> bool:
    entries = catalog.title_index.get(phrase, ())
    hashes = {entry.hash_b for entry in entries}
    if len(hashes) <= 1:
        return song.hash_b in hashes
    if station_norm:
        filtered = [
            entry for entry in entries
            if station_norm in entry.station_norms
        ]
        if filtered and len({entry.hash_b for entry in filtered}) == 1:
            return filtered[0].hash_b == song.hash_b
    return False


def artist_match_is_unique(
    phrase: tuple[str, ...],
    song: SongEntry,
    station_norm: str | None,
    catalog: CatalogIndex,
) -> bool:
    entries = catalog.artist_index.get(phrase, ())
    hashes = {entry.hash_b for entry in entries}
    if len(hashes) <= 1:
        return song.hash_b in hashes
    if station_norm:
        filtered = [
            entry for entry in entries
            if station_norm in entry.station_norms
        ]
        if filtered and len({entry.hash_b for entry in filtered}) == 1:
            return filtered[0].hash_b == song.hash_b
    return False


def find_entry_occurrences(
    text: TextData,
    variants: tuple[tuple[str, ...], ...],
) -> list[tuple[tuple[str, ...], int, int]]:
    occurrences: dict[tuple[int, int], tuple[str, ...]] = {}
    for phrase in variants:
        if phrase[0] not in text.word_set:
            continue
        for start, end in text.find(phrase):
            existing = occurrences.get((start, end))
            if existing is None or len(phrase) > len(existing):
                occurrences[(start, end)] = phrase
    return [
        (phrase, start, end)
        for (start, end), phrase in sorted(occurrences.items())
    ]


def make_candidate(
    song: SongEntry,
    kind: str,
    span: tuple[int, int],
    text: TextData,
    cues: Iterable[CueHit],
    mention_cues: Iterable[CueHit],
    category: str,
    station_display: str | None,
    station_norm: str | None,
    title_phrase: tuple[str, ...] | None,
    artist_phrase: tuple[str, ...] | None,
    cue_gap_limit: int,
    both: bool,
    catalog: CatalogIndex,
) -> SongCandidate | None:
    station_relation, matched_station = song_station_match(
        song, station_display, station_norm
    )
    sentence_cues = [
        cue for cue in cues
        if text.same_sentence(span[0], cue.start)
    ]
    cue = nearest_cue(sentence_cues, span, max_gap=cue_gap_limit)
    title_generic = is_generic_phrase(title_phrase) if title_phrase else True
    cue_usable = cue.cue is not None and cue.gap is not None

    if kind == "title":
        if not title_phrase or not title_match_is_unique(
            title_phrase, song, station_norm, catalog
        ):
            return None
    elif kind == "artist":
        if not artist_phrase or not song.artist_distinctive:
            return None
        if not cue_usable:
            return None
        if not artist_match_is_unique(
            artist_phrase, song, station_norm, catalog
        ):
            return None
    elif (
        not artist_phrase
        or " ".join(artist_phrase) in GENERIC_ARTIST_NAMES
    ):
        return None

    weak_mention: CueSelection | None = None
    if kind == "title" and not cue_usable and title_phrase:
        sentence_mentions = [
            item for item in mention_cues
            if text.same_sentence(span[0], item.start)
        ]
        candidate_weak = nearest_cue(sentence_mentions, span, max_gap=4)
        content_words = [
            word for word in title_phrase
            if word not in STOPWORDS and len(word) >= 3
        ]
        if (
            candidate_weak.cue is not None
            and candidate_weak.gap is not None
            and len(title_phrase) >= 3
            and len("".join(title_phrase)) >= 12
            and content_words
        ):
            weak_mention = candidate_weak

    if weak_mention is None:
        if kind == "title" and not title_generic and not is_title_only_distinctive(
            title_phrase
        ):
            return None
    else:
        confidence = 0.86
        if weak_mention.gap is not None and weak_mention.gap <= 2:
            confidence += 0.01
        if station_relation == "same":
            confidence += 0.02
        elif station_relation == "cross":
            confidence -= 0.03
        confidence = round(max(0.0, min(0.94, confidence)), 2)
        evidence_start = min(span[0], weak_mention.cue.start)
        evidence_end = max(span[1], weak_mention.cue.end)
        evidence = text.extract(evidence_start, evidence_end, extra_words=2)
        return SongCandidate(
            entry=song,
            relation="mention",
            confidence=confidence,
            evidence=evidence,
            both=False,
            title_generic=title_generic,
            cue=weak_mention,
            station_relation=station_relation,
            matched_station=matched_station,
            reason="title mention cue",
        )

    if kind == "title" and title_generic:
        if (
            not cue_usable
            or cue.ambiguous
            or cue.gap is None
            or cue.gap > 2
            or station_relation != "same"
        ):
            return None
        confidence = 0.88
        if cue.gap <= 1:
            confidence += 0.01
    elif kind == "title":
        word_count = len(title_phrase or ())
        compact = len("".join(title_phrase or ()))
        very_distinctive = word_count >= 3 or compact >= 15
        if cue_usable:
            confidence = 0.89
            if very_distinctive:
                confidence += 0.02
            if cue.gap is not None and cue.gap <= 2:
                confidence += 0.01
            if station_relation == "same":
                confidence += 0.02
            elif station_relation == "cross":
                confidence -= 0.04
        else:
            confidence = 0.77
            if very_distinctive:
                confidence += 0.03
            if station_relation == "same":
                confidence += 0.03
            elif station_relation == "cross":
                confidence -= 0.03
    elif kind == "artist":
        if not cue_usable:
            return None
        confidence = 0.86
        if song.artist_distinctive:
            confidence += 0.01
        if cue.gap is not None and cue.gap <= 2:
            confidence += 0.01
        if station_relation == "same":
            confidence += 0.03
        elif station_relation == "cross":
            confidence -= 0.04
    else:
        if title_generic:
            base = 0.91
        else:
            base = 0.93
        confidence = base
        if cue_usable:
            confidence += 0.03
            if cue.gap is not None and cue.gap <= 2:
                confidence += 0.01
        if title_phrase and not is_generic_phrase(title_phrase):
            confidence += 0.01
        if artist_phrase and is_artist_bonus_distinctive(artist_phrase):
            confidence += 0.01
        if station_relation == "same":
            confidence += 0.02
        elif station_relation == "cross":
            confidence -= 0.04

    if cue.ambiguous:
        confidence -= 0.02
    confidence = round(max(0.0, min(0.99, confidence)), 2)

    relation = "mention"
    if cue_usable and not cue.ambiguous and cue.cue is not None:
        relation = cue.cue.direction

    if (
        category in AD_NEWS_WEATHER
        and not both
        and relation in ("intro", "outro")
    ):
        return None

    if cue.cue is not None:
        evidence_start = min(span[0], cue.cue.start)
        evidence_end = max(span[1], cue.cue.end)
    else:
        evidence_start, evidence_end = span
    evidence = text.extract(evidence_start, evidence_end, extra_words=2)

    if kind == "both":
        reason = "artist and title"
    elif kind == "title":
        reason = "title only"
    else:
        reason = "artist only"
    if title_generic:
        reason += "; generic title"
    if station_relation == "cross":
        reason += "; cross-station"
    if cue.ambiguous:
        reason += "; mixed cue direction"

    return SongCandidate(
        entry=song,
        relation=relation,
        confidence=confidence,
        evidence=evidence,
        both=both,
        title_generic=title_generic,
        cue=cue,
        station_relation=station_relation,
        matched_station=matched_station,
        reason=reason,
    )


def find_song_candidates(
    clip: ClipInput,
    text: TextData,
    catalog: CatalogIndex,
    category: str,
    station_display: str | None,
    station_norm: str | None,
) -> list[SongCandidate]:
    cues = find_cues(text)
    mention_cues = find_mention_cues(text)
    candidates: list[SongCandidate] = []

    for song in catalog.songs:
        if not song.title_variants:
            continue
        titles = find_entry_occurrences(text, song.title_variants)
        artists = (
            find_entry_occurrences(text, song.artist_variants)
            if song.artist_variants
            else []
        )
        if not titles and not artists:
            continue

        best_for_song: SongCandidate | None = None
        for title_phrase, title_start, title_end in titles:
            for artist_phrase, artist_start, artist_end in artists:
                if not (title_end <= artist_start or artist_end <= title_start):
                    continue
                gap = max(
                    0,
                    max(title_start, artist_start) - min(title_end, artist_end),
                )
                if gap > 12:
                    continue
                span = (
                    min(title_start, artist_start),
                    max(title_end, artist_end),
                )
                candidate = make_candidate(
                    song=song,
                    kind="both",
                    span=span,
                    text=text,
                    cues=cues,
                    mention_cues=mention_cues,
                    category=category,
                    station_display=station_display,
                    station_norm=station_norm,
                    title_phrase=title_phrase,
                    artist_phrase=artist_phrase,
                    cue_gap_limit=12,
                    both=True,
                    catalog=catalog,
                )
                if candidate is not None and (
                    best_for_song is None
                    or candidate.confidence > best_for_song.confidence
                ):
                    best_for_song = candidate

        pair_found = best_for_song is not None
        if not pair_found:
            for title_phrase, title_start, title_end in titles:
                candidate = make_candidate(
                    song=song,
                    kind="title",
                    span=(title_start, title_end),
                    text=text,
                    cues=cues,
                    mention_cues=mention_cues,
                    category=category,
                    station_display=station_display,
                    station_norm=station_norm,
                    title_phrase=title_phrase,
                    artist_phrase=None,
                    cue_gap_limit=8,
                    both=False,
                    catalog=catalog,
                )
                if candidate is not None and (
                    best_for_song is None
                    or candidate.confidence > best_for_song.confidence
                ):
                    best_for_song = candidate

            for artist_phrase, artist_start, artist_end in artists:
                candidate = make_candidate(
                    song=song,
                    kind="artist",
                    span=(artist_start, artist_end),
                    text=text,
                    cues=cues,
                    mention_cues=mention_cues,
                    category=category,
                    station_display=station_display,
                    station_norm=station_norm,
                    title_phrase=None,
                    artist_phrase=artist_phrase,
                    cue_gap_limit=8,
                    both=False,
                    catalog=catalog,
                )
                if candidate is not None and (
                    best_for_song is None
                    or candidate.confidence > best_for_song.confidence
                ):
                    best_for_song = candidate

        if best_for_song is not None:
            candidates.append(best_for_song)

    candidates.sort(
        key=lambda item: (
            item.confidence,
            1 if item.both else 0,
            item.entry.hash_b,
        ),
        reverse=True,
    )
    return candidates


def category_confidence(category: str, source: str) -> float:
    if category in ("ad", "news", "weather"):
        if source in ("catalog", "suggested"):
            return 0.90
        if source == "heuristic":
            return 0.82
        return 0.78
    if category == "ident":
        return 0.78
    if category == "stinger":
        return 0.82
    if category == "host":
        return 0.55
    return 0.90


def topic_tokens(
    sentence: str,
    noise: frozenset[str],
) -> list[tuple[str, str]]:
    result: list[tuple[str, str]] = []
    for match in TOKEN_RE.finditer(sentence):
        token_text = match.group(0)
        normalized_words = normalize_token(token_text)
        if not normalized_words:
            continue
        normalized = " ".join(normalized_words)
        if all(word in STOPWORDS or word in noise for word in normalized_words):
            continue
        result.append((token_text, normalized))
    return result


def extract_brand(sentence: str) -> str:
    tokens = list(TOKEN_RE.finditer(sentence))
    sequences: list[list[tuple[int, str]]] = []
    current: list[tuple[int, str]] = []
    for index, match in enumerate(tokens):
        token_text = match.group(0)
        normalized_words = normalize_token(token_text)
        normalized = " ".join(normalized_words)
        is_capitalized = bool(CAPITAL_WORD_RE.match(token_text)) or token_text.isupper()
        is_noise = not normalized_words or any(
            word in STOPWORDS or word in AD_TOPIC_NOISE
            for word in normalized_words
        )
        if is_capitalized and not is_noise:
            current.append((index, token_text))
            continue
        if current:
            sequences.append(current)
            current = []
    if current:
        sequences.append(current)

    usable = []
    for sequence in sequences:
        if len(sequence) >= 2:
            usable.append(sequence)
        elif sequence:
            index, token_text = sequence[0]
            if index > 0 and len(token_text) >= 4:
                usable.append(sequence)
    if not usable:
        return ""
    usable.sort(
        key=lambda sequence: (
            min(len(sequence), 3),
            sum(len(item[1]) for item in sequence),
        ),
        reverse=True,
    )
    return " ".join(item[1] for item in usable[0][:3])


def extract_topic(
    category: str,
    text: TextData,
    clip: ClipInput,
) -> tuple[str, str]:
    if not clip.has_speech or not text.raw.strip():
        return "", ""

    if category == "weather":
        evidence, _ = text.best_sentence(WEATHER_TERMS)
        noise = WEATHER_TOPIC_NOISE
    elif category == "news":
        evidence, _ = text.best_sentence(NEWS_TERMS)
        noise = NEWS_TOPIC_NOISE
    elif category == "ad":
        evidence, _ = text.best_sentence(AD_TERMS)
        noise = AD_TOPIC_NOISE
        brand = extract_brand(evidence)
        if brand:
            return brand, evidence
        tokens = topic_tokens(evidence, noise)
        if tokens:
            return " ".join(token_text for token_text, _ in tokens[:5]), evidence
        if PHONE_RE.search(evidence):
            return "Phone offer", evidence
        if PRICE_RE.search(evidence):
            return "Special offer", evidence
        return "", evidence
    else:
        evidence, _ = text.best_sentence(())
        noise = HOST_TOPIC_NOISE

    tokens = topic_tokens(evidence, noise)
    if tokens:
        return " ".join(token_text for token_text, _ in tokens[:5]), evidence
    return "", evidence


def capitalize_topic(topic: str) -> str:
    topic = " ".join(topic.split()).strip()
    if not topic:
        return topic
    if topic[0].isalpha() and topic[0].islower():
        return topic[0].upper() + topic[1:]
    return topic


def make_song_short_title(candidate: SongCandidate) -> str:
    title = candidate.entry.title
    artist = candidate.entry.artist
    prefix = candidate.relation.capitalize()
    if artist:
        return make_short_title(prefix, f"{artist} - {title}")
    return make_short_title(prefix, title)


def make_category_short_title(
    category: str,
    station: str | None,
    callout: CalloutHit | None,
    topic: str,
    has_speech: bool,
) -> str:
    topic = capitalize_topic(topic)
    if category == "ad":
        if not has_speech:
            return "Ad: Instrumental spot"
        return make_short_title("Ad", topic or "Promotional spot")
    if category == "news":
        if not has_speech:
            return "News: Instrumental segment"
        return make_short_title("News", topic or "Headlines")
    if category == "weather":
        if not has_speech:
            return "Weather: Instrumental segment"
        return make_short_title("Weather", topic or "Forecast")
    if not has_speech:
        return "Stinger (Instrumental)"
    if category == "ident":
        if callout is not None:
            return make_short_title("Ident", callout.station)
        if station:
            return make_short_title("Ident", station)
        return "Ident: Station callout"
    if category == "stinger":
        return make_short_title("Stinger", topic or "Instrumental")
    return make_short_title("Host", topic or "General chatter")


def build_clip_analysis(
    clip: ClipInput,
    catalog: CatalogIndex,
) -> ClipAnalysis:
    text = make_text_data(clip.transcript)
    category, category_source = classify_category(clip, text)
    callout = detect_station_callout(text, catalog) if clip.has_speech else None

    clip_station = clip.station
    clip_station_norm = normalize_string(clip_station) if clip_station else None
    station = clip_station
    station_norm = clip_station_norm
    if station is None and callout is not None:
        station = callout.station
        station_norm = callout.station_norm

    callout_usable = (
        callout is not None
        and (
            clip_station_norm is None
            or station_norm == callout.station_norm
        )
    )
    topic, topic_evidence = extract_topic(category, text, clip)
    candidates: tuple[SongCandidate, ...] = ()
    if clip.has_speech:
        candidates = tuple(
            find_song_candidates(
                clip=clip,
                text=text,
                catalog=catalog,
                category=category,
                station_display=station,
                station_norm=station_norm,
            )
        )
    best_candidate = candidates[0] if candidates else None
    fallback_same_station = False

    if category in AD_NEWS_WEATHER:
        relation = category
        confidence = category_confidence(category, category_source)
        matched_station = None
        matched_title = None
        matched_artist = None
        matched_hash = None
        evidence = topic_evidence
        short_title = make_category_short_title(
            category, station, callout, topic, clip.has_speech
        )
    elif not clip.has_speech:
        relation = "stinger"
        confidence = 0.95
        matched_station = None
        matched_title = None
        matched_artist = None
        matched_hash = None
        evidence = ""
        short_title = "Stinger (Instrumental)"
    elif callout_usable and callout is not None:
        relation = "station_callout"
        confidence = 0.94 if station_norm == callout.station_norm else 0.88
        matched_station = callout.station
        matched_title = None
        matched_artist = None
        matched_hash = None
        evidence = callout.evidence
        short_title = make_short_title("Station", callout.station)
        fallback_same_station = station_norm == callout.station_norm
    elif category == "ident":
        relation = "stinger"
        confidence = 0.78
        matched_station = None
        matched_title = None
        matched_artist = None
        matched_hash = None
        evidence = topic_evidence
        short_title = make_category_short_title(
            category, station, callout, topic, clip.has_speech
        )
    elif category == "stinger":
        relation = "stinger"
        confidence = 0.82
        matched_station = None
        matched_title = None
        matched_artist = None
        matched_hash = None
        evidence = topic_evidence
        short_title = make_category_short_title(
            category, station, callout, topic, clip.has_speech
        )
    else:
        relation = "host_generic"
        confidence = 0.55
        matched_station = None
        matched_title = None
        matched_artist = None
        matched_hash = None
        evidence = topic_evidence
        short_title = make_category_short_title(
            category, station, callout, topic, clip.has_speech
        )

    recording_offset = (
        f"0x{clip.recording_offset:x}"
        if clip.recording_offset is not None
        else None
    )
    match = {
        "clip_id": clip.clip_id,
        "recording_offset": recording_offset,
        "station": station,
        "matched_station": matched_station,
        "relation": relation,
        "confidence": confidence,
        "matched_song_title": matched_title,
        "matched_artist": matched_artist,
        "matched_hash_b": matched_hash,
        "same_station": fallback_same_station,
        "evidence": evidence,
        "short_title": fit_title(short_title),
        "transcript": clip.transcript,
    }
    return ClipAnalysis(
        clip=clip,
        category=category,
        category_source=category_source,
        station=station,
        station_norm=station_norm,
        callout=callout,
        candidates=candidates,
        best_candidate=best_candidate,
        accepted_candidate=None,
        match=match,
        topic=topic,
        topic_evidence=topic_evidence,
        station_relation=(
            best_candidate.station_relation if best_candidate else "unknown"
        ),
    )


def _close_alternative(
    candidates: Iterable[SongCandidate],
) -> SongCandidate | None:
    ordered = list(candidates)
    if len(ordered) < 2:
        return None
    best = ordered[0]
    for candidate in ordered[1:]:
        if candidate.entry.hash_b == best.entry.hash_b:
            continue
        if (
            normalize_string(candidate.entry.title)
            == normalize_string(best.entry.title)
            and normalize_string(candidate.entry.artist or "")
            == normalize_string(best.entry.artist or "")
        ):
            continue
        if candidate.confidence < REVIEW_LOW:
            continue
        if best.confidence - candidate.confidence <= 0.04:
            return candidate
    return None


def analyze_clips(
    clips: list[ClipInput],
    catalog: CatalogIndex,
    min_confidence: float,
) -> AnalysisResult:
    analyses: list[ClipAnalysis] = []
    matches: list[dict[str, Any]] = []
    borderline: list[ReviewItem] = []
    ambiguous: list[ReviewItem] = []
    cross_station: list[ClipAnalysis] = []
    callout_suggestions: list[str] = []
    callout_conflicts: list[str] = []
    callouts_count = 0

    for clip in clips:
        analysis = build_clip_analysis(clip, catalog)
        candidate = analysis.best_candidate
        close_alt = _close_alternative(analysis.candidates)
        if candidate is not None and close_alt is not None:
            candidate = replace(
                candidate,
                ambiguous=True,
                reason=(
                    candidate.reason
                    + "; close alternative: "
                    + (close_alt.entry.artist or "-")
                    + " - "
                    + close_alt.entry.title
                    + f" ({close_alt.confidence:.2f})"
                ),
            )
            analysis.best_candidate = candidate
            ambiguous.append(
                ReviewItem(
                    clip_id=clip.clip_id,
                    relation=candidate.relation,
                    confidence=candidate.confidence,
                    title=candidate.entry.title,
                    artist=candidate.entry.artist,
                    reason=candidate.reason,
                    evidence=candidate.evidence,
                    accepted=False,
                )
            )

        accepted = (
            candidate is not None
            and candidate.confidence >= min_confidence
            and not candidate.ambiguous
        )
        if accepted and candidate is not None:
            analysis.accepted_candidate = candidate
            analysis.match["relation"] = candidate.relation
            analysis.match["confidence"] = candidate.confidence
            analysis.match["matched_station"] = candidate.matched_station
            analysis.match["matched_song_title"] = candidate.entry.title
            analysis.match["matched_artist"] = candidate.entry.artist
            analysis.match["matched_hash_b"] = candidate.entry.hash_text
            analysis.match["same_station"] = (
                candidate.station_relation == "same"
            )
            analysis.match["evidence"] = candidate.evidence
            analysis.match["short_title"] = fit_title(
                make_song_short_title(candidate)
            )
            if candidate.station_relation == "cross":
                cross_station.append(analysis)

        if (
            candidate is not None
            and REVIEW_LOW <= candidate.confidence < REVIEW_HIGH
        ):
            borderline.append(
                ReviewItem(
                    clip_id=clip.clip_id,
                    relation=candidate.relation,
                    confidence=candidate.confidence,
                    title=candidate.entry.title,
                    artist=candidate.entry.artist,
                    reason=candidate.reason,
                    evidence=candidate.evidence,
                    accepted=accepted,
                )
            )

        if analysis.callout is not None:
            if clip.station is None:
                callouts_count += 1
                callout_suggestions.append(
                    f"{clip.clip_id}: suggested station {analysis.callout.station}"
                )
            elif analysis.station_norm == analysis.callout.station_norm:
                callouts_count += 1
            else:
                callout_conflicts.append(
                    f"{clip.clip_id}: catalog station {clip.station}; "
                    f"transcript callout {analysis.callout.station}"
                )

        analyses.append(analysis)
        matches.append(analysis.match)

    relation_counts = {relation: 0 for relation in RELATION_ORDER}
    for match in matches:
        relation = match["relation"]
        relation_counts[relation] = relation_counts.get(relation, 0) + 1

    same_count = sum(
        1 for analysis in analyses
        if analysis.accepted_candidate is not None
        and analysis.accepted_candidate.station_relation == "same"
    )
    cross_count = sum(
        1 for analysis in analyses
        if analysis.accepted_candidate is not None
        and analysis.accepted_candidate.station_relation == "cross"
    )
    unknown_count = sum(
        1 for analysis in analyses
        if analysis.accepted_candidate is not None
        and analysis.accepted_candidate.station_relation == "unknown"
    )

    summary = {
        "total_clips": len(clips),
        "intros_matched": relation_counts.get("intro", 0),
        "outros_matched": relation_counts.get("outro", 0),
        "mentions_matched": relation_counts.get("mention", 0),
        "station_callouts_matched": callouts_count,
        "unmatched_host": relation_counts.get("host_generic", 0),
        "ads": sum(1 for analysis in analyses if analysis.category == "ad"),
        "news_weather": sum(
            1 for analysis in analyses
            if analysis.category in ("news", "weather")
        ),
        "non_speech": sum(
            1 for analysis in analyses if not analysis.clip.has_speech
        ),
    }

    return AnalysisResult(
        matches=matches,
        summary=summary,
        analyses=analyses,
        borderline=borderline,
        ambiguous=ambiguous,
        cross_station=cross_station,
        callout_suggestions=callout_suggestions,
        callout_conflicts=callout_conflicts,
        callouts_count=callouts_count,
        same_station_count=same_count,
        cross_station_count=cross_count,
        unknown_station_count=unknown_count,
    )


def load_transcripts(path: Path) -> list[ClipInput]:
    try:
        with path.open("r", encoding="utf-8-sig") as handle:
            data = json.load(handle)
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise CorrelationInputError(
            f"could not read transcripts {path}: {exc}"
        ) from exc
    if not isinstance(data, dict):
        raise CorrelationInputError("transcript root is not a JSON object")
    clips = data.get("clips")
    if not isinstance(clips, list):
        raise CorrelationInputError("transcript JSON has no clips list")

    result: list[ClipInput] = []
    for index, clip in enumerate(clips):
        if not isinstance(clip, dict):
            raise CorrelationInputError(f"transcript clip {index} is not an object")
        clip_id = (
            text_value(clip.get("id"))
            or text_value(clip.get("relative_path"))
            or text_value(clip.get("file_name"))
            or f"clip-{index + 1}"
        )
        transcript = text_value(clip.get("transcript"))
        has_speech_value = clip.get("has_speech")
        if isinstance(has_speech_value, bool):
            has_speech = has_speech_value
        else:
            has_speech = bool(normalize_phrase(transcript))
        if not normalize_phrase(transcript):
            has_speech = False
        station = text_value(clip.get("station")) or None
        catalog_kind = text_value(clip.get("catalog_kind")) or None
        suggested = text_value(clip.get("suggested_category")) or None
        offset = parse_offset(clip.get("recording_offset"))
        duration_value = clip.get("duration_sec")
        try:
            duration = float(duration_value) if duration_value is not None else 0.0
        except (TypeError, ValueError):
            duration = 0.0
        if not math.isfinite(duration) or duration < 0:
            duration = 0.0
        result.append(
            ClipInput(
                clip_id=clip_id,
                transcript=transcript,
                station=station,
                catalog_kind=catalog_kind,
                suggested_category=suggested,
                recording_offset=offset,
                has_speech=has_speech,
                duration_sec=duration,
            )
        )
    return result


def load_catalog(path: Path) -> dict[str, Any]:
    try:
        with path.open("r", encoding="utf-8-sig") as handle:
            data = json.load(handle)
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise CorrelationInputError(f"could not read catalog {path}: {exc}") from exc
    if not isinstance(data, dict):
        raise CorrelationInputError("catalog root is not a JSON object")
    for key in ("stations", "recordings", "names"):
        if not isinstance(data.get(key), list):
            raise CorrelationInputError(f"catalog is missing list '{key}'")
    return data


def save_json_atomic(path: Path, data: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name + ".tmp")
    try:
        with temporary.open("w", encoding="utf-8", newline="\n") as handle:
            json.dump(data, handle, ensure_ascii=False, indent=2)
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


def save_text_atomic(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name + ".tmp")
    try:
        with temporary.open("w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(temporary, path)
    finally:
        if temporary.exists():
            try:
                temporary.unlink()
            except OSError:
                pass


def apply_catalog_matches(
    catalog_path: Path,
    catalog_data: dict[str, Any],
    analyses: list[ClipAnalysis],
    min_confidence: float,
) -> ApplyStats:
    stats = ApplyStats(requested=True)
    by_offset: dict[int, list[dict[str, Any]]] = {}
    for row in catalog_data.get("recordings", []):
        if not isinstance(row, dict):
            continue
        offset = parse_offset(row.get("offset"))
        if offset is None:
            continue
        by_offset.setdefault(offset, []).append(row)

    seen_offsets: set[int] = set()
    for analysis in analyses:
        candidate = analysis.accepted_candidate
        clip = analysis.clip
        if candidate is None or candidate.relation not in ("intro", "outro"):
            continue
        if candidate.confidence < min_confidence or candidate.ambiguous:
            stats.guarded += 1
            continue
        if analysis.category in AD_NEWS_WEATHER and not candidate.both:
            stats.guarded += 1
            continue
        if candidate.station_relation != "same" and not candidate.both:
            stats.guarded += 1
            continue
        if clip.recording_offset is None:
            stats.missing_targets += 1
            continue
        if clip.recording_offset in seen_offsets:
            continue
        seen_offsets.add(clip.recording_offset)
        records = by_offset.get(clip.recording_offset, [])
        if not records:
            stats.missing_targets += 1
            continue
        for record in records:
            role = text_value(record.get("role")).casefold()
            if role == "music":
                stats.guarded += 1
                continue
            existing = text_value(record.get("forSong"))
            existing_position = text_value(record.get("forSongPosition")).casefold()
            if existing:
                if normalize_string(existing) != normalize_string(candidate.entry.title):
                    stats.conflicts += 1
                    continue
                if existing_position and existing_position != candidate.relation:
                    stats.conflicts += 1
                    continue
                if not existing_position:
                    record["forSongPosition"] = candidate.relation
                    stats.updated_records += 1
                else:
                    stats.already_set += 1
                continue
            record["forSong"] = candidate.entry.title
            record["forSongPosition"] = candidate.relation
            stats.updated_records += 1

    if stats.updated_records == 0:
        return stats

    backup_path = catalog_path.with_name(catalog_path.name + ".bak")
    try:
        shutil.copy2(catalog_path, backup_path)
        stats.backup_path = backup_path
        save_json_atomic(catalog_path, catalog_data)
    except OSError as exc:
        stats.error = str(exc)
    return stats


def match_relation_counts(matches: list[dict[str, Any]]) -> dict[str, int]:
    counts = {relation: 0 for relation in RELATION_ORDER}
    for match in matches:
        relation = match.get("relation")
        if relation in counts:
            counts[relation] += 1
    return counts


def display_evidence(value: str, limit: int = 180) -> str:
    value = " ".join(value.split())
    if len(value) <= limit:
        return value
    return value[: limit - 3].rstrip() + "..."


def top_song_relation_lines(
    result: AnalysisResult,
    relations: tuple[str, ...],
    limit: int = 20,
) -> list[str]:
    rows = [
        analysis for analysis in result.analyses
        if analysis.accepted_candidate is not None
        and analysis.accepted_candidate.relation in relations
    ]
    rows.sort(
        key=lambda analysis: (
            analysis.accepted_candidate.confidence,
            analysis.clip.clip_id.casefold(),
        ),
        reverse=True,
    )
    rows = rows[:limit]
    if not rows:
        return ["(none)"]
    lines: list[str] = []
    for index, analysis in enumerate(rows, start=1):
        candidate = analysis.accepted_candidate
        station = candidate.matched_station or "-"
        evidence = display_evidence(candidate.evidence)
        lines.append(
            f"{index:>2}. {candidate.confidence:.2f} {candidate.relation} | "
            f"{candidate.entry.artist or '-'} - {candidate.entry.title} | "
            f"{station} | {analysis.clip.clip_id} | \"{evidence}\""
        )
    return lines


def top_intro_outro_lines(result: AnalysisResult) -> list[str]:
    return top_song_relation_lines(result, ("intro", "outro"))


def top_mention_lines(result: AnalysisResult) -> list[str]:
    return top_song_relation_lines(result, ("mention",), limit=20)


def review_lines(items: list[ReviewItem], limit: int | None = None) -> list[str]:
    if not items:
        return ["(none)"]
    rows = sorted(items, key=lambda item: item.confidence, reverse=True)
    if limit is not None:
        rows = rows[:limit]
    lines: list[str] = []
    for item in rows:
        title = item.title or "-"
        artist = item.artist or "-"
        accepted = "accepted" if item.accepted else "review"
        lines.append(
            f"{item.confidence:.2f} {item.relation} | {artist} - {title} | "
            f"{item.clip_id} | {accepted} | {item.reason} | "
            f"\"{display_evidence(item.evidence)}\""
        )
    return lines


def console_review_lines(
    items: list[ReviewItem],
    limit: int,
) -> list[str]:
    lines = review_lines(items, limit=limit)
    if len(items) > limit:
        lines.append(f"... {len(items) - limit} more in the report file.")
    return lines


def console_cross_lines(
    result: AnalysisResult,
    limit: int,
) -> list[str]:
    lines = cross_lines(result, limit=limit)
    if len(result.cross_station) > limit:
        lines.append(
            f"... {len(result.cross_station) - limit} more in the report file."
        )
    return lines


def cross_lines(result: AnalysisResult, limit: int | None = None) -> list[str]:
    rows = sorted(
        result.cross_station,
        key=lambda analysis: analysis.accepted_candidate.confidence
        if analysis.accepted_candidate else 0.0,
        reverse=True,
    )
    if limit is not None:
        rows = rows[:limit]
    if not rows:
        return ["(none)"]
    lines: list[str] = []
    for analysis in rows:
        candidate = analysis.accepted_candidate
        if candidate is None:
            continue
        lines.append(
            f"{candidate.confidence:.2f} {candidate.relation} | "
            f"{candidate.entry.artist or '-'} - {candidate.entry.title} | "
            f"clip station {analysis.clip.station or '-'} | "
            f"song station {candidate.matched_station or candidate.entry.stations or '-'} | "
            f"{analysis.clip.clip_id}"
        )
    return lines


def apply_summary_lines(stats: ApplyStats) -> list[str]:
    if not stats.requested:
        return ["Apply: disabled (use --apply to write catalog intros/outros)."]
    lines = [
        f"Apply: updated {stats.updated_records} record(s), "
        f"already set {stats.already_set}, conflicts {stats.conflicts}, "
        f"missing targets {stats.missing_targets}, guarded {stats.guarded}."
    ]
    if stats.backup_path is not None:
        lines.append(f"Catalog backup: {stats.backup_path}")
    if stats.error:
        lines.append(f"Apply error: {stats.error}")
    return lines


def build_report_text(
    result: AnalysisResult,
    stats: ApplyStats,
    transcripts_path: Path,
    catalog_path: Path,
    output_path: Path,
) -> str:
    lines: list[str] = []
    lines.append("CrabForge radio transcript correlation report")
    lines.append("=" * 47)
    lines.append(f"Generated: {datetime.now(timezone.utc).isoformat(timespec='seconds')}")
    lines.append(f"Transcripts: {transcripts_path}")
    lines.append(f"Catalog: {catalog_path}")
    lines.append(f"Output: {output_path}")
    lines.append("")
    lines.append("Summary")
    lines.append("-------")
    summary = result.summary
    lines.append(f"Total clips: {summary['total_clips']}")
    lines.append(f"Intros matched: {summary['intros_matched']}")
    lines.append(f"Outros matched: {summary['outros_matched']}")
    lines.append(f"Mentions matched: {summary['mentions_matched']}")
    lines.append(f"Station callouts matched: {summary['station_callouts_matched']}")
    lines.append(f"Unmatched host clips: {summary['unmatched_host']}")
    lines.append(f"Ad clips: {summary['ads']}")
    lines.append(f"News/weather clips: {summary['news_weather']}")
    lines.append(f"Non-speech clips: {summary['non_speech']}")
    lines.append("")
    counts = match_relation_counts(result.matches)
    lines.append("Relations")
    lines.append("---------")
    for relation in RELATION_ORDER:
        lines.append(f"{relation:<20} {counts.get(relation, 0)}")
    lines.append("")
    lines.append(
        f"Song station check: same-station {result.same_station_count}, "
        f"cross-station {result.cross_station_count}, "
        f"unknown-station {result.unknown_station_count}"
    )
    lines.append(
        "Note: classification and callout counts can overlap with "
        "category/song relations."
    )
    lines.append("")
    lines.append("Top 20 intros and outros")
    lines.append("------------------------")
    lines.extend(top_intro_outro_lines(result))
    lines.append("")
    lines.append("Top 20 mentions")
    lines.append("----------------")
    lines.extend(top_mention_lines(result))
    lines.append("")
    lines.append("Borderline matches (0.70 to 0.85)")
    lines.append("--------------------------------")
    lines.extend(review_lines(result.borderline))
    lines.append("")
    lines.append("Ambiguous matches")
    lines.append("-----------------")
    lines.extend(review_lines(result.ambiguous))
    lines.append("")
    lines.append("Cross-station matches")
    lines.append("---------------------")
    lines.extend(cross_lines(result))
    lines.append("")
    lines.append("Station callout suggestions")
    lines.append("---------------------------")
    lines.extend(result.callout_suggestions or ["(none)"])
    lines.append("")
    lines.append("Station callout conflicts")
    lines.append("-------------------------")
    lines.extend(result.callout_conflicts or ["(none)"])
    lines.append("")
    lines.append("Apply")
    lines.append("-----")
    lines.extend(apply_summary_lines(stats))
    lines.append("")
    return "\n".join(lines)


def print_console_report(
    result: AnalysisResult,
    stats: ApplyStats,
    output_path: Path,
    report_path: Path,
) -> None:
    summary = result.summary
    print("Radio transcript correlation summary")
    print("====================================")
    print(f"Total clips: {summary['total_clips']}")
    print("")
    counts = match_relation_counts(result.matches)
    print("Relation          Count")
    print("----------------  -----")
    for relation in RELATION_ORDER:
        print(f"{relation:<16}  {counts.get(relation, 0)}")
    print("")
    print(
        f"Song station check: same-station {result.same_station_count}, "
        f"cross-station {result.cross_station_count}, "
        f"unknown-station {result.unknown_station_count}"
    )
    print(
        f"Classification: ads {summary['ads']}, "
        f"news/weather {summary['news_weather']}, "
        f"non-speech {summary['non_speech']}, "
        f"station callouts {summary['station_callouts_matched']}"
    )
    print(
        "Note: classification and callout counts can overlap with "
        "category/song relations."
    )
    print("")
    print("Top 20 intros and outros")
    print("------------------------")
    for line in top_intro_outro_lines(result):
        print(console_text(line))
    print("")
    print("Top 20 mentions")
    print("----------------")
    for line in top_mention_lines(result):
        print(console_text(line))
    print("")
    print("Borderline matches (0.70 to 0.85)")
    print("--------------------------------")
    for line in console_review_lines(result.borderline, 20):
        print(console_text(line))
    print("")
    print("Ambiguous matches")
    print("-----------------")
    for line in console_review_lines(result.ambiguous, 20):
        print(console_text(line))
    print("")
    print("Cross-station matches")
    print("---------------------")
    for line in console_cross_lines(result, 10):
        print(console_text(line))
    print("")
    print("Apply")
    print("-----")
    for line in apply_summary_lines(stats):
        print(console_text(line))
    print("")
    print(f"Output: {console_text(str(output_path))}")
    print(f"Report: {console_text(str(report_path))}")


def validate_paths(
    transcripts_path: Path,
    catalog_path: Path,
    output_path: Path,
    report_path: Path,
) -> None:
    if not transcripts_path.is_file():
        raise CorrelationInputError(f"transcript file not found: {transcripts_path}")
    if not catalog_path.is_file():
        raise CorrelationInputError(f"catalog file not found: {catalog_path}")
    protected = {
        transcripts_path.resolve(),
        catalog_path.resolve(),
    }
    if output_path.resolve() in protected:
        raise CorrelationInputError("output path must not overwrite an input file")
    if report_path.resolve() in protected:
        raise CorrelationInputError("report path must not overwrite an input file")
    if output_path.resolve() == report_path.resolve():
        raise CorrelationInputError("output and report paths must be different")


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    if not math.isfinite(args.min_confidence) or not 0 <= args.min_confidence <= 1:
        print("error: --min-confidence must be between 0 and 1.", file=sys.stderr)
        return 2

    transcripts_path = prepare_path(args.transcripts).resolve()
    catalog_path = prepare_path(args.catalog).resolve()
    output_path = prepare_path(args.output).resolve()
    report_path = prepare_path(args.report).resolve()

    try:
        validate_paths(transcripts_path, catalog_path, output_path, report_path)
        clips = load_transcripts(transcripts_path)
        catalog_data = load_catalog(catalog_path)
        catalog = build_catalog_index(catalog_data)
    except CorrelationInputError as exc:
        print(f"error: {console_text(str(exc))}", file=sys.stderr)
        return 2

    print(f"Loaded {len(clips)} clip(s) and {len(catalog.songs)} song(s).")
    result = analyze_clips(clips, catalog, args.min_confidence)

    stats = ApplyStats(requested=args.apply)
    if args.apply:
        stats = apply_catalog_matches(
            catalog_path=catalog_path,
            catalog_data=catalog_data,
            analyses=result.analyses,
            min_confidence=args.min_confidence,
        )

    output_document = {
        "format": FORMAT_VERSION,
        "summary": result.summary,
        "matches": result.matches,
    }
    write_errors: list[str] = []
    try:
        save_json_atomic(output_path, output_document)
    except OSError as exc:
        write_errors.append(f"could not write output {output_path}: {exc}")
    try:
        report_text = build_report_text(
            result=result,
            stats=stats,
            transcripts_path=transcripts_path,
            catalog_path=catalog_path,
            output_path=output_path,
        )
        save_text_atomic(report_path, report_text)
    except OSError as exc:
        write_errors.append(f"could not write report {report_path}: {exc}")

    print_console_report(result, stats, output_path, report_path)
    if stats.error:
        print(f"error: catalog apply failed: {console_text(stats.error)}", file=sys.stderr)
    for error in write_errors:
        print(f"error: {console_text(error)}", file=sys.stderr)
    if stats.error or write_errors:
        return 1
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except KeyboardInterrupt:
        print("\nInterrupted.", file=sys.stderr)
        raise SystemExit(130)
