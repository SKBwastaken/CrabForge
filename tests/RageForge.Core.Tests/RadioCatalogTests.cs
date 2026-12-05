/* RAGEFORGE - Optional Radio Catalog Tests */

using System.Text;
using RageForge.Core.Audio;

namespace RageForge.Core.Tests;

public class RadioCatalogTests
{
    [Fact]
    public void Parses_names_recordings_and_station_members()
    {
        const string json = """
            {
              "names": [
                { "hash32": "0x1234ABCD", "title": "TEST_TITLE", "artist": "TEST_ARTIST" },
                { "hash32": "0x11111111", "title": "TEST_TITLE", "artist": "" }
              ],
              "recordings": [
                { "archive": "test.rpf", "offset": 4096, "role": "music", "native_name": "TEST_TITLE", "hash_b": "0x1234ABCD", "duration_hint_s": 123.5 },
                { "archive": "test.rpf", "offset": 8192, "role": "non-song", "native_name": "", "duration_hint_s": 4.5, "forSong": "TEST_TITLE" }
              ],
              "stations": [
                { "key": "test_station", "name": "Test Station", "kind": "music", "members": [4096, 8192] }
              ]
            }
            """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var catalog = RadioCatalogData.TryParse(stream);

        Assert.NotNull(catalog);
        Assert.Equal("TEST_ARTIST", catalog!.NamesByHash[0x1234ABCD].Artist);
        Assert.Equal(123_500, catalog.RecordingsByOffset[("test.rpf", 4096)].DurationMs);
        Assert.Null(catalog.RecordingsByOffset[("test.rpf", 4096)].ForSong);
        Assert.Equal("TEST_TITLE", catalog.RecordingsByOffset[("test.rpf", 8192)].ForSong);
        var station = Assert.Single(catalog.Stations);
        Assert.Equal("test_station", station.Key);
        Assert.Equal(2, station.Members.Count);
        Assert.Equal(4096UL, station.Members[0]);
    }

    [Fact]
    public void Resolves_catalog_names_by_recording_offset_and_stream_id()
    {
        const string json = """
            {
              "names": [
                { "hash32": "0x1234ABCD", "title": "TEST_TITLE", "artist": "TEST_ARTIST" },
                { "hash32": "0x22222222", "title": "SOLO_TITLE", "artist": "" }
              ],
              "recordings": [
                { "archive": "test.rpf", "offset": 4096, "role": "music", "hash_b": "0x1234ABCD" },
                { "archive": "test.rpf", "offset": 8192, "role": "music", "hash_b": "0x22222222" },
                { "archive": "test.rpf", "offset": 12288, "role": "non-song", "native_name": "MUSIC_BED" }
              ],
              "stations": [
                { "key": "test_station", "name": "Test Station", "kind": "music", "members": [4096, 8192, 12288] }
              ]
            }
            """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var catalog = RadioCatalogData.TryParse(stream);

        Assert.NotNull(catalog);
        Assert.Equal("TEST_ARTIST - TEST_TITLE", catalog!.ResolveName("test.rpf", 4096));
        Assert.Equal("SOLO_TITLE (Test Station)", catalog.ResolveName("test.rpf", 8192));
        Assert.Equal("Music Bed (Test Station)", catalog.ResolveName("test.rpf", 12288));
        Assert.Null(catalog.ResolveName("test.rpf", 16384));
        Assert.Equal("TEST_ARTIST - TEST_TITLE", catalog.ResolveStreamName(0x1234ABCD));
        Assert.Null(catalog.ResolveStreamName(0));
    }

    [Fact]
    public void Rejects_incomplete_catalog_shape()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""{"names":[]}"""));

        Assert.Null(RadioCatalogData.TryParse(stream));
    }
}
