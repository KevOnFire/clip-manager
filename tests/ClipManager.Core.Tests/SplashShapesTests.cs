using ClipManager.Core.Splash;

namespace ClipManager.Core.Tests;

public class SplashShapesTests
{
    /// <summary>Punkte im Wolf, gleichmäßig verteilt.</summary>
    private static IEnumerable<(double X, double Y)> InsideWolf() =>
        from x in Enumerable.Range(0, 80)
        from y in Enumerable.Range(0, 70)
        where SplashShapes.InOutline(x * 10, y * 10)
        select (x * 10.0, y * 10.0);

    [Fact]
    public void InOutlineFurAndEye_MatchTheLogo()
    {
        Assert.True(SplashShapes.InOutline(400, 300));
        Assert.True(SplashShapes.Hidden(400, 300));
        Assert.All(new[] { (20.0, 20.0), (-1, 300), (400, -1), (ClippyLogo.Size, 300), (400, ClippyLogo.Size) }, p => Assert.False(SplashShapes.Hidden(p.Item1, p.Item2)));
        Assert.False(SplashShapes.InOutline(20, 20));
        Assert.False(SplashShapes.InOutline(780, 700));
        // Das Auge ist ein Loch im Gesicht
        Assert.True(SplashShapes.InEye(290, 415));
        Assert.True(SplashShapes.InOutline(290, 415));
        Assert.False(SplashShapes.InFur(290, 415));
        Assert.All(ClippyLogo.Wolf.Where((_, i) => i is ClippyLogo.Ear or ClippyLogo.Headphone), part => Assert.True(SplashShapes.InFur(part.X, part.Y)));
        Assert.InRange(InsideWolf().Count(p => SplashShapes.InFur(p.X, p.Y)) / (double)InsideWolf().Count(), 0.8, 0.98);
    }

    [Fact]
    public void Folds_CoverTheWholeWolf()
    {
        var folds = SplashShapes.Folds;
        Assert.InRange(folds.Count, 50, 128);
        Assert.All(folds, f => Assert.InRange(f.Shade, 0, 1));
        Assert.All(InsideWolf(), p => Assert.Contains(folds, f => InTriangle(p, f)));
    }

    [Fact]
    public void Scales_CoverTheWholeWolf()
    {
        Assert.InRange(SplashShapes.Scales.Count, 200, 700);
        // Weiter als die Spitze eines Sechsecks ist kein Punkt weg
        Assert.All(InsideWolf(), p => Assert.True(SplashShapes.Scales.Min(s => Distance(s, p)) <= SplashShapes.ScaleSize + 0.5));
    }

    [Fact]
    public void Drops_PaintTheWholeWolf()
    {
        // Kleinster Radius eines ausgelaufenen Flecks (siehe SplashScenes.Watercolor)
        const double smallest = 215 * (1 - 0.13 - 0.08 - 0.035);
        Assert.All(InsideWolf(), p => Assert.True(SplashShapes.Drops.Min(d => Distance(d, p)) < smallest, $"{p} bleibt weiß"));
    }

    [Fact]
    public void Flames_AreInsideOrOnTheEdge()
    {
        Assert.InRange(SplashShapes.Flames.Count, 200, 300);
        Assert.All(SplashShapes.Flames, p =>
        {
            Assert.InRange(p.X, 0, ClippyLogo.Size);
            Assert.InRange(p.Y, 0, 690);
        });
        Assert.Contains(SplashShapes.Flames, p => p.Y > 550); // unten geht es los
    }

    [Fact]
    public void Bars_FollowTheOutline()
    {
        Assert.InRange(SplashShapes.Bars.Count, 28, 31);
        Assert.Equal(SplashShapes.Bars.OrderBy(b => b.X), SplashShapes.Bars);
        Assert.All(SplashShapes.Bars, bar =>
        {
            Assert.NotEmpty(bar.Parts);
            var above = double.MinValue;
            Assert.All(bar.Parts, part =>
            {
                Assert.True(part.Top > above && part.Bottom - part.Top > 14);
                Assert.True(SplashShapes.InOutline(bar.X, (part.Top + part.Bottom) / 2));
                above = part.Bottom;
            });
        });
    }

    [Fact]
    public void Relief_RisesInsideTheWolfOnly()
    {
        var relief = SplashShapes.Relief;
        Assert.Equal(SplashShapes.WaveRows, relief.Length);
        Assert.All(relief, row =>
        {
            Assert.Equal(SplashShapes.WavePoints, row.Length);
            Assert.All(row, h => Assert.InRange(h, 0, 142.5));
            Assert.Equal(0, row[0]);
            Assert.Equal(0, row[^1]);
        });
        Assert.InRange(relief.Sum(row => row.Count(h => h > 0)), 700, 2000);
    }

    [Fact]
    public void Rain_HasFurAndABrightEye()
    {
        var cells = SplashShapes.Rain.Cast<SplashShapes.RainCell>().ToList();
        Assert.Equal(SplashShapes.RainColumns * SplashShapes.RainRows, cells.Count);
        Assert.InRange(cells.Count(c => c == SplashShapes.RainCell.Fur), 250, 700);
        Assert.InRange(cells.Count(c => c == SplashShapes.RainCell.Bright), 5, 150);
        var eye = from x in Enumerable.Range(0, SplashShapes.RainColumns)
                  from y in Enumerable.Range(0, SplashShapes.RainRows)
                  let p = SplashShapes.RainPoint(x, y)
                  where SplashShapes.InEye(p.X, p.Y)
                  select SplashShapes.Rain[x, y];
        Assert.NotEmpty(eye);
        Assert.All(eye, c => Assert.Equal(SplashShapes.RainCell.Bright, c));
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    private static bool InTriangle((double X, double Y) p, SplashShapes.Fold f)
    {
        double Side((double X, double Y) a, (double X, double Y) b) => ((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X));
        var sides = new[] { Side(f.A, f.B), Side(f.B, f.C), Side(f.C, f.A) };
        return sides.All(s => s >= -1e-6) || sides.All(s => s <= 1e-6);
    }
}
