/* RAGEFORGE - Native Radio Config & Rule-Graph Model */

using System.Text;
using System.Text.Json;

namespace RageForge.Core.Audio;

public sealed record RadioRulePoolNode(
    uint Key,
    string Name,
    RadioPoolKind Kind,
    int DeclaredCount,
    uint GroupId,
    uint Flags);

public sealed record RadioRuleListNode(
    uint Key,
    string Name,
    uint HeaderValue,
    int EntryCount,
    IReadOnlyList<RadioNamedListEntry> Entries);

public sealed record RadioRuleTrackLink(
    uint HashB,
    uint StreamId,
    string SongName,
    string? Artist,
    int DurationMs,
    ushort ConfigId,
    string? ArchiveName,
    ulong BankOffset);

public sealed record RadioRuleStationNode(
    string StationKey,
    string DisplayName,
    IReadOnlyList<RadioRulePoolNode> Pools,
    IReadOnlyList<RadioRuleListNode> Lists,
    IReadOnlyList<RadioRuleTrackLink> MatchedTracks)
{
    public int TotalDeclaredPoolEntries => Pools.Sum(p => p.DeclaredCount);
    public int TotalListEntries => Lists.Sum(l => l.EntryCount);
    public string SummaryText => $"{Pools.Count} pools · {Lists.Count} lists · {MatchedTracks.Count} linked tracks";
}

public sealed record RadioRuleGraph(
    IReadOnlyList<RadioRuleStationNode> Stations,
    IReadOnlyList<RadioRulePoolNode> UnassignedPools,
    int TotalSongNames,
    int TotalArtists,
    int TotalMusicRecords,
    int TotalLinkedStreams)
{
    public static RadioRuleGraph Empty { get; } = new([], [], 0, 0, 0, 0);

    public static RadioRuleGraph Build(
        ReadOnlySpan<byte> gameConfig,
        ReadOnlySpan<byte> musicConfig,
        IReadOnlyList<RadioStation> stations,
        IReadOnlyDictionary<uint, (string Archive, ulong Offset)>? streamToBank = null)
    {
        var allPools = RadioMetadata.ParseNamedPools(gameConfig);
        var allLists = RadioMetadata.ParseNamedLists(gameConfig);
        var songs = RadioMetadata.ParseSongNames(gameConfig);
        var artists = RadioMetadata.ParseArtistNames(gameConfig);
        var music = RadioMetadata.ParseMusicRecords(musicConfig);

        var musicByHash = music
            .GroupBy(m => m.HashB)
            .ToDictionary(g => g.Key, g => g.First());
        var artistByRecord = artists
            .Where(a => a.SoundRecordIndex > 0)
            .GroupBy(a => a.SoundRecordIndex)
            .ToDictionary(g => g.Key, g => g.First().Name);

        var allLinks = new List<RadioRuleTrackLink>(songs.Count);
        foreach (var song in songs)
        {
            if (!musicByHash.TryGetValue(song.HashB, out var rec))
                continue;
            artistByRecord.TryGetValue(song.SoundRecordIndex, out var artist);
            string? archive = null;
            ulong bankOffset = 0;
            if (streamToBank is not null && streamToBank.TryGetValue(rec.StreamId, out var bank))
            {
                archive = bank.Archive;
                bankOffset = bank.Offset;
            }
            allLinks.Add(new RadioRuleTrackLink(
                song.HashB,
                rec.StreamId,
                song.Name,
                artist,
                rec.DurationMs,
                rec.ConfigId,
                archive,
                bankOffset));
        }

        var assignedPoolKeys = new HashSet<uint>();
        var stationNodes = new List<RadioRuleStationNode>(stations.Count);
        foreach (var st in stations)
        {
            var pools = allPools
                .Where(p => RadioMetadata.RecordTargetsStation(p.Name, st))
                .Select(p =>
                {
                    assignedPoolKeys.Add(p.Key);
                    return new RadioRulePoolNode(p.Key, p.Name, p.Kind, p.Count, p.GroupId, p.Flags);
                })
                .ToList();
            var lists = allLists
                .Where(l => RadioMetadata.RecordTargetsStation(l.Name, st))
                .Select(l => new RadioRuleListNode(l.Key, l.Name, l.HeaderValue, l.Entries.Count, l.Entries))
                .ToList();

            var matched = allLinks
                .Where(t => RadioMetadata.RecordTargetsStation(t.SongName, st))
                .ToList();

            stationNodes.Add(new RadioRuleStationNode(
                st.Key,
                st.DisplayName,
                pools,
                lists,
                matched));
        }

        var unassigned = allPools
            .Where(p => !assignedPoolKeys.Contains(p.Key))
            .Select(p => new RadioRulePoolNode(p.Key, p.Name, p.Kind, p.Count, p.GroupId, p.Flags))
            .ToList();

        int linkedCount = allLinks.Count(t => !string.IsNullOrEmpty(t.ArchiveName));
        return new RadioRuleGraph(
            stationNodes,
            unassigned,
            songs.Count,
            artists.Count,
            music.Count,
            linkedCount);
    }

    public string ToSummaryText()
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine($"Native Radio Rule Graph — {Stations.Count} stations, {TotalSongNames:N0} song names, {TotalArtists:N0} artists, {TotalMusicRecords:N0} music records, {TotalLinkedStreams:N0} AWC-linked streams");
        sb.AppendLine();
        foreach (var st in Stations)
        {
            sb.AppendLine($"[{st.DisplayName}] ({st.StationKey}) — {st.SummaryText}");
            foreach (var p in st.Pools)
                sb.AppendLine($"  POOL  [{p.Kind,-10}]  {p.Name,-40}  count={p.DeclaredCount,-4}  group=0x{p.GroupId:X8}  key=0x{p.Key:X8}");
            foreach (var l in st.Lists)
                sb.AppendLine($"  LIST  ({l.EntryCount,3} items)  {l.Name,-40}  hdr=0x{l.HeaderValue:X8}  key=0x{l.Key:X8}");
            foreach (var t in st.MatchedTracks.Take(64))
            {
                string bank = string.IsNullOrEmpty(t.ArchiveName) ? "unlinked" : $"{t.ArchiveName}@0x{t.BankOffset:X}";
                sb.AppendLine($"  TRACK 0x{t.StreamId:X8}  {t.SongName,-36}  {t.DurationMs / 1000.0:F1}s  [{bank}]");
            }
            sb.AppendLine();
        }
        if (UnassignedPools.Count > 0)
        {
            sb.AppendLine($"[Unassigned Pools] ({UnassignedPools.Count})");
            foreach (var p in UnassignedPools.Take(128))
                sb.AppendLine($"  POOL  [{p.Kind,-10}]  {p.Name,-40}  count={p.DeclaredCount,-4}  key=0x{p.Key:X8}");
        }
        return sb.ToString();
    }

    public string ToJson()
    {
        return JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
    }
}
