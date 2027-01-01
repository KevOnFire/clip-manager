namespace ClipManager.Core.Toast;

/// <summary>Kasten, Schrift und Punkt von „Recording: Spiel“. null = so, wie das Design es vorsieht.</summary>
/// <param name="BoxOpacity">0 (kein Kasten) … 1.</param>
public sealed record ToastBox(uint? Color, double? BoxOpacity, uint? TextColor, bool Dot)
{
    public static ToastBox Default { get; } = new(null, null, null, true);
}

/// <summary>Alles, was ein Design zum Zeichnen braucht.</summary>
/// <param name="Shot">Bild aus dem neuen Clip (nur „Vorschaubild“), null = noch keins da.</param>
/// <param name="ClipLength">Länge des Clips wie „0:30“, leer = unbekannt.</param>
/// <param name="SideX">−1 links, 0 Mitte, 1 rechts.</param>
/// <param name="SideY">−1 oben, 1 unten.</param>
public sealed record ToastScene(uint A, uint B, string Text, string Sub, ToastImage? Wolf, ToastImage? Shot, string ClipLength, int SideX, int SideY)
{
    /// <summary>Gerade sichtbares Bild eines eigenen GIFs.</summary>
    public ToastImage? Frame { get; init; }

    /// <summary>Logo des Spiels (nur „Recording: Spiel“), null = keins da.</summary>
    public ToastImage? Logo { get; init; }

    /// <summary>Hintergrund aus dem Icon des Spiels, nur für Designs mit <see cref="ToastDesigns.UsesGameColors"/>.</summary>
    public ToastGameColors? Colors { get; init; }

    /// <summary>Genaue Lage 0 (links) … 1 (rechts): Daran richten sich Kästen aus, die so breit sind wie ihr Text.</summary>
    public double AlignX { get; init; } = 0.5;

    public ToastBox Box { get; init; } = ToastBox.Default;
}

/// <summary>
/// Eine Einblendung zur Auswahl. Maße gelten für einen 1080p-Monitor bei Größe 100 %.
/// </summary>
/// <param name="HasText">Eigener Text wird angezeigt.</param>
/// <param name="HasSub">Zweite Zeile mit Spiel und Uhrzeit.</param>
/// <param name="Edge">Klebt am Bildschirmrand (kein Randabstand zur Seite).</param>
/// <param name="SlideX">So weit rutscht sie seitlich rein (Platz im Fenster).</param>
/// <param name="StillFrom">Ab dieser Sekunde bewegt sich nichts mehr …</param>
/// <param name="StillTail">… bis so viele Sekunden vor dem Ende. Dazwischen wird nicht neu gezeichnet.</param>
/// <param name="FrameRate">Höchstens so viele Bilder pro Sekunde.</param>
public sealed record ToastDesign(
    string Id, string Name, string Hint, double Width, double Height,
    bool HasText, bool HasSub, bool Edge, double SlideX, double SlideY, double StillFrom, double StillTail, int FrameRate,
    Action<ToastCanvas, double, double, ToastScene> Draw)
{
    /// <summary>Zeigt ein Bild aus dem Clip.</summary>
    public bool HasPicture => Id == "bild";

    /// <summary>Eigenes GIF, sonst null.</summary>
    public ToastGif? Gif { get; init; }

    /// <summary>
    /// Wie viele Sekunden die Einblendung zu sehen ist: so lange wie eingestellt, ein GIF aber in ganzen Durchläufen,
    /// damit es nicht mittendrin verschwindet. Ist es länger als eingestellt, wird es abgeschnitten.
    /// </summary>
    public double Seconds(ToastConfig config)
    {
        var run = (Gif?.Length ?? 0) / config.Tempo;
        // Der Regler geht in 0,1-Schritten, ein GIF ist selten genau so lang
        return run > 0 && config.Duration > run - 0.06 ? Math.Max(1, Math.Round(config.Duration / run)) * run : config.Duration;
    }
}

/// <summary>
/// Die Designs, die Kev aus der Vorschau ausgesucht hat (22.12.2026, https://claude.ai/artifact/Vah2L2gooEVEZJo4Dyqobt).
/// Übertragen aus der <c>designs.js</c> der Vorschau, deshalb reine Funktionen der Zeit: t = Sekunde, d = Gesamtdauer.
/// </summary>
public static partial class ToastDesigns
{
    private const uint White = 0xFFFFFFFF;
    private const uint Glass = 0xEB0F0C13;

    public static IReadOnlyList<ToastDesign> All { get; } =
    [
        new("neon", Tr("Neon-Glas", "Neon glass"), Tr("Dunkles Glas mit leuchtendem Rand, wie deine Bibliothek.", "Dark glass with a glowing edge, like your library."), 350, 82, true, true, false, 90, 50, 1.4, 0.35, 60, Neon),
        new("bild", Tr("Vorschaubild", "Thumbnail"), Tr("Zeigt gleich ein Bild aus dem neuen Clip.", "Shows a picture from the new clip right away."), 380, 116, true, true, false, 160, 70, double.MaxValue, 0, 60, Picture),
        new("lade", Tr("Seiten-Lasche", "Side tab"), Tr("Eine Lasche klebt am Rand und schiebt sich raus.", "A tab sticks to the edge and slides out."), 250, 64, true, false, true, 0, 0, 0.45, 0.35, 60, Tab),
        new("klappe", Tr("Filmklappe", "Clapperboard"), Tr("Klappt zu, und Clippy ploppt auf der Tafel auf.", "Snaps shut, and Clippy pops up on the slate."), 150, 156, false, false, false, 0, 0, 1.45, 0.3, 60, Clapper),
        new("blende", Tr("Blende mit Haken", "Shutter with check mark"), Tr("Der Aufnahme-Punkt leuchtet, die Kamera-Blende geht zu und wieder auf, und dann steht da ein Haken.",
            "The recording dot lights up, the camera shutter closes and opens again, and then there's a check mark."), 132, 132, false, false, false, 0, 0, 1.1, 0.25, 60, IrisCheck),
        new("blendeclippy", Tr("Blende mit Clippy", "Shutter with Clippy"), Tr("Die Kamera-Blende geht zu und wieder auf, und Clippy springt über den Rand raus.",
            "The camera shutter closes and opens again, and Clippy jumps out over the edge."), 140, 150, false, false, false, 0, 0, 1.65, 0.25, 60, IrisWolf),
        new("glitch", "Glitch", Tr("Logo und Text zucken digital ins Bild.", "Logo and text twitch into view digitally."), 300, 88, true, false, false, 60, 0, 0.55, 0.3, 30, Glitch),
        new("klammer", Tr("Büroklammer", "Paper clip"), Tr("Clippys Klammer biegt sich zur Ablage auf, dann fällt der Download-Pfeil rein.",
            "Clippy's paper clip bends into a tray, then the download arrow drops in."), 104, 116, false, false, false, 0, 0, 2.1, 0.4, 60, Paperclip),
        new("miniwolf", Tr("Mini-Wolf", "Mini wolf"), Tr("Der Clippy-Kopf ploppt kurz auf und nickt.", "Clippy's head pops up briefly and nods."), 116, 116, false, false, false, 20, 20, 1.2, 0.25, 60, MiniWolf),
    ];

    /// <summary>Eingebautes Design oder eigenes GIF. Unbekannt (z.B. aus einer neueren Version, GIF gelöscht) = das erste.</summary>
    public static ToastDesign Find(string? id) =>
        All.Concat(Mic).Concat(MicParts).Concat(Start).FirstOrDefault(d => d.Id == id) ?? (ToastGifs.Load(id) is { } gif ? ToastGifs.Design(gif) : All[0]);

    // ---------- Bewegung ----------

    private const double Tau = Math.PI * 2;

    private static double Limit(double v, double min = 0, double max = 1) => Math.Max(min, Math.Min(max, v));

    /// <summary>Fortschritt 0…1 eines Abschnitts, der bei start beginnt und length dauert.</summary>
    private static double Part(double t, double start, double length) => Limit((t - start) / Math.Max(length, 0.001));

    private static double EaseOut(double x) => 1 - Math.Pow(1 - x, 3);

    private static double EaseIn(double x) => x * x * x;

    private static double Ease(double x) => x < 0.5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2;

    /// <summary>Schießt kurz übers Ziel hinaus und federt zurück.</summary>
    private static double Bounce(double x, double s) => 1 + (s + 1) * Math.Pow(x - 1, 3) + s * Math.Pow(x - 1, 2);

    private static double Mix(double a, double b, double k) => a + (b - a) * k;

    /// <summary>Rein, stehen, raus (0…1).</summary>
    private static double Envelope(double t, double d, double fadeIn, double fadeOut) =>
        Math.Min(EaseOut(Part(t, 0, fadeIn)), 1 - EaseIn(Part(t, d - fadeOut, fadeOut)));

    /// <summary>Zufall, der für dieselbe Zahl immer gleich ist.</summary>
    private static double Noise(double i)
    {
        var s = Math.Sin(i * 127.1 + 311.7) * 43758.5453;
        return s - Math.Floor(s);
    }

    /// <summary>Nicken, das ausklingt.</summary>
    private static double Nod(double k) => Math.Sin(k * Tau * 1.5) * (1 - k);

    private static uint Fade(uint color, double alpha) => (uint)Math.Round(Limit(alpha) * 255) << 24 | (color & 0xFFFFFF);

    private static void SlideIn(ToastCanvas c, ToastScene s, double k, double x, double y) =>
        c.Translate(s.SideX * (1 - k) * x, s.SideX != 0 ? 0 : s.SideY * (1 - k) * y);

    private static ToastPath Round(double x, double y, double w, double h, double r) => new ToastPath().Round(x, y, w, h, r);

    private static void Wolf(ToastCanvas c, ToastScene s, double x, double y, double size)
    {
        if (s.Wolf is not null)
        {
            c.Image(s.Wolf, x, y, size);
        }
    }

    // ---------- Designs ----------

    private static void Neon(ToastCanvas c, double t, double d, ToastScene s)
    {
        var e = Envelope(t, d, 0.45, 0.35);
        c.Alpha *= Limit(e * 1.6);
        SlideIn(c, s, e, 90, 50);
        using var body = Round(4, 4, 342, 74, 18);
        c.Shadow(20, Fade(s.A, 0.55), 0);
        c.Fill(body, Glass);
        c.NoShadow();
        using (var edge = Round(5, 5, 340, 72, 17))
        {
            c.Stroke(edge, Paint.Line(4, 0, 346, 0, s.B, s.A), 2);
        }

        var shine = Part(t, 0.3, 1.1);
        if (shine is > 0 and < 1)
        {
            var x = Mix(-90, 400, Ease(shine));
            c.Save();
            // Schräger Streifen, senkrecht zum Verlauf (100 breit, 30 tief)
            using (var strip = Band(x - 50, 0, x + 50, 30, 200))
            {
                c.Clip(strip);
                c.Fill(body, Paint.Line3(x - 50, 0, x + 50, 30, 0x00FFFFFF, 0x33FFFFFF, 0x00FFFFFF));
            }

            c.Restore();
        }

        c.At(44, 41, Bounce(Part(t, 0.12, 0.4), 2), 0, () => Wolf(c, s, 0, 0, 56));
        c.Text(s.Text, 82, s.Sub.Length > 0 ? 31 : 41, 20, 700, White, maxWidth: 250);
        c.Text(s.Sub, 82, 55, 15, 500, 0xB8FFFFFF, maxWidth: 250);
    }

    /// <summary>Der Streifen zwischen zwei Punkten, quer dazu so lang wie angegeben (in beide Richtungen).</summary>
    private static ToastPath Band(double x0, double y0, double x1, double y1, double length)
    {
        var l = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
        var nx = -(y1 - y0) / l * length;
        var ny = (x1 - x0) / l * length;
        return new ToastPath().Move(x0 + nx, y0 + ny).Line(x0 - nx, y0 - ny).Line(x1 - nx, y1 - ny).Line(x1 + nx, y1 + ny).Close();
    }

    private static void Picture(ToastCanvas c, double t, double d, ToastScene s)
    {
        var e = Envelope(t, d, 0.5, 0.35);
        c.Alpha *= Limit(e * 1.5);
        SlideIn(c, s, e, 160, 70);
        using (var body = Round(4, 4, 372, 108, 16))
        using (var edge = Round(4.75, 4.75, 370.5, 106.5, 15.25))
        {
            c.Shadow(18, 0x8C000000, 4);
            c.Fill(body, 0xE60F0C13);
            c.NoShadow();
            c.Stroke(edge, 0x29FFFFFF, 1.5);
        }

        using (var frame = Round(12, 12, 164, 92, 10))
        {
            if (s.Shot is not null)
            {
                c.FillImage(frame, s.Shot, 12, 12, 164, 92);
            }
            else
            {
                c.Fill(frame, Paint.Line(12, 12, 176, 104, s.B, s.A));
                Wolf(c, s, 94, 58, 64);
            }

            var flash = 1 - EaseOut(Part(t, 0.35, 0.5));
            if (t > 0.35 && flash > 0)
            {
                c.Fill(frame, Fade(White, flash));
            }
        }

        if (s.ClipLength.Length > 0)
        {
            var w = 18 + s.ClipLength.Length * 7;
            using var badge = Round(170 - w, 80, w, 20, 6);
            c.Fill(badge, 0xBF000000);
            c.Text(s.ClipLength, 170 - w / 2.0, 90.5, 13, 650, White, centered: true);
        }

        c.Text(s.Text, 192, s.Sub.Length > 0 ? 38 : 48, 19, 700, White, maxWidth: 172);
        c.Text(s.Sub, 192, 62, 14, 500, 0xB3FFFFFF, maxWidth: 172);
        using (var line = Round(192, 88, 166, 4, 2))
        {
            c.Fill(line, 0x29FFFFFF);
        }

        var left = 166 * (1 - Part(t, 0.4, d - 0.7));
        if (left > 0.5)
        {
            using var rest = Round(192, 88, left, 4, 2);
            c.Fill(rest, s.A);
        }
    }

    private static void Tab(ToastCanvas c, double t, double d, ToastScene s)
    {
        var k = Math.Min(Bounce(Part(t, 0, 0.45), 1.1), 1 - EaseIn(Part(t, d - 0.35, 0.35)));
        var right = s.SideX >= 0;
        var middle = s.SideX == 0;
        if (middle)
        {
            c.Translate(0, s.SideY * (1 - k) * 70);
        }
        else
        {
            c.Translate((right ? 1 : -1) * (1 - k) * 260, 0);
        }

        // Am Rand etwas breiter: beim Überschwingen wäre dort sonst kurz eine Lücke
        const double more = 14;
        using (var body = middle ? Round(0, 4, 250, 56, 14)
                   : right ? new ToastPath().Round(0, 4, 250 + more, 56, 16, 0, 0, 16)
                   : new ToastPath().Round(-more, 4, 250 + more, 56, 0, 16, 16, 0))
        {
            c.Shadow(16, 0x8C000000, 4);
            c.Fill(body, 0xF00F0C13);
            c.NoShadow();
        }

        if (!middle)
        {
            using var stripe = new ToastPath().Box(right ? 244 : -more, 4, 6 + more, 56);
            c.Fill(stripe, Paint.Line(0, 4, 0, 60, s.A, s.B));
        }

        Wolf(c, s, right ? 34 : 42, 32, 40);
        c.Text(s.Text, right ? 64 : 72, 32, 18, 700, White, maxWidth: 170);
    }

    private static void Clapper(ToastCanvas c, double t, double d, ToastScene s)
    {
        var hit = Part(t, 0.42, 0.12);
        var shake = Part(t, 0.54, 0.3);
        c.Alpha *= Envelope(t, d, 0.22, 0.3);
        c.Translate(0, 18 + Math.Sin(shake * Tau * 2) * 4 * (1 - shake));
        using (var board = Round(20, 56, 110, 72, 8))
        {
            c.Shadow(16, 0x8C000000, 4);
            c.Fill(board, 0xFF17141C);
            c.NoShadow();
            c.Stroke(board, 0xBFFFFFFF, 2);
        }

        c.Save();
        c.Translate(20, 57);
        c.Rotate(Mix(-0.55, 0, EaseIn(hit)));
        using (var bar = Round(0, -20, 110, 20, 4))
        {
            c.Fill(bar, 0xFF17141C);
            c.Save();
            c.Clip(bar);
            for (var i = -1; i < 6; i++)
            {
                using var stripe = new ToastPath().Move(i * 24, 0).Line(i * 24 + 12, 0).Line(i * 24 + 24, -20).Line(i * 24 + 12, -20).Close();
                c.Fill(stripe, White);
            }

            c.Restore();
            c.Stroke(bar, 0xBFFFFFFF, 2);
        }

        c.Restore();
        var spark = Part(t, 0.54, 0.35);
        if (spark is > 0 and < 1)
        {
            for (var i = 0; i < 5; i++)
            {
                var g = -1.2 + i * 0.45;
                var far = 8 + 14 * EaseOut(spark);
                using var ray = new ToastPath().Move(130 + Math.Cos(g) * 6, 44 + Math.Sin(g) * 6).Line(130 + Math.Cos(g) * far, 44 + Math.Sin(g) * far);
                c.Stroke(ray, Fade(s.A, 1 - spark), 4, round: true);
            }
        }

        if (t <= 0.5)
        {
            return;
        }

        var pop = Bounce(Part(t, 0.5, 0.32), 1.5);
        using (var inner = Round(22, 58, 106, 68, 6))
        {
            c.Glow(inner, 75, 92, 56, Fade(s.A, 0.75 * Limit(pop)), Fade(s.A, 0));
        }

        c.At(75, 93, Limit(pop, 0, 1.25), Nod(Part(t, 0.85, 0.6)) * 0.12, () => Wolf(c, s, 0, 0, 64));
    }

    private static void IrisCheck(ToastCanvas c, double t, double d, ToastScene s) => Iris(c, t, d, s, 66, 66, () =>
    {
        if (t <= IrisShut)
        {
            using var dot = new ToastPath().Circle(0, 0, 11);
            c.Shadow(14, 0xFFFF2F3F, 0);
            c.Fill(dot, 0xFFFF2F3F);
            c.NoShadow();
            return;
        }

        Check(c, 0, 1, 44, EaseOut(Part(t, 0.72, 0.34)), White, 8);
        LensShine(c);
    });

    private static void IrisWolf(ToastCanvas c, double t, double d, ToastScene s) => Iris(c, t, d, s, 70, 78, () => { }, () =>
    {
        if (t <= 0.6)
        {
            return;
        }

        // Oben guckt er über den Rand raus, unten bleibt er hinter dem Ring
        c.Save();
        using (var window = new ToastPath().Move(-76, -96).Line(76, -96).Line(76, 0))
        {
            for (var i = 0; i <= 48; i++)
            {
                var g = i / 48.0 * Math.PI;
                window.Line(Math.Cos(g) * 51, Math.Sin(g) * 51);
            }

            c.Clip(window.Line(-76, 0).Close());
        }

        var pop = Bounce(Part(t, 0.6, 0.42), 1.8);
        var before = c.Alpha;
        c.Alpha *= Part(t, 0.6, 0.1);
        c.At(0, -4 + (1 - pop) * 44, Mix(0.7, 1, Limit(pop, 0, 1.15)), Nod(Part(t, 1, 0.6)) * 0.1, () => Wolf(c, s, 0, 0, 96));
        c.Alpha = before;
        c.Restore();
        c.Save();
        using (var lower = new ToastPath().Box(-76, 0, 152, 76))
        {
            c.Clip(lower);
        }

        IrisRing(c, t, s);
        c.Restore();
    });

    /// <summary>In dieser Sekunde ist die Blende ganz zu, danach sieht man das neue Motiv.</summary>
    private const double IrisShut = 0.46;

    /// <summary>Kamera-Blende: Gehäuse, Motiv, sieben Lamellen, Ring.</summary>
    /// <param name="inside">Motiv in der Mitte, hinter den Lamellen.</param>
    /// <param name="front">Kommt zum Schluss über alles.</param>
    private static void Iris(ToastCanvas c, double t, double d, ToastScene s, double x, double y, Action inside, Action? front = null)
    {
        var e = Envelope(t, d, 0.2, 0.25);
        var open = t > IrisShut;
        var close = Math.Min(Ease(Part(t, 0.16, 0.26)), 1 - Ease(Part(t, 0.5, 0.4)));
        var r = Mix(open ? 49 : 36, 1.5, close);
        var turn = close * 1.15 + (open ? 0.25 : 0);
        c.Alpha *= e;
        c.At(x, y, Mix(0.85, 1, e) * (1 - 0.05 * Math.Sin(Part(t, 0.38, 0.2) * Math.PI)), 0, () =>
        {
            using (var body = new ToastPath().Circle(0, 0, 54))
            {
                c.Shadow(16, 0x8C000000, 4);
                c.Fill(body, 0xFF131017);
                c.NoShadow();
            }

            c.Save();
            using (var hole = new ToastPath().Circle(0, 0, 51))
            {
                // Der Rand liegt unter dem hellen Ring
                c.Clip(hole);
                c.Fill(hole, 0xFF0D0B11);
                c.Glow(hole, -6, -9, 56, 0xFF292231, 0xFF0D0B11);
                inside();
                for (var i = 0; i < 7; i++)
                {
                    var g = i * Tau / 7 + turn;
                    var g2 = g + Tau / 7;
                    var (x0, y0) = (Math.Cos(g) * r, Math.Sin(g) * r);
                    var (x1, y1) = (Math.Cos(g2) * r, Math.Sin(g2) * r);
                    var (x2, y2) = (x0 + Math.Cos(g + 0.9) * 90, y0 + Math.Sin(g + 0.9) * 90);
                    using var blade = new ToastPath().Move(x0, y0).Line(x1, y1)
                        .Line(x1 + Math.Cos(g2 + 0.9) * 90, y1 + Math.Sin(g2 + 0.9) * 90).Line(x2, y2).Close();
                    c.Fill(blade, Metal(0.18 + 0.14 * (0.5 + 0.5 * Math.Cos(g + 2.4))));
                    c.Stroke(blade, 0xB3000000, 1);

                    // Lichtkante
                    using var edge = new ToastPath().Move(x0, y0).Line(x2, y2);
                    c.Stroke(edge, 0x29FFFFFF, 0.8);
                }
            }

            c.Restore();
            IrisRing(c, t, s);
            front?.Invoke();
        });
    }

    /// <summary>Heller Ring, um den nach dem Auslösen die Akzentfarbe läuft.</summary>
    private static void IrisRing(ToastCanvas c, double t, ToastScene s)
    {
        using (var ring = new ToastPath().Circle(0, 0, 52))
        {
            c.Stroke(ring, Paint.Line(-50, -50, 50, 50, 0xFFE9E6EE, 0xFF5B5563), 5);
        }

        var run = EaseOut(Part(t, IrisShut, 0.5));
        if (run <= 0)
        {
            return;
        }

        using var part = new ToastPath();
        var steps = Math.Max(1, (int)Math.Ceiling(96 * run));
        for (var i = 0; i <= steps; i++)
        {
            var g = -Math.PI / 2 + Tau * run * i / steps;
            var (px, py) = (Math.Cos(g) * 52, Math.Sin(g) * 52);
            _ = i == 0 ? part.Move(px, py) : part.Line(px, py);
        }

        c.Stroke(run >= 1 ? part.Close() : part, Paint.Line(-55, 0, 55, 0, s.B, s.A), 5, round: true);
    }

    /// <summary>Spiegelung oben links auf der Linse.</summary>
    private static void LensShine(ToastCanvas c)
    {
        c.Save();
        c.Translate(-8, -22);
        c.Rotate(-0.35);
        c.Scale(1, 0.61);
        using (var spot = new ToastPath().Circle(0, 0, 36))
        {
            c.Fill(spot, Paint.Line(-12, -40, 12, 40, 0x40FFFFFF, 0x00FFFFFF));
        }

        c.Restore();
    }

    /// <summary>Häkchen, k = wie weit es schon gezeichnet ist (0…1).</summary>
    private static void Check(ToastCanvas c, double x, double y, double size, double k, uint color, double width)
    {
        if (k <= 0)
        {
            return;
        }

        var a = Part(k, 0, 0.38);
        var b = Part(k, 0.38, 0.62);
        using var tick = new ToastPath().Move(x - 0.5 * size, y + 0.02 * size).Line(x + Mix(-0.5, -0.14, a) * size, y + Mix(0.02, 0.38, a) * size);
        if (b > 0)
        {
            tick.Line(x + Mix(-0.14, 0.52, b) * size, y + Mix(0.38, -0.36, b) * size);
        }

        c.Stroke(tick, color, width, round: true);
    }

    /// <summary>Kühles Grau mit einem Hauch Violett (hsl 265°, 9 %).</summary>
    private static uint Metal(double light)
    {
        var c = 0.09 * light;
        uint Channel(double v) => (uint)Math.Round(Limit(v) * 255);
        return 0xFF000000 | Channel(light - c * 0.17) << 16 | Channel(light - c) << 8 | Channel(light + c);
    }

    private static void Glitch(ToastCanvas c, double t, double d, ToastScene s)
    {
        var near = Math.Max(1 - Part(t, 0.05, 0.5), Part(t, d - 0.3, 0.3));
        var f = Math.Floor(t * 20);
        c.Alpha *= Envelope(t, d, 0.06, 0.08);
        void Body(uint color, bool wolf)
        {
            // Schatten nur unter dem Hauptbild, die farbigen Ränder liegen direkt daneben
            c.Shadow(8, wolf ? 0xE6000000 : 0, 1);
            if (wolf)
            {
                Wolf(c, s, 44, 44, 66);
            }

            c.Text(s.Text, 86, 45, 25, 800, color, maxWidth: 208);
        }

        if (near <= 0.02)
        {
            // Steht still: am Stück zeichnen
            Body(White, true);
            c.NoShadow();
            return;
        }

        for (var i = 0; i < 8; i++)
        {
            c.Save();
            using (var strip = new ToastPath().Box(-60, i * 11, 420, 11.3))
            {
                c.Clip(strip);
            }

            c.Translate(near * (Noise(f * 9 + i) - 0.5) * 70, 0);
            c.Save();
            c.Translate(-5 * near - 1, 0);
            Body(s.B, false);
            c.Translate(10 * near + 2, 0);
            Body(s.A, false);
            c.Restore();
            Body(White, true);
            c.Restore();
        }

        c.NoShadow();
        for (var i = 0; i < 5 * near; i++)
        {
            using var bit = new ToastPath().Box(Noise(f + i * 3) * 250, Noise(f * 5 + i) * 84, Math.Max(1, 60 * Noise(f + i)), 4);
            c.Fill(bit, i % 2 == 1 ? s.A : s.B);
        }
    }

    /// <summary>
    /// Die Klammer zeichnet sich, dieselbe Linie biegt sich zur Ablage auf, dann der Pfeil wie bei einem Download: fällt rein,
    /// rutscht unten durch und kommt von oben nochmal (Kev, 22.12.2026).
    /// </summary>
    private static void Paperclip(ToastCanvas c, double t, double d, ToastScene s)
    {
        // Bei kurzer Dauer läuft alles schneller, damit man das Ende noch sieht
        var speed = Math.Max(1, 2.65 / d);
        t *= speed;
        d *= speed;
        var bend = Ease(Part(t, 0.66, 0.4));
        var swing = Part(t, 0.5, 0.26);
        var press = Math.Sin(Part(t, 1.84, 0.22) * Math.PI) * 0.09;
        var gone = Part(t, d - 0.38, 0.38);
        var size = (1 - press) * (gone < 0.35 ? 1 + 0.12 * EaseOut(gone / 0.35) : 1.12 * (1 - EaseIn((gone - 0.35) / 0.65)));
        c.Alpha *= 1 - Part(gone, 0.75, 0.25);
        c.At(52, 58, size, Mix(-0.22, 0, bend) + 0.1 * Math.Sin(swing * Tau) * (1 - swing), () =>
        {
            using (var line = Morph(ClipShape, TrayShape, bend, Ease(Part(t, 0, 0.56))))
            {
                Glowing(c, s, line, -46, 46);
            }

            if (t > 0.98)
            {
                Arrow(c, t, s);
            }
        });
    }

    private static void Arrow(ToastCanvas c, double t, ToastScene s)
    {
        const double again = 1.54;
        var (y, alpha) = t < again
            ? (Mix(-30, 0, EaseIn(Part(t, 0.98, 0.26))) + 62 * EaseIn(Part(t, 1.3, again - 1.3)), Part(t, 0.98, 0.1))
            : (Mix(-30, 0, EaseIn(Part(t, again, 0.3))) - 5 * Math.Sin(Part(t, 1.84, 0.24) * Math.PI), Part(t, again, 0.12));
        var before = c.Alpha;
        c.Alpha *= alpha;
        c.Save();
        using (var above = new ToastPath().Box(-60, -90, 120, 114))
        {
            // Rutscht hinter den Boden der Ablage
            c.Clip(above);
        }

        using (var arrow = new ToastPath().Move(-13, y - 6).Line(0, y + 7).Line(13, y - 6).Move(0, y - 34).Line(0, y + 6))
        {
            Glowing(c, s, arrow, -34, 20);
        }

        c.Restore();
        c.Alpha = before;
    }

    /// <summary>Leuchtende Linie mit dunklem Rand, damit man sie auf jedem Spiel sieht.</summary>
    private static void Glowing(ToastCanvas c, ToastScene s, ToastPath path, double top, double bottom)
    {
        c.Stroke(path, 0xBF0A080E, 11, round: true);
        c.Shadow(14, s.A, 0);
        c.Stroke(path, Paint.Line(0, top, 0, bottom, White, s.A), 5.5, round: true);
        c.NoShadow();
    }

    private const int LinePoints = 180;

    /// <summary>Zwischenform zweier Linien (k = 0…1), gezeichnet bis zum Anteil <paramref name="drawn"/>.</summary>
    private static ToastPath Morph((double X, double Y)[] a, (double X, double Y)[] b, double k, double drawn)
    {
        var path = new ToastPath();
        var last = (int)Math.Round(drawn * (LinePoints - 1));
        for (var i = 0; i <= last && last > 0; i++)
        {
            var (x, y) = (Mix(a[i].X, b[i].X, k), Mix(a[i].Y, b[i].Y, k));
            _ = i == 0 ? path.Move(x, y) : path.Line(x, y);
        }

        return path;
    }

    /// <summary>Clippys Büroklammer in einem Strich.</summary>
    private static readonly (double X, double Y)[] ClipShape = Trace(
        [(17, -20), (17, 22), .. Arc(0, 22, 17, 0, Math.PI), (-17, -26), .. Arc(-3, -26, 14, Math.PI, Tau), (11, 18), .. Arc(1, 18, 10, 0, Math.PI), (-9, -16)]);

    /// <summary>Ablage: unten rund, oben offen.</summary>
    private static readonly (double X, double Y)[] TrayShape = Trace(
        [(30, 4), .. Arc(22, 22, 8, 0, Math.PI / 2), .. Arc(-22, 22, 8, Math.PI / 2, Math.PI), (-30, 4)]);

    private static IEnumerable<(double X, double Y)> Arc(double x, double y, double r, double start, double end) =>
        Enumerable.Range(0, 25).Select(i => Mix(start, end, i / 24.0)).Select(g => (x + Math.Cos(g) * r, y + Math.Sin(g) * r));

    /// <summary>Linie in gleich weit entfernte Punkte teilen, damit sich zwei Formen Punkt für Punkt mischen lassen.</summary>
    private static (double X, double Y)[] Trace((double X, double Y)[] corners)
    {
        var at = new double[corners.Length];
        for (var i = 1; i < corners.Length; i++)
        {
            at[i] = at[i - 1] + Math.Sqrt(Math.Pow(corners[i].X - corners[i - 1].X, 2) + Math.Pow(corners[i].Y - corners[i - 1].Y, 2));
        }

        var points = new (double X, double Y)[LinePoints];
        var j = 0;
        for (var i = 0; i < LinePoints; i++)
        {
            var target = at[^1] * i / (LinePoints - 1);
            while (j < corners.Length - 2 && at[j + 1] < target)
            {
                j++;
            }

            var k = Part(target, at[j], at[j + 1] - at[j]);
            points[i] = (Mix(corners[j].X, corners[j + 1].X, k), Mix(corners[j].Y, corners[j + 1].Y, k));
        }

        return points;
    }

    private static void MiniWolf(ToastCanvas c, double t, double d, ToastScene s)
    {
        var pop = Bounce(Part(t, 0, 0.4), 2.4) * (1 - EaseIn(Part(t, d - 0.25, 0.25)));
        c.Shadow(14, 0x8C000000, 4);
        c.At(58, 60, Limit(pop, 0, 1.3), Nod(Part(t, 0.5, 0.7)) * 0.16, () => Wolf(c, s, 0, 0, 96));
        c.NoShadow();
    }
}
