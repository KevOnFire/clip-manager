using ClipManager.Core.Editing;
using Xunit;

namespace ClipManager.Core.Tests;

public class TimelineZoomTests
{
    [Fact]
    public void OhneZoomPasstDerGanzeClipHinein()
    {
        var z = new TimelineZoom();
        z.Reset(60);
        Assert.False(z.IsZoomed);
        Assert.Equal(0, z.ToX(0, 600), 6);
        Assert.Equal(600, z.ToX(60, 600), 6);
        Assert.Equal(30, z.ToSeconds(300, 600), 6);
    }

    [Fact]
    public void ZoomBehaeltDieStelleUnterDerMaus()
    {
        var z = new TimelineZoom();
        z.Reset(60);
        var before = z.ToSeconds(450, 600);
        Assert.True(z.ZoomAt(450, 600, 4));
        Assert.Equal(4, z.Zoom, 6);
        Assert.Equal(15, z.VisibleSeconds, 6);
        Assert.Equal(before, z.ToSeconds(450, 600), 6);
    }

    [Fact]
    public void RauszoomenEndetBeiGanzemClip()
    {
        var z = new TimelineZoom();
        z.Reset(60);
        z.ZoomAt(300, 600, 3);
        z.ZoomWheel(100, 600, -120 * 20);
        Assert.Equal(1, z.Zoom, 6);
        Assert.Equal(0, z.Offset, 6);
    }

    [Fact]
    public void ZoomIstNachObenBegrenzt()
    {
        var z = new TimelineZoom();
        z.Reset(10);
        z.ZoomAt(0, 600, 1e6);
        Assert.Equal(TimelineZoom.MinVisibleSeconds, z.VisibleSeconds, 6);
    }

    [Fact]
    public void ScrollenBleibtImClip()
    {
        var z = new TimelineZoom();
        z.Reset(60);
        z.ZoomAt(0, 600, 2);
        z.ScrollBy(1000);
        Assert.Equal(30, z.Offset, 6);
        z.ScrollBy(-1000);
        Assert.Equal(0, z.Offset, 6);
        Assert.False(new TimelineZoom().ScrollBy(5));
    }

    [Fact]
    public void AbspielkopfWirdNurMitgenommenWennErSichtbarWar()
    {
        var z = new TimelineZoom();
        z.Reset(60);
        z.ZoomAt(0, 600, 6); // 0..10 s sichtbar
        Assert.False(z.Follow(5, 6));
        Assert.True(z.Follow(9.9, 10.1));
        Assert.Equal(10.1 - 1, z.Offset, 6);

        // Nutzer hat woandershin gescrollt: nicht zurückspringen
        z.ScrollTo(40);
        Assert.False(z.Follow(12, 12.1));
        Assert.Equal(40, z.Offset, 6);
    }

    [Fact]
    public void NeueLaengeBegrenztZoomUndAusschnitt()
    {
        var z = new TimelineZoom();
        z.Reset(100);
        z.ZoomAt(600, 600, 100);
        z.Duration = 2;
        Assert.True(z.Zoom <= z.MaxZoom);
        Assert.True(z.End <= 2 + 1e-9);
    }
}
