using System.Text;
using RageForge.Core.Video;

namespace RageForge.Core.Tests;

public class VideoTranscriptStoreTests
{
    [Fact]
    public void TryParse_LoadsSpokenAndTranslatedVideosByOffset()
    {
        const string json = """
        {
          "format": "crabforge-video-transcripts-v1",
          "videos": [
            {
              "video_id": "Video/video_102d6f000_1920x1080",
              "detected_language": "es",
              "has_audio": true,
              "has_speech": true,
              "duration_sec": 399.1,
              "transcript": "Hola mundo desde la casa.",
              "transcript_en": "Hello world from the house.",
              "keywords": ["world", "house"]
            },
            {
              "video_id": "Video/video_1082000_2560x1440",
              "detected_language": "en",
              "has_audio": true,
              "has_speech": false,
              "duration_sec": 14.9,
              "transcript": "",
              "transcript_en": "",
              "keywords": []
            }
          ]
        }
        """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var store = VideoTranscriptStore.TryParse(ms);
        Assert.NotNull(store);
        Assert.Equal(2, store!.Count);

        var es = store.TryGetByOffset(0x102d6f000UL);
        Assert.NotNull(es);
        Assert.Equal("es", es!.DetectedLanguage);
        Assert.True(es.HasSpeech);
        Assert.True(es.HasEnglishTranslation);
        Assert.Equal("Hello world from the house.", es.PrimaryEnglishText);
        Assert.Equal(5, es.WordCount);
        Assert.Equal(["world", "house"], es.Keywords);

        var silent = store.TryGetByOffset(0x1082000UL);
        Assert.NotNull(silent);
        Assert.False(silent!.HasSpeech);
        Assert.Equal(0, silent.WordCount);
    }

    [Theory]
    [InlineData("Video/video_102d6f000_1920x1080", 0x102d6f000UL)]
    [InlineData("movies.rpf@0xdeadbeef", 0xdeadbeefUL)]
    [InlineData("clip_0x1234.mp4", 0x1234UL)]
    public void TryExtractOffset_ParsesCommonFormats(string input, ulong expected)
    {
        Assert.True(VideoTranscriptStore.TryExtractOffset(input, out ulong actual));
        Assert.Equal(expected, actual);
    }
}
