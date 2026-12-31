namespace ClipManager.Core.Toast;

/// <summary>
/// Designs für „Recording: Spiel“ (Kev, 22.12.2026: 1, 2, 3, 7, 8 und 15 aus https://claude.ai/artifact/BgqcQ8dJqHzS1p14xdAYcY).
/// Übertragen aus <c>rec.js</c>/<c>rec2.js</c> der Vorschau. <see cref="ToastScene.Text"/> = „Recording“, <see cref="ToastScene.Sub"/> = Spiel.
/// Die zehn vom 23.12.2026 stehen in <c>ToastDesigns.Start2.cs</c>, die zwei in Spielfarben in <c>ToastDesigns.Start3.cs</c>.
/// Kasten, Schriftfarbe und Punkt sind einstellbar (<see cref="ToastBox"/>). Die Kästen sind so breit wie der Text.
/// </summary>
public static partial class ToastDesigns
{
    /// <summary>Rot wie ein Aufnahme-Punkt.</summary>
    public const string StartColor = "#FF2F3F";

    public const string StartColor2 = "#FF7A4D";

    /// <summary>Kürzeste Dauer in Sekunden, damit man den Namen noch lesen kann.</summary>
    public const double StartShortest = 2;

    public static IReadOnlyList<ToastDesign> Start { get; } =
    [
        new("recneon", Tr("Neon-Glas", "Neon glass"), Tr("Dunkles Glas mit leuchtendem Rand und pulsierendem Punkt.",
            "Dark glass with a glowing edge and a pulsing dot."), 420, 66, true, true, false, 90, 50, PulseEnd, 0.35, 60, RecNeon),
        new("recpille", Tr("Punkt klappt auf", "Dot unfolds"), Tr("Erst nur der Punkt, dann zieht er sich zur Pille auf und am Ende wieder zu.",
            "Just the dot at first, then it stretches into a pill and closes again at the end."), 410, 60, true, true, false, 0, 0, PulseEnd, 0.75, 60, RecPill),
        new("reclasche", Tr("Seiten-Lasche", "Side tab"), Tr("Schiebt sich vom Bildschirmrand rein.", "Slides in from the edge of the screen."), 410, 60, true, true, true, 0, 0, PulseEnd, 0.35, 60, RecTab),
        new("recgleiten", Tr("Gleitet rein", "Glides in"), Tr("Banner in den Farben des Spiels: schnell da, bremst ganz weich ab.",
            "Banner in the game's colors: in fast, slows down softly."), 410, 60, true, true, true, 0, 0, PulseEnd, 0.38, 60, RecGlide),
        new("recfarbe", Tr("Farbe zuerst", "Color first"), Tr("Ein Streifen in der Spielfarbe schießt vor, das Banner zieht hinterher.",
            "A streak in the game's color shoots ahead, the banner follows."), 422, 60, true, true, true, 0, 0, PulseEnd, 0.38, 60, RecColorFirst),
        new("recwolf", Tr("Mini-Wolf", "Mini wolf"), Tr("Clippy ploppt rein und sagt, was er aufnimmt.", "Clippy pops in and says what it's recording."), 480, 112, true, true, false, 0, 0, PulseEnd, 0.25, 60, RecWolf),
        new("recglitch", "Glitch", Tr("Zuckt ins Bild wie eine alte Kassette, dann steht der Name da.",
            "Twitches into view like an old tape, then the name appears."), 430, 70, true, true, false, 40, 0, 1.8, 0.3, 30, RecGlitch),
        new("recmodul", Tr("Spielmodul", "Cartridge"), Tr("Clippys Spielmodul rutscht in die Konsole, klick, Lampe an.",
            "Clippy's cartridge slides into the console, click, light on."), 260, 158, true, true, false, 0, 40, 1.2, 0.28, 60, RecCartridge),
        new("reclinie", Tr("Linie", "Line"), Tr("Ein feiner Strich zieht sich auf, der Name steigt dahinter hoch.",
            "A fine line draws itself, the name rises up behind it."), 364, 96, true, true, false, 0, 0, 1.15, 0.7, 60, RecLine),
        new("recring", "Ring", Tr("Ein dünner Ring zeichnet sich um den Aufnahmepunkt und läuft leise ab.",
            "A thin ring draws itself around the recording dot and quietly runs down."), 380, 78, true, true, false, 0, 0, double.MaxValue, 0, 60, RecRing),
        new("reckante", Tr("Kante", "Edge"), Tr("Eine schmale Farbkante wächst hoch, die Schrift gleitet dahinter hervor.",
            "A narrow colored edge grows upward, the text glides out from behind it."), 360, 78, true, true, false, 0, 0, 1, 0.6, 60, RecEdge),
        new("rectippen", Tr("Tippen", "Typing"), Tr("Ein Cursor tippt den Namen und löscht ihn am Ende wieder.",
            "A cursor types the name and deletes it again at the end."), 380, 78, true, true, false, 0, 0, double.MaxValue, 0, 30, RecTyping),
        new("recwechsel", Tr("Wechsel", "Switch"), Tr("Eine Zeile: „Recording“ rollt weg und wird zum Namen.",
            "One line: “Recording” rolls away and turns into the name."), 364, 60, true, true, false, 0, 0, 2.15, 0.55, 60, RecSwap),
        new("reckontur", Tr("Kontur", "Outline"), Tr("Die Umrisse der Buchstaben zeichnen sich, dann füllen sie sich.",
            "The outlines of the letters draw themselves, then they fill in."), 390, 90, true, true, false, 0, 0, 1.35, 0.65, 60, RecOutline),
        new("recstaub", Tr("Feiner Staub", "Fine dust"), Tr("Feine Punkte setzen sich zum Namen und wehen am Ende leise davon.",
            "Fine dots settle into the name and quietly drift away at the end."), 390, 88, true, true, false, 30, 10, 1.3, 1.15, 60, RecDust),
        new("reclicht", Tr("Lichtstreif", "Light streak"), Tr("Ein Lichtschein wandert durch und lässt nur die Schrift zurück.",
            "A gleam of light passes through and leaves only the text behind."), 390, 86, true, true, false, 0, 0, 1.15, 0.75, 60, RecLight),
        new("recsturm", Tr("Partikelsturm", "Particle storm"), Tr("Hunderte Lichtpunkte wirbeln rein und bauen den Namen, am Ende weht der Wind ihn weg.",
            "Hundreds of light dots whirl in and build the name, at the end the wind blows it away."), 460, 120, true, true, false, 130, 60, 1.7, 0.85, 60, RecStorm),
        new("recfinale", "Finale", Tr("Wie im E-Sport-Finale: Streifen peitschen rein, jeder Buchstabe schlägt einzeln ein.",
            "Like an esports final: streaks whip in, every letter lands one by one."), 500, 128, true, true, false, 60, 20, 2.05, 0.45, 60, RecFinal),
    ];

    /// <summary>Deckkraft des Kastens, die das Design selbst vorsieht (0…1).</summary>
    public static double StartBoxOpacity(string design) => design switch
    {
        "recwolf" or "recmodul" or "recfinale" or "recgleiten" or "recfarbe" => 1,
        "recneon" or "recpille" or "reclasche" => 0.94,
        _ => 0,
    };

    /// <summary>Kantenlänge des Spiel-Logos in diesem Design, passend zur Schrift. 0 = das Design zeigt keins.</summary>
    public static double StartLogoSide(string design) => design switch
    {
        "recmodul" => 21,
        "recpille" or "reclasche" or "recwolf" => 25,
        "recgleiten" or "recfarbe" => 26,
        "recneon" => 26,
        "recglitch" or "recring" or "reckante" or "rectippen" or "recwechsel" => 30,
        "reclinie" or "recstaub" or "reclicht" => 34,
        "reckontur" => 38,
        "recsturm" or "recfinale" => 46,
        _ => 0,
    };

    private const uint RecDark = 0xFF0F0C13, RecInk = 0xFF1B1722;

    // ---------- Kasten, Zeile, Punkt ----------

    /// <summary>Farbe und Deckkraft des Kastens, dazu eine Schriftfarbe, die man darauf lesen kann.</summary>
    /// <param name="Loose">Kasten so durchsichtig, dass die Schrift einen eigenen Schatten braucht.</param>
    /// <param name="Logo">Logo des Spiels, steht vor dem Namen. null = keins da oder ausgeschaltet.</param>
    /// <param name="Side">So groß ist das Logo.</param>
    private readonly record struct RecLook(uint Fill, double Opacity, uint Text, bool Loose, bool Dot, ToastImage? Logo, double Side)
    {
        public uint Paint => Fade(Fill, Opacity);

        /// <summary>So weit rückt der Name wegen des Logos nach rechts.</summary>
        public double Gap => Logo is null ? 0 : Side * 1.3;
    }

    private static RecLook Look(ToastScene s, string design, uint fill = RecDark)
    {
        var color = s.Box.Color ?? fill;
        var opacity = s.Box.BoxOpacity ?? StartBoxOpacity(design);
        var loose = opacity < 0.5;
        var bright = (0.299 * (color >> 16 & 255) + 0.587 * (color >> 8 & 255) + 0.114 * (color & 255)) / 255;
        return new RecLook(color, opacity, s.Box.TextColor ?? (!loose && bright > 0.58 ? RecInk : White), loose, s.Box.Dot,
            s.Sub.Length > 0 ? s.Logo : null, StartLogoSide(design));
    }

    private static void RecBody(ToastCanvas c, RecLook look, ToastPath path, double blur, uint shadow, double y)
    {
        if (look.Opacity <= 0)
        {
            return;
        }

        c.Shadow(blur, Fade(shadow, (shadow >> 24) / 255.0 * look.Opacity), y);
        c.Fill(path, look.Paint);
        c.NoShadow();
    }

    /// <summary>Logo des Spiels, linker Rand auf x, senkrecht mittig auf y. Ohne Kasten dahinter mit weichem Schatten wie die Schrift.</summary>
    private static void Logo(ToastCanvas c, RecLook look, double x, double y)
    {
        if (look.Logo is null)
        {
            return;
        }

        if (look.Loose)
        {
            c.Shadow(9, 0xD0000000, 1);
        }

        c.Image(look.Logo, x + look.Side / 2, y, look.Side);
        c.NoShadow();
    }

    private static string Before(ToastScene s) => s.Text.Length > 0 ? s.Text + ": " : "";

    /// <summary>Breite von „Recording: Spiel“ samt Logo, höchstens <paramref name="max"/>.</summary>
    private static double LineWidth(ToastCanvas c, ToastScene s, RecLook look, double size, double max) =>
        Math.Min(max, c.TextWidth(Before(s), size, 500) + look.Gap + c.TextWidth(s.Sub, size, 700) + 1);

    private static void Line(ToastCanvas c, ToastScene s, RecLook look, double x, double y, double size, double max, uint? color = null)
    {
        max -= look.Gap;
        // Zu lang: erst beides gleich verkleinern, dann abschneiden. Ein langes eigenes Wort lässt dem Spiel mindestens 40 % der Zeile
        var (word, game) = (c.TextWidth(Before(s), size, 500), c.TextWidth(s.Sub, size, 700));
        var fit = Math.Clamp((max - 1) / Math.Max(1, word + game), 0.7, 1);
        if (fit < 1)
        {
            // Neu messen: Schrift wird nicht in jeder Größe genau gleich breit
            size *= fit;
            (word, game) = (c.TextWidth(Before(s), size, 500), c.TextWidth(s.Sub, size, 700));
        }

        word = Math.Min(word, Math.Max(max * 0.6, max - 1 - game));
        var ink = color ?? look.Text;
        if (color is null)
        {
            Logo(c, look, x + word, y);
        }

        if (look.Loose && color is null)
        {
            c.Shadow(7, 0xF2000000, 1);
        }

        c.Text(Before(s), x, y, size, 500, color ?? Fade(ink, 0.8), maxWidth: word + 4);
        c.Text(s.Sub, x + word + look.Gap, y, size, 700, ink, maxWidth: max - word + 4);
        c.NoShadow();
    }

    /// <summary>So lange pulsiert der Punkt (zweimal), danach steht das Bild und kostet nichts mehr.</summary>
    private const double PulseEnd = 2.23;

    private static void RecDot(ToastCanvas c, RecLook look, double x, double y, double r, double t, uint color)
    {
        if (!look.Dot || r <= 0)
        {
            return;
        }

        if (t < PulseEnd - 0.01)
        {
            var p = t * 0.9 % 1;
            using var wave = new ToastPath().Circle(x, y, r * (1 + 1.1 * EaseOut(p)));
            c.Fill(wave, Fade(color, 0.38 * (1 - p)));
        }

        using var dot = new ToastPath().Circle(x, y, r);
        c.Shadow(12, color, 0);
        c.Fill(dot, color);
        c.NoShadow();
    }

    // ---------- Designs ----------

    private static void RecNeon(ToastCanvas c, double t, double d, ToastScene s)
    {
        var look = Look(s, "recneon");
        var text = look.Dot ? 54 : 25;
        var line = LineWidth(c, s, look, 20, 420 - text - 21);
        var w = line + text + 21;
        var x = (420 - w) * s.AlignX;
        var e = Envelope(t, d, 0.45, 0.35);
        c.Alpha *= Limit(e * 1.6);
        SlideIn(c, s, e, 90, 50);
        using (var body = Round(x + 4, 6, w - 8, 54, 17))
        {
            RecBody(c, look, body, 18, Fade(s.A, 0.55), 0);
        }

        using (var edge = Round(x + 5, 7, w - 10, 52, 16))
        {
            c.Stroke(edge, Paint.Line(x, 0, x + w, 0, s.B, s.A), 2);
        }

        RecDot(c, look, x + 32, 33, 8 * Bounce(Part(t, 0.15, 0.4), 2.4), t, s.A);
        Line(c, s, look, x + text, 33, 20, line);
    }

    private static void RecPill(ToastCanvas c, double t, double d, ToastScene s)
    {
        var look = Look(s, "recpille");
        var text = look.Dot ? 46 : 22;
        var line = LineWidth(c, s, look, 19, 410 - text - 22);
        var open = Math.Min(Ease(Part(t, 0.42, 0.45)), 1 - Ease(Part(t, d - 0.75, 0.4)));
        var w = Mix(48, line + text + 22, open);
        var x = (410 - w) * s.AlignX;
        var size = Bounce(Part(t, 0, 0.32), 2.2) * (1 - EaseIn(Part(t, d - 0.3, 0.3)));
        var middle = Mix(24, w * s.AlignX, open);
        c.At(x + middle, 30, size, 0, () =>
        {
            c.Translate(-x - middle, -30);
            using var pill = Round(x, 6, w, 48, 24);
            RecBody(c, look, pill, 16, 0x8C000000, 4);
            var before = c.Alpha;
            c.Alpha *= Part(open, 0.35, 0.5);
            c.Save();
            c.Clip(pill);
            Line(c, s, look, x + text, 30, 19, line);
            c.Restore();
            c.Alpha = before;
            RecDot(c, look, x + 24, 30, 8.5, t, s.A);
        });
    }

    private static void RecTab(ToastCanvas c, double t, double d, ToastScene s)
    {
        var look = Look(s, "reclasche");
        var pad = look.Dot ? 48 : 22;
        var line = LineWidth(c, s, look, 18, 410 - pad - 28);
        var w = line + pad + 28;
        var k = Math.Min(Bounce(Part(t, 0, 0.45), 1.1), 1 - EaseIn(Part(t, d - 0.35, 0.35)));
        var (right, middle) = (s.SideX > 0, s.SideX == 0);
        var x = middle ? (410 - w) / 2 : right ? 410 - w : 0;
        c.Translate(middle ? 0 : (right ? 1 : -1) * (1 - k) * (w + 20), middle ? s.SideY * (1 - k) * 80 : 0);

        // Am Rand etwas breiter: beim Überschwingen wäre dort sonst kurz eine Lücke
        const double more = 14;
        using (var body = middle ? Round(x, 4, w, 52, 14)
                   : right ? new ToastPath().Round(x, 4, w + more, 52, 16, 0, 0, 16)
                   : new ToastPath().Round(-more, 4, w + more, 52, 0, 16, 16, 0))
        {
            RecBody(c, look, body, 16, 0x8C000000, 4);
        }

        if (!middle)
        {
            using var stripe = new ToastPath().Box(right ? 404 : -more, 4, 6 + more, 52);
            c.Fill(stripe, Paint.Line(0, 4, 0, 56, s.A, s.B));
        }

        var shift = !middle && !right ? 8 : 0;
        RecDot(c, look, x + 28 + shift, 30, 7.5, t, s.A);
        Line(c, s, look, x + pad + shift, 30, 18, line);
    }

    private static void RecWolf(ToastCanvas c, double t, double d, ToastScene s)
    {
        var look = Look(s, "recwolf", White);
        var pad = look.Dot ? 43 : 21;
        var line = LineWidth(c, s, look, 18, 376 - pad - 16);
        var w = line + pad + 16;
        var x = (480 - w - 104) * s.AlignX;
        var stay = 1 - EaseIn(Part(t, d - 0.25, 0.25));
        var pop = Limit(Bounce(Part(t, 0, 0.4), 2.2) * stay, 0, 1.3);
        var nod = Part(t, 0.95, 0.7);
        c.Shadow(14, 0x8C000000, 4);
        c.At(x + w + 56, 58, pop, Math.Sin(nod * Tau * 2) * 0.1 * (1 - nod), () => Wolf(c, s, 0, 0, 96));
        c.NoShadow();
        if (t <= 0.38)
        {
            return;
        }

        // Die Blase wächst aus ihrer Spitze heraus
        c.At(x + w + 12, 60, Limit(Bounce(Part(t, 0.38, 0.35), 1.5) * stay, 0, 1.2), 0, () =>
        {
            c.Translate(-x - w - 12, -60);
            // Ein Umriss samt Spitze: Bei einem durchsichtigen Kasten sähe man sonst, wo sich beide überlappen
            using (var bubble = Bubble(x + 4, 14, w - 4, 48, 17, x + w + 12, 74))
            {
                RecBody(c, look, bubble, 10, 0x8C000000, 4);
            }

            RecDot(c, look, x + 26, 38, 7, t, s.A);
            Line(c, s, look, x + pad, 38, 18, line);
        });
    }

    /// <summary>Sprechblase in einem Strich, Spitze unten rechts.</summary>
    private static ToastPath Bubble(double x, double y, double w, double h, double r, double tipX, double tipY)
    {
        var (right, bottom) = (x + w, y + h);
        (double, double)[] points =
        [
            .. Arc(x + r, y + r, r, Math.PI, Math.PI * 1.5), .. Arc(right - r, y + r, r, Math.PI * 1.5, Tau),
            (right, bottom - 18), (tipX, tipY), (right - 24, bottom), .. Arc(x + r, bottom - r, r, Math.PI / 2, Math.PI),
        ];
        return Polyline(points).Close();
    }

    private static void RecGlitch(ToastCanvas c, double t, double d, ToastScene s)
    {
        var look = Look(s, "recglitch");
        var pad = look.Dot ? 40 : 14;
        var line = LineWidth(c, s, look, 24, 420 - pad - 14);
        var w = line + pad + 14;
        var x = (430 - w) * s.AlignX;
        var near = Math.Max(Math.Max(1 - Part(t, 0.05, 0.5), Part(t, d - 0.3, 0.3)), t is > 1.6 and < 1.8 ? 0.4 : 0);
        var f = Math.Floor(t * 20);
        c.Alpha *= Envelope(t, d, 0.06, 0.08);
        void Body(uint? color)
        {
            if (color is null)
            {
                using var box = Round(x, 8, w, 54, 8);
                RecBody(c, look, box, 0, 0, 0);
            }

            if (look.Dot)
            {
                using var dot = new ToastPath().Circle(x + 23, 35, 9);
                c.Fill(dot, color ?? s.A);
            }

            Line(c, s, look, x + pad, 35, 24, line, color);
        }

        if (near <= 0.02)
        {
            // Steht still: am Stück zeichnen
            Body(null);
            return;
        }

        for (var i = 0; i < 7; i++)
        {
            c.Save();
            using (var strip = new ToastPath().Box(-60, i * 10, 550, 10.3))
            {
                c.Clip(strip);
            }

            c.Translate(near * (Noise(f * 9 + i) - 0.5) * 70, 0);
            Body(null);
            c.Save();
            // Nur ein Hauch Farbe daneben, der Name muss lesbar bleiben
            var before = c.Alpha;
            c.Alpha *= 0.55;
            c.Translate(-5 * near - 1, 0);
            Body(s.B);
            c.Translate(10 * near + 2, 0);
            Body(s.A);
            c.Alpha = before;
            c.Restore();
            c.Restore();
        }
    }

    private static void RecCartridge(ToastCanvas c, double t, double d, ToastScene s)
    {
        // Der Kasten ist hier die Anzeige der Konsole
        var look = Look(s, "recmodul", 0xFF17131C);
        var e = Envelope(t, d, 0.22, 0.28);
        var drop = Part(t, 0.3, 0.42);
        var hit = Part(t, 0.72, 0.3);
        c.Alpha *= e;
        c.Translate(0, s.SideY * (1 - e) * 30 + Math.Sin(hit * Tau) * 4 * (1 - hit));
        if (drop > 0)
        {
            var y = Mix(-46, 26, EaseIn(drop));
            var before = c.Alpha;
            c.Alpha *= Part(drop, 0, 0.3);
            c.Save();
            using (var above = new ToastPath().Box(-40, -60, 340, 158))
            {
                c.Clip(above);
            }

            using (var body = new ToastPath().Round(76, y, 108, 100, 9, 9, 2, 2))
            {
                c.Shadow(10, 0x8C000000, 4);
                c.Fill(body, 0xFFB9B3C2);
                c.NoShadow();
            }

            for (var i = 0; i < 8; i++)
            {
                using var notch = new ToastPath().Box(i < 4 ? 80 : 176, y + 14 + i % 4 * 7, 4, 3.4);
                c.Fill(notch, 0xFF9D96A8);
            }

            using (var label = Round(90, y + 9, 80, 60, 5))
            {
                c.Fill(label, Paint.Line(90, y, 170, y + 70, s.B, s.A));
            }

            Wolf(c, s, 130, y + 39, 52);
            c.Restore();
            c.Alpha = before;
        }

        using (var shell = Round(8, 92, 244, 60, 13))
        {
            c.Shadow(18, 0x8C000000, 4);
            c.Fill(shell, 0xFFDDD8E4);
            c.NoShadow();
        }

        using (var foot = new ToastPath().Round(8, 132, 244, 20, 0, 0, 13, 13))
        {
            c.Fill(foot, 0xFFB9B3C2);
        }

        using (var slot = Round(68, 90, 124, 7, 3))
        {
            c.Fill(slot, 0xFF2D2934);
        }

        var left = look.Dot ? 40 : 20;
        using (var screen = Round(left, 104, 240 - left, 36, 6))
        {
            c.Fill(screen, look.Paint);
        }

        var on = t > 0.92;
        if (look.Dot)
        {
            using var lamp = new ToastPath().Circle(24, 122, 6);
            c.Shadow(14, on ? s.A : 0, 0);
            c.Fill(lamp, on ? s.A : 0xFF7B5A62);
            c.NoShadow();
        }

        if (on)
        {
            c.Alpha *= Part(t, 0.98, 0.2);
            // Hinter der Anzeige liegt die helle Konsole, nicht das Spiel
            var ink = s.Box.TextColor ?? (look.Loose ? RecInk : look.Text);
            const double size = 15.5;
            var room = 240 - left - 15;
            // Wenig Platz: Mit Logo lieber den Namen ganz zeigen und „Recording“ weglassen, die Lampe leuchtet ja schon
            var tight = look.Logo is not null && (LineWidth(c, s, look, size, 1000) - look.Gap) * 0.7 > room - look.Gap;
            Line(c, tight ? s with { Text = "" } : s, look with { Text = ink, Loose = false }, left + 8, 122, size, room);
        }
    }
}
