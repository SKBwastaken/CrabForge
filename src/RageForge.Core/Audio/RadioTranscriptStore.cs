/* CRABFORGE - Optional Local Radio Transcripts Loader */

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RageForge.Core.Audio;

public sealed record RadioTranscriptEntry(
    ulong Offset,
    string Station,
    string CatalogKind,
    bool HasSpeech,
    string Transcript,
    string ShortTitle,
    string SuggestedCategory,
    double DurationSeconds)
{
    public bool HasText => HasSpeech && !string.IsNullOrWhiteSpace(Transcript);

    public int WordCount
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Transcript)) return 0;
            int count = 0;
            bool inWord = false;
            foreach (char ch in Transcript)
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

    public string SearchText => string.Join(' ',
        ShortTitle,
        Station,
        CatalogKind,
        SuggestedCategory,
        Transcript);
}

public sealed class RadioTranscriptStore
{
    private static readonly Regex OffsetHintRegex = new(
        @"(?:@?0x|_)([0-9a-fA-F]{4,16})(?:[^0-9a-fA-F]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static RadioTranscriptStore Empty { get; } = new(new Dictionary<ulong, RadioTranscriptEntry>());

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "radio_transcripts.json");

    private static readonly Lock SharedGate = new();
    private static RadioTranscriptStore? _shared;
    private static DateTime _sharedWriteUtc;

    public static event Action? Changed;

    public static RadioTranscriptStore Shared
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

    private readonly Dictionary<ulong, RadioTranscriptEntry> _byOffset;

    public int Count => _byOffset.Count;
    public int SpeechCount { get; }

    public RadioTranscriptStore(Dictionary<ulong, RadioTranscriptEntry> byOffset)
    {
        _byOffset = byOffset;
        SpeechCount = byOffset.Values.Count(e => e.HasText);
    }

    public RadioTranscriptEntry? TryGetByOffset(ulong offset) =>
        offset != 0 && _byOffset.TryGetValue(offset, out var entry) ? entry : null;

    public static RadioTranscriptStore Reload()
    {
        string path = DefaultPath;
        var loaded = TryLoad(path) ?? Empty;
        lock (SharedGate)
        {
            _shared = loaded;
            _sharedWriteUtc = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        }
        Changed?.Invoke();
        return loaded;
    }

    public static RadioTranscriptStore? TryLoad(string path)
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

    public static RadioTranscriptStore? TryParse(Stream stream)
    {
        try
        {
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("clips", out var clipsEl)
                || clipsEl.ValueKind != JsonValueKind.Array)
                return null;

            var map = new Dictionary<ulong, RadioTranscriptEntry>();
            foreach (var row in clipsEl.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;

                if (!TryExtractOffset(Text(row, "recording_offset"), out ulong offset)
                    && !TryExtractOffset(Text(row, "file_name"), out offset)
                    && !TryExtractOffset(Text(row, "relative_path"), out offset))
                    continue;

                string station = Text(row, "station");
                string kind = Text(row, "catalog_kind");
                bool hasSpeech = row.TryGetProperty("has_speech", out var hsEl) && hsEl.ValueKind == JsonValueKind.True;
                double duration = row.TryGetProperty("duration_sec", out var dEl) && dEl.TryGetDouble(out double d) && d > 0 ? d : 0;
                var entry = new RadioTranscriptEntry(
                    offset,
                    station,
                    kind,
                    hasSpeech,
                    Text(row, "transcript"),
                    Text(row, "short_title"),
                    Text(row, "suggested_category"),
                    duration);

                if (map.TryGetValue(offset, out var existing) && existing.HasText && !entry.HasText)
                    continue;
                map[offset] = entry;
            }

            return new RadioTranscriptStore(map);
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
        text = text.Trim();
        string candidate = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
        if (ulong.TryParse(candidate, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset) && offset != 0)
            return true;

        var match = OffsetHintRegex.Match(text);
        if (!match.Success) return false;
        return ulong.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset)
            && offset != 0;
    }

    private static string Text(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim() ?? string.Empty
            : string.Empty;
}
