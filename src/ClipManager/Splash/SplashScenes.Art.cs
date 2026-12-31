using System.Windows;
using System.Windows.Media;
using ClipManager.Core.Splash;
using static ClipManager.Splash.SplashPainter;

namespace ClipManager.Splash;

/// <summary>
/// Neun Startbildschirme, bei denen sich der Wolf selbst aufbaut (Kev, 30.12.2026; Vorschauen:
/// https://claude.ai/artifact/MChXhnTKqPGzpm8rXbwmD1, https://claude.ai/artifact/Voj5C9oGsfFjehJBGTYQc1,
/// https://claude.ai/artifact/53htvaGD2hfxjjij4WT4e7). Alle haben denselben Rahmen (<see cref="Art"/>): Motiv um 0/0,
/// darunter Name und Status. Die Formen kommen fertig gerechnet aus <see cref="SplashShapes"/>.
/// </summary>
internal static partial class SplashScenes
{
    /// <summary>Breite des Wolfs bei den meisten dieser Designs.</summary>
    private const double ArtSize = 252;

    private const string Paper = "#F4F0FA";
    private const string RainLetters = "CLIPPY01<>/{}*+=#";

    /// <summary>Eine Flamme rund um 0/0, Radius 1, Spitze oben.</summary>
    private static readonly Point[] Tongue = Polygons(Geometry.Parse("M1 0A1 1 0 0 1 -1 0Q-0.9 -1.1 0 -2.3Q0.9 -1.1 1 0Z"), 0.06)[0];

    /// <summary>Ein Farbtropfen, Spitze oben.</summary>
    private static readonly Geometry Drop = Frozen(Geometry.Parse("M0 -34C6 -16 17 -6 17 6A17 17 0 0 1 -17 6C-17 -6 -6 -16 0 -34Z").Clone());

    /// <summary>Die untergehende Sonne ist nach unten hin in Streifen geschnitten.</summary>
    private static readonly Geometry SunStripes = MakeSunStripes();

    /// <summary>Umrisse der Buchstaben für den Zeichenregen, jeder mittig um 0/0.</summary>
    private static readonly Lazy<Point[][][]> RainShapes = new(MakeRainShapes);

    /// <summary>Gemeinsamer Rahmen: sanft rein und raus, unter dem Motiv „Clippy“ und die Tafel mit dem Ladestand.</summary>
    private static void Art(SplashPainter p, SplashFrame f, Action<SplashPainter, SplashFrame> draw)
    {
        var enter = EaseOut(Seg(f.Time, 0, 0.5));
        var leave = EaseIn(f.Exit);
        using (p.Opacity(EaseOut(Seg(f.Time, 0, 0.35)) * (1 - leave)))
        using (p.At(0, (8 * (1 - enter)) - 8, Lerp(0.97, 1, enter) + (0.05 * leave)))
        {
            using (p.At(0, -28))
            {
                draw(p, f);
            }

            p.WriteOnDesktop("Clippy", 0, 154, 25, FontWeights.SemiBold, TextAlignment.Center);
            using (p.At(0, 164, 0.78))
            {
                Pill(p, 0, 0, 290, f, bar: false);
            }
        }
    }

    // ---------- Origami ----------
    private static void Origami(SplashPainter p, SplashFrame f)
    {
        const double size = 250;
        using (p.Opacity(0.5 + (0.5 * f.Progress)))
        {
            p.Sprite("papierschatten", 0, 0, size * 1.4, size * 1.4, new Layer(s =>
            {
                using (s.Logo(0, 0, size))
                {
                    s.Fill(Outline, Solid("#241F30"));
                }
            }, Shadow(20, 0.7, 8)));
        }

        using (p.Logo(0, 0, size))
        {
            using (p.Clip(Outline))
            {
                var tone = new Tones(f);
                var folds = SplashShapes.Folds;
                for (var i = 0; i < folds.Count; i++)
                {
                    var start = (double)i / folds.Count * 0.84;
                    var k = Seg(f.Progress, start, start + 0.14);
                    if (k <= 0)
                    {
                        continue;
                    }

                    var fold = folds[i];
                    var open = (EaseOut(k) * 2) - 1; // −1 = noch auf der Nachbarseite, 1 = liegt flach
                    var light = (fold.Shade * 0.42) - 0.12 + (k < 1 ? Math.Sin(k * Math.PI) * 0.45 : 0);
                    var color = tone.At(fold.CenterY, light > 0 ? light : light * 2.2);
                    if (open < 0)
                    {
                        color = Blend(color, Colors.White, 0.5); // Rückseite
                    }

                    var brush = Solid(color);
                    var (a, b, c) = (P(fold.A), FoldOver(fold.B), FoldOver(fold.C));
                    p.Dc.DrawGeometry(brush, Stroke(brush, 2), Polygon(a, b, c));

                    // Um die Kante A–B klappen: Abstand zur Kante schrumpft, B bleibt liegen
                    Point FoldOver((double X, double Y) q)
                    {
                        var origin = P(fold.A);
                        var edge = P(fold.B) - origin;
                        edge.Normalize();
                        var v = P(q) - origin;
                        var alongEdge = edge * (v * edge);
                        return origin + alongEdge + ((v - alongEdge) * open);
                    }
                }
            }

            Details(p, Seg(f.Progress, 0.8, 0.97), Rgb("#140C20", 0.5));
        }
    }

    // ---------- Wasserfarbe ----------
    private static void Watercolor(SplashPainter p, SplashFrame f)
    {
        const string paper = "#FBF8F2";
        Backing(p, paper, 26, 0.5);
        using (p.Logo(0, 0, ArtSize))
        {
            var drops = SplashShapes.Drops;
            double Start(int i) => ((double)i / drops.Count * 0.68) + 0.03;
            using (p.Clip(Outline))
            {
                for (var i = 0; i < drops.Count; i++)
                {
                    var k = Seg(f.Progress, Start(i), Start(i) + 0.3);
                    if (k <= 0)
                    {
                        continue;
                    }

                    var (x, y) = drops[i];
                    var radius = 215 * EaseOut(k);
                    var color = Mix(f.At((y / 640) + ((Rnd(i + 4) - 0.5) * 0.5)), "#FFFFFF", 0.16);
                    var blot = new Point[44];
                    for (var j = 0; j < blot.Length; j++)
                    {
                        var w = j * Math.Tau / blot.Length;
                        var r = radius * (1 + (0.13 * Math.Sin((w * 3) + i)) + (0.08 * Math.Sin((w * 7) + (i * 2) + (k * 2))) + (0.035 * Math.Sin((w * 13) + i)));
                        blot[j] = new Point(x + (Math.Cos(w) * r), y + (Math.Sin(w) * r));
                    }

                    // Zum Rand hin dunkler, wie trocknende Farbe
                    p.Dc.DrawGeometry(Radial(x, y, radius * 1.2, Rgb(color, 0.38), Rgb(color, 0.5), Rgb(color, 0.72)), Stroke(Solid(color, 0.5), 4), Polygon(blot));
                }
            }

            Details(p, Seg(f.Progress, 0.8, 1), Rgb(paper), 9);
            for (var i = 0; i < drops.Count; i++)
            {
                var k = Seg(f.Progress, Start(i) - 0.07, Start(i));
                if (k is <= 0 or >= 1)
                {
                    continue;
                }

                var (x, y) = drops[i];
                // Höchstens von der Oberkante des Startfensters, sonst taucht der Tropfen abgeschnitten auf
                using (p.Opacity(k * 3))
                using (p.At(x, Lerp(Math.Max(y - 420, -200), y, EaseIn(k))))
                {
                    p.Fill(Drop, Solid(f.At(y / 640)));
                    p.Circle(-6, 6, 4, Solid(White(0.8)));
                }
            }
        }
    }

    // ---------- Schuppen ----------
    private static void Scales(SplashPainter p, SplashFrame f)
    {
        const double half = SplashShapes.ScaleSize - 1.5;
        Backing(p, "#17131F", 20, 0.55);
        using (p.Logo(0, 0, ArtSize))
        {
            using (p.Clip(Outline))
            {
                var tone = new Tones(f);
                using var batch = new ColorBatch(p);
                var shine = Lerp(-200, 1500, Clamp01(f.Done / ScalesShine));
                var (dark, bright) = (Rgb("#3A3448"), Rgb("#8D86A3"));
                var scales = SplashShapes.Scales;
                Span<Point> corners = stackalloc Point[6];
                for (var i = 0; i < scales.Count; i++)
                {
                    var (x, y) = scales[i];
                    // Die Welle läuft von der Schnauze nach oben rechts
                    var d = Math.Sqrt(((x - 110) * (x - 110)) + ((y - 590) * (y - 590))) / 860 * 0.82;
                    var turn = Math.Cos(Seg(f.Progress, d, d + 0.16 + (0.02 * Rnd(i))) * Math.PI); // 1 = Rückseite, −1 = Farbe
                    Color color;
                    if (turn < 0)
                    {
                        var shimmer = Math.Sin((f.Time * 2.4) - (x * 0.012) + (y * 0.008)) * 0.12;
                        var flash = f.Done > 0 ? 0.7 * Math.Exp(-Square((x + (y * 0.6) - shine) / 80)) : 0;
                        color = tone.At(y, ((Rnd(i + 5) - 0.45) * 0.34) + shimmer + flash + ((1 + turn) * 0.8));
                    }
                    else
                    {
                        color = Blend(dark, bright, ((1 - turn) * 0.6) + (Rnd(i) * 0.15));
                    }

                    var narrow = half * Math.Max(0.06, Math.Abs(turn));
                    for (var j = 0; j < 6; j++)
                    {
                        corners[j] = new Point(x + (Math.Sin(j * Math.PI / 3) * narrow), y + (Math.Cos(j * Math.PI / 3) * half));
                    }

                    batch.Add(color, corners);
                }
            }

            Details(p, Seg(f.Progress, 0.88, 1), Colors.White);
        }
    }

    // ---------- Bänder ----------
    private static void Ribbons(SplashPainter p, SplashFrame f)
    {
        const int count = 13;
        const double tilt = -24, height = 270.0 / count, front = 130, tail = 190;
        if (f.Progress >= 0.95)
        {
            PaperWolf(p, f, 0, 0);
        }
        else
        {
            for (var i = 0; i < count; i++)
            {
                var start = (double)i / count * 0.62;
                var k = EaseOut(Seg(f.Progress, start, start + 0.32));
                if (k <= 0)
                {
                    continue;
                }

                var row = i % 2 == 1 ? count - 1 - (i / 2) : i / 2; // abwechselnd von oben und unten
                var y = ((row - (count / 2.0)) * height) + 4;
                var side = row % 2 == 1 ? 1 : -1;
                // Nicht weiter weg, sonst sieht man auf dem Bildschirm die Kante des Startfensters
                var x = side * (1 - k) * 170;
                using (p.At(0, 0, degrees: tilt))
                using (p.Clip(Frozen(new RectangleGeometry(new Rect(-Width, y, 2 * Width, height + 0.4)))))
                {
                    using (p.Opacity(Seg(k, 0, 0.3) * (1 - Seg(k, 0.75, 1))))
                    {
                        var color = f.At((double)row / (count - 1));
                        var (from, to) = (x - (side * front), x + (side * tail));
                        p.Rect(Math.Min(from, to), y + 1, front + tail, height - 2, 0, Horizontal(from, to, Rgb(color, 0.95), Rgb(color, 0.95), Rgb(color, 0)));
                    }

                    using (p.Opacity(Seg(k, 0.55, 0.95)))
                    using (p.At(x, 0, degrees: -tilt))
                    {
                        PaperWolf(p, f, 0, 0);
                    }
                }
            }
        }

        if (f.Done is > 0 and < RibbonsShine)
        {
            var x = Lerp(-240, 240, f.Done / RibbonsShine);
            using (p.Clip(Polygon(new(x - 24, -160), new(x + 24, -160), new(x - 36, 160), new(x - 84, 160))))
            using (p.Opacity(0.5))
            {
                p.Sprite("weisserwolf", 0, 0, ArtSize * 1.2, ArtSize * 1.2, new Layer(s =>
                {
                    using (s.Logo(0, 0, ArtSize))
                    {
                        s.Dc.DrawGeometry(Brushes.White, Stroke(Brushes.White, 26), Outline);
                    }
                }));
            }
        }
    }

    // ---------- Feuer ----------
    private static void Fire(SplashPainter p, SplashFrame f)
    {
        var t = f.Time;
        using (p.At(0, 14))
        {
            Ember(p, "#FF8A2A", 0, 0, 175, 0.5 * f.Progress);
            using (p.Logo(0, 12, 222))
            {
                SplashShapes.Hidden(0, 0); // schon im ersten Bild rechnen, nicht erst mitten in der Animation
                var front = Lerp(720, -60, f.Progress); // so weit nach oben brennt es schon
                var flames = SplashShapes.Flames;
                foreach (var (color, grow) in new[] { (Mix(f.First, "#FF3B1F", 0.35), 1.25), (Mix(f.Last, "#FF7A1A", 0.5), 0.92), ("#FFB52E", 0.6) })
                {
                    var flame = Rgb(color);
                    using var batch = new ColorBatch(p);
                    for (var i = 0; i < flames.Count; i++)
                    {
                        var (x, y) = flames[i];
                        var strength = Clamp01((y - front) / 110) * (y < 200 ? 0.8 : 1);
                        var life = ((t * (0.9 + (0.6 * Rnd(i)))) + Rnd(i + 5)) % 1;
                        var radius = 58 * grow * strength * Math.Pow(1 - life, 0.8) * Clamp01(life * 8);
                        if (radius < 1.5)
                        {
                            continue;
                        }

                        var fx = x + (Math.Sin((t * 6) + i + (life * 5)) * 16 * life);
                        var fy = y - (life * (120 + (130 * Rnd(i + 8))) * strength);
                        // Was der Wolf komplett verdeckt, gar nicht erst zeichnen
                        if (!SplashShapes.Hidden(fx, fy - (radius * 2.3)) || !SplashShapes.Hidden(fx - radius, fy) || !SplashShapes.Hidden(fx + radius, fy)
                            || !SplashShapes.Hidden(fx, fy + radius))
                        {
                            batch.Add(flame, Tongue, fx, fy, radius);
                        }
                    }
                }

                p.Fill(Outline, Solid("#1B1220"));
                using (p.Opacity(0.3 + (0.7 * Clamp01(f.Progress * 3))))
                {
                    p.Fill(AllWolf, Vertical(front - 90, front + 160, Rgb("#FFF0AA", 0), Rgb("#FFF0A8"), Rgb("#FFB52E"), Rgb(f.Last)));
                }

                using (p.Opacity(Seg(f.Progress, 0.75, 1)))
                {
                    var colors = f.Colors.Select((c, i) => i > 0 && i == f.Colors.Count - 1 ? Mix(c, "#FF8A2A", 0.25) : c).Append("#FFC545");
                    p.Fill(AllWolf, Vertical(0, 640, colors.Select(c => Rgb(c)).ToArray()));
                }

                using (p.Opacity(Seg(f.Progress, 0.5, 0.65)))
                {
                    p.Fill(Eye, Solid("#FFFBE8"));
                }
            }

            for (var i = 0; i < 18; i++)
            {
                var life = ((t * 0.7) + Rnd(i)) % 1;
                Ember(p, "#FFC163", ((Rnd(i + 3) - 0.5) * 220) + (Math.Sin((t * 3) + i) * 10), 80 - (life * 220), 3.4, (1 - life) * Seg(f.Progress, 0.1, 0.3));
            }
        }
    }

    // ---------- Zeichenregen ----------
    private static void LetterRain(SplashPainter p, SplashFrame f)
    {
        p.Sprite("regengrund", 0, 0, 360, 330, new Layer(s =>
        {
            using (s.At(0, 0, 1, 0.92))
            {
                s.Circle(0, 0, 178, Radial(0, 0, 176, Rgb("#05060E", 0.94), Rgb("#05060E", 0.9), Rgb("#05060E", 0.7), Rgb("#05060E", 0)));
            }
        }));
        var flicker = Math.Floor(f.Time * 11);
        var calm = 1 - (0.75 * Seg(f.Progress, 0.9, 1));
        var cells = SplashShapes.Rain;
        var falling = Blend(Rgb(f.First), Rgb("#0A0A18"), 0.3);
        // Was stehen bleibt, bekommt einen gemeinsamen Verlauf von oben nach unten, das spart Hunderte einzelne Farben
        const double scale = SplashShapes.RainLogoSize / ClippyLogo.Size, top = (SplashShapes.RainLogoTop - ClippyLogo.CenterY) * scale, bottom = top + (640 * scale);
        var shapes = RainShapes.Value;
        using var fur = new ColorBatch(p, Vertical(top, bottom, f.Colors.Select(c => Rgb(Mix(c, "#FFFFFF", 0.12))).ToArray()));
        using var bright = new ColorBatch(p, Vertical(top, bottom, f.Colors.Select(c => Rgb(Mix(c, "#FFFFFF", 0.9))).ToArray()));
        using var rain = new ColorBatch(p);
        for (var x = 0; x < SplashShapes.RainColumns; x++)
        {
            var speed = 14 + (16 * Rnd(x));
            var head = (((f.Time * speed) + (Rnd(x + 7) * 50)) % (SplashShapes.RainRows + 22)) - 4;
            var settled = (f.Progress * 1.3) - (Rnd(x + 40) * 0.3);
            for (var y = 0; y < SplashShapes.RainRows; y++)
            {
                var cell = cells[x, y];
                var behind = head - y;
                var trail = behind is >= 0 and < 13 ? 1 - (behind / 13) : 0;
                var stays = cell != SplashShapes.RainCell.Empty && settled > ((double)y / SplashShapes.RainRows * 0.9) + 0.06;
                var alpha = stays ? 1 : trail * 0.55 * calm;
                if (alpha < 0.05)
                {
                    continue;
                }

                var changes = trail > 0 || Rnd(x + (y * 3) + flicker) > 0.97;
                var letter = shapes[(int)(Rnd((x * 31) + (y * 7) + (changes ? flicker : 0)) * shapes.Length)];
                var first = behind is >= 0 and < 1;
                var batch = first || !stays ? rain : cell == SplashShapes.RainCell.Bright ? bright : fur;
                var color = first ? Colors.White : falling;
                color.A = (byte)(Math.Round(alpha * 8) / 8 * 255);
                foreach (var ring in letter)
                {
                    batch.Add(color, ring, (x - ((SplashShapes.RainColumns - 1) / 2.0)) * SplashShapes.RainColumnWidth, (y - ((SplashShapes.RainRows - 1) / 2.0)) * SplashShapes.RainRowHeight);
                }
            }
        }
    }

    // ---------- Equalizer ----------
    private static void Equalizer(SplashPainter p, SplashFrame f)
    {
        const double width = 16.8, floor = SplashShapes.BarsFloor;
        var t = f.Time;
        using (p.Logo(0, 0, ArtSize))
        {
            var brush = WolfBrush(f.Colors, 0.05);
            var bars = SplashShapes.Bars;
            var middle = (bars.Count - 1) / 2.0;
            for (var i = 0; i < bars.Count; i++)
            {
                var bar = bars[i];
                var outside = Math.Abs(i - middle) / middle;
                var k = Smooth(Seg(f.Progress, 0.2 + (0.4 * outside), 0.55 + (0.45 * outside)));
                var top = floor - 70 - (250 * Math.Abs(Math.Sin((t * 5.3) + (i * 0.55)) * Math.Sin((t * 3.1) + (i * 0.27))) * (0.55 + (0.45 * Rnd(i))));
                var n = bar.Parts.Count;
                var wave = f.Done > 0 ? Math.Sin((t * 9) - (i * 0.45)) * 7 * Math.Exp(-f.Done) : 0;
                for (var j = 0; j < n; j++)
                {
                    var from = Lerp(Lerp(top, floor, (double)j / n), bar.Parts[j].Top, k) - wave;
                    var to = Lerp(Lerp(top, floor, (double)(j + 1) / n), bar.Parts[j].Bottom, k) + (j == n - 1 ? wave * 0.4 : 0);
                    p.Rect(bar.X - (width / 2), from, width, Math.Max(10, to - from - (j < n - 1 ? 3 : 0)), width / 2, brush);
                }

                if (k < 1)
                {
                    var peak = Math.Min(top, Lerp(top, bar.Parts[0].Top, k)) - 26 - (14 * Math.Abs(Math.Sin((t * 2) + i)));
                    p.Rect(bar.X - (width / 2), peak, width, 8, 4, Solid(White(1 - k)));
                }
            }

            Details(p, Seg(f.Progress, 0.92, 1), Rgb("#FFFFFF", 0.95));
        }
    }

    // ---------- Klangwellen ----------
    private static void Waves(SplashPainter p, SplashFrame f)
    {
        const string cover = "#08070C";
        const double width = SplashShapes.WaveWidth;
        const int last = SplashShapes.WavePoints - 1;
        p.Sprite("plattencover", 0, 0, 370, 340, new Layer(s => s.Rect(-144, -134, 288, 268, 8, Solid(cover)), Shadow(22, 0.6, 8)));
        var t = f.Time;
        var relief = SplashShapes.Relief;
        var back = Solid(cover);
        var points = new Point[SplashShapes.WavePoints];
        for (var row = 0; row < relief.Length; row++)
        {
            var at = (double)row / (relief.Length - 1);
            var y = ((at - 0.5) * SplashShapes.WaveHeight) + 8;
            var k = Smooth(Seg(f.Progress, at * 0.55, (at * 0.55) + 0.42));
            var heights = relief[row];
            for (var i = 0; i <= last; i++)
            {
                var edge = Math.Min(1, Math.Min(i, last - i) / 14.0);
                var wolf = heights[i] * 0.17 * k * (1 + (0.2 * Math.Sin((i * 0.9) + (row * 2) + (t * 3))));
                var noise = edge * (1 - (k * 0.6)) * 3.4 * Math.Max(0, Math.Sin((i * 0.5) + (row * 1.7) + (t * 4)) * Math.Sin((i * 0.17) - (t * 2) + row));
                points[i] = new Point((((double)i / last) - 0.5) * width, y - wolf - noise);
            }

            var color = f.At(at);
            var (hidden, line, thick) = (new StreamGeometry(), new StreamGeometry(), new StreamGeometry());
            using (var g = hidden.Open())
            {
                // Verdeckt die Linien dahinter
                g.BeginFigure(points[0], true, true);
                g.PolyLineTo(points[1..], false, false);
                g.PolyLineTo(new[] { new Point(width / 2, y + 9), new Point(-width / 2, y + 9) }, false, false);
            }

            using (var g = line.Open())
            {
                g.BeginFigure(points[0], false, false);
                g.PolyLineTo(points[1..], true, false);
            }

            using (var g = thick.Open())
            {
                for (var i = 0; i <= last; i++)
                {
                    if (heights[i] > 0)
                    {
                        if (i == 0 || heights[i - 1] <= 0)
                        {
                            g.BeginFigure(points[i], false, false);
                        }
                        else
                        {
                            g.LineTo(points[i], true, false);
                        }
                    }
                }
            }

            p.Fill(Frozen(hidden), back);
            p.Dc.DrawGeometry(null, Thin(Solid(Mix(color, "#FFFFFF", 0.1), Lerp(0.9, 0.4, k)), 1.3), Frozen(line));
            if (k > 0.05)
            {
                p.Dc.DrawGeometry(null, Thin(Solid(Mix(color, "#FFFFFF", 0.35), k), 2.9), Frozen(thick));
            }
        }

        using (p.Opacity(Seg(f.Progress, 0.92, 1)))
        using (p.Logo(0, -14, SplashShapes.WaveLogoSize))
        {
            p.Line(Eye, back, 16);
            p.Fill(Eye, Brushes.White);
        }

        static Pen Thin(Brush brush, double thickness) => Frozen(new Pen(brush, thickness) { LineJoin = PenLineJoin.Bevel });
    }

    // ---------- Synthwave ----------
    private static void Synthwave(SplashPainter p, SplashFrame f)
    {
        const double horizon = 44, left = -156, top = -132, width = 312, height = 264;
        var t = f.Time;
        p.Sprite("synthrahmen", 0, 0, 380, 340, new Layer(s => s.Rect(left, top, width, height, 22, Solid("#0D0524")), Shadow(22, 0.6, 8)));
        using (p.Clip(Frozen(new RectangleGeometry(new Rect(left, top, width, height), 22, 22))))
        {
            // Himmel und Sterne
            p.Rect(left, top, width, 180, 0, Vertical(top, horizon, Rgb("#0D0524"), Rgb(Mix(f.First, "#1A0838", 0.6)), Rgb(Mix(f.Last, "#2A0A3A", 0.35))));
            for (var i = 0; i < 40; i++)
            {
                p.Rect((Rnd(i) - 0.5) * 306, top + 2 + (Rnd(i + 8) * 110), 1.6, 1.6, 0, Solid(White(0.3 + (0.5 * Math.Abs(Math.Sin((t * 2) + i))))));
            }

            // Sonne und Wolf gehen hinter dem Horizont auf
            using (p.Clip(Frozen(new RectangleGeometry(new Rect(-160, -140, 320, 140 + horizon)))))
            {
                var sun = Lerp(horizon + 90, horizon - 62, EaseOut(Seg(f.Progress, 0, 0.55)));
                Ember(p, f.Last, 0, sun, 150, 0.5);
                using (p.At(0, sun))
                using (p.Clip(SunStripes))
                {
                    p.Circle(0, 0, 86, Vertical(-86, 86, Rgb("#FFE46B"), Rgb(Mix(f.Last, "#FF9A4A", 0.3)), Rgb(f.Last)));
                }

                const double wolf = 176;
                p.Sprite("synthwolf" + f.Key, 0, Lerp(170, -30, EaseOut(Seg(f.Progress, 0.3, 0.95))), wolf * 1.3, wolf * 1.3,
                    new Layer(s => PaperOutline(s, wolf), Shadow(10, 0.5, 4)),
                    new Layer(s => WolfOnPaper(s, wolf, f)));
            }

            // Boden mit Gitter, das auf einen zurollt
            p.Rect(left, horizon, width, 100, 0, Vertical(horizon, 132, Rgb(Mix(f.First, "#0A0320", 0.72)), Rgb("#0A0320")));
            var grid = f.At(0.5);
            var roll = t * 1.4 % 1;
            for (var i = 0; i < 9; i++)
            {
                var near = (i + roll) / 9;
                p.Rect(-160, horizon + (90 * Math.Pow(near, 2.2)) - 0.8, 320, 1.6, 0, Solid(grid, 0.3 + (0.7 * near)));
            }

            var pen = Stroke(Solid(grid), 1.6);
            for (var i = -12; i <= 12; i++)
            {
                p.Dc.DrawLine(pen, new Point(i * 13, horizon), new Point(i * 62, 140));
            }

            Ember(p, f.Last, 0, horizon, 120, 0.4);
            p.Rect(-160, horizon - 1, 320, 2, 0, Solid(Mix(f.Last, "#FFFFFF", 0.6)));
            p.Rect(-100, 112, 200, 6, 3, Solid(White(0.2)));
            p.Rect(-100, 112, 200 * f.Progress, 6, 3, Brushes.White);
        }
    }

    // ---------- Gemeinsames ----------

    /// <summary>Kopfband, Kopfhörer, Pfeil und Auge über den Teilen, damit man am Ende wirklich Clippy erkennt (in Logo-Koordinaten).</summary>
    private static void Details(SplashPainter p, double alpha, Color color, double width = 7)
    {
        if (alpha <= 0)
        {
            return;
        }

        using (p.Opacity(alpha))
        {
            using (p.Clip(Outline))
            {
                var brush = Solid(color);
                p.Line(Wolf[ClippyLogo.Band], brush, width);
                p.Line(Wolf[ClippyLogo.Headphone], brush, width);
                p.Line(Wolf[ClippyLogo.Arrow], brush, width);
            }

            p.Fill(Eye, Brushes.White);
        }
    }

    /// <summary>Einfarbige Wolfsform mit Rand und Schatten als Untergrund.</summary>
    private static void Backing(SplashPainter p, string color, double border, double shadow) =>
        p.Sprite($"untergrund{color}", 0, 0, ArtSize * 1.3, ArtSize * 1.3, new Layer(s =>
        {
            using (s.Logo(0, 0, ArtSize))
            {
                s.Dc.DrawGeometry(Solid(color), Stroke(Solid(color), border), Outline);
            }
        }, Shadow(13, shadow, 5)));

    /// <summary>Der fertige bunte Wolf auf hellem Papier.</summary>
    private static void PaperWolf(SplashPainter p, SplashFrame f, double x, double y) =>
        p.Sprite("papierwolf" + f.Key, x, y, ArtSize * 1.2, ArtSize * 1.2, new Layer(s =>
        {
            PaperOutline(s, ArtSize);
            WolfOnPaper(s, ArtSize, f);
        }));

    private static void PaperOutline(SplashPainter p, double size)
    {
        using (p.Logo(0, 0, size))
        {
            p.Dc.DrawGeometry(Solid(Paper), Stroke(Solid(Paper), 26), Outline);
        }
    }

    private static void WolfOnPaper(SplashPainter p, double size, SplashFrame f)
    {
        using (p.Logo(0, 0, size))
        {
            p.Fill(AllWolf, WolfBrush(f.Colors));
        }
    }

    /// <summary>Weicher Lichtfleck.</summary>
    private static void Ember(SplashPainter p, string color, double x, double y, double radius, double alpha)
    {
        if (alpha <= 0)
        {
            return;
        }

        // Viele kleine Funken: Deckkraft in Stufen ins Bild gemalt, statt für jeden eine eigene Zwischenfläche zu brauchen
        var step = radius < 20 ? Math.Round(alpha * 10) / 10 : 1;
        using (p.Opacity(radius < 20 ? 1 : alpha))
        using (p.At(x, y, radius / 32))
        {
            p.Sprite($"glut{color}{step}", 0, 0, 64, 64,
                new Layer(s => s.Circle(0, 0, 32, Radial(0, 0, 32, Rgb(color, step), Rgb(color, 0.55 * step), Rgb(color, 0.16 * step), Rgb(color, 0)))));
        }
    }

    private static Point P((double X, double Y) point) => new(point.X, point.Y);

    private static double Square(double x) => x * x;

    private static Color Blend(Color a, Color b, double k)
    {
        k = Clamp01(k);
        byte Channel(byte from, byte to) => (byte)Math.Round(from + ((to - from) * k));
        return Color.FromArgb(Channel(a.A, b.A), Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B));
    }

    private static Geometry Polygon(params Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(points[0], true, true);
            g.PolyLineTo(points[1..], true, true);
        }

        return Frozen(geometry);
    }

    private static Geometry MakeSunStripes()
    {
        var stripes = new GeometryGroup();
        for (var i = 0; i < 12; i++)
        {
            stripes.Children.Add(new RectangleGeometry(new Rect(-120, -90 + (i * 16), 240, 16 - (Math.Max(0, i - 3) * 1.25))));
        }

        return Frozen(stripes);
    }

    private static Point[][][] MakeRainShapes()
    {
        const double size = 10.5;
        var typeface = new Typeface(new FontFamily("Consolas, Cascadia Mono, Courier New"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        return RainLetters.Select(c =>
        {
            var text = new FormattedText(c.ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Brushes.White, 1);
            return Polygons(text.BuildGeometry(new Point(-text.Width / 2, (size * 0.35) - text.Baseline)), 0.05);
        }).ToArray();
    }

    /// <summary>Eine Form als einfache Vielecke, damit man viele davon in einem Rutsch zeichnen kann.</summary>
    private static Point[][] Polygons(Geometry shape, double tolerance) =>
        shape.GetFlattenedPathGeometry(tolerance, ToleranceType.Absolute).Figures.Select(figure => figure.Segments.SelectMany(s => s switch
        {
            PolyLineSegment many => many.Points,
            LineSegment one => new[] { one.Point },
            _ => Enumerable.Empty<Point>(),
        }).Prepend(figure.StartPoint).ToArray()).ToArray();

    /// <summary>Farbverlauf des Wolfs für viele kleine Teile: einmal pro Bild gerechnet, dann nur noch nachgesehen.</summary>
    private sealed class Tones
    {
        private static readonly Color Dark = Rgb("#120C20");
        private readonly Color[] _steps = new Color[65];

        public Tones(SplashFrame f)
        {
            for (var i = 0; i < _steps.Length; i++)
            {
                _steps[i] = Rgb(f.At((double)i / (_steps.Length - 1)));
            }
        }

        /// <summary>Farbe auf Höhe <paramref name="y"/> des Logos; Licht über 0 = heller, unter 0 = dunkler.</summary>
        public Color At(double y, double light)
        {
            var color = _steps[(int)Math.Round(Clamp01(y / 640) * (_steps.Length - 1))];
            return light > 0 ? Blend(color, Colors.White, light) : Blend(color, Dark, -light);
        }
    }

    /// <summary>
    /// Sammelt Vielecke nach Farbe (leicht gerundet) und zeichnet jede Farbe auf einmal: Hunderte einzelne Teile wären teuer.
    /// Mit <paramref name="brush"/> bekommen alle denselben Pinsel.
    /// </summary>
    private sealed class ColorBatch(SplashPainter p, Brush? brush = null) : IDisposable
    {
        private readonly Dictionary<Color, (StreamGeometry Shape, StreamGeometryContext Context)> _shapes = new();

        public void Add(Color color, ReadOnlySpan<Point> points, double x = 0, double y = 0, double scale = 1)
        {
            static byte Step(byte channel) => (byte)Math.Min(255, (channel + 4) / 8 * 8);
            color = brush != null ? default : Color.FromArgb(color.A, Step(color.R), Step(color.G), Step(color.B));
            if (!_shapes.TryGetValue(color, out var shape))
            {
                // Überlappende Flammen sollen keine Löcher ergeben
                var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
                _shapes[color] = shape = (geometry, geometry.Open());
            }

            shape.Context.BeginFigure(new Point(x + (points[0].X * scale), y + (points[0].Y * scale)), true, true);
            for (var i = 1; i < points.Length; i++)
            {
                shape.Context.LineTo(new Point(x + (points[i].X * scale), y + (points[i].Y * scale)), false, false);
            }
        }

        public void Dispose()
        {
            foreach (var (color, (shape, context)) in _shapes)
            {
                context.Close();
                p.Fill(Frozen(shape), brush ?? Solid(color));
            }
        }
    }
}
