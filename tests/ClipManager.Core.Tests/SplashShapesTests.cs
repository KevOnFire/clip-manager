using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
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

    [Fact]
    public void Hidden_DiffersFromInOutlineOnlyAtTheEdge()
    {
        // Die Karte hat Felder von 5 Einheiten und kennt nur deren Mitte: weiter als eine halbe Diagonale daneben darf sie nie falsch liegen
        const double tolerance = (5 * 0.7072) + 0.001;
        var different = 0;
        for (var x = 0.7; x < ClippyLogo.Size; x += 3.1)
        {
            for (var y = 0.3; y < ClippyLogo.Size; y += 3.1)
            {
                if (SplashShapes.Hidden(x, y) != SplashShapes.InOutline(x, y))
                {
                    different++;
                    Assert.True(DistanceToOutline(x, y) <= tolerance, $"({x}, {y}) liegt nicht am Rand");
                }
            }
        }

        Assert.True(different > 0); // sonst wäre der Rand gar nicht geprüft worden
    }

    [Theory]
    [InlineData(-0.001, 300)]
    [InlineData(400, -0.001)]
    [InlineData(double.NaN, 300)]
    [InlineData(400, double.NaN)]
    [InlineData(double.PositiveInfinity, 300)]
    [InlineData(400, double.NegativeInfinity)]
    public void Hidden_OutsideTheField_IsFalse(double x, double y) => Assert.False(SplashShapes.Hidden(x, y));

    [Fact]
    public void Hidden_InTheCornersOfTheField_DoesNotThrow()
    {
        var last = Math.BitDecrement(ClippyLogo.Size);
        Assert.All(new[] { (0.0, 0.0), (last, 0), (0, last), (last, last) }, p => Assert.False(SplashShapes.Hidden(p.Item1, p.Item2)));
    }

    [Fact]
    public void Flames_ComeFromTheWolfOnly() =>
        Assert.All(SplashShapes.Flames, p => Assert.True(SplashShapes.InOutline(p.X, p.Y) || DistanceToOutline(p.X, p.Y) < 0.01, $"{p} brennt neben dem Wolf"));

    [Fact]
    public void Rnd_IsStable_AndBetweenZeroAndOne()
    {
        var values = Enumerable.Range(-500, 2000).Select(i => SplashShapes.Rnd(i * 0.5)).ToList();
        Assert.All(values, v => Assert.True(v is >= 0 and < 1));
        Assert.Equal(values, Enumerable.Range(-500, 2000).Select(i => SplashShapes.Rnd(i * 0.5)));
        Assert.InRange(values.Average(), 0.45, 0.55);
    }

    /// <summary>
    /// Der Startbildschirm zeichnet in einem eigenen Thread, die Einstellungen im Hauptthread. Die anderen Tests haben die Formen
    /// vielleicht schon gerechnet, deshalb wird Core hier jedes Mal frisch geladen: So ist der allererste Zugriff wirklich gleichzeitig.
    /// Dabei gilt deutsches Zahlenformat (Komma), damit das Lesen der Logo-Punkte mitgeprüft wird.
    /// </summary>
    [Fact]
    public async Task FirstUse_FromManyThreads_GivesTheSameShapes()
    {
        var expected = Snapshot(typeof(SplashShapes));
        for (var round = 0; round < 3; round++)
        {
            var context = new AssemblyLoadContext("Startbildschirm", isCollectible: true);
            try
            {
                var fresh = context.LoadFromAssemblyPath(typeof(SplashShapes).Assembly.Location).GetType(typeof(SplashShapes).FullName!)!;
                Assert.NotSame(typeof(SplashShapes), fresh);
                const int threads = 8;
                using var start = new Barrier(threads);
                var runs = Enumerable.Range(0, threads).Select(i => Task.Factory.StartNew(
                    () =>
                    {
                        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                        start.SignalAndWait();
                        return Snapshot(fresh, i);
                    },
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToList();
                var results = await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(60));
                Assert.All(results, r => Assert.Equal(expected, r));
            }
            finally
            {
                context.Unload();
            }
        }
    }

    /// <summary>Alle Formen als Text; <paramref name="first"/> = mit welcher angefangen wird (jeder Thread mit einer anderen).</summary>
    private static string Snapshot(Type shapes, int first = 0)
    {
        var names = new[]
        {
            nameof(SplashShapes.Folds), nameof(SplashShapes.Scales), nameof(SplashShapes.Drops), nameof(SplashShapes.Flames),
            nameof(SplashShapes.Bars), nameof(SplashShapes.Relief), nameof(SplashShapes.Rain),
        };
        var hidden = shapes.GetMethod(nameof(SplashShapes.Hidden))!.CreateDelegate<Func<double, double, bool>>();
        var texts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var i in Enumerable.Range(first, names.Length + 1).Select(i => i % (names.Length + 1)))
        {
            if (i == names.Length)
            {
                texts["Hidden"] = string.Concat(Enumerable.Range(0, 1600).Select(n => hidden(n % 40 * 20, n / 40 * 20) ? '#' : '.'));
            }
            else
            {
                texts[names[i]] = Text(shapes.GetProperty(names[i], BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!);
            }
        }

        return string.Join("\n", texts.Select(t => $"{t.Key}: {t.Value}"));
    }

    private static string Text(object value) => value switch
    {
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        System.Runtime.CompilerServices.ITuple tuple => $"({string.Join(' ', Enumerable.Range(0, tuple.Length).Select(i => Text(tuple[i]!)))})",
        System.Collections.IEnumerable list => $"[{string.Join(' ', list.Cast<object>().Select(Text))}]",
        Enum => value.ToString()!,
        // Fold und Bar
        _ => $"<{string.Join(' ', value.GetType().GetProperties().Select(p => Text(p.GetValue(value)!)))}>",
    };

    private static double DistanceToOutline(double x, double y)
    {
        var ring = ClippyLogo.Outline;
        return Enumerable.Range(0, ring.Count).Min(i =>
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
            var (dx, dy) = (b.X - a.X, b.Y - a.Y);
            var length = (dx * dx) + (dy * dy);
            var t = length == 0 ? 0 : Math.Clamp((((x - a.X) * dx) + ((y - a.Y) * dy)) / length, 0, 1);
            return Distance((a.X + (dx * t), a.Y + (dy * t)), (x, y));
        });
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    private static bool InTriangle((double X, double Y) p, SplashShapes.Fold f)
    {
        double Side((double X, double Y) a, (double X, double Y) b) => ((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X));
        var sides = new[] { Side(f.A, f.B), Side(f.B, f.C), Side(f.C, f.A) };
        return sides.All(s => s >= -1e-6) || sides.All(s => s <= 1e-6);
    }
}
