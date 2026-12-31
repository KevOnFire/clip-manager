using ClipManager.Core.Recording;

namespace ClipManager.Core.Tests;

public class RecordingMonitorTests
{
    private static readonly MonitorSize Main = new("A", 2560, 1440);
    private static readonly MonitorSize Side = new("B", 1920, 1080);
    private static readonly MonitorSize Tall = new("C", 1080, 1920);

    private static RecordingConfig Config(int baseHeight, int outWidth, int outHeight) => new()
    {
        Video = { BaseWidth = baseHeight * 16 / 9, BaseHeight = baseHeight, OutputWidth = outWidth, OutputHeight = outHeight },
    };

    private static (int, int, int, int) Sizes(RecordingConfig c) => (c.Video.BaseWidth, c.Video.BaseHeight, c.Video.OutputWidth, c.Video.OutputHeight);

    [Fact]
    public void Switch_AndBack_KeepsSizesOfBothMonitors()
    {
        var config = Config(1440, 2560, 1440);
        config.SwitchMonitor("B", Main, Side);
        Assert.Equal("B", config.Video.MonitorId);
        Assert.Equal((0, 0, 0, 0), Sizes(config)); // so groß wie der Monitor

        (config.Video.OutputWidth, config.Video.OutputHeight) = (1280, 720);
        config = config.Copy(); // überlebt auch das Speichern
        config.SwitchMonitor("", Side, Main);
        Assert.Equal("", config.Video.MonitorId);
        Assert.Equal((2560, 1440, 2560, 1440), Sizes(config));

        config.SwitchMonitor("B", Main, Side);
        Assert.Equal((0, 0, 1280, 720), Sizes(config));
    }

    [Fact]
    public void Switch_SmallerClip_KeepsHeightInNewShape()
    {
        var config = Config(0, 1280, 720);
        config.SwitchMonitor("C", Main, Tall);
        Assert.Equal((0, 0, 404, 720), Sizes(config));
    }

    [Fact]
    public void Switch_SameSize_ChangesOnlyTheMonitor()
    {
        var config = Config(1440, 1920, 1080);
        config.SwitchMonitor("D", Main, Main with { Id = "D" });
        Assert.Equal((2560, 1440, 1920, 1080), Sizes(config));
    }

    [Fact]
    public void Switch_FromMonitorThatIsGone()
    {
        var config = Config(1440, 2560, 1440);
        config.Video.MonitorId = "weg";
        config.SwitchMonitor("", null, Side);
        Assert.Equal((0, 0, 0, 0), Sizes(config));
        Assert.True(config.MonitorSizes.ContainsKey("weg"));
    }

    [Theory]
    [InlineData("capturing", "", RecordingPicture.Monitor, "2", "Desktop", "Monitor 2", true, false)]
    [InlineData("capturing", "Valorant", RecordingPicture.Monitor, "1", "Desktop", "Monitor 1", true, false)]
    [InlineData("capturing", "Valorant", RecordingPicture.GameOrMonitor, "1", "Valorant", "", true, false)]
    [InlineData("capturing", "Valorant", RecordingPicture.Game, null, "Valorant", "", true, false)]
    [InlineData("capturing", "", RecordingPicture.GameOrMonitor, null, "Monitor nicht angeschlossen", "", false, true)]
    [InlineData("idle", "", RecordingPicture.Game, "1", "Wartet auf ein Spiel", "", false, false)]
    [InlineData("paused", "", RecordingPicture.Monitor, "1", "Pausiert", "", false, false)]
    [InlineData("failed", "", RecordingPicture.Monitor, "1", "Aufnahme geht gerade nicht", "", false, true)]
    public void Label_ShowsWhatIsInThePicture(string state, string game, string source, string? monitor, string title, string detail, bool recording, bool problem)
    {
        var label = RecordingLabel.Of(new RecordingStatus { State = state, Game = game }, source, monitor);
        Assert.Equal((title, detail, recording, problem), (label.Title, label.Monitor, label.IsRecording, label.IsProblem));
    }
}
