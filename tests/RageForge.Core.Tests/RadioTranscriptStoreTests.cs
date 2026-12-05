using System.Text;
using RageForge.Core.Audio;

namespace RageForge.Core.Tests;

public class RadioTranscriptStoreTests
{
    [Fact]
    public void TryParse_Loads_speech_transcripts_by_recording_offset()
    {
        const string json = """
        {
          "format": "crabforge-radio-transcripts-v1",
          "clips": [
            {
              "recording_offset": "0x11d346000",
              "station": "Test FM",
              "catalog_kind": "ad",
              "has_speech": true,
              "transcript": "Buy the new product today.",
              "short_title": "New Product Spot",
              "suggested_category": "ad",
              "duration_sec": 12.5
            },
            {
              "recording_offset": "0x11d3ec000",
              "station": "Test FM",
              "catalog_kind": "host",
              "has_speech": false,
              "transcript": "",
              "short_title": "",
              "suggested_category": "host",
              "duration_sec": 4.25
            },
            {
              "recording_offset": "not-an-offset",
              "has_speech": true,
              "transcript": "Ignored."
            }
          ]
        }
        """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var store = RadioTranscriptStore.TryParse(stream);

        Assert.NotNull(store);
        Assert.Equal(2, store!.Count);
        Assert.Equal(1, store.SpeechCount);

        var spoken = store.TryGetByOffset(0x11d346000UL);
        Assert.NotNull(spoken);
        Assert.True(spoken!.HasSpeech);
        Assert.True(spoken.HasText);
        Assert.Equal("Test FM", spoken.Station);
        Assert.Equal("ad", spoken.CatalogKind);
        Assert.Equal("New Product Spot", spoken.ShortTitle);
        Assert.Equal(12.5, spoken.DurationSeconds);
        Assert.Equal(5, spoken.WordCount);
        Assert.Contains("Buy the new product", spoken.SearchText);

        var silent = store.TryGetByOffset(0x11d3ec000UL);
        Assert.NotNull(silent);
        Assert.False(silent!.HasText);
        Assert.Null(store.TryGetByOffset(0UL));
    }

    [Theory]
    [InlineData("0x11d346000", 0x11d346000UL)]
    [InlineData("11d346000", 0x11d346000UL)]
    [InlineData("ads/11d346000_0x11d346000.wav", 0x11d346000UL)]
    public void TryExtractOffset_parses_common_formats(string input, ulong expected)
    {
        Assert.True(RadioTranscriptStore.TryExtractOffset(input, out ulong actual));
        Assert.Equal(expected, actual);
    }
}
