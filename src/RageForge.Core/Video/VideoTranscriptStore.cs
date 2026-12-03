/* RAGEFORGE - Optional Local Video Transcripts Loader */

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RageForge.Core.Video;

public sealed record VideoTranscriptEntry(
    string VideoId,
    ulong Offset,
    string DetectedLanguage,
    bool HasAudio,
    bool HasSpeech,
    double DurationSeconds,
    string Transcript,
    string TranscriptEnglish,
    IReadOnlyList<string> Keywords)
{
    public bool HasEnglishTranslation =>
        !string.IsNullOrWhiteSpace(TranscriptEnglish)
        && !string.Equals(TranscriptEnglish.Trim(), Transcript.Trim(), StringComparison.Ordinal);

    public string PrimaryEnglishText =>
        !string.IsNullOrWhiteSpace(TranscriptEnglish) ? TranscriptEnglish : Transcript;

    public int WordCount
    {
        get
        {
            string text = PrimaryEnglishText;
            if (string.IsNullOrWhiteSpace(text)) return 0;
            int count = 0;
            bool inWord = false;
            foreach (char ch in text)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    if (!inWord) { count++; inWord = true; }
                }
                else
                {
                    inWord = false;
                }
            }
            return count;
        }
    }
}

public sealed class VideoTranscriptStore
{
    private static readonly Regex VideoHexRegex = new(
        @"(?:@?0x|video_)([0-9a-fA-F]{4,16})(?:[^0-9a-fA-F]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static VideoTranscriptStore Empty { get; } = new(new Dictionary<ulong, VideoTranscriptEntry>());

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "video_transcripts.json");

    private static readonly Lock SharedGate = new();
    private static VideoTranscriptStore? _shared;
    private static DateTime _sharedWriteUtc;

    public static VideoTranscriptStore Shared
    {
        get
        {
            lock (SharedGate)
            {
                string path = DefaultPath;
                DateTime writeUtc = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (_shared is null || _sharedWriteUtc != writeUtc)
                {
                    _shared = TryLoad(path) ?? Empty;
                    _sharedWriteUtc = writeUtc;
                }
                return _shared;
            }
        }
    }

    private readonly Dictionary<ulong, VideoTranscriptEntry> _byOffset;

    public int Count => _byOffset.Count;

    public VideoTranscriptStore(Dictionary<ulong, VideoTranscriptEntry> byOffset)
    {
        _byOffset = byOffset;
    }

    public VideoTranscriptEntry? TryGetByOffset(ulong offset) =>
        offset != 0 && _byOffset.TryGetValue(offset, out var entry) ? entry : null;

    public static VideoTranscriptStore? TryLoad(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;
            using var fs = File.OpenRead(path);
            return TryParse(fs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static VideoTranscriptStore? TryParse(Stream stream)
    {
        try
        {
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("videos", out var videosEl)
                || videosEl.ValueKind != JsonValueKind.Array)
                return null;

            var map = new Dictionary<ulong, VideoTranscriptEntry>();
            foreach (var row in videosEl.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;
                string videoId = Text(row, "video_id");
                string relPath = Text(row, "relative_path");
                string archiveHint = Text(row, "archive_hint");

                if (!TryExtractOffset(videoId, out ulong offset)
                    && !TryExtractOffset(relPath, out offset)
                    && !TryExtractOffset(archiveHint, out offset))
                    continue;

                string lang = Text(row, "detected_language");
                if (lang.Length == 0) lang = "en";
                bool hasAudio = row.TryGetProperty("has_audio", out var haEl) && haEl.ValueKind == JsonValueKind.True;
                bool hasSpeech = row.TryGetProperty("has_speech", out var hsEl) && hsEl.ValueKind == JsonValueKind.True;
                double dur = row.TryGetProperty("duration_sec", out var dEl) && dEl.TryGetDouble(out double d) && d > 0 ? d : 0;
                string transcript = Text(row, "transcript");
                string transcriptEn = Text(row, "transcript_en");

                var keywords = new List<string>();
                if (row.TryGetProperty("keywords", out var kwEl) && kwEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var kw in kwEl.EnumerateArray())
                    {
                        if (kw.ValueKind == JsonValueKind.String)
                        {
                            string s = kw.GetString()?.Trim() ?? string.Empty;
                            if (s.Length > 0) keywords.Add(s);
                        }
                    }
                }

                map[offset] = new VideoTranscriptEntry(
                    videoId.Length > 0 ? videoId : relPath,
                    offset,
                    lang,
                    hasAudio,
                    hasSpeech,
                    dur,
                    transcript,
                    transcriptEn,
                    keywords);
            }

            return new VideoTranscriptStore(map);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool TryExtractOffset(string? text, out ulong offset)
    {
        offset = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var match = VideoHexRegex.Match(text);
        if (!match.Success) return false;
        return ulong.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset)
            && offset != 0;
    }

    private static string Text(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim() ?? string.Empty
            : string.Empty;
}
