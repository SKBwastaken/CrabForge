/* RAGEFORGE - Optional per-stream host-to-song matches */

using System.IO;
using System.Text.Json;

namespace RageForge.Core.Audio;

public sealed record RadioHostMatch(
    string Archive,
    ulong Offset,
    int StreamIndex,
    uint StreamId,
    string ForSong);

/// <summary>
/// Loads user-local per-stream host matches. The file is optional and is kept
/// outside the repository so research titles never enter source control.
/// </summary>
public sealed class RadioHostMatchSet
{
    private readonly Dictionary<(string Archive, ulong Offset, int StreamIndex, uint StreamId), string> _matches;

    private RadioHostMatchSet(
        Dictionary<(string Archive, ulong Offset, int StreamIndex, uint StreamId), string> matches)
    {
        _matches = matches;
    }

    public static RadioHostMatchSet Empty { get; } = new([]);

    public static string UserPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "radio_host_matches.json");

    public int Count => _matches.Count;

    public static RadioHostMatchSet Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return Empty;
            using var stream = File.OpenRead(path);
            return Parse(stream);
        }
        catch (IOException)
        {
            return Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
        catch (InvalidOperationException)
        {
            return Empty;
        }
    }

    public static RadioHostMatchSet Parse(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return Empty;

        var matches = new Dictionary<(string, ulong, int, uint), string>();
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
                continue;

            string archive = Text(row, "archive");
            string forSong = Text(row, "forSong");
            if (archive.Length == 0 || forSong.Length == 0)
                continue;
            if (!TryUInt64(row, "offset", out ulong offset))
                continue;
            if (!TryInt32(row, "streamIndex", out int streamIndex) || streamIndex < 0)
                continue;
            if (!TryUInt32(row, "streamId", out uint streamId))
                continue;

            matches[(archive.ToLowerInvariant(), offset, streamIndex, streamId)] = forSong;
        }

        return matches.Count == 0 ? Empty : new RadioHostMatchSet(matches);
    }

    public bool TryGet(string archive, ulong offset, int streamIndex, uint streamId, out string? forSong)
    {
        if (_matches.TryGetValue((archive.ToLowerInvariant(), offset, streamIndex, streamId), out var match))
        {
            forSong = match;
            return true;
        }

        forSong = null;
        return false;
    }

    private static string Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()?.Trim() ?? string.Empty
            : string.Empty;

    private static bool TryUInt64(JsonElement row, string name, out ulong value)
    {
        value = 0;
        if (!row.TryGetProperty(name, out var element))
            return false;
        return element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetUInt64(out value),
            JsonValueKind.String => TryParseUnsigned(element.GetString(), out value),
            _ => false,
        };
    }

    private static bool TryUInt32(JsonElement row, string name, out uint value)
    {
        value = 0;
        if (!TryUInt64(row, name, out ulong parsed) || parsed > uint.MaxValue)
            return false;
        value = (uint)parsed;
        return true;
    }

    private static bool TryInt32(JsonElement row, string name, out int value)
    {
        value = 0;
        if (!row.TryGetProperty(name, out var element))
            return false;
        return element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetInt32(out value),
            JsonValueKind.String => int.TryParse(element.GetString(), out value),
            _ => false,
        };
    }

    private static bool TryParseUnsigned(string? text, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(text[2..], System.Globalization.NumberStyles.HexNumber, null, out value);
        return ulong.TryParse(text, out value);
    }
}
