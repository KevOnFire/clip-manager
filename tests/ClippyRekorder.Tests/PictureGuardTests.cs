using ClippyRekorder;

namespace ClippyRekorder.Tests;

public class PictureGuardTests
{
    [Fact]
    public void Monitor_SwitchesWhenBlackAndStaysOnceThereIsAPicture()
    {
        var guard = new MonitorGuard(0);
        Assert.False(guard.Look(false, 0));
        Assert.False(guard.Look(true, 1000, seen: true));
        Assert.False(guard.Look(true, 4000, seen: true));
        Assert.True(guard.Look(true, 5000, seen: true));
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
        guard.Look(true, 0, seen: true);
        Assert.True(guard.Look(true, 4000, seen: true));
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
        guard.Look(true, 36000, seen: true);
        Assert.True(guard.Look(true, 40000, seen: true));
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
    }

    [Fact]
    public void Monitor_ReallyBlackScreenTakesLongerThanAStuckCapture()
    {
        var guard = new MonitorGuard(0);
        guard.Look(true, 0);
        Assert.False(guard.Look(true, 19000));
        Assert.True(guard.Look(true, 20000));

        // Erst schwarz (Spiel startet), dann ein Bild: Die Aufnahme bekommt noch einen Moment, um es auch zu sehen
        guard = new MonitorGuard(0);
        guard.Look(true, 0);
        Assert.False(guard.Look(true, 15000, seen: true));
        Assert.False(guard.Look(false, 16000));
        Assert.False(guard.Look(true, 17000, seen: true));
    }

    [Fact]
    public void Monitor_NeverShowsTheBorderOnceDxgiWorked()
    {
        var guard = new MonitorGuard(0, avoidWgc: true);
        guard.Look(false, 0);
        Assert.True(guard.DxgiWorks);
        for (var t = 1000L; t < 3600000; t += 1000)
        {
            Assert.False(guard.Look(true, t)); // Wirklich schwarz
        }

        var restarts = 0;
        for (var t = 3600000L; t < 7200000; t += 1000)
        {
            restarts += guard.Look(true, t, seen: true) ? 1 : 0;
            Assert.Equal(MonitorGuard.Dxgi, guard.Method);
        }

        Assert.InRange(restarts, 2, 40);
    }

    [Fact]
    public void Monitor_TakesTheBorderOnlyWhereDxgiNeverWorked()
    {
        var guard = new MonitorGuard(0, avoidWgc: true);
        guard.Look(true, 0, seen: true);
        Assert.True(guard.Look(true, 4000, seen: true));
        Assert.Equal(MonitorGuard.Dxgi, guard.Method);
        guard.Look(true, 5000, seen: true);
        Assert.True(guard.Look(true, 9000, seen: true));
        Assert.Equal(MonitorGuard.Wgc, guard.Method);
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
            Assert.False(guard.Look(false, null, t, seen: true));
        }

        Assert.True(guard.Look(false, null, 10000, seen: true));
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
        Assert.False(guard.Look(true, true, 1000, seen: true));
        Assert.True(guard.Look(true, true, 5000, seen: true));
        guard.Forget();
        Assert.False(guard.UsesWindow);
    }

    [Fact]
    public void Game_WaitsWhileTheGameItselfIsBlack()
    {
        var guard = new GameGuard();
        Assert.False(guard.Look(false, null, 0));
        Assert.False(guard.Look(false, null, 15000));
        Assert.False(guard.Look(true, true, 16000));
        Assert.False(guard.Look(true, true, 30000));
        Assert.False(guard.Look(true, false, 31000));
        Assert.False(guard.UsesWindow);
    }

    [Theory]
    [InlineData("GLFW30", "javaw.exe", true)]
    [InlineData("LWJGL", "Minecraft.exe", true)]
    [InlineData("SDL_app", "javaw.exe", true)]
    [InlineData("UnrealWindow", "VALORANT-Win64-Shipping.exe", false)]
    public void Direct_OnlyForGamesLikeMinecraft(string windowClass, string exe, bool expected) =>
        Assert.Equal(expected, DirectGuard.Fits(windowClass, exe));

    [Fact]
    public void Direct_CoversTheScreenOnlyWhileTheGameFillsIt()
    {
        var guard = new DirectGuard();
        Assert.False(guard.Start(null, wgc: false));
        Assert.False(guard.Start(false, wgc: false));
        Assert.True(guard.Start(true, wgc: false));
        Assert.False(guard.Start(true, wgc: false));
        Assert.True(guard.Look(true, hooked: false, null, seen: false, 1000));
        Assert.False(guard.Covers);
        Assert.True(guard.Look(true, hooked: true, false, seen: false, 2000));
        Assert.True(guard.Covers);

        // Rausgetabbt, auch lange: der Bildschirm ist wieder dran, die Spielaufnahme bleibt bereit
        Assert.True(guard.Look(false, hooked: false, null, seen: false, 3000));
        Assert.False(guard.Covers);
        Assert.True(guard.Look(false, hooked: false, null, seen: false, 90000));
        Assert.True(guard.Look(true, hooked: false, null, seen: false, 91000));
        Assert.True(guard.Look(true, hooked: true, false, seen: false, 92000));
        Assert.True(guard.Covers);
    }

    [Fact]
    public void Direct_ReplacesWgcEvenWithAPicture() => Assert.True(new DirectGuard().Start(false, wgc: true));

    [Fact]
    public void Direct_GivesUpUntilTheNextGame()
    {
        var guard = new DirectGuard();
        guard.Start(true, wgc: false);
        Assert.True(guard.Look(true, hooked: false, null, seen: false, 0));
        Assert.False(guard.Look(true, hooked: false, null, seen: false, DirectGuard.HookWithin));
        Assert.False(guard.Covers);
        Assert.False(guard.Start(true, wgc: true));
        guard.Forget();
        Assert.True(guard.Start(true, wgc: false));

        // Ladebildschirm: wirklich schwarz. Erst wenn auf dem Bildschirm etwas zu sehen ist, liegt es an der Spielaufnahme
        Assert.True(guard.Look(true, hooked: true, true, seen: false, 1000));
        Assert.True(guard.Look(true, hooked: true, true, seen: false, 60000));
        Assert.True(guard.Look(true, hooked: true, true, seen: true, 61000));
        Assert.False(guard.Look(true, hooked: true, true, seen: true, 65000));
    }
}
