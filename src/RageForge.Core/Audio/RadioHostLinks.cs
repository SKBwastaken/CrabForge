/* RAGEFORGE - Optional Local Radio Host Intro/Outro Links Loader */

using System.Globalization;
using System.Text.Json;

namespace RageForge.Core.Audio;

public sealed record RadioHostLink(
    string Archive,
    ulong BankOffset,
    int StreamIndex,
    uint StreamId,
    string Station,
    string Position,
    uint SongHashB,
    string SongTitle,
    string SongArtist,
    double DurationSeconds,
    double Confidence,
    string ShortTitle)
{
    public bool IsIntro => string.Equals(Position, "intro", StringComparison.OrdinalIgnoreCase);
    public bool IsOutro => string.Equals(Position, "outro", StringComparison.OrdinalIgnoreCase);
}

public sealed record RadioClipClassification(
    ulong RecordingOffset,
    string Relation,
    string ShortTitle,
    string Station,
    double DurationSeconds = 0)
{
    public RadioSimClipKind? ToSimKind() => Relation.ToLowerInvariant() switch
    {
        "stinger" => RadioSimClipKind.Ident,
        "station_callout" when !ShortTitle.StartsWith("Ad:", StringComparison.OrdinalIgnoreCase) => RadioSimClipKind.Ident,
        "ad" => RadioSimClipKind.Ad,
        "news" or "weather" => RadioSimClipKind.News,
        "host_generic" => RadioSimClipKind.Host,
        _ => null,
    };
}

public sealed class RadioHostLinksData
{
    public static RadioHostLinksData Empty { get; } = new(
        new Dictionary<ulong, string>(),
        [],
        new Dictionary<ulong, RadioClipClassification>());

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "radio_host_links.json");

    public static string DefaultCorrelationsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "radio_correlations.json");

    public IReadOnlyDictionary<ulong, string> BankStations { get; }
    public IReadOnlyList<RadioHostLink> Links { get; }
    public IReadOnlyDictionary<ulong, RadioClipClassification> ClassificationsByOffset { get; }

    public RadioHostLinksData(
        IReadOnlyDictionary<ulong, string> bankStations,
        IReadOnlyList<RadioHostLink> links,
        IReadOnlyDictionary<ulong, RadioClipClassification>? classificationsByOffset = null)
    {
        BankStations = bankStations;
        Links = links;
        ClassificationsByOffset = classificationsByOffset ?? new Dictionary<ulong, RadioClipClassification>();
    }

    public IReadOnlyList<RadioHostLink> ForStation(string? stationName)
    {
        if (string.IsNullOrWhiteSpace(stationName) || Links.Count == 0)
            return [];
        return Links
            .Where(l => string.Equals(l.Station, stationName, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public static RadioHostLinksData TryLoadDefault()
    {
        var baseData = TryLoad(DefaultPath) ?? Empty;
        var classifications = TryLoadCorrelations(DefaultCorrelationsPath);
        if (classifications.Count == 0)
            return baseData;
        return new RadioHostLinksData(baseData.BankStations, baseData.Links, classifications);
    }

    public static IReadOnlyDictionary<ulong, RadioClipClassification> TryLoadCorrelations(string path)
    {
        var result = new Dictionary<ulong, RadioClipClassification>();
        var measuredDurations = TryLoadTranscriptDurations(
            Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, "radio_transcripts.json"));

        try
        {
            if (!File.Exists(path)) return result;
            using var fs = File.OpenRead(path);
            using var doc = JsonDocument.Parse(fs);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("matches", out var matchesEl)
                || matchesEl.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var row in matchesEl.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;
                if (!TryParseHexU64(Text(row, "recording_offset"), out ulong off) || off == 0)
                    continue;
                string relation = Text(row, "relation");
                if (relation.Length == 0) continue;
                string shortTitle = Text(row, "short_title");
                string station = Text(row, "matched_station");
                if (station.Length == 0) station = Text(row, "station");
                double durSec = measuredDurations.TryGetValue(off, out double d) ? d : 0;
                result[off] = new RadioClipClassification(off, relation, shortTitle, station, durSec);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return result;
    }

    private static Dictionary<ulong, double> TryLoadTranscriptDurations(string path)
    {
        var durations = new Dictionary<ulong, double>();
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return durations;
            using var fs = File.OpenRead(path);
            using var doc = JsonDocument.Parse(fs);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("clips", out var clipsEl)
                || clipsEl.ValueKind != JsonValueKind.Array)
                return durations;

            foreach (var row in clipsEl.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;
                if (!TryParseHexU64(Text(row, "recording_offset"), out ulong off) || off == 0)
                    continue;
                if (row.TryGetProperty("duration_sec", out var dEl) && dEl.TryGetDouble(out double sec) && sec > 0)
                    durations[off] = sec;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return durations;
    }

    public static RadioHostLinksData? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = File.OpenRead(path);
            return TryParse(fs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static RadioHostLinksData? TryParse(Stream stream)
    {
        try
        {
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("links", out var linksEl) || linksEl.ValueKind != JsonValueKind.Array)
                return null;

            var bankStations = new Dictionary<ulong, string>();
            if (root.TryGetProperty("bank_stations", out var bsEl) && bsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in bsEl.EnumerateObject())
                {
                    if (TryParseHexU64(prop.Name, out ulong off) && prop.Value.ValueKind == JsonValueKind.String)
                    {
                        string st = prop.Value.GetString()?.Trim() ?? string.Empty;
                        if (st.Length > 0) bankStations[off] = st;
                    }
                }
            }

            var links = new List<RadioHostLink>();
            foreach (var row in linksEl.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;
                if (!TryParseHexU64(Text(row, "bank_offset"), out ulong bankOffset))
                    continue;

                string archive = Text(row, "archive");
                if (archive.Length == 0) archive = "audio.rpf";
                int streamIndex = row.TryGetProperty("stream_index", out var siEl) && siEl.TryGetInt32(out int si) ? si : 0;
                TryParseHexU32(Text(row, "stream_id"), out uint streamId);
                TryParseHexU32(Text(row, "song_hash_b"), out uint songHashB);

                string station = Text(row, "station");
                string position = Text(row, "position");
                if (position.Length == 0) position = "intro";
                string songTitle = Text(row, "song_title");
                string songArtist = Text(row, "song_artist");
                if (songTitle.Length == 0) continue;

                double duration = row.TryGetProperty("duration_sec", out var durEl) && durEl.TryGetDouble(out double d) && d > 0 ? d : 6.0;
                double confidence = row.TryGetProperty("confidence", out var cEl) && cEl.TryGetDouble(out double c) ? c : 0.9;
                string shortTitle = Text(row, "short_title");
                if (shortTitle.Length == 0)
                    shortTitle = $"{(position.Equals("outro", StringComparison.OrdinalIgnoreCase) ? "Outro" : "Intro")}: {songTitle}";

                links.Add(new RadioHostLink(
                    archive,
                    bankOffset,
                    streamIndex,
                    streamId,
                    station,
                    position,
                    songHashB,
                    songTitle,
                    songArtist,
                    duration,
                    confidence,
                    shortTitle));
            }

            return new RadioHostLinksData(bankStations, links);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Text(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim() ?? string.Empty
            : string.Empty;

    private static bool TryParseHexU64(string text, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var span = text.AsSpan().Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            span = span[2..];
        return ulong.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseHexU32(string text, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var span = text.AsSpan().Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            span = span[2..];
        return uint.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
}
