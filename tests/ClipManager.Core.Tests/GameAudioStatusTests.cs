using ClipManager.Core.Obs;

namespace ClipManager.Core.Tests;

public class GameAudioStatusTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public void Capturing_ShowsProgramWithoutExe()
    {
        var s = GameAudioStatus.Parse("state=capturing\r\nexe=VALORANT-Win64-Shipping.exe\r\ntitle=VALORANT\r\ntime=1800000000\r\n", Now);
        Assert.Equal(GameAudioState.Capturing, s.State);
        Assert.Equal("Game-Audio: VALORANT-Win64-Shipping", s.Text);
        Assert.Contains("VALORANT", s.Tooltip);
    }

    [Fact]
    public void ClippyItself_IsFlagged()
    {
        var s = GameAudioStatus.Parse("state=capturing\nexe=ClipManager.exe\ntime=1800000000", Now);
        Assert.True(s.IsClippy);
        Assert.Contains("Clippy", s.Text);
    }

    [Fact]
    public void Idle_IsNotCapturing()
    {
        var s = GameAudioStatus.Parse("state=idle\nexe=\ntime=1800000000", Now);
        Assert.Equal(GameAudioState.NotCapturing, s.State);
        Assert.Equal("Nimmt kein Game-Audio auf", s.Text);
    }

    [Fact]
    public void Closed_OrOldHeartbeat_IsObsClosed()
    {
        Assert.Equal(GameAudioState.ObsClosed, GameAudioStatus.Parse("state=closed", Now).State);
        Assert.Equal(GameAudioState.ObsClosed,
            GameAudioStatus.Parse($"state=capturing\nexe=a.exe\ntime={1_800_000_000 - 60}", Now).State);
    }

    [Fact]
    public void EmptyOrMissing_IsUnknown()
    {
        Assert.Equal(GameAudioState.Unknown, GameAudioStatus.Parse("", Now).State);
        Assert.Equal(GameAudioState.Unknown, GameAudioStatus.Parse("kaputt", Now).State);
        using var dir = new TempDir();
        Assert.Equal(GameAudioState.Unknown, GameAudioStatus.Read(Path.Combine(dir.Path, "fehlt.txt"), Now).State);
    }

    [Fact]
    public void Read_ParsesFile()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, GameAudioStatus.FileName);
        File.WriteAllText(path, "state=capturing\nexe=game.exe\ntitle=Mein Spiel ä\ntime=1800000000\n");
        var s = GameAudioStatus.Read(path, Now);
        Assert.Equal("game.exe", s.Executable);
        Assert.Equal("Mein Spiel ä", s.Title);
    }
}
