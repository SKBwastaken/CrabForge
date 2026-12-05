/* RAGEFORGE - Optional researched radio catalog */

using System.Text.Json;

namespace RageForge.Core.Audio;

public sealed record RadioCatalogName(string Title, string Artist, string Station);

public sealed record RadioCatalogRecording(
    string Archive,
    ulong Offset,
    string Role,
    string NativeName,
    uint? HashB,
    int? DurationMs,
    string? ForSong = null);

public sealed record RadioCatalogStation(string Key, string Name, string Kind, IReadOnlyList<ulong> Members);

public sealed class RadioCatalogData
{
    private Dictionary<uint, string>? _streamNames;
    private Dictionary<ulong, string>? _stationNamesByOffset;

    public required IReadOnlyDictionary<uint, RadioCatalogName> NamesByHash { get; init; }
    public required IReadOnlyDictionary<(string Archive, ulong Offset), RadioCatalogRecording> RecordingsByOffset { get; init; }
    public required IReadOnlyList<RadioCatalogStation> Stations { get; init; }

    public string? ResolveName(string archive, ulong offset)
    {
        if (string.IsNullOrWhiteSpace(archive) || offset == 0)
            return null;
        return RecordingsByOffset.TryGetValue((archive, offset), out var recording)
            ? FormatName(recording)
            : null;
    }

    public string? ResolveStreamName(uint streamId)
    {
        if (streamId == 0)
            return null;
        var names = _streamNames ??= BuildStreamNames();
        return names.TryGetValue(streamId, out string? name) ? name : null;
    }

    private Dictionary<uint, string> BuildStreamNames()
    {
        var names = new Dictionary<uint, string>();
        foreach (var recording in RecordingsByOffset.Values)
        {
            if (recording.HashB is not uint hash)
                continue;
            uint streamId = hash & 0x1FFF_FFFFu;
            if (streamId == 0)
                continue;
            if (FormatName(recording) is { Length: > 0 } name)
                names.TryAdd(streamId, name);
        }
        return names;
    }

    private string? FormatName(RadioCatalogRecording recording)
    {
        string title = string.Empty;
        string artist = string.Empty;
        string station = string.Empty;
        if (recording.HashB is uint hash && NamesByHash.TryGetValue(hash, out var credit))
        {
            title = credit.Title.Trim();
            artist = credit.Artist.Trim();
            station = credit.Station.Trim();
        }

        if (title.Length == 0)
            title = RadioMetadata.FormatStationName(recording.NativeName);
        if (title.Length == 0 && !string.IsNullOrWhiteSpace(recording.ForSong))
            title = RadioMetadata.FormatStationName(recording.ForSong);
        if (title.Length == 0)
            return null;

        if (artist.Length > 0)
            return $"{artist} - {title}";

        if (station.Length == 0)
        {
            var stations = _stationNamesByOffset ??= BuildStationNames();
            if (stations.TryGetValue(recording.Offset, out string? stationName))
                station = stationName;
        }

        return station.Length > 0 ? $"{title} ({station})" : title;
    }

    private Dictionary<ulong, string> BuildStationNames()
    {
        var names = new Dictionary<ulong, string>();
        foreach (var station in Stations)
        {
            foreach (ulong member in station.Members)
                names.TryAdd(member, station.Name);
        }
        return names;
    }

    public static RadioCatalogData? TryParse(Stream stream)
    {
        try
        {
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("names", out var namesElement)
                || !root.TryGetProperty("recordings", out var recordingsElement)
                || !root.TryGetProperty("stations", out var stationsElement))
                return null;

            var names = new Dictionary<uint, RadioCatalogName>();
            foreach (var row in namesElement.EnumerateArray())
            {
                if (!TryHash(row, out uint hash))
                    continue;
                string title = Text(row, "title");
                string artist = Text(row, "artist");
                string station = Text(row, "station");
                var candidate = new RadioCatalogName(title, artist, station);
                if (!names.TryGetValue(hash, out var existing)
                    || (string.IsNullOrWhiteSpace(existing.Artist) && !string.IsNullOrWhiteSpace(artist)))
                    names[hash] = candidate;
            }

            var recordings = new Dictionary<(string, ulong), RadioCatalogRecording>();
            foreach (var row in recordingsElement.EnumerateArray())
            {
                if (!row.TryGetProperty("offset", out var offsetElement)
                    || !offsetElement.TryGetUInt64(out ulong offset))
                    continue;
                string archive = Text(row, "archive");
                if (archive.Length == 0)
                    continue;
                uint? hashB = TryHash(row, out uint h) ? h : null;
                int? duration = null;
                if (row.TryGetProperty("duration_hint_s", out var durationElement)
                    && durationElement.TryGetDouble(out double seconds)
                    && seconds is > 0 and < 86_400)
                    duration = (int)Math.Round(seconds * 1000);
                string forSong = Text(row, "forSong");
                recordings[(archive, offset)] = new RadioCatalogRecording(
                    archive,
                    offset,
                    Text(row, "role"),
                    Text(row, "native_name"),
                    hashB,
                    duration,
                    string.IsNullOrWhiteSpace(forSong) ? null : forSong.Trim());
            }

            var stations = new List<RadioCatalogStation>();
            foreach (var row in stationsElement.EnumerateArray())
            {
                string key = Text(row, "key");
                string name = Text(row, "name");
                if (key.Length == 0 || name.Length == 0)
                    continue;
                var members = new List<ulong>();
                if (row.TryGetProperty("members", out var membersElement))
                {
                    foreach (var member in membersElement.EnumerateArray())
                        if (member.TryGetUInt64(out ulong offset))
                            members.Add(offset);
                }
                stations.Add(new RadioCatalogStation(key, name, Text(row, "kind"), members));
            }

            return new RadioCatalogData
            {
                NamesByHash = names,
                RecordingsByOffset = recordings,
                Stations = stations,
            };
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public static RadioCatalogData? TryLoad(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return TryParse(stream);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool TryHash(JsonElement row, out uint hash)
    {
        hash = 0;
        if (!row.TryGetProperty("hash32", out var element) && !row.TryGetProperty("hash_b", out element))
            return false;
        string? text = element.GetString();
        if (string.IsNullOrWhiteSpace(text))
            return false;
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            text = text[2..];
        return uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out hash);
    }

    private static string Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : string.Empty;
}
