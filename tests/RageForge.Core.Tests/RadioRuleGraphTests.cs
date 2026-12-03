using RageForge.Core.Audio;
using Xunit;

namespace RageForge.Core.Tests;

public sealed class RadioRuleGraphTests
{
    [Fact]
    public void Build_OnEmptyBuffers_ReturnsEmptyGraphWithStations()
    {
        var stations = new[]
        {
            new RadioStation("Core.RadioStation.TEST_FM", "Test FM"),
            new RadioStation("Core.RadioStation.SECOND_WAVE", "Second Wave"),
        };

        var graph = RadioRuleGraph.Build([], [], stations);
        Assert.Equal(2, graph.Stations.Count);
        Assert.Equal("Test FM", graph.Stations[0].DisplayName);
        Assert.Equal(0, graph.TotalSongNames);
        Assert.Equal(0, graph.TotalMusicRecords);

        string summary = graph.ToSummaryText();
        Assert.Contains("Test FM", summary);
        Assert.Contains("Second Wave", summary);

        string json = graph.ToJson();
        Assert.Contains("\"stationKey\": \"Core.RadioStation.TEST_FM\"", json);
    }
}
