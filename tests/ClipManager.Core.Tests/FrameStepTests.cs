using ClipManager.Core.Editing;

namespace ClipManager.Core.Tests;

public class FrameStepTests
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);

    [Fact]
    public void Vor_UndZurueck_GenauEinBild()
    {
        var pos = TimeSpan.FromSeconds(1.0);
        var next = FrameStep.Next(pos, 60, 1, Duration);
        Assert.Equal(61, FrameStep.Index(next, 60));
        var back = FrameStep.Next(next, 60, -1, Duration);
        Assert.Equal(60, FrameStep.Index(back, 60));
    }

    [Fact]
    public void Mehrfach_BleibtNichtHaengen()
    {
        var pos = TimeSpan.Zero;
        for (var i = 0; i < 100; i++)
        {
            pos = FrameStep.Next(pos, 59.94, 1, Duration);
        }

        Assert.Equal(100, FrameStep.Index(pos, 59.94));
    }

    [Fact]
    public void Grenzen_AnfangUndEnde()
    {
        Assert.Equal(0, FrameStep.Index(FrameStep.Next(TimeSpan.Zero, 30, -1, Duration), 30));
        var last = FrameStep.Next(TimeSpan.FromSeconds(9.99), 30, 1, Duration);
        Assert.Equal(299, FrameStep.Index(last, 30));
        Assert.True(last < Duration);
    }
}
