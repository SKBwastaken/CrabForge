using System.Text;
using RageForge.Core.Audio;
using Xunit;

namespace RageForge.Core.Tests;

public sealed class RadioHostLinksTests
{
    [Fact]
    public void TryParse_LoadsIntroAndOutroLinksAndPlansStartWithIntro()
    {
        const string json = """
        {
          "format": "crabforge-radio-host-links-v1",
          "bank_stations": { "0x170be3000": "Test FM" },
          "links": [
            {
              "archive": "audio.rpf",
              "bank_offset": "0x170be3000",
              "stream_index": 5,
              "stream_id": "0x00112233",
              "station": "Test FM",
              "position": "intro",
              "song_hash_b": "0x12345678",
              "song_title": "Alpha Track",
              "song_artist": "Artist A",
              "duration_sec": 6.0,
              "confidence": 0.96,
              "short_title": "Intro: Artist A - Alpha Track"
            },
            {
              "archive": "audio.rpf",
              "bank_offset": "0x170be3000",
              "stream_index": 6,
              "stream_id": "0x00112234",
              "station": "Test FM",
              "position": "outro",
              "song_hash_b": "0x12345678",
              "song_title": "Alpha Track",
              "song_artist": "Artist A",
              "duration_sec": 5.0,
              "confidence": 0.95,
              "short_title": "Outro: Artist A - Alpha Track"
            }
          ]
        }
        """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var data = RadioHostLinksData.TryParse(ms);
        Assert.NotNull(data);
        Assert.Equal(2, data.Links.Count);
        Assert.Single(data.BankStations);

        var stationLinks = data.ForStation("Test FM");
        Assert.Equal(2, stationLinks.Count);
        Assert.True(stationLinks[0].IsIntro);
        Assert.True(stationLinks[1].IsOutro);

        var songs = new[]
        {
            new RadioSimClip("s1", "Other Track", RadioSimClipKind.Song, 180, Artist: "Artist B"),
            new RadioSimClip("s2", "Alpha Track", RadioSimClipKind.Song, 180, Artist: "Artist A"),
        };
        var hosts = stationLinks
            .Select(l => new RadioSimClip(
                $"h:{l.StreamIndex}",
                l.ShortTitle,
                RadioSimClipKind.Host,
                l.DurationSeconds,
                ForSong: l.SongTitle,
                Artist: l.SongArtist,
                ForSongPosition: l.Position))
            .ToList();

        var plan = RadioMixPlanner.BuildPlan(
            songs,
            hosts,
            options: new RadioSimOptions { TargetDurationSeconds = 200, AlwaysStartWithIntro = true, Seed = 1 });

        Assert.True(plan.Events.Count >= 3);
        Assert.Equal(RadioSimClipKind.Host, plan.Events[0].Clip.Kind);
        Assert.Equal("intro", plan.Events[0].Clip.ForSongPosition);
        Assert.Equal("Alpha Track", plan.Events[1].Clip.Label);
        Assert.Contains(plan.Events, e => e.Clip.Kind == RadioSimClipKind.Host && e.Clip.ForSongPosition == "outro");
    }
}
