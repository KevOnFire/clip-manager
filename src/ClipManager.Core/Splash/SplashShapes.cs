using System.Globalization;

namespace ClipManager.Core.Splash;

/// <summary>
/// Vorberechnete Formen für die Startbildschirme, die den Wolf aus vielen kleinen Teilen aufbauen
/// (Papierdreiecke, Schuppen, Balken, Zeichen …). Alles in Logo-Koordinaten (<see cref="ClippyLogo"/>).
/// Wird erst gerechnet, wenn ein Startbildschirm es braucht, und dann nur einmal.
/// </summary>
public static class SplashShapes
{
    /// <summary>Halbe Höhe einer Schuppe (Sechseck mit Spitze nach oben).</summary>
    public const double ScaleSize = 21;

    /// <summary>Unterkante der tanzenden Equalizer-Balken.</summary>
    public const double BarsFloor = 620;

    // Klangwellen: Feld um den Wolf, in Einheiten des Bildes
    public const int WaveRows = 37;
    public const int WavePoints = 81;
    public const double WaveWidth = 268;
    public const double WaveHeight = 232;
    public const double WaveLogoSize = 236;

    // Zeichenregen: Raster der Buchstaben, in Einheiten des Bildes
    public const int RainColumns = 38;
    public const int RainRows = 30;
    public const double RainColumnWidth = 7.6;
    public const double RainRowHeight = 9;
    public const double RainLogoSize = 252;
    public const double RainLogoTop = 26;

    private static readonly Lazy<(double X, double Y)[][]> WolfRings = new(() => ClippyLogo.Wolf.SelectMany(p => Rings(p.Data)).ToArray());
    private static readonly Lazy<(double X, double Y)[][]> EyeRing = new(() => Rings(ClippyLogo.Eye));
    private static readonly Lazy<IReadOnlyList<Fold>> LazyFolds = new(MakeFolds);
    private static readonly Lazy<IReadOnlyList<(double X, double Y)>> LazyScales = new(MakeScales);
    private static readonly Lazy<IReadOnlyList<(double X, double Y)>> LazyDrops = new(MakeDrops);
    private static readonly Lazy<IReadOnlyList<(double X, double Y)>> LazyFlames = new(MakeFlames);
    private static readonly Lazy<IReadOnlyList<Bar>> LazyBars = new(MakeBars);
    private static readonly Lazy<double[][]> LazyRelief = new(MakeRelief);
    private static readonly Lazy<RainCell[,]> LazyRain = new(MakeRain);
    private static readonly Lazy<bool[]> Mask = new(MakeMask);
    private const int MaskStep = 5;
    private const int MaskWidth = (int)ClippyLogo.Size / MaskStep;

    /// <summary>Ein Papierdreieck: klappt um die Kante A–B auf.</summary>
    public sealed record Fold((double X, double Y) A, (double X, double Y) B, (double X, double Y) C, double Shade)
    {
        public double CenterX => (A.X + B.X + C.X) / 3;

        public double CenterY => (A.Y + B.Y + C.Y) / 3;
    }

    /// <summary>Ein Equalizer-Balken: Mitte und die Stücke, aus denen der Wolf dort besteht (oben → unten).</summary>
    public sealed record Bar(double X, IReadOnlyList<(double Top, double Bottom)> Parts);

    /// <summary>Was an einer Stelle des Zeichenregens stehen bleibt.</summary>
    public enum RainCell
    {
        /// <summary>Neben dem Wolf: bleibt leer.</summary>
        Empty,

        /// <summary>Fell: bunt.</summary>
        Fur,

        /// <summary>Auge und Zwischenräume im Wolf: fast weiß.</summary>
        Bright,
    }

    /// <summary>„Origami“: Papierdreiecke von links unten nach rechts oben, decken den ganzen Wolf ab.</summary>
    public static IReadOnlyList<Fold> Folds => LazyFolds.Value;

    /// <summary>„Schuppen“: Mitten der sechseckigen Plättchen.</summary>
    public static IReadOnlyList<(double X, double Y)> Scales => LazyScales.Value;

    /// <summary>„Wasserfarbe“: wohin die Tropfen fallen, in der Reihenfolge.</summary>
    public static IReadOnlyList<(double X, double Y)> Drops => LazyDrops.Value;

    /// <summary>„Feuer“: Stellen, aus denen Flammen züngeln.</summary>
    public static IReadOnlyList<(double X, double Y)> Flames => LazyFlames.Value;

    /// <summary>„Equalizer“: Balken von links nach rechts.</summary>
    public static IReadOnlyList<Bar> Bars => LazyBars.Value;

    /// <summary>„Klangwellen“: Höhe des Wolfs je Zeile und Punkt (0 = daneben).</summary>
    public static double[][] Relief => LazyRelief.Value;

    /// <summary>„Zeichenregen“: [Spalte, Zeile].</summary>
    public static RainCell[,] Rain => LazyRain.Value;

    /// <summary>Fester „Zufall“ 0–1 zu einer Nummer (sieht bei jedem Bild gleich aus).</summary>
    public static double Rnd(double i)
    {
        var s = Math.Sin((i * 127.1) + 11.7) * 43758.5453;
        return s - Math.Floor(s);
    }

    /// <summary>Liegt der Punkt im Umriss des ganzen Wolfs?</summary>
    public static bool InOutline(double x, double y) => Inside(ClippyLogo.Outline, x, y);

    /// <summary>Wie <see cref="InOutline"/>, aber nur nachgesehen (auf 5 Einheiten genau): für Hunderte Abfragen pro Bild.</summary>
    public static bool Hidden(double x, double y) =>
        x >= 0 && y >= 0 && x < ClippyLogo.Size && y < ClippyLogo.Size && Mask.Value[((int)(y / MaskStep) * MaskWidth) + (int)(x / MaskStep)];

    /// <summary>Liegt der Punkt im Fell (also nicht in den Zwischenräumen und nicht im Auge)?</summary>
    public static bool InFur(double x, double y) => WolfRings.Value.Count(ring => Inside(ring, x, y)) % 2 == 1;

    public static bool InEye(double x, double y) => Inside(EyeRing.Value[0], x, y);

    /// <summary>Mitte eines Zeichens im Zeichenregen, in Logo-Koordinaten.</summary>
    public static (double X, double Y) RainPoint(int column, int row) => (
        ((column - ((RainColumns - 1) / 2.0)) * RainColumnWidth / RainLogoSize * ClippyLogo.Size) + ClippyLogo.CenterX,
        ((row - ((RainRows - 1) / 2.0)) * RainRowHeight / RainLogoSize * ClippyLogo.Size) + ClippyLogo.CenterY - RainLogoTop);

    private static bool Inside(IReadOnlyList<(double X, double Y)> ring, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            var (a, b) = (ring[i], ring[j]);
            if (a.Y > y != b.Y > y && x < ((b.X - a.X) * (y - a.Y) / (b.Y - a.Y)) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static (double X, double Y)[][] Rings(string data) => data.Split('Z', StringSplitOptions.RemoveEmptyEntries)
        .Select(ring => ring[1..].Split('L').Select(point =>
        {
            var xy = point.Split(' ');
            return (double.Parse(xy[0], CultureInfo.InvariantCulture), double.Parse(xy[1], CultureInfo.InvariantCulture));
        }).ToArray()).ToArray();

    private static bool[] MakeMask() => Enumerable.Range(0, MaskWidth * MaskWidth)
        .Select(i => InOutline(((i % MaskWidth) + 0.5) * MaskStep, ((i / MaskWidth) + 0.5) * MaskStep)).ToArray();

    private static IReadOnlyList<Fold> MakeFolds()
    {
        const int n = 9;
        const double s = ClippyLogo.Size / (n - 1);
        (double X, double Y) Corner(int x, int y) => (
            (x * s) - 10 + ((Rnd((x * 7) + (y * 3)) - 0.5) * s * 0.62),
            (y * s * 0.84) - 20 + ((Rnd((x * 5) + (y * 11) + 2) - 0.5) * s * 0.55));

        var folds = new List<Fold>();
        void Add((double X, double Y) a, (double X, double Y) b, (double X, double Y) c)
        {
            var fold = new Fold(a, b, c, Rnd(folds.Count + 40));
            if (TouchesWolf(a, b, c))
            {
                folds.Add(fold);
            }
        }

        for (var y = 0; y < n - 1; y++)
        {
            for (var x = 0; x < n - 1; x++)
            {
                var (a, b, d, e) = (Corner(x, y), Corner(x + 1, y), Corner(x, y + 1), Corner(x + 1, y + 1));
                if ((x + y) % 2 == 1)
                {
                    Add(a, b, d);
                    Add(b, e, d);
                }
                else
                {
                    Add(a, b, e);
                    Add(a, e, d);
                }
            }
        }

        return folds.OrderBy(f => f.CenterX - (f.CenterY * 0.8)).ToList();
    }

    /// <summary>Punkte im Dreieck abtasten: Ohrspitzen ragen auch mal nur quer durch eine Ecke.</summary>
    private static bool TouchesWolf((double X, double Y) a, (double X, double Y) b, (double X, double Y) c)
    {
        const int steps = 30;
        for (var i = 0; i <= steps; i++)
        {
            for (var j = 0; j <= steps - i; j++)
            {
                var (u, v, w) = ((double)i / steps, (double)j / steps, (double)(steps - i - j) / steps);
                if (InOutline((a.X * u) + (b.X * v) + (c.X * w), (a.Y * u) + (b.Y * v) + (c.Y * w)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static IReadOnlyList<(double X, double Y)> MakeScales()
    {
        var scales = new List<(double, double)>();
        for (var row = 0; row < 22; row++)
        {
            var y = -10 + (row * ScaleSize * 1.5);
            for (var x = 60 + (row % 2 * ScaleSize * 0.866); x < 800; x += ScaleSize * 1.732)
            {
                if (InOutline(x, y) || Enumerable.Range(0, 6).Any(i => InOutline(x + (Math.Sin(i * Math.PI / 3) * ScaleSize), y + (Math.Cos(i * Math.PI / 3) * ScaleSize))))
                {
                    scales.Add((x, y));
                }
            }
        }

        return scales;
    }

    private static IReadOnlyList<(double X, double Y)> MakeDrops()
    {
        var drops = new List<(double, double)>();
        for (var i = 0; i < 11; i++)
        {
            double x, y;
            var n = 0;
            do
            {
                x = 90 + (640 * Rnd((i * 5) + (n * 31) + 1));
                y = 20 + (610 * Rnd((i * 9) + (n * 17) + 2));
                n++;
            }
            while (!InOutline(x, y) && n < 60);
            drops.Add((x, y));
        }

        // Zum Schluss dorthin, wo sonst Papier frei bliebe
        drops.AddRange(new (double, double)[] { (140, 580), (330, 90), (500, 140), (690, 300), (640, 560), (300, 420) });
        return drops;
    }

    private static IReadOnlyList<(double X, double Y)> MakeFlames()
    {
        var inside = Enumerable.Range(0, 900).Select(i => (X: 60 + (700 * Rnd((i * 2) + 0.3)), Y: 690 * Rnd((i * 5) + 0.7))).Where(q => InOutline(q.X, q.Y)).Take(210);
        // Am Rücken und an den Ohren entlang noch eine Reihe, sonst brennt es dort zu dünn
        const int along = 120;
        var outline = ClippyLogo.Outline.Append(ClippyLogo.Outline[0]).ToList();
        var length = outline.Zip(outline.Skip(1), Distance).Sum();
        var edge = Enumerable.Range(0, along).Select(i => PointAt(outline, i * length / along)).Where((q, i) => q.Y < 420 && i % 2 == 1);
        return inside.Concat(edge).ToList();
    }

    private static IReadOnlyList<Bar> MakeBars()
    {
        var bars = new List<Bar>();
        for (var i = 0; i < 31; i++)
        {
            var x = 82 + (i * 21.6);
            var parts = new List<(double, double)>();
            double? top = null;
            for (var y = -10; y < 670; y += 4)
            {
                var inside = InOutline(x, y);
                if (inside && top == null)
                {
                    top = y;
                }
                else if (!inside && top is { } start)
                {
                    if (y - start > 14)
                    {
                        parts.Add((start, y));
                    }

                    top = null;
                }
            }

            if (parts.Count > 0)
            {
                bars.Add(new Bar(x, parts));
            }
        }

        return bars;
    }

    private static double[][] MakeRelief() => Enumerable.Range(0, WaveRows).Select(row => Enumerable.Range(0, WavePoints).Select(i =>
    {
        var x = (((double)i / (WavePoints - 1)) - 0.5) * WaveWidth / WaveLogoSize * ClippyLogo.Size;
        var y = (((double)row / (WaveRows - 1)) - 0.5) * WaveHeight / WaveLogoSize * ClippyLogo.Size;
        return Height(x + ClippyLogo.CenterX, y + ClippyLogo.CenterY + 4);
    }).ToArray()).ToArray();

    /// <summary>Je weiter im Wolf, desto höher (0 = daneben, höchstens 142,5).</summary>
    private static double Height(double x, double y) =>
        InOutline(x, y) ? Math.Min(150, ClippyLogo.Outline.Min(q => Distance(q, (x, y)))) * 0.95 : 0;

    private static RainCell[,] MakeRain()
    {
        var cells = new RainCell[RainColumns, RainRows];
        for (var column = 0; column < RainColumns; column++)
        {
            for (var row = 0; row < RainRows; row++)
            {
                var (x, y) = RainPoint(column, row);
                cells[column, row] = InFur(x, y) ? RainCell.Fur : InOutline(x, y) ? RainCell.Bright : RainCell.Empty;
            }
        }

        return cells;
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    private static (double X, double Y) PointAt(IReadOnlyList<(double X, double Y)> line, double distance)
    {
        for (var i = 1; i < line.Count; i++)
        {
            var (a, b) = (line[i - 1], line[i]);
            var length = Distance(a, b);
            if (distance <= length)
            {
                return (a.X + ((b.X - a.X) * distance / length), a.Y + ((b.Y - a.Y) * distance / length));
            }

            distance -= length;
        }

        return line[^1];
    }
}
