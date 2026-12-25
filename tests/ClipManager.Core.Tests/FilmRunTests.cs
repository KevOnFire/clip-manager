using ClipManager.Core.Splash;

namespace ClipManager.Core.Tests;

public class FilmRunTests
{
    [Theory]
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
}
