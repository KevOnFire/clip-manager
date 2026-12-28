using ClipManager.Core.Editing;

namespace ClipManager.Core.Tests;

public class ScissorCutTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    [Theory]
    [InlineData(4, 9)]
    [InlineData(9, 4)]
    public void Drag_SelectsAtOnce(double from, double to)
    {
        var cut = new ScissorCut();
        cut.Press(S(from));
        Assert.Equal(new TimeRange(S(4), S(9)), cut.Release(S(to), dragged: true));
        Assert.Null(cut.First);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // zweiter Klick leicht verwackelt oder gezogen
    public void TwoClicks_Select(bool secondDragged)
    {
        var cut = new ScissorCut();
        cut.Press(S(9));
        Assert.Null(cut.Release(S(9), dragged: false));
        Assert.Equal(S(9), cut.First);
        cut.Press(S(4));
        Assert.Equal(new TimeRange(S(4), S(9)), cut.Release(S(4), secondDragged));
    }

    [Fact]
    public void SecondClickOnSameSpot_KeepsWaiting()
    {
        var cut = new ScissorCut();
        cut.Press(S(3));
        Assert.Null(cut.Release(S(3.01), dragged: true)); // zu kurz gezogen zählt als Klick
        cut.Press(S(3.02));
        Assert.Null(cut.Release(S(3.02), dragged: false));
        Assert.Equal(S(3), cut.First);
        cut.Press(S(5));
        Assert.Equal(new TimeRange(S(3), S(5)), cut.Release(S(5), dragged: false));
    }

    [Fact]
    public void Reset_ForgetsTheStart()
    {
        var cut = new ScissorCut();
        cut.Press(S(3));
        cut.Reset();
        Assert.Null(cut.Release(S(8), dragged: true));
        cut.Press(S(5));
        Assert.Equal(S(5), cut.First);
    }

    [Fact]
    public void Result_IsRemovedAndCanBeUndone()
    {
        var timeline = new EditTimeline(S(20));
        var cut = new ScissorCut();
        cut.Press(S(5));
        var range = cut.Release(S(8), dragged: true)!.Value;
        Assert.True(timeline.RemoveRange(range.Start, range.End));
        Assert.True(timeline.SegmentAt(S(6))!.Removed);
        timeline.Undo();
        Assert.False(timeline.SegmentAt(S(6))!.Removed);
    }
}
