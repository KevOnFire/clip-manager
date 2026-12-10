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

    [Fact]
    public void Maximiert_RahmenUeberall_AusserAnDerTaskleiste()
    {
        // Taskleiste unten ausgeblendet: Arbeitsbereich = ganzer Monitor, Rahmen 8 px
        var r = TaskbarGap.Maximized(Monitor, Monitor, 8, 8, ScreenEdges.Bottom);
        Assert.Equal(new PixelRect(-8, -8, 2568, 1438), r);

        // Ohne Auto-Ausblenden genau wie Windows
        Assert.Equal(new PixelRect(-8, -8, 2568, 1448), TaskbarGap.Maximized(Monitor, Monitor, 8, 8, ScreenEdges.None));
    }

    [Fact]
    public void MaxSize_WirdFuerAndereMonitoreRichtigUmgerechnet()
    {
        // Gleicher Monitor wie der Hauptmonitor: bleibt
        Assert.Equal(1446, TaskbarGap.MaxSizeFor(1446, 1440, 1440));

        // Zweiter Monitor 1080 hoch, Hauptmonitor 1440: Windows addiert (1080 − 1440) → vorher ausgleichen
        var given = TaskbarGap.MaxSizeFor(1086, 1080, 1440);
        Assert.True(given >= 1440);
        Assert.Equal(1086, given + (1080 - 1440));

        // Kleiner als beide Monitore: bleibt wie er ist
        Assert.Equal(1000, TaskbarGap.MaxSizeFor(1000, 1080, 1440));
    }

    [Fact]
    public void Ueberhang_NurWoDasFensterRausragt()
    {
        var window = new PixelRect(-8, -8, 2568, 1438);
        Assert.Equal(new PixelRect(8, 8, 8, 0), TaskbarGap.Overhang(window, Monitor));

        // Sichtbare Taskleiste unten (48 px): Arbeitsbereich endet früher, Fenster ragt 8 px drüber
        var work = new PixelRect(0, 0, 2560, 1392);
        Assert.Equal(new PixelRect(8, 8, 8, 8), TaskbarGap.Overhang(new PixelRect(-8, -8, 2568, 1400), work));
    }
}
