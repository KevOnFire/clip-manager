using ClipManager.Core.Splash;

namespace ClipManager.Core.Tests;

public class FilmRunTests
{
    [Theory]
    [InlineData(0.0)] // schon beim ersten Bild fertig geladen
    [InlineData(1.0)]
    [InlineData(1.61)]
    [InlineData(2.37)]
    [InlineData(7.913)]
    public void Film_RollsOutSmoothlyAndStopsLikeTheLogo(double loaded)
    {
        const double step = 1 / 240.0;
        var last = FilmRun.Offset(loaded - step, 0);
        var speed = FilmRun.Speed;
        for (var done = 0.0; done < FilmRun.MaxRollOutSeconds + 0.1; done += step)
        {
            var now = FilmRun.Offset(loaded + done, done);
            var current = (now - last) / step;
            // Nie rückwärts, nie schneller, kein plötzlicher Halt
            Assert.InRange(current, -0.001, speed + 0.001);
            Assert.True(speed - current < FilmRun.Speed * 0.05, $"Ruck bei {done:0.00} s");
            (last, speed) = (now, current);
        }

        var holes = last / FilmRun.Hole;
        Assert.Equal(Math.Round(holes), holes, 6);
        Assert.Equal(last, FilmRun.Offset(loaded + 60, 60), 6);
    }

    [Fact]
    public void Film_StopsWithinMaxRollOut_AndIsAlreadyStillWhenTheSplashLeaves()
    {
        // So lange bleibt „Aufgewacht“ fertig stehen (SplashScenes.HoldSeconds, dort nicht erreichbar: WPF)
        const double hold = 1.1;
        var longest = 0.0;
        // Alle Lochstellungen durchgehen: ein Loch dauert 0,25 s
        for (var i = 0; i <= 500; i++)
        {
            var loaded = 1 + (i / 1000.0);
            var end = FilmRun.Offset(loaded + 60, 60);
            Assert.Equal(end, FilmRun.Offset(loaded + FilmRun.MaxRollOutSeconds, FilmRun.MaxRollOutSeconds), 6);
            // Rest unter 2 Logo-Einheiten = weniger als ein halbes Pixel bei 190 px Größe
            Assert.InRange(end - FilmRun.Offset(loaded + hold, hold), -1e-6, 2);
            longest = Math.Max(longest, 2 * (end - (loaded * FilmRun.Speed)) / FilmRun.Speed);
        }

        // Die Obergrenze ist auch nicht zu großzügig angegeben
        Assert.InRange(longest, FilmRun.MaxRollOutSeconds - 0.01, FilmRun.MaxRollOutSeconds + 1e-6);
    }

    [Fact]
    public void Film_InStillPicture_StandsLikeTheLogo()
    {
        // Kacheln in den Einstellungen und ohne Windows-Animationen: feste Werte aus SplashStage, „fertig seit“ ist größer als die Zeit
        foreach (var offset in new[] { FilmRun.Offset(6, 60), FilmRun.Offset(6, 0) })
        {
            Assert.Equal(Math.Round(offset / FilmRun.Hole), offset / FilmRun.Hole, 6);
        }
    }
}
