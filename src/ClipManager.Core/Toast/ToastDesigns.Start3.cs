namespace ClipManager.Core.Toast;

/// <summary>
/// „Recording: Spiel“ in den Farben des Spiels (Kev, 31.12.2026: 1 und 2 aus https://claude.ai/artifact/QRB7xu5464Gobf9BXXT9ht):
/// wie die Seiten-Lasche, aber ohne Nachwippen, der Hintergrund ist das sehr unscharfe Icon (<see cref="ToastGameColors"/>).
/// </summary>
public static partial class ToastDesigns
{
    /// <summary>Braucht das Spiel-Icon für den Hintergrund, auch wenn das Logo vor dem Namen ausgeschaltet ist.</summary>
    public static bool UsesGameColors(string design) => design is "recgleiten" or "recfarbe";

    /// <summary>Schnell los, ganz weich auslaufen.</summary>
    private static double Glide(double x) => x >= 1 ? 1 : (1 - Math.Pow(2, -10 * x)) / (1 - Math.Pow(2, -10));

    private static void RecGlide(ToastCanvas c, double t, double d, ToastScene s) => GameTab(c, t, d, s, "recgleiten", false);

    private static void RecColorFirst(ToastCanvas c, double t, double d, ToastScene s) => GameTab(c, t, d, s, "recfarbe", true);

    /// <param name="streak">Erst schießt ein Streifen in der Spielfarbe rein, das Banner zieht hinterher.</param>
    private static void GameTab(ToastCanvas c, double t, double d, ToastScene s, string design, bool streak)
    {
        const double widest = 410, top = 4, height = 52, more = 20, ahead = 12;
        // Schatten hinter Schrift und Logo: Der Hintergrund kann jede Farbe haben
        var look = Look(s, design) with { Loose = true };
        // Eigene Kastenfarbe geht vor, dann gilt auch wieder die eingestellte Akzentfarbe
        var colors = s.Box.Color is null ? s.Colors : null;
        var bright = colors?.Bright ?? s.A;
        var (right, middle) = (s.SideX > 0, s.SideX == 0);
        var before = (look.Dot ? 48 : 22) + (right ? 0 : 6);
        var line = LineWidth(c, s, look, 18, widest - before - 26);
        var w = line + before + 26;
        var full = streak ? widest + ahead : widest;
        var x = middle ? (full - w) / 2 : right ? full - w : 0;

        // Zum Rand hin raus, k = 1 steht
        (double X, double Y) Away(double k, double room) => middle ? (0, s.SideY * (1 - k) * 84) : ((right ? 1 : -1) * (1 - k) * (w + room), 0);
        ToastPath Shape(double left, double wide, double radius) => middle ? Round(left, top, wide, height, radius)
            : right ? new ToastPath().Round(left, top, wide + more, height, radius, 0, 0, radius)
            : new ToastPath().Round(left - more, top, wide + more, height, 0, radius, radius, 0);

        var late = streak ? 0.1 : 0;
        var k = Glide(Part(t, late, 0.62));
        var (dx, dy) = Away(k - EaseIn(Part(t, d - 0.38, 0.38)), 30);
        using var body = Shape(x, w, 16);
        if (streak)
        {
            var first = Glide(Part(t, 0, 0.5));
            var (sx, sy) = Away((middle ? first : 1) - EaseIn(Part(t, d - 0.3, 0.3)), 50);
            var long1 = middle ? w + ahead : (w + ahead) * first;
            c.Save();
            if (look.Opacity < 0.99)
            {
                // Sonst scheint der Streifen durch den Kasten durch
                c.Translate(dx, dy);
                c.ClipOut(body);
                c.Translate(-dx, -dy);
            }

            c.Alpha *= look.Opacity;
            c.Translate(sx, sy);
            using var stripe = Shape(middle ? x - ahead / 2 : right ? full - long1 : 0, long1, 18);
            c.Shadow(18, bright, 0);
            c.Fill(stripe, bright);
            c.Restore();
            if (t <= late)
            {
                return;
            }
        }

        c.Translate(dx, dy);
        if (colors is null)
        {
            RecBody(c, look, body, 16, 0x8C000000, 4);
        }
        else if (look.Opacity > 0)
        {
            var alpha = c.Alpha;
            c.Alpha *= look.Opacity;
            c.Shadow(16, 0x8C000000, 4);
            // Das Bild steht über und zieht beim Reinkommen ein Stück nach
            c.FillImage(body, colors.Image, x - 40 - (1 - k) * 70, top - height * (ToastGameColors.Overlap - 1) / 2,
                w + 150, height * ToastGameColors.Overlap, stretch: true);
            c.NoShadow();
            c.Alpha = alpha;
        }

        if (!streak && !middle)
        {
            using var edge = new ToastPath().Box(right ? x + w - 5 : -more, top, 5 + more, height);
            c.Fill(edge, bright);
        }

        // Punkt und Name kommen einen Hauch später
        c.Alpha *= Ease(Part(t, late + 0.07, 0.22));
        c.Translate((middle ? 0 : right ? 1 : -1) * (1 - Glide(Part(t, late + 0.07, 0.62))) * 46, 0);
        var y = top + height / 2;
        var dot = x + (right ? 26 : 32);
        RecDot(c, look, dot, y, 7, t, s.A);
        if (look.Dot)
        {
            // Rand, damit ein roter Punkt auch auf Rot zu sehen ist
            using var ring = new ToastPath().Circle(dot, y, 7);
            c.Stroke(ring, 0xE6FFFFFF, 1.4);
        }

        Line(c, s, look, x + before, y, 18, line);
    }
}
