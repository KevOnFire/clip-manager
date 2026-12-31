using System.Windows;
using System.Windows.Media;
using ClipManager.Core.Splash;
using static ClipManager.Splash.SplashPainter;

namespace ClipManager.Splash;

/// <summary>Was ein Startbildschirm gerade zeigen soll.</summary>
/// <param name="Time">Sekunden seit dem Start.</param>
/// <param name="Progress">Ladestand 0–1.</param>
/// <param name="Exit">Verschwinden 0–1.</param>
/// <param name="Done">Sekunden, seit alles geladen ist (0 = lädt noch).</param>
internal sealed record SplashFrame(double Time, double Progress, double Exit, IReadOnlyList<string> Colors, string Step, string Version, double Done)
{
    public string First => Colors[0];

    public string Last => Colors[^1];

    public string At(double position) => SplashDesigns.ColorAt(Colors, position);

    public string Key => string.Concat(Colors);
}

/// <summary>
/// Die Startbildschirme (Vorschau: https://claude.ai/artifact/Ez2VyMk9Cz6hA5nsMaUq1P). Mitte = 0/0, Platz etwa 640 × 400,
/// ohne Fenster dahinter: alles schwebt frei auf dem Bildschirm.
/// </summary>
internal static partial class SplashScenes
{
    public const double Width = 720;
    public const double Height = 470;

    private static readonly Brush TextMain = Solid("#D9D3E6");
    private static readonly Brush TextSoft = Solid("#9F97B3");
    private static readonly Brush Plate = Solid("#100D17", 0.94);
    private static readonly ImageSource Logo = LoadLogo();

    // Baukasten: Gesicht und Ohren früh, damit man schnell etwas erkennt; Kopfhörer zum Schluss
    private static readonly (Geometry Shape, ClippyLogo.Part Part, bool Film)[] BuildOrder = MakeBuildOrder();

    // So lange läuft am Ende das Licht über den Wolf
    private const double ScalesShine = 0.7;
    private const double RibbonsShine = 0.6;

    /// <summary>So lange bleibt das fertige Bild stehen, bevor es verschwindet. Bei manchen passiert am Ende noch etwas.</summary>
    public static double HoldSeconds(string design) => design switch
    {
        SplashDesigns.Awake => 1.1, // aufwachen
        SplashDesigns.Scales => ScalesShine + 0.15,
        SplashDesigns.Ribbons => RibbonsShine + 0.15,
        SplashDesigns.Fire or SplashDesigns.Rain or SplashDesigns.Bars or SplashDesigns.Waves => 0.8, // kurz fertig ansehen, es bewegt sich weiter
        _ => 0.35,
    };

    /// <summary>Kleine Designs etwas vergrößern, sonst erkennt man sie auf der Kachel in den Einstellungen kaum.</summary>
    public static double TileZoom(string design) => design switch
    {
        SplashDesigns.Awake => 1.45,
        SplashDesigns.Origami or SplashDesigns.Watercolor or SplashDesigns.Scales or SplashDesigns.Ribbons or SplashDesigns.Fire
            or SplashDesigns.Rain or SplashDesigns.Bars or SplashDesigns.Waves or SplashDesigns.Synthwave => 1.2,
        _ => 1,
    };

    public static void Draw(SplashPainter p, string design, SplashFrame f)
    {
        switch (design)
        {
            case SplashDesigns.Neon: Neon(p, f); break;
            case SplashDesigns.Fill: Tank(p, f); break;
            case SplashDesigns.Sticker: Sticker(p, f); break;
            case SplashDesigns.Line: OneLine(p, f); break;
            case SplashDesigns.Awake: Awake(p, f); break;
            case SplashDesigns.Origami: Art(p, f, Origami); break;
            case SplashDesigns.Watercolor: Art(p, f, Watercolor); break;
            case SplashDesigns.Scales: Art(p, f, Scales); break;
            case SplashDesigns.Ribbons: Art(p, f, Ribbons); break;
            case SplashDesigns.Fire: Art(p, f, Fire); break;
            case SplashDesigns.Rain: Art(p, f, LetterRain); break;
            case SplashDesigns.Bars: Art(p, f, Equalizer); break;
            case SplashDesigns.Waves: Art(p, f, Waves); break;
            case SplashDesigns.Synthwave: Art(p, f, Synthwave); break;
            case SplashDesigns.Card: Card(p, f); break;
            default: Build(p, f); break;
        }
    }

    private static void Build(SplashPainter p, SplashFrame f)
    {
        const double x = -150, y = -30, size = 300;
        var (t, q) = (f.Time, f.Exit);
        using (p.Opacity(EaseOut(Seg(t, 0, 0.4)) * (1 - EaseIn(q))))
        {
            LogoPlate(p, x, y, size, 30, "#0D0B13");
        }

        using (p.Logo(x, y, size))
        {
            for (var i = 0; i < BuildOrder.Length; i++)
            {
                var (shape, part, isFilm) = BuildOrder[i];
                var start = (double)i / BuildOrder.Length * 0.86;
                var k = Seg(f.Progress, start, start + 0.13);
                if (k <= 0)
                {
                    continue;
                }

                var s = Spring(k);
                var angle = i * 2.4;
                var away = EaseIn(q) * 900 * (0.5 + Rnd(i));
                var m = Matrix.Identity;
                m.Translate(-part.X, -part.Y);
                var scale = 1 + (0.5 * (1 - s));
                m.Scale(scale, scale);
                m.Rotate((((1 - s) * (Rnd(i) - 0.5) * 6) + (q * (Rnd(i + 9) - 0.5) * 4)) * 180 / Math.PI);
                m.Translate(part.X + (Math.Cos(angle) * ((820 * (1 - s)) + away)), part.Y + (Math.Sin(angle) * ((560 * (1 - s)) + away)));
                var alpha = Seg(k, 0, 0.35) * (1 - q);
                using (p.Transform(m))
                {
                    p.Fill(shape, isFilm ? Solid("#2B2638", alpha) : WolfBrush(f.Colors, alpha: alpha));
                    var flash = k >= 1 ? 1 - Seg(f.Progress, start + 0.13, start + 0.22) : 0;
                    if (flash > 0 && q <= 0)
                    {
                        p.Fill(shape, Solid(White(flash * 0.8)));
                    }
                }
            }
        }

        using (p.Opacity(EaseOut(Seg(t, 0.15, 0.6)) * (1 - EaseIn(q))))
        {
            p.WriteOnDesktop("Clippy", 28, 0, 88, FontWeights.Bold);
            Pill(p, 160, 26, 268, f, bar: true);
        }
    }

    private static void Neon(SplashPainter p, SplashFrame f)
    {
        const double x = 0, y = -62, size = 270;
        var (t, q) = (f.Time, f.Exit);
        double On(int i, double at)
        {
            if (q > 0)
            {
                // Strom weg: jede Röhre flackert kurz und geht aus
                return q > 0.25 + (Rnd(i) * 0.5) ? 0 : Rnd(i + Math.Floor(q * 30)) > 0.4 ? 1 : 0.2;
            }

            var since = f.Progress - at;
            return since < 0 ? 0
                : since < 0.07 ? (Rnd((i * 9) + Math.Floor(t * 26)) > 0.5 ? 1 : 0.12)
                : 0.93 + (0.07 * Math.Sin((t * 40) + i));
        }

        using (p.Opacity(EaseOut(Seg(t, 0, 0.3)) * (1 - Seg(q, 0.7, 1))))
        {
            LogoPlate(p, x, y, size, 60, "#0B0910");
            var tubes = new (int Part, double At, string Color)[]
            {
                (ClippyLogo.Ear, 0.06, f.First), (ClippyLogo.Mane, 0.18, f.At(0.25)), (ClippyLogo.Band, 0.32, "#FFFFFF"),
                (ClippyLogo.Face, 0.44, f.Last), (ClippyLogo.Headphone, 0.6, "#FFFFFF"), (ClippyLogo.Arrow, 0.68, f.At(0.6)),
            };
            using (p.Logo(x, y, size))
            {
                p.Line(AllFilm, Solid("#4A4560", 0.2 + (0.7 * Seg(f.Progress, 0, 0.4))), 5);
                p.Line(AllWolf, Solid("#CFC8DD", 0.13), 6.6);
            }

            for (var i = 0; i < tubes.Length; i++)
            {
                var (part, at, color) = tubes[i];
                using (p.Opacity(On(i, at)))
                {
                    Tube(p, $"neon{part}{color}", Wolf[part], color, x, y, size);
                }
            }

            p.Rect(-160, 66, 320, 82, 41, Solid("#0B0910", 0.94));
            p.Write("Clippy", 0, 121, 62, Solid("#D2C8E1", 0.12), font: Script, align: TextAlignment.Center);
            using (p.Opacity(On(8, 0.78)))
            {
                var color = f.Last;
                void Name(SplashPainter s, Brush brush) => s.Write("Clippy", 0, 14, 62, brush, font: Script, align: TextAlignment.Center);
                p.Sprite("neonname" + color, 0, 107, 420, 170,
                    new Layer(s => Name(s, Solid(color, 0.6)), Glow(Rgb(color), 40)),
                    new Layer(s => Name(s, Solid(color, 0.6)), Glow(Rgb(color), 16)),
                    new Layer(s => Name(s, Solid(Mix(color, "#FFFFFF", 0.78)))));
            }

            Pill(p, 0, 156, 400, f, bar: false);
        }
    }

    private static void Tube(SplashPainter p, string key, Geometry shape, string color, double x, double y, double size)
    {
        void Draw(SplashPainter s, Brush brush, double width)
        {
            using (s.Logo(0, 0, size))
            {
                s.Line(shape, brush, width);
            }
        }

        p.Sprite(key, x, y, size * 1.5, size * 1.5,
            new Layer(s => Draw(s, Solid(color, 0.45), 28), Glow(Rgb(color), 44)),
            new Layer(s => Draw(s, Solid(color, 0.45), 17), Glow(Rgb(color), 18)),
            new Layer(s => Draw(s, Solid(color), 11)),
            new Layer(s => Draw(s, Solid(Mix(color, "#FFFFFF", 0.8)), 4.6)));
    }

    private static void Tank(SplashPainter p, SplashFrame f)
    {
        const double x = -140, y = -8, size = 330;
        var (t, q) = (f.Time, f.Exit);
        using (p.Opacity(1 - Seg(q, 0.5, 1)))
        using (Enter(p, t))
        using (Appear(p, t))
        {
            LogoPlate(p, x, y, size, 34, "#100D17");
            using (p.Logo(x, y, size))
            {
                p.Fill(AllFilm, Solid("#241F30"));
                p.Fill(AllWolf, Solid("#1B1726"));
                using (p.Clip(AllWolf))
                {
                    var level = Lerp(650, -20, f.Progress) + (EaseIn(q) * 720);
                    var wave = (14 * (1 - (0.6 * f.Progress))) + (10 * Math.Sin(f.Progress * Math.PI));
                    p.Fill(Wave(level - 16, wave, t, -1.7), Solid(f.At(0.3), 0.55));
                    // Farben über die ganze Füllung verteilt: erste an der Oberfläche, letzte ganz unten.
                    p.Fill(Wave(level, wave, t, 2.3), Vertical(level, Math.Max(level + 120, 650), f.Colors.Select(c => Rgb(c)).ToArray()));
                    var bubble = Stroke(Solid(White(0.55)), 2.5);
                    for (var i = 0; i < 26; i++)
                    {
                        var u = ((t * (0.25 + (Rnd(i) * 0.3))) + Rnd(i + 2)) % 1;
                        var by = Lerp(660, level + 16, u);
                        if (by >= level + 14)
                        {
                            p.Circle(90 + (Rnd(i + 7) * 600) + (Math.Sin((t * 3) + i) * 8), by, 4 + (Rnd(i + 5) * 9), null, bubble);
                        }
                    }
                }

                p.Line(AllWolf, Solid(White(0.4)), 5);
            }

            var percent = Math.Round(f.Progress * 100).ToString("0");
            var width = p.Text(percent, 156, Brushes.White, font: Heavy).WidthIncludingTrailingWhitespace;
            // Ändert sich dauernd: Schatten einfach als zweiter Text statt als gemerktes Bild
            p.Write(percent, 48, 30, 156, Solid(Black(0.35)), font: Heavy);
            p.Write(percent, 46, 26, 156, Brushes.White, font: Heavy);
            p.Write("%", 54 + width, 26, 62, Solid(Mix(f.Last, "#FFFFFF", 0.35)), font: Heavy);
            p.WriteOnDesktop("Clippy", 48, -128, 30, FontWeights.SemiBold);
            Pill(p, 176, 50, 268, f, bar: false);
        }
    }

    private static Geometry Wave(double level, double height, double t, double speed)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(0, 800), true, true);
            for (var x = 0; x <= 800; x += 20)
            {
                g.LineTo(new Point(x, level + (Math.Sin((x / 74.0) + (t * speed * 1.6)) * height) + (Math.Sin((x / 33.0) - (t * 3)) * height * 0.3)), false, true);
            }

            g.LineTo(new Point(800, 800), false, false);
        }

        return Frozen(geometry);
    }

    private static void Sticker(SplashPainter p, SplashFrame f)
    {
        const double size = 300, box = 440;
        var (t, q) = (f.Time, f.Exit);
        var angle = -0.62;
        var n = new Vector(Math.Cos(angle), Math.Sin(angle));
        // Falzlinie: links davon klebt der Sticker schon, rechts ist er noch umgeklappt.
        // Beim Ablösen nur so weit, dass er im Fenster bleibt (sonst abgeschnitten), dabei ausblenden.
        var fold = q > 0 ? Lerp(210, -90, Smooth(q)) : Lerp(-170, 230, (EaseOut(Seg(t, 0.1, 0.6)) * 0.35) + (f.Progress * 0.65));

        void Form(SplashPainter s, Brush brush)
        {
            using (s.Logo(0, 0, size))
            {
                s.Line(Outline, brush, 46);
                s.Fill(Outline, brush);
            }
        }

        using (p.Opacity(Seg(t, 0, 0.15) * (1 - Seg(q, 0.45, 0.95))))
        using (p.At(0, -40, degrees: (-0.07 + (0.02 * Math.Sin(t))) * 180 / Math.PI))
        {
            using (p.Clip(HalfPlane(n, fold)))
            {
                p.Sprite("stickerweiss", 0, 0, box, box, new Layer(s => Form(s, Brushes.White), Shadow(12, 0.55, 3)));
                using (p.Logo(0, 0, size))
                {
                    p.Fill(AllWolf, WolfBrush(f.Colors));
                    // Glitzerfolie: schräger Regenbogen, der langsam durchläuft
                    p.Fill(AllWolf, Holo(t));
                }
            }

            if (fold < 215)
            {
                // Umgeklappter Teil = Rückseite, an der Falzlinie gespiegelt
                var mirror = new Matrix(1 - (2 * n.X * n.X), -2 * n.X * n.Y, -2 * n.X * n.Y, 1 - (2 * n.Y * n.Y), 2 * fold * n.X, 2 * fold * n.Y);
                using (p.Clip(HalfPlane(n, fold)))
                using (p.Transform(mirror))
                {
                    p.Sprite("stickerhinten", 0, 0, box, box,
                        new Layer(s => Form(s, Horizontal(0, 800, Rgb("#EDEAF0"), Rgb("#BDB9C6"))), Shadow(14, 0.5, 0)));
                }
            }
        }

        using (p.Opacity(EaseOut(Seg(t, 0.2, 0.6)) * (1 - q)))
        {
            p.WriteOnDesktop("Clippy", 0, 142, 36, FontWeights.Bold, TextAlignment.Center);
            Pill(p, 0, 154, 400, f, bar: false);
        }
    }

    private static Geometry HalfPlane(Vector n, double distance)
    {
        var at = new Point(n.X * distance, n.Y * distance);
        var along = new Vector(-n.Y, n.X) * 500;
        var back = n * -900;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(at + along, true, true);
            g.LineTo(at - along, false, false);
            g.LineTo(at - along + back, false, false);
            g.LineTo(at + along + back, false, false);
        }

        return Frozen(geometry);
    }

    private static readonly string[] Rainbow = { "#FF5C7A", "#FFD84D", "#6BFF8E", "#4DE3FF", "#8C7BFF", "#FF6BE6", "#FF5C7A" };

    private static Brush Holo(double t)
    {
        // So breit ist eine Wiederholung waagerecht: genau so weit läuft der Verlauf, dann springt nichts.
        const double dx = 380, dy = 180;
        var shift = t * 130 % (((dx * dx) + (dy * dy)) / dx);
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(shift, 0),
            EndPoint = new Point(shift + dx, dy),
            SpreadMethod = GradientSpreadMethod.Repeat,
            Opacity = 0.42,
        };
        for (var i = 0; i < Rainbow.Length; i++)
        {
            brush.GradientStops.Add(new GradientStop(Rgb(Rainbow[i]), i / (Rainbow.Length - 1.0)));
        }

        return Frozen(brush);
    }

    private static void OneLine(SplashPainter p, SplashFrame f)
    {
        const double x = 0, y = -44, size = 290;
        var (t, q) = (f.Time, f.Exit);
        var k = Seg(f.Progress, 0, 0.88);
        var end = OutlineLength * k;
        var from = OutlineLength * Smooth(q);
        using (p.Opacity(Seg(t, 0, 0.2)))
        using (p.Logo(x, y, size))
        {
            if (end - from > 1)
            {
                var line = PartOf(OutlinePoints, from, end);
                p.Line(line, Solid("#08060E", 0.4), 40);
                p.Line(line, Solid("#08060E", 0.75), 22);
                p.Line(line, WolfBrush(f.Colors, 0.2), 9);
            }

            var clip = Seg(f.Progress, 0.88, 1);
            if (clip > 0 && q < 1)
            {
                using (p.Opacity(1 - q))
                {
                    using (p.At(ClippyLogo.HeadphoneX, ClippyLogo.HeadphoneY, 3.3, degrees: -20))
                    {
                        var wire = PartOf(PaperclipPoints, 0, PaperclipLength * clip);
                        p.Line(wire, Solid("#08060E", 0.75), 9);
                        p.Line(wire, Brushes.White, 3);
                    }

                    using (p.Opacity(clip))
                    {
                        p.Line(Eye, Solid("#08060E", 0.8), 14);
                        p.Fill(Eye, Brushes.White);
                    }
                }
            }

            if (k < 1)
            {
                var spark = PointAt(OutlinePoints, end);
                var r = 46 + (8 * Math.Sin(t * 20));
                var glow = f.At(spark.Y / 640);
                p.Circle(spark.X, spark.Y, r, Radial(spark.X, spark.Y, r, Colors.White, Rgb(glow, 0.8), Rgb(glow, 0)));
            }
        }

        using (p.Opacity(EaseOut(Seg(t, 0.15, 0.6)) * (1 - q)))
        {
            p.WriteOnDesktop("Clippy", 0, 134, 32, FontWeights.SemiBold, TextAlignment.Center);
            Pill(p, 0, 148, 380, f, bar: false);
        }
    }

    // Aufgewacht: Farben des Streifens und das geschlossene Lid (Logo-Koordinaten)
    private const string FilmWhite = "#F4F0FA", FilmDark = "#1A1622", HoleDark = "#2A2535";
    private const double FilmTilt = -36.3;
    private static readonly Rect FilmArea = new(-FilmRun.HalfLength, -FilmRun.HalfWidth, FilmRun.HalfLength * 2, FilmRun.HalfWidth * 2);
    private static readonly Geometry FilmShape = Frozen(new RectangleGeometry(FilmArea));
    private static readonly Geometry Lid = Frozen(Geometry.Parse("M262 446Q294 445 313 419").Clone());

    /// <summary>Klein und ruhig: Film läuft hinter dem Wolf, am Ende wacht er auf (Vorschau https://claude.ai/artifact/7gCHViDFFSHF33BD4uBPDY, Nr. 2).</summary>
    private static void Awake(SplashPainter p, SplashFrame f)
    {
        const double y = -28, size = 190;
        var (t, q) = (f.Time, f.Exit);
        var open = EaseOut(Seg(f.Done, 0.25, 0.5));
        var enter = EaseOut(Seg(t, 0, 0.5));
        var dark = f.Colors.Select(c => Mix(c, "#120C1B", 0.7)).ToList();
        using (p.Opacity(EaseOut(Seg(t, 0, 0.35)) * (1 - EaseIn(q))))
        using (p.At(0, 6 * (1 - enter), Lerp(0.97, 1, enter) + (0.05 * EaseIn(q))))
        {
            p.Sprite("filmplatte", 0, y, size * 1.4, size * 1.4, new Layer(
                s =>
                {
                    using (s.Logo(0, 0, size))
                    using (s.At(400, 396, degrees: FilmTilt))
                    {
                        s.Rect(FilmArea.X - 15, FilmArea.Y - 15, FilmArea.Width + 30, FilmArea.Height + 30, 10, Solid(FilmWhite));
                        var edge = FilmRun.Hole + 5;
                        s.Rect(FilmArea.X, FilmArea.Y + edge, FilmArea.Width, FilmArea.Height - (2 * edge), 0, Solid(FilmDark));
                    }
                },
                Shadow(12, 0.55, 5)));
            using (p.Logo(0, y, size))
            using (p.At(400, 396, degrees: FilmTilt))
            using (p.Clip(FilmShape))
            {
                var offset = FilmRun.Offset(t, f.Done) - FilmRun.HalfLength;
                for (var n = (int)Math.Floor((offset - FilmRun.HalfLength) / FilmRun.Hole); (n * FilmRun.Hole) - offset < FilmRun.HalfLength; n++)
                {
                    var x = (n * FilmRun.Hole) - offset;
                    var color = f.At((x + FilmRun.HalfLength) / (2 * FilmRun.HalfLength));
                    var brush = Solid(Mix(HoleDark, color, n % 2 == 0 ? 0.95 : 0.55));
                    p.Rect(x + 6, -FilmRun.HalfWidth, FilmRun.Hole - 12, FilmRun.Hole - 6, 0, brush);
                    p.Rect(x + 6, FilmRun.HalfWidth - FilmRun.Hole + 6, FilmRun.Hole - 12, FilmRun.Hole - 6, 0, brush);
                }
            }

            // Dösen = langsam atmen, Aufwachen = einmal kurz hoch
            var lift = (Math.Sin(t * 2.2) * 1.4 * (1 - open)) - (Math.Sin(Seg(f.Done, 0.25, 0.65) * Math.PI) * 3.5);
            p.Sprite("filmwolf" + f.Key, 0, y + lift, size * 1.3, size * 1.3,
                new Layer(
                    s =>
                    {
                        using (s.Logo(0, 0, size))
                        {
                            s.Line(Outline, Solid(FilmWhite), 29);
                            s.Fill(Outline, Solid(FilmWhite));
                        }
                    },
                    Shadow(6, 0.35, 2)),
                new Layer(s =>
                {
                    using (s.Logo(0, 0, size))
                    {
                        s.Fill(AllWolf, WolfBrush(dark));
                    }
                }));
            if (open < 1)
            {
                using (p.Logo(0, y + lift, size))
                {
                    var fur = WolfBrush(dark);
                    p.Line(Eye, fur, 6);
                    p.Fill(Eye, fur);
                    using (p.Clip(Eye))
                    {
                        p.Rect(230, 432 - (32 * open), 120, 64 * open, 0, Solid(FilmWhite));
                    }

                    using (p.Opacity(1 - Seg(open, 0, 0.3)))
                    {
                        p.Line(Lid, Solid(FilmWhite), 9);
                    }
                }
            }

            p.WriteOnDesktop("Clippy", 0, 104, 23, FontWeights.SemiBold, TextAlignment.Center);
            using (p.At(0, 115, 0.82))
            {
                Pill(p, 0, 0, 290, f, bar: false);
            }
        }
    }

    /// <summary>Der erste Startbildschirm (Variante A „Karte“, 25.11.2026).</summary>
    private static void Card(SplashPainter p, SplashFrame f)
    {
        const double w = 460, h = 226, left = -w / 2, top = -h / 2;
        var (t, q) = (f.Time, f.Exit);
        var enter = EaseOut(Seg(t, 0, 0.5));
        using (p.Opacity(enter * (1 - EaseIn(q))))
        using (p.At(0, 16 * (1 - enter), Lerp(0.97, 1, enter) + (0.03 * EaseIn(q))))
        {
            var shape = Frozen(new RectangleGeometry(new Rect(left, top, w, h), 16, 16));
            p.Sprite("karte", 0, 0, w + 90, h + 90, new Layer(
                s => s.Rect(left, top, w, h, 16, Gradient(new Point(left, top), new Point(-left, -top), Rgb("#1D1830"), Rgb("#17141F"), Rgb("#1A1220")), Stroke(Solid("#2C2540"), 1)),
                Shadow(40, 0.6, 10)));
            using (p.Clip(shape))
            using (p.Opacity(0.08))
            using (p.At(150, 43 - (4 * (1 - Math.Cos(t * Math.PI / 4))), degrees: -6 - (2 * Math.Cos(t * Math.PI / 4))))
            {
                p.Dc.DrawImage(Logo, new Rect(-150, -150, 300, 300));
            }

            var pop = Spring(Seg(t, 0.15, 0.95));
            using (p.Opacity(EaseOut(Seg(t, 0.15, 0.55))))
            using (p.At(left + 74, top + 74, Lerp(0.6, 1, pop), degrees: -12 * (1 - pop)))
            {
                p.Sprite("kartenlogo" + f.First, 0, 0, 150, 150, new Layer(s => s.Dc.DrawImage(Logo, new Rect(-48, -48, 96, 96)), Glow(Rgb(f.First), 18, 0.4, 6)));
            }

            Rise(p, t, 0.45, () => p.Write("Clippy", left + 140, top + 75, 40, Solid("#F1EEF8"), FontWeights.SemiBold));
            Rise(p, t, 0.6, () => p.Write(Tr("OBS-Clips schneiden & teilen", "Cut & share OBS clips"), left + 142, top + 102, 14, Solid("#A39CB8")));
            Rise(p, t, 0.75, () =>
            {
                const double x = left + 26, width = w - 52, y = top + 142;
                p.Rect(x, y, width, 6, 3, Solid(White(0.12)));
                var brush = Horizontal(x, x + (width * Math.Max(0.02, f.Progress)), f.Colors.Select(c => Rgb(c)).ToArray());
                p.Rect(x - 3, y - 3, (width * f.Progress) + 6, 12, 6, Solid(f.At(0.6), 0.18));
                p.Rect(x, y, width * f.Progress, 6, 3, brush);
                p.Write(f.Step, x, y + 27, 12, TextMain);
                p.Write(Percent(f), x + width, y + 27, 12, TextMain, align: TextAlignment.Right);
                p.Write("Version " + f.Version, x, y + 58, 11, TextSoft);
                p.Write(Tr("Von Kev · Logo & Name: Yippie", "By Kev · Logo & name: Yippie"), x + width, y + 58, 11, TextSoft, align: TextAlignment.Right);
            });
        }
    }

    private static void Rise(SplashPainter p, double t, double delay, Action draw)
    {
        var k = EaseOut(Seg(t, delay, delay + 0.5));
        using (p.Opacity(k))
        using (p.At(0, 10 * (1 - k)))
        {
            draw();
        }
    }

    // ---------- Gemeinsames ----------
    private static IDisposable Enter(SplashPainter p, double t)
    {
        var k = EaseOut(Seg(t, 0, 0.5));
        return p.At(0, 14 * (1 - k), Lerp(0.97, 1, k));
    }

    private static IDisposable? Appear(SplashPainter p, double t) => p.Opacity(EaseOut(Seg(t, 0, 0.35)));

    /// <summary>Dunkle Platte in Logo-Form mit Schatten, damit das Logo auf jedem Hintergrund lesbar ist.</summary>
    private static void LogoPlate(SplashPainter p, double x, double y, double size, double border, string color) =>
        p.Sprite($"platte{border}{color}", x, y, size * 1.35, size * 1.35, new Layer(
            s =>
            {
                using (s.Logo(0, 0, size))
                {
                    var brush = Solid(color);
                    foreach (var shape in new[] { AllFilm, AllWolf })
                    {
                        s.Line(shape, brush, border);
                        s.Fill(shape, brush);
                    }

                    s.Fill(Outline, brush);
                }
            },
            Shadow(26, 0.65, 8)));

    /// <summary>Kleine Tafel mit Ladeschritt, Prozent, Version und Credits.</summary>
    private static void Pill(SplashPainter p, double x, double y, double width, SplashFrame f, bool bar)
    {
        var height = bar ? 62 : 54;
        p.Sprite($"tafel{width}{bar}", x, y + (height / 2.0), width + 50, height + 50, new Layer(s => s.Rect(-width / 2, -height / 2.0, width, height, 15, Plate), Shadow(18, 0.5, 4)));
        var left = x - (width / 2) + 16;
        var inner = width - 32;
        if (bar)
        {
            p.Rect(left, y + 10, inner, 3, 1.5, Solid(White(0.14)));
            p.Rect(left, y + 10, inner * f.Progress, 3, 1.5, Horizontal(left, left + inner, f.Colors.Select(c => Rgb(c)).ToArray()));
        }

        var line = y + (bar ? 31 : 22);
        p.Write(f.Step, left, line, 14, TextMain);
        p.Write(Percent(f), left + inner, line, 14, TextMain, FontWeights.SemiBold, align: TextAlignment.Right);
        p.Write("Version " + f.Version, left, line + 19, 11.5, TextSoft);
        p.Write(width < 300 ? "Kev & Yippie" : Tr("Von Kev · Logo & Name: Yippie", "By Kev · Logo & name: Yippie"), left + inner, line + 19, 11.5, TextSoft, align: TextAlignment.Right);
    }

    private static string Percent(SplashFrame f) => $"{Math.Round(f.Progress * 100):0} %";

    private static (Geometry, ClippyLogo.Part, bool)[] MakeBuildOrder()
    {
        (Geometry, ClippyLogo.Part, bool) W(int i) => (Wolf[i], ClippyLogo.Wolf[i], false);
        IEnumerable<(Geometry, ClippyLogo.Part, bool)> F(int from, int to) => Enumerable.Range(from, to - from).Select(i => (Film[i], ClippyLogo.Film[i], true));
        return F(0, 1).Append(W(ClippyLogo.Face)).Concat(F(1, 5)).Append(W(ClippyLogo.Ear)).Concat(F(5, 8)).Append(W(ClippyLogo.Mane))
            .Concat(F(8, 12)).Append(W(ClippyLogo.Band)).Concat(F(12, Film.Length)).Append(W(ClippyLogo.Headphone)).Append(W(ClippyLogo.Arrow)).ToArray();
    }

    private static ImageSource LoadLogo()
    {
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Assets/clippy-large.png");
        image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        image.EndInit();
        return Frozen(image);
    }
}
