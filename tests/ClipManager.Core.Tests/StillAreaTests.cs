using ClipManager.Core.Editing;
using ClipManager.Core.Export;

namespace ClipManager.Core.Tests;

public class StillAreaTests
{
    [Fact]
    public void Drag_InAnyDirection_GivesTheSamePixels()
    {
        var expected = new PixelRect(200, 100, 600, 400);
        Assert.Equal(expected, StillArea.FromDrag(100, 50, 400, 250, 960, 540, 1920, 1080));
        Assert.Equal(expected, StillArea.FromDrag(400, 250, 100, 50, 960, 540, 1920, 1080));
        Assert.Equal(expected, StillArea.FromDrag(400, 50, 100, 250, 960, 540, 1920, 1080));
    }

    [Fact]
    public void Drag_OverTheEdge_StopsAtTheEdge() =>
        Assert.Equal(new PixelRect(0, 0, 2560, 1440), StillArea.FromDrag(-50, -9, 5000, 900, 853, 480, 2560, 1440));

    [Theory]
    [InlineData(10, 10, 10, 10)] // nur geklickt
    [InlineData(10, 10, 13, 200)] // zu schmal
    [InlineData(-90, 10, -5, 200)] // ganz neben dem Bild
    public void TooSmall_IsNoArea(double x1, double y1, double x2, double y2) =>
        Assert.Null(StillArea.FromDrag(x1, y1, x2, y2, 960, 540, 1920, 1080));

    [Fact]
    public void WithoutSize_IsNoArea()
    {
        Assert.Null(StillArea.FromDrag(0, 0, 50, 50, 0, 540, 1920, 1080));
        Assert.Null(StillArea.FromDrag(0, 0, 50, 50, 960, double.NaN, 1920, 1080));
        Assert.Null(StillArea.FromDrag(0, 0, 50, 50, 960, 540, 0, 0));
    }
}
