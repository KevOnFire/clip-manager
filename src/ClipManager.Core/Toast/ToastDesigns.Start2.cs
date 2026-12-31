using System.Globalization;

namespace ClipManager.Core.Toast;

/// <summary>
/// Zehn weitere Designs für „Recording: Spiel“ (Kev, 23.12.2026): acht schlichte aus https://claude.ai/artifact/WTEytPsheTmsUz9ri1gfJn,
/// dazu Partikelsturm und Finale. Übertragen aus <c>neu4.js</c> der Vorschau. Außer „Finale“ haben sie von sich aus keinen Kasten:
/// ein weicher Schatten hält die Schrift auf hellem Bild lesbar. Stellt man einen Kasten ein, liegt er hinter dem Text (<see cref="Plate"/>).
/// </summary>
public static partial class ToastDesigns
{
    /// <summary>Rand links und rechts, Platz für den Kasten.</summary>
    private const double PlatePad = 16;

    /// <summary>„Recording“ in klein.</summary>
    private const double SmallSize = 13;

    /// <summary>Rollt sehr weich aus.</summary>
    private static double Settle(double x) => 1 - Math.Pow(1 - Limit(x), 4);

    private static uint Blend(uint a, uint b, double k)
    {
        uint Channel(int shift) => (uint)Math.Round(Mix(a >> shift & 255, b >> shift & 255, k)) << shift;
        return Channel(24) | Channel(16) | Channel(8) | Channel(0);
    }

    /// <summary>Was groß dasteht (das Spiel) und was klein darüber. Ohne Spiel steht das Wort groß da.</summary>
    private static (string Name, string Word) Words(ToastScene s) => s.Sub.Length > 0 ? (s.Sub, s.Text) : (s.Text, "");

    /// <summary>Zu lang: erst kleiner, dann „…“.</summary>
    private static (string Text, double Size) Fit(ToastCanvas c, string text, double size, int weight, double max, bool italic = false, double smallest = 0.55)
    {
        var fit = Math.Min(1, max / Math.Max(1, c.TextWidth(text, size, weight, italic)));
        if (fit >= smallest)
        {
            return (text, size * fit);
        }

        size *= smallest;
        var parts = Letters(text);
        for (var n = parts.Length - 1; n > 0; n--)
        {
            var cut = string.Concat(parts[..n]).TrimEnd() + "…";
            if (c.TextWidth(cut, size, weight, italic) <= max)
            {
                return (cut, size);
            }
        }

        return ("…", size);
    }

    /// <summary>Einzelne Zeichen, wie man sie sieht (ein Emoji oder Akzent wird nicht zerteilt).</summary>
    private static string[] Letters(string text)
    {
        var list = new List<string>(text.Length);
        for (var e = StringInfo.GetTextElementEnumerator(text); e.MoveNext();)
        {
            list.Add(e.GetTextElement());
        }

        return [.. list];
    }

    /// <summary>Die Zeichen einzeln mit ihrer Stelle in der Zeile (samt Buchstabenabstand der Schrift).</summary>
    private static List<(string Text, double X, double Width)> Spread(ToastCanvas c, string text, double size, int weight, bool italic = false)
    {
        var list = new List<(string, double, double)>();
        var before = "";
        var x = 0.0;
        foreach (var letter in Letters(text))
        {
            before += letter;
            var next = c.TextWidth(before, size, weight, italic);
            list.Add((letter, x, next - x));
            x = next;
        }

        return list;
    }

    /// <summary>Schrift, ohne Kasten dahinter mit weichem Schatten.</summary>
    private static void Soft(ToastCanvas c, RecLook look, string text, double x, double y, double size, int weight, uint color, double max = 0, bool shadowOnly = false)
    {
        if (look.Loose)
        {
            c.Shadow(9, 0xD0000000, 1);
        }

        c.Text(text, x, y, size, weight, color, maxWidth: max, shadowOnly: shadowOnly);
        c.NoShadow();
    }

    /// <summary>Name des Spiels mit dem Logo davor.</summary>
    private static void Name(ToastCanvas c, RecLook look, string name, double x, double y, double size, int weight)
    {
        Logo(c, look, x, y);
        Soft(c, look, name, x + look.Gap, y, size, weight, look.Text);
    }

    /// <summary>Kleine Formen (Strich, Punkt) mit dezentem Schatten.</summary>
    private static void Mark(ToastCanvas c, ToastPath path, uint color)
    {
        c.Shadow(6, 0x80000000, 1);
        c.Fill(path, color);
        c.NoShadow();
    }

    private static void Bar(ToastCanvas c, double x, double y, double w, double h, uint color)
    {
        if (w > 0.5 && h > 0.5)
        {
            using var bar = Round(x, y, w, h, Math.Min(w, h) / 2);
            Mark(c, bar, color);
        }
    }

    private static void Spot(ToastCanvas c, double x, double y, double r, uint color)
    {
        if (r > 0.1)
        {
            using var dot = new ToastPath().Circle(x, y, r);
            Mark(c, dot, color);
        }
    }

    /// <summary>Nur in diesem Rechteck zeichnen.</summary>
    private static void Within(ToastCanvas c, double x, double y, double w, double h, Action draw)
    {
        if (w <= 0 || h <= 0)
        {
            return;
        }

        c.Save();
        using (var box = new ToastPath().Box(x, y, w, h))
        {
            c.Clip(box);
        }

        draw();
        c.Restore();
    }

    /// <summary>Eingestellter Kasten hinter dem Text, blendet mit ihm ein und aus.</summary>
    private static void Plate(ToastCanvas c, RecLook look, double x, double y, double w, double h, double show)
    {
        if (look.Opacity <= 0 || show <= 0)
        {
            return;
        }

        var before = c.Alpha;
        c.Alpha *= show;
        using (var body = Round(x - PlatePad + 2, y, w + 2 * PlatePad - 4, h, 14))
        {
            RecBody(c, look, body, 14, 0x73000000, 3);
        }

        c.Alpha = before;
    }

    private static double PlateShow(double t, double d) => EaseOut(Part(t, 0, 0.3)) * (1 - Ease(Part(t, d - 0.3, 0.3)));

    /// <summary>Kleine Zeile „● Recording“.</summary>
    private static void Caption(ToastCanvas c, ToastScene s, RecLook look, string word, double x, double y, double show, double max)
    {
        if (word.Length == 0 || show <= 0)
        {
            return;
        }

        var before = c.Alpha;
        c.Alpha *= show;
        var pad = look.Dot ? 14 : 0;
        if (look.Dot)
        {
            Spot(c, x + 4, y, 3.6, s.A);
        }

        Soft(c, look, word, x + pad, y, SmallSize, 600, Fade(look.Text, 0.78), max - pad);
        c.Alpha = before;
    }

    private static double SmallWidth(ToastCanvas c, string word, double max) => Math.Min(max, c.TextWidth(word, SmallSize, 600) + 1);

    /// <summary>Linker Rand von etwas, das <paramref name="b"/> breit ist.</summary>
    private static double Left(ToastScene s, double width, double b) => PlatePad + (width - 2 * PlatePad - b) * s.AlignX;

    // ---------- Schlicht ----------

    private static void RecLine(ToastCanvas c, double t, double d, ToastScene s)
    {
        const double max = 364 - 2 * PlatePad;
        var look = Look(s, "reclinie");
        var (name, word) = Words(s);
        (name, var size) = Fit(c, name, 30, 600, max - look.Gap);
        var b = Math.Max(Math.Max(c.TextWidth(name, size, 600) + look.Gap, SmallWidth(c, word, max)), 40);
        var x = Left(s, 364, b);
        var end = Part(t, d - 0.7, 0.7);
        var up = Settle(Part(t, 0.3, 0.6)) * (1 - Ease(Part(end, 0, 0.55)));
        var down = Settle(Part(t, 0.5, 0.6)) * (1 - Ease(Part(end, 0, 0.5)));
        Plate(c, look, x, 6, b, 84, PlateShow(t, d));
        Within(c, x - 14, 0, b + 28, 56, () => Name(c, look, name, x, 35 + (1 - up) * 44, size, 600));
        Within(c, x - 14, 59, b + 28, 37, () => Soft(c, look, word, x, 74 - (1 - down) * 26, SmallSize, 600, Fade(look.Text, 0.78), max));
        // Der Strich ist hier der Farbakzent und bleibt auch ohne Punkt
        var close = Ease(Part(end, 0.5, 0.5));
        Bar(c, x + b * close, 56, b * Settle(Part(t, 0, 0.55)) * (1 - close), 2.5, s.A);
    }

    private static void RecRing(ToastCanvas c, double t, double d, ToastScene s)
    {
        const double max = 380 - 2 * PlatePad - 54;
        var look = Look(s, "recring");
        var (name, word) = Words(s);
        (name, var size) = Fit(c, name, 25, 600, max - look.Gap);
        var b = Math.Max(c.TextWidth(name, size, 600) + look.Gap, SmallWidth(c, word, max)) + 54;
        var x = Left(s, 380, b);
        var middle = x + 20;
        var end = Part(t, d - 0.4, 0.4);
        var on = Ease(Part(t, 0.1, 0.65));
        var gone = Part(t, 0.95, d - 1.35);
        Plate(c, look, x, 6, b, 66, PlateShow(t, d));
        c.Shadow(7, look.Loose ? 0x99000000 : 0, 1);
        using (var whole = new ToastPath().Circle(middle, 39, 18))
        {
            c.Stroke(whole, Fade(look.Text, 0.26 * on * (1 - end)), 2);
        }

        if (on > 0 && gone < on)
        {
            using var rest = Polyline(Arc(middle, 39, 18, -Math.PI / 2 + Tau * gone, -Math.PI / 2 + Tau * on));
            c.Stroke(rest, look.Text, 2.6, true);
        }

        c.NoShadow();
        if (look.Dot)
        {
            Spot(c, middle, 39, 7 * Bounce(Part(t, 0, 0.35), 2.2) * (1 - EaseIn(end)), s.A);
        }

        var before = c.Alpha;
        c.Alpha *= EaseOut(Part(t, 0.45, 0.4)) * (1 - end);
        var slide = -(1 - Settle(Part(t, 0.45, 0.7))) * 46 - Ease(end) * 30;
        Within(c, middle + 23, 0, b, 78, () =>
        {
            var single = word.Length == 0;
            Soft(c, look, word, x + 54 + slide, 25, SmallSize, 600, Fade(look.Text, 0.78), max);
            Name(c, look, name, x + 54 + slide, single ? 39 : 48, size, 600);
        });
        c.Alpha = before;
    }

    private static void RecEdge(ToastCanvas c, double t, double d, ToastScene s)
    {
        const double max = 360 - 2 * PlatePad - 18;
        var look = Look(s, "reckante");
        var (name, word) = Words(s);
        (name, var size) = Fit(c, name, 28, 600, max - look.Gap);
        var (wide, small) = (c.TextWidth(name, size, 600) + look.Gap, SmallWidth(c, word, max));
        var b = Math.Max(wide, small) + 18;
        var x = Left(s, 360, b);
        var right = s.AlignX > 0.5;
        var end = Part(t, d - 0.6, 0.6);
        var first = Settle(Part(t, 0.22, 0.65)) * (1 - Ease(Part(end, 0.08, 0.5)));
        var second = Settle(Part(t, 0.32, 0.65)) * (1 - Ease(Part(end, 0, 0.5)));
        Plate(c, look, x, 6, b, 66, PlateShow(t, d));
        Within(c, right ? x - 14 : x + 6, 0, b + 8, 78, () =>
        {
            double At(double w, double k) => right ? x + b - 18 - w + (1 - k) * b : x + 18 - (1 - k) * b;
            Soft(c, look, word, At(small, second), 25, SmallSize, 600, Fade(look.Text, 0.78), max);
            Name(c, look, name, At(wide, first), word.Length == 0 ? 39 : 49, size, 600);
        });
        var h = 48 * Settle(Part(t, 0, 0.45)) * (1 - Ease(Part(end, 0.55, 0.45)));
        Bar(c, right ? x + b - 3.5 : x, 39 - h / 2, 3.5, h, s.A);
    }

    private static void RecTyping(ToastCanvas c, double t, double d, ToastScene s)
    {
        const double max = 380 - 2 * PlatePad - 8;
        var look = Look(s, "rectippen");
        var (name, word) = Words(s);
        (name, var size) = Fit(c, name, 28, 600, max - look.Gap);
        var letters = Letters(name);
        var b = Math.Max(c.TextWidth(name, size, 600) + look.Gap, SmallWidth(c, word, max)) + 8;
        var x = Left(s, 380, b);
        // Lange Namen tippen schneller, damit man sie auch bei kurzer Dauer noch ganz sieht
        var typing = Math.Min(letters.Length * 0.07, Math.Min(0.9, d * 0.25));
        var erase = d - 0.75;
        var count = t < erase ? (int)(Part(t, 0.4, typing) * letters.Length + 0.001) : (int)Math.Round(letters.Length * (1 - Part(t, erase, 0.45)));
        var shown = string.Concat(letters[..count]);
        var busy = (t > 0.4 && t < 0.4 + typing) || t > erase;
        Plate(c, look, x, 6, b, 66, PlateShow(t, d));
        var before = c.Alpha;
        c.Alpha *= EaseOut(Part(t, 0.1, 0.35)) * (1 - Part(t, d - 0.4, 0.25));
        Soft(c, look, word, x + 1, 23, SmallSize, 600, Fade(look.Text, 0.78), max);
        var y = word.Length == 0 ? 39 : 48;
        Logo(c, look, x, y);
        c.Alpha = before;
        Soft(c, look, shown, x + look.Gap, y, size, 600, look.Text);
        if (busy || (t * 1.9 + 0.2) % 1 < 0.55)
        {
            var h = 28 * Settle(Part(t, 0, 0.25)) * (1 - Part(t, d - 0.22, 0.2));
            Bar(c, x + look.Gap + c.TextWidth(shown, size, 600) + (count > 0 ? 4 : 1), y - h / 2, 3, h, s.A);
        }
    }

    private static void RecSwap(ToastCanvas c, double t, double d, ToastScene s)
    {
        const double max = 364 - 2 * PlatePad - 24;
        var look = Look(s, "recwechsel");
        var (name, word) = Words(s);
        (name, var size) = Fit(c, name, 26, 600, max - look.Gap);
        (word, var wordSize) = Fit(c, word, 26, 600, max);
        var gap = look.Dot ? 24 : 0;
        var (from, to) = (c.TextWidth(word, wordSize, 600), c.TextWidth(name, size, 600) + look.Gap);
        var b = Math.Max(from, to) + gap;
        var x = Left(s, 364, b);
        // Bei kurzer Dauer früher wechseln, sonst bliebe für den Namen keine Zeit
        var swap = word.Length == 0 ? 0 : Math.Clamp(d - 2.4, 0.45, 1);
        var left = x + (b - gap - Mix(from, to, word.Length == 0 ? 1 : Ease(Part(t, swap + 0.05, 0.5)))) * s.AlignX;
        void Roll(string text, double textSize, double start, double leave, RecLook look)
        {
            var at = left + gap + look.Gap;
            var letters = Spread(c, text, textSize, 600);
            var (into, away) = (Math.Min(0.022, d * 0.1 / Math.Max(1, letters.Count)), Math.Min(0.018, 0.17 / Math.Max(1, letters.Count)));
            var before = c.Alpha;
            if (t >= start + 0.5 + letters.Count * into && t <= leave)
            {
                Name(c, look, text, left + gap, 30, textSize, 600);
                return;
            }

            // Das Logo rollt mit dem ersten Buchstaben
            var (logoUp, logoOff) = (Settle(Part(t, start, 0.5)), Ease(Part(t, leave, 0.36)));
            if (logoUp > 0 && logoOff < 1)
            {
                c.Alpha = before * Limit(logoUp * 1.4) * (1 - logoOff);
                Logo(c, look, left + gap, 30 + (1 - logoUp - logoOff) * 26);
            }

            // Erst alle Schatten: Der eines Buchstabens läge sonst grau auf dem Nachbarn
            for (var n = look.Loose ? 0 : letters.Count; n < 2 * letters.Count; n++)
            {
                var i = n % letters.Count;
                var up = Settle(Part(t, start + i * into, 0.5));
                var off = Ease(Part(t, leave + i * away, 0.36));
                if (up > 0 && off < 1)
                {
                    c.Alpha = before * Limit(up * 1.4) * (1 - off);
                    Soft(c, look with { Loose = look.Loose && n < letters.Count }, letters[i].Text, at + letters[i].X, 30 + (1 - up - off) * 26, textSize, 600, look.Text, shadowOnly: n < letters.Count);
                }
            }

            c.Alpha = before;
        }

        Plate(c, look, x, 6, b, 48, PlateShow(t, d));
        Within(c, x - 12, 8, b + 26, 44, () =>
        {
            if (word.Length > 0)
            {
                Roll(word, wordSize, 0.12, swap, look with { Logo = null });
            }

            Roll(name, size, swap + 0.12, d - 0.55, look);
        });
        if (look.Dot)
        {
            // Schlägt ein paar Mal und steht dann, damit nicht dauernd neu gezeichnet wird
            var beat = 1 + 0.1 * Math.Sin(t * 5) * (1 - Part(t, 1.6, 0.5));
            Spot(c, left + 7, 30, 5.5 * Bounce(Part(t, 0, 0.35), 2.4) * (1 - EaseIn(Part(t, d - 0.25, 0.25))) * beat, s.A);
        }
    }

    private static void RecOutline(ToastCanvas c, double t, double d, ToastScene s)
    {
        const double max = 390 - 2 * PlatePad;
        var look = Look(s, "reckontur");
        var (name, word) = Words(s);
        (name, var size) = Fit(c, name, 36, 700, max - look.Gap);
        var b = Math.Max(c.TextWidth(name, size, 700) + look.Gap, SmallWidth(c, word, max - 14) + 14);
        var x = Left(s, 390, b);
        var end = Part(t, d - 0.65, 0.65);
        var fill = Ease(Part(t, 0.7, 0.6)) * (1 - Ease(Part(end, 0, 0.5)));
        var line = Ease(Part(t, 0, 1)) * (1 - Ease(Part(end, 0.4, 0.6)));
        Plate(c, look, x, 6, b, 78, PlateShow(t, d));
        if (fill < 1 && line > 0.001)
        {
            using var edge = c.TextPath(name, x + look.Gap, 57, size, 700);
            // Geht weg, während die Füllung kommt, sonst verschwände der farbige Rand auf einen Schlag
            var before = c.Alpha;
            c.Alpha *= 1 - Part(fill, 0.5, 0.5);
            c.Shadow(3, look.Loose ? 0x99000000 : 0, 0);
            // Der längste Umriss eines Buchstabens ist gut fünfmal so lang wie die Schrift hoch
            c.Stroke(edge, Blend(s.A, look.Text, 0.35), 1.5, drawn: size * 5.2 * line);
            c.NoShadow();
            c.Alpha = before;
        }

        Within(c, x - 10, 14 + 70 * (1 - fill), b + 20, 70 * fill, () => Name(c, look, name, x, 57, size, 700));
        Caption(c, s, look, word, x + 1, 23, EaseOut(Part(t, 0.9, 0.4)) * (1 - Part(end, 0, 0.4)), max);
    }

    private static void RecLight(ToastCanvas c, double t, double d, ToastScene s)
    {
        const double max = 390 - 2 * PlatePad;
        var look = Look(s, "reclicht");
        var (name, word) = Words(s);
        (name, var size) = Fit(c, name, 31, 600, max - look.Gap);
        var wide = c.TextWidth(name, size, 600) + look.Gap;
        var b = Math.Max(wide, SmallWidth(c, word, max - 14) + 14);
        var x = Left(s, 390, b);
        var (into, away) = (Ease(Part(t, 0.05, 0.85)), Ease(Part(t, d - 0.75, 0.7)));
        var (front, back) = (Mix(x - 14, x + wide + 14, into), Mix(x - 14, x + wide + 14, away));
        Plate(c, look, x, 6, b, 74, PlateShow(t, d));
        if (into >= 1 && away <= 0)
        {
            Name(c, look, name, x, 54, size, 600);
        }
        else
        {
            var before = c.Alpha;
            var letters = Spread(c, name, size, 600);
            double Shown(double m) => Limit((front - m) / 26 + 0.5) * (away > 0 ? Limit((m - back) / 26 + 0.5) : 1);
            c.Alpha = before * Shown(x + look.Side / 2);
            Logo(c, look, x, 54);
            void Pass(bool shadow)
            {
                foreach (var (letter, at, width) in letters)
                {
                    var m = x + look.Gap + at + width / 2;
                    var hot = Math.Max((1 - Math.Abs(front - m) / 46) * (1 - Part(into, 0.85, 0.15)), (1 - Math.Abs(back - m) / 46) * Part(away, 0, 0.15));
                    c.Alpha = before * Shown(m);
                    if (c.Alpha > 0)
                    {
                        Soft(c, look with { Loose = look.Loose && shadow }, letter, x + look.Gap + at, 54, size, 600, Blend(look.Text, s.A, Limit(hot) * 0.75), shadowOnly: shadow);
                    }
                }
            }

            // Erst alle Schatten: Der eines Buchstabens läge sonst grau auf dem Nachbarn
            if (look.Loose)
            {
                Pass(true);
            }

            Pass(false);

            c.Alpha = before;
        }

        foreach (var (k, at) in new[] { (into, front), (away, back) })
        {
            if (k is > 0 and < 1)
            {
                var before = c.Alpha;
                c.Alpha *= Math.Sin(Math.PI * k);
                using var ray = new ToastPath().Box(at - 0.9, 30, 1.8, 46);
                c.Shadow(12, s.A, 0);
                c.Fill(ray, Paint.Line3(0, 30, 0, 76, Fade(s.A, 0), White, Fade(s.A, 0)));
                c.NoShadow();
                c.Alpha = before;
            }
        }

        Caption(c, s, look, word, x + 1, 22, EaseOut(Part(t, 0.6, 0.5)) * (1 - Part(t, d - 0.75, 0.4)), max);
    }

    // ---------- Aus Punkten ----------

    private static void RecDust(ToastCanvas c, double t, double d, ToastScene s)
    {
        const double max = 390 - 2 * PlatePad;
        const double y = 55;
        var look = Look(s, "recstaub");
        var (name, word) = Words(s);
        (name, var size) = Fit(c, name, 32, 600, max - look.Gap);
        var wide = Math.Max(1, c.TextWidth(name, size, 600) + look.Gap);
        var b = Math.Max(wide, SmallWidth(c, word, max - 14) + 14);
        var x = Left(s, 390, b);
        // Bei kurzer Dauer weht es schneller weg
        var tail = Math.Min(1.15, d * 0.34);
        var wind = Math.Max(0, (t - d + tail) * 1.15 / tail);
        var (from, to) = (x - 6 + (wide + 12) * Part(wind, 0, 0.45), x - 6 + (wide + 12) * Part(t, 0.5, 0.6));
        Plate(c, look, x, 6, b, 76, PlateShow(t, d));
        if (t < 1.25 || wind > 0)
        {
            var dots = c.TextDots(name, size, 600, 1.5);
            var list = new List<ToastDot>(dots.Count);
            for (var i = 0; i < dots.Count; i++)
            {
                var (tx, ty) = (look.Gap + dots[i].X, dots[i].Y);
                var (u, r1, r2) = (tx / wide, Noise(i), Noise(i + 5000));
                var k = Settle(Part(t, u * 0.55 + r1 * 0.15, 0.55));
                var v = wind - u * 0.45 - r2 * 0.12;
                var (px, py, a) = (x + tx, y + ty, 0.0);
                if (v > 0)
                {
                    px += v * v * (60 + r1 * 130);
                    py += -v * v * (30 + r2 * 90) + Math.Sin(v * 7 + r1 * 9) * 5 * v;
                    a = 1 - Part(v, 0.05, 0.55);
                }
                else if (wind <= 0)
                {
                    px -= (1 - k) * (14 + r1 * 34);
                    py += (1 - k) * (r2 - 0.5) * 46;
                    // Liegt der Punkt, übernimmt gleich die richtige Schrift
                    a = Part(k, 0, 0.6) * (1 - Part(t, 0.48 + u * 0.55, 0.2));
                }
                else if (px < from)
                {
                    // Die Schrift ist hier schon weg, der Punkt aber noch nicht losgeflogen
                    a = 1;
                }

                if (a > 0)
                {
                    list.Add(new ToastDot(px, py, 1.45, Fade(r1 < 0.22 ? s.A : look.Text, a)));
                }
            }

            c.Dots(list);
        }

        Within(c, from, 24, to - from, 58, () => Soft(c, look, name, x + look.Gap, y, size, 600, look.Text));
        if (look.Logo is not null)
        {
            // Das Logo hat keine Punkte: weich ein- und ausblenden, statt es mitten durchzuschneiden
            var before = c.Alpha;
            c.Alpha *= Limit((to - x) / look.Side) * Limit((x + look.Side - from) / look.Side);
            Logo(c, look, x, y);
            c.Alpha = before;
        }

        Caption(c, s, look, word, x + 1, 24, EaseOut(Part(t, 0.8, 0.4)) * (1 - Part(wind, 0, 0.35)), max);
    }

    private static void RecStorm(ToastCanvas c, double t, double d, ToastScene s)
    {
        const double max = 460 - 2 * PlatePad;
        const double y = 78;
        var look = Look(s, "recsturm");
        var (name, word) = Words(s);
        (name, var size) = Fit(c, name, 46, 900, max - look.Gap);
        var wide = Math.Max(1, c.TextWidth(name, size, 900) + look.Gap);
        var b = Math.Max(wide, SmallWidth(c, word, max - 14) + 14);
        var x = Left(s, 460, b);
        var tail = Math.Min(0.85, d * 0.34);
        var wind = Math.Max(0, (t - d + tail) * 0.85 / tail);
        var solid = Part(t, 1.02, 0.25);
        // Bis hierhin ist die Schrift schon verweht (samt Leuchten drumherum)
        var from = x - 40 + (wide + 80) * Part(wind, 0, 0.3);
        if (look.Opacity > 0)
        {
            Plate(c, look, x, 16, b, 96, PlateShow(t, d));
        }
        else
        {
            // Dunkler Hauch dahinter, damit man die Punkte auf hellem Bild sieht
            var before = c.Alpha;
            c.Alpha *= Part(t, 0.2, 0.5) * (1 - Part(t, d - 0.5, 0.5));
            c.Save();
            c.Translate(x + wide / 2, 66);
            c.Scale(1, 0.42);
            var r = Math.Max(110, wide * 0.7);
            using (var cloud = new ToastPath().Circle(0, 0, r))
            {
                c.Glow(cloud, 0, 0, r, 0x9E06040A, 0x0006040A);
            }

            c.Restore();
            c.Alpha = before;
        }

        if (solid < 1 || wind > 0)
        {
            var dots = c.TextDots(name, size, 900, 2.5);
            var list = new List<ToastDot>(dots.Count);
            for (var i = 0; i < dots.Count; i++)
            {
                var (tx, ty) = (look.Gap + dots[i].X, dots[i].Y);
                var (u, r1, r2) = (tx / wide, Noise(i), Noise(i + 5000));
                var color = r1 < 0.3 ? look.Text : r1 < 0.65 ? s.A : s.B;
                var v = wind - u * 0.28 - r2 * 0.1;
                if (v > 0)
                {
                    var e = v * v;
                    list.Add(new ToastDot(x + tx + e * (520 + r1 * 700), y + ty + Math.Sin(v * 9 + r2 * 9) * 26 * v - e * 160 * (r2 - 0.2),
                        Mix(1.7, 2.3, Part(v, 0, 0.2)), Fade(color, 1 - Part(v, 0.1, 0.35))));
                }
                else if (wind > 0 && x + tx < from)
                {
                    list.Add(new ToastDot(x + tx, y + ty, 1.7, color));
                }
                else if (wind <= 0)
                {
                    var k = Ease(Part(t, u * 0.22 + r1 * 0.22, 0.72));
                    var angle = 4.4 * (1 - k) + r2 * 1.4 * (1 - k) + r1 * Tau;
                    var away = (1 - k) * (70 + r1 * 180);
                    list.Add(new ToastDot(Mix(x + wide / 2, x + tx, k) + Math.Cos(angle) * away, Mix(56, y + ty, k) + Math.Sin(angle) * away * 0.42,
                        Mix(2.1, 1.7, k), Fade(k > 0.97 ? look.Text : color, Part(t, r1 * 0.2, 0.15) * (1 - solid))));
                }
            }

            c.Dots(list);
        }

        if (solid > 0 && wind < 0.3)
        {
            Within(c, from, 20, x + wide + 40 - from, 110, () =>
            {
                var before = c.Alpha;
                c.Alpha *= solid;
                c.Shadow(16 + 20 * (1 - Part(t, 1.1, 0.5)), Fade(s.A, 0.9), 0);
                c.Text(name, x + look.Gap, y, size, 900, look.Text);
                if (look.Logo is not null)
                {
                    c.Image(look.Logo, x + look.Side / 2, y, look.Side);
                }

                c.NoShadow();
                c.Alpha = before;
            });
        }

        Caption(c, s, look, word, x + 2, 38, Part(t, 0.95, 0.3) * (1 - Part(wind, 0, 0.25)), max);
    }

    // ---------- Finale ----------

    private static void RecFinal(ToastCanvas c, double t, double d, ToastScene s)
    {
        const double max = 350, y = 40, h = 64, slant = 22;
        var look = Look(s, "recfinale", 0xFF120A14);
        var (name, word) = Words(s);
        name = name.ToUpperInvariant();
        (name, var size) = Fit(c, name, 45, 900, max - look.Gap, italic: true, smallest: look.Logo is null ? 0.55 : 0.47);
        (word, var wordSize) = Fit(c, word.ToUpperInvariant(), 13.5, 700, 220, italic: true);
        var letters = Spread(c, name, size, 900, italic: true);
        var tab = c.TextWidth(word, wordSize, 700, italic: true) + (look.Dot ? 46 : 32);
        var b = Math.Max(Math.Max(letters.Sum(l => l.Width) + look.Gap, tab - 20), 130) + 88;
        var x = 8 + (500 - 16 - slant - 6 - b) * s.AlignX;
        var end = Part(t, d - 0.45, 0.45);
        var step = Math.Min(0.05, Math.Min(0.8, d * 0.2) / Math.Max(1, letters.Count));
        double In(double q) => Math.Min(EaseOut(Part(t, q, 0.3)), 1 - EaseIn(Part(end, 0.3 - q, 0.6)));
        ToastPath Slab(double left, double w, double top, double high) => new ToastPath()
            .Move(left + slant * high / h, top).Line(left + w + slant * high / h, top).Line(left + w, top + high).Line(left, top + high).Close();

        c.Save();
        c.Translate(0, Math.Min(5, Enumerable.Range(0, letters.Count).Sum(i => t > 0.52 + i * step ? 4 * Math.Exp(-(t - 0.52 - i * step) * 22) : 0)));
        var k = In(0.13);
        using (var body = Slab(x + (1 - k) * b, b * k, y, h))
        {
            c.Save();
            if (look.Opacity < 1 && k > 0)
            {
                // Durchsichtiger Kasten: Die Streifen dahinter sollen nur als Rahmen zu sehen sein
                c.ClipOut(body);
            }

            foreach (var (late, top, high, off) in new[] { (0.0, y - 9, h + 18, -30.0), (0.07, y - 4, h + 8, 16) })
            {
                var show = In(late);
                if (show > 0)
                {
                    var back = late == 0;
                    using var stripe = Slab(x + (1 - show) * (b + off) + (back ? 6 : 0), b * show - (back ? 0 : 4), top, high);
                    c.Fill(stripe, back ? Paint.Line(x, 0, x + b, 0, s.A, s.B) : White);
                }
            }

            c.Restore();
            if (k > 0.02)
            {
                RecBody(c, look, body, 18, 0x8C000000, 4);
                c.Save();
                c.Clip(body);
                var tint = Math.Max(0.3, look.Opacity);
                c.Fill(body, Paint.Line3(x, 0, x + b + slant, 0, Fade(s.A, 0.55 * tint), Fade(s.A, 0.08 * tint), Fade(s.A, 0)));
                // Riesige Umrisse laufen durch und bleiben stehen
                var wide = c.TextWidth(name, 74, 900, italic: true) + 40;
                var run = 110 * EaseOut(Part(t, 0, 2));
                for (var at = x + 20 - run; at < x + b + slant; at += wide)
                {
                    using var ghost = c.TextPath(name, at, y + h / 2, 74, 900, italic: true);
                    c.Stroke(ghost, Fade(look.Text, 0.13), 1.5);
                }

                var shine = Part(t, 1.3, 0.5);
                if (shine is > 0 and < 1)
                {
                    var m = Mix(x - 60, x + b + 60, shine);
                    using var ray = new ToastPath().Move(m + 14, y).Line(m + 74, y).Line(m + 74 - slant, y + h).Line(m + 14 - slant, y + h).Close();
                    c.Fill(ray, Paint.Line3(m, 0, m + 66, 0, 0x00FFFFFF, 0x80FFFFFF, 0x00FFFFFF));
                }

                c.Restore();
            }
        }

        var before = c.Alpha;
        var text = x + 44 + look.Gap;
        // Sitzen alle Buchstaben, am Stück zeichnen
        var settled = end <= 0 && t > 0.8 + letters.Count * step;
        // Das Logo schlägt mit dem ersten Buchstaben ein und geht auch mit ihm
        var (land, leave) = (Part(t, 0.4, 0.12), Part(end, 0, 0.3));
        if (look.Logo is { } logo && land > 0 && leave < 1)
        {
            c.Alpha = before * Part(land, 0, 0.5) * (1 - leave);
            c.At(x + 44 + look.Side / 2 - EaseIn(leave) * 120, y + h / 2 + 1, Mix(3.2, 1, EaseIn(land)), 0, () =>
            {
                c.Shadow(8, 0xCC000000, 3);
                c.Image(logo, 0, 0, look.Side);
                c.NoShadow();
            });
            c.Alpha = before;
        }

        if (settled)
        {
            c.Shadow(8, 0xCC000000, 3);
            c.Text(name, text, y + h / 2 + 1, size, 900, look.Text, italic: true);
            c.NoShadow();
        }

        // Erst alle Schatten: Der Schatten eines Buchstabens läge sonst grau auf dem Nachbarn
        for (var n = 0; n < 2 * letters.Count && !settled; n++)
        {
            var i = n % letters.Count;
            var shadow = n < letters.Count;
            var (letter, at, width) = letters[i];
            var hit = Part(t, 0.4 + i * step, 0.12);
            var gone = Part(end, i / (double)letters.Count * 0.3, 0.3);
            if (hit <= 0 || gone >= 1)
            {
                continue;
            }

            c.Alpha = before * Part(hit, 0, 0.5) * (1 - gone);
            c.At(text + at + width / 2 - EaseIn(gone) * 120, y + h / 2 + 1, Mix(3.2, 1, EaseIn(hit)), 0, () =>
            {
                c.Shadow(8, shadow ? 0xCC000000 : 0, 3);
                c.Text(letter, -width / 2, 0, size, 900, look.Text, italic: true, shadowOnly: shadow);
                var flash = 1 - Part(t, 0.52 + i * step, 0.25);
                if (!shadow && hit >= 1 && flash > 0)
                {
                    c.Alpha *= flash;
                    c.Shadow(24, s.A, 0);
                    c.Text(letter, -width / 2, 0, size, 900, s.B, italic: true);
                }

                c.NoShadow();
            });
        }

        c.Alpha = before;
        var label = Math.Min(EaseOut(Part(t, 0.62, 0.28)), 1 - EaseIn(Part(end, 0, 0.4)));
        if (label > 0 && word.Length > 0)
        {
            var left = x + 26 - (1 - label) * 60;
            c.Alpha = before * label;
            var bright = (0.299 * (s.A >> 16 & 255) + 0.587 * (s.A >> 8 & 255) + 0.114 * (s.A & 255)) / 255;
            var ink = bright > 0.7 ? RecInk : White;
            using (var flag = Slab(left, tab, 16, 24))
            {
                c.Shadow(14, Fade(s.A, 0.8), 0);
                c.Fill(flag, s.A);
                c.NoShadow();
            }

            if (look.Dot && (t >= 2 || t * 1.6 % 1 < 0.62))
            {
                using var dot = new ToastPath().Circle(left + 21, 28, 5);
                c.Fill(dot, ink);
            }

            c.Text(word, left + (look.Dot ? 32 : 20), 28, wordSize, 700, ink, italic: true);
            c.Alpha = before;
        }

        c.Restore();
        for (var i = 0; i < 10; i++)
        {
            var q = Part(t, 0.02 + Noise(i) * 0.3, 0.22);
            if (q is > 0 and < 1)
            {
                var (at, line) = (x + b * (1.1 - q * 1.2), 14 + Noise(i + 3) * 100);
                c.Alpha = before * Math.Sin(q * Math.PI);
                using var streak = Polyline([(at, line), (at + 70 + Noise(i) * 60, line)]);
                c.Stroke(streak, i % 2 == 1 ? White : s.B, 1.4 + Noise(i + 6) * 2.4, true);
            }
        }

        c.Alpha = before;
    }
}
