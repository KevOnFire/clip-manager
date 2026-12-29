using ClippyRekorder;

namespace ClippyRekorder.Tests;

public class PictureGuardTests
{
    [Fact]
    public void Monitor_SwitchesWhenBlackAndStaysOnceThereIsAPicture()
    {
        var guard = new MonitorGuard(0);
        Assert.False(guard.Look(false, 0));
        Assert.False(guard.Look(true, 1000));
        Assert.False(guard.Look(true, 4000));
        Assert.True(guard.Look(true, 5000));
        Assert.Equal(MonitorGuard.Wgc, guard.Method);
        Assert.True(guard.IsTrying);
        Assert.False(guard.Look(null, 6000));
        Assert.False(guard.Look(false, 7000));
        Assert.False(guard.IsTrying);
        Assert.Equal(MonitorGuard.Wgc, guard.Method);
    }

    [Fact]
    public void Monitor_GoesBackToDxgiAndProbesLessOften()
    {
        var guard = new MonitorGuard(0);
        guard.Look(true, 0);
        Assert.True(guard.Look(true, 4000));
        Assert.False(guard.ShouldProbe(5000));
        guard.Look(false, 5000);
        Assert.False(guard.ShouldProbe(6000));
        Assert.True(guard.ShouldProbe(7000));
        guard.Probed(false, 13000);
        Assert.False(guard.ShouldProbe(32000));
        Assert.True(guard.ShouldProbe(33000));
        guard.Probed(true, 35000);
        Assert.Equal(MonitorGuard.Dxgi, guard.Method);
        Assert.False(guard.ShouldProbe(900000));

        // DXGI ist gleich wieder schwarz: jetzt länger bei WGC bleiben
        guard.Look(true, 36000);
        Assert.True(guard.Look(true, 40000));
        guard.Look(false, 41000);
        Assert.False(guard.ShouldProbe(60000));
        Assert.True(guard.ShouldProbe(81000));
    }

    [Fact]
    public void Monitor_ChosenWgcStaysUnlessItHasABorder()
    {
        var chosen = new MonitorGuard(MonitorGuard.Wgc);
        chosen.Look(false, 0);
        Assert.Equal(MonitorGuard.Wgc, chosen.Method);
        Assert.False(chosen.ShouldProbe(900000));

        var border = new MonitorGuard(MonitorGuard.Wgc, avoidWgc: true);
        Assert.Equal(MonitorGuard.Dxgi, border.Method);
        border.Look(true, 0);
        Assert.False(border.Look(true, 14000));
        border.Forget(); // Sperrbildschirm
        Assert.False(border.Look(true, 16000));
        Assert.True(border.Look(true, 31000));
    }

    [Fact]
    public void Monitor_ShortBlackDoesNothing()
    {
        var guard = new MonitorGuard(MonitorGuard.Dxgi);
        for (var t = 0; t < 60000; t += 1000)
        {
            Assert.False(guard.Look(t % 4000 != 0, t));
        }
    }

    [Fact]
    public void Monitor_ReallyBlackScreenSwitchesLessAndLess()
    {
        var guard = new MonitorGuard(MonitorGuard.Dxgi);
        var switches = Enumerable.Range(0, 3600).Count(s => guard.Look(true, s * 1000L));
        Assert.InRange(switches, 4, 24);
    }

    [Fact]
    public void Game_TakesWindowWhenNotHooked()
    {
        var guard = new GameGuard();
        for (var t = 0; t < 10000; t += 1000)
        {
            Assert.False(guard.Look(false, null, t));
        }

        Assert.True(guard.Look(false, null, 10000));
        Assert.True(guard.UsesWindow);

        // Hängt sie später doch noch am Spiel, zählt sie erst mit einem Bild
        Assert.False(guard.Look(true, true, 11000));
        Assert.False(guard.Look(true, false, 12000));
        Assert.True(guard.Look(true, false, 14000));
        Assert.False(guard.UsesWindow);
    }

    [Fact]
    public void Game_TakesWindowWhenHookedButBlack()
    {
        var guard = new GameGuard();
        Assert.False(guard.Look(true, null, 0));
        Assert.False(guard.Look(true, true, 1000));
        Assert.True(guard.Look(true, true, 5000));
        guard.Forget();
        Assert.False(guard.UsesWindow);
    }
}
