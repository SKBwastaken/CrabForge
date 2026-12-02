/* RAGEFORGE - Optional Host Match Loader Tests */

using System.Text;
using RageForge.Core.Audio;

namespace RageForge.Core.Tests;

public class RadioHostMatchTests
{
    [Fact]
    public void Parses_per_stream_host_matches_and_matches_archive_case_insensitively()
    {
        const string json = """
            [
              {
                "archive": "TEST_ARCHIVE.RPF",
                "offset": "0x1234",
                "streamIndex": 2,
                "streamId": "0xABCDEF01",
                "forSong": "TEST_SONG"
              }
            ]
            """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var matches = RadioHostMatchSet.Parse(stream);

        Assert.Equal(1, matches.Count);
        Assert.True(matches.TryGet("test_archive.rpf", 0x1234, 2, 0xABCDEF01, out string? forSong));
        Assert.Equal("TEST_SONG", forSong);
        Assert.False(matches.TryGet("test_archive.rpf", 0x1234, 2, 0xABCDEF02, out _));
        Assert.False(matches.TryGet("test_archive.rpf", 0x1234, 1, 0xABCDEF01, out _));
    }

    [Fact]
    public void Ignores_malformed_entries_and_returns_empty_for_non_array()
    {
        using var malformed = new MemoryStream(Encoding.UTF8.GetBytes("""{"archive":"TEST_ARCHIVE.RPF"}"""));
        Assert.Same(RadioHostMatchSet.Empty, RadioHostMatchSet.Parse(malformed));

        using var rows = new MemoryStream(Encoding.UTF8.GetBytes("""
            [
              { "archive": "TEST_ARCHIVE.RPF", "offset": "not-a-number", "streamIndex": 0, "streamId": 1, "forSong": "TEST_SONG" },
              { "archive": "", "offset": 1, "streamIndex": 0, "streamId": 1, "forSong": "TEST_SONG" },
              { "archive": "TEST_ARCHIVE.RPF", "offset": 2, "streamIndex": 0, "streamId": 1, "forSong": "" }
            ]
            """));
        Assert.Same(RadioHostMatchSet.Empty, RadioHostMatchSet.Parse(rows));
    }
}
