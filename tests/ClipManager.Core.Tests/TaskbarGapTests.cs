using ClipManager.Core.Screen;

namespace ClipManager.Core.Tests;

public class TaskbarGapTests
{
    private static readonly PixelRect Monitor = new(0, 0, 2560, 1440);

    [Fact]
    public void OhneAutoAusblenden_BleibtAlles()
    {
        var maximized = new PixelRect(-8, -8, 2568, 1448);
        Assert.Equal(maximized, TaskbarGap.Fit(maximized, Monitor, ScreenEdges.None));
    }

    [Fact]
    public void TaskleisteUnten_LaesstZweiPixelFrei()
    {
        // Maximiert ragt das Fenster ein paar Pixel über den Rand, unten wird es gekürzt.
        var maximized = new PixelRect(-8, -8, 2568, 1448);
        Assert.Equal(new PixelRect(-8, -8, 2568, 1438), TaskbarGap.Fit(maximized, Monitor, ScreenEdges.Bottom));

        // Vollbild genau auf dem Monitor
        Assert.Equal(new PixelRect(0, 0, 2560, 1438), TaskbarGap.Fit(Monitor, Monitor, ScreenEdges.Bottom));
    }

    [Fact]
    public void TaskleisteLinks_ZweiterMonitor()
    {
        var second = new PixelRect(2560, 0, 4480, 1080);
        Assert.Equal(new PixelRect(2562, 0, 4480, 1080), TaskbarGap.Fit(second, second, ScreenEdges.Left));
    }
}
