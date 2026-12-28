namespace ClipManager.Core.Toast;

/// <summary>
/// Designs der Mikro-Warnung (Kev, 22.12.2026: 4, 5 und 6 aus https://claude.ai/artifact/2jg9UpwKDe39fW3xfPjdob).
/// Übertragen aus der <c>mikro.js</c> der Vorschau.
/// </summary>
public static partial class ToastDesigns
{
    /// <summary>Orange, damit man die Warnung nicht mit „Clip gespeichert“ verwechselt.</summary>
    public const string MicColor = "#FFB020";

    /// <summary>Kleines Symbol nach der Warnung.</summary>
    public const string MicSymbolId = "mikrosymbol";

    /// <summary>„Mikro geht wieder“: das Symbol wird grün und verschwindet.</summary>
    public const string MicBackId = "mikrook";

    private const uint MicGreen = 0xFF3DDC84, MicDark = 0xFF131017, MicRed = 0xFFE3142E;

    public static IReadOnlyList<ToastDesign> Mic { get; } =
    [
        new("mikro", Tr("Nur Zeichen", "Icon only"), Tr("Rundes Mikro, der Strich zieht durch.", "Round mic, the line strikes through it."), 124, 124, false, false, false, 0, 0, 2.4, 0.25, 60, MicSign),
        new("mikrowolf", Tr("Mini-Wolf", "Mini wolf"), Tr("Clippy will was sagen, aber in der Sprechblase ist das Mikro durchgestrichen.",
            "Clippy wants to say something, but the mic in the speech bubble is crossed out."), 196, 126, false, false, false, 20, 20, 2, 0.25, 60, MicWolf),
        new("mikroklammer", Tr("Klammer wird Mikro", "Clip turns into mic"), Tr("Clippys Klammer biegt sich zum Mikro um, dann geht der Strich durch.",
            "Clippy's paper clip bends into a mic, then the line strikes through it."), 112, 122, false, false, false, 0, 0, 2.15, 0.3, 60, MicPaperclip),
    ];

    private static readonly ToastDesign[] MicParts =
    [
        // Steht still, damit es das Spiel keine Leistung kostet
        new(MicSymbolId, "", "", 52, 52, false, false, false, 0, 0, 0, 0, 60, (c, _, _, s) => MicBadge(c, s, 1, 0)),
        new(MicBackId, "", "", 52, 52, false, false, false, 0, 0, double.MaxValue, 0, 60, MicBack),
    ];

    /// <summary>Kürzeste Warnung in Sekunden, so lange brauchen die Animationen.</summary>
    public const double MicShortest = 2;

    /// <summary>Feste Dauer für Symbol und „geht wieder“, null = einstellbar.</summary>
    public static double? MicSeconds(string design) => design switch
    {
        MicSymbolId => 2,
        MicBackId => 1.7,
        _ => null,
    };

    /// <summary>Mikrofon, etwa 33×51 um die Mitte. <paramref name="struck"/> = wie weit der Strich schon durch ist (0…1).</summary>
    private static void Microphone(ToastCanvas c, double x, double y, double size, double struck, uint slash, uint color, uint back) =>
        c.At(x, y, size, 0, () =>
        {
            using (var head = Round(-9, -28, 18, 33, 9))
            {
                c.Fill(head, color);
            }

            using (var stand = Polyline(Arc(0, -3, 16.5, 0, Math.PI)).Move(0, 13.5).Line(0, 23).Move(-9, 23).Line(9, 23))
            {
                c.Stroke(stand, color, 4.6, round: true);
            }

            if (struck > 0)
            {
                using var line = new ToastPath().Move(-22, -26).Line(Mix(-22, 22, struck), Mix(-26, 23, struck));
                c.Stroke(line, back, 13, round: true);
                c.Stroke(line, slash, 5.6, round: true);
            }
        });

    private static ToastPath Polyline(IEnumerable<(double X, double Y)> points)
    {
        var path = new ToastPath();
        var first = true;
        foreach (var (x, y) in points)
        {
            _ = first ? path.Move(x, y) : path.Line(x, y);
            first = false;
        }

        return path;
    }

    private static void Disc(ToastCanvas c, double r, uint ring)
    {
        using var disc = new ToastPath().Circle(0, 0, r);
        c.Shadow(16, 0x8C000000, 4);
        c.Fill(disc, MicDark);
        c.NoShadow();
        c.Stroke(disc, ring, r * 0.09);
    }

    private static void MicSign(ToastCanvas c, double t, double d, ToastScene s)
    {
        foreach (var start in new[] { 0.65, 1.35 })
        {
            var k = Part(t, start, 1);
            if (k is > 0 and < 1)
            {
                using var wave = new ToastPath().Circle(62, 62, 38 + EaseOut(k) * 21);
                c.Stroke(wave, Fade(s.A, 1 - k), 3.5 * (1 - k));
            }
        }

        var shake = Part(t, 0.62, 0.4);
        c.Alpha *= Envelope(t, d, 0.2, 0.25);
        c.At(62 + Math.Sin(shake * Tau * 2) * 4 * (1 - shake), 62, Bounce(Part(t, 0, 0.35), 2.2), 0, () =>
        {
            Disc(c, 38, s.A);
            Microphone(c, 0, 2, 0.86, Ease(Part(t, 0.42, 0.24)), s.A, White, MicDark);
        });
    }

    private static void MicWolf(ToastCanvas c, double t, double d, ToastScene s)
    {
        var stay = 1 - EaseIn(Part(t, d - 0.25, 0.25));
        var pop = Limit(Bounce(Part(t, 0, 0.4), 2.2) * stay, 0, 1.3);
        var nod = Part(t, 1.15, 0.8);
        c.Shadow(14, 0x8C000000, 4);
        c.At(138, 70, pop, Math.Sin(nod * Tau * 2) * 0.11 * (1 - nod), () => Wolf(c, s, 0, 0, 104));
        c.NoShadow();
        if (t <= 0.4)
        {
            return;
        }

        // Die Blase wächst aus ihrer Spitze heraus
        c.At(78, 72, Limit(Bounce(Part(t, 0.4, 0.35), 1.8) * stay, 0, 1.2), 0, () =>
        {
            c.Translate(-78, -72);
            using (var bubble = Round(8, 8, 66, 58, 17))
            using (var tip = new ToastPath().Move(48, 60).Line(80, 80).Line(66, 52).Close())
            {
                c.Shadow(10, 0x8C000000, 4);
                c.Fill(bubble, White);
                c.NoShadow();
                c.Fill(tip, White);
            }

            Microphone(c, 41, 39, 0.74, Ease(Part(t, 0.85, 0.26)), MicRed, 0xFF1B1722, White);
        });
    }

    private static void MicPaperclip(ToastCanvas c, double t, double d, ToastScene s)
    {
        var bend = Ease(Part(t, 0.7, 0.4));
        var gone = Part(t, d - 0.3, 0.3);
        var shake = Part(t, 1.6, 0.5);
        var stand = Ease(Part(t, 1.02, 0.3));
        var struck = Ease(Part(t, 1.38, 0.25));
        c.Alpha *= 1 - gone;
        c.At(56, 60, 1 - 0.3 * EaseIn(gone), Mix(-0.22, 0, bend) + Math.Sin(shake * Tau * 2) * 0.09 * (1 - shake), () =>
        {
            if (stand > 0)
            {
                using var foot = Polyline(Arc(0, -3, 25, Math.PI * (1 - stand), Math.PI));
                if (stand > 0.6)
                {
                    foot.Move(0, 22).Line(0, Mix(22, 38, (stand - 0.6) / 0.4));
                }

                if (stand > 0.9)
                {
                    foot.Move(-13, 38).Line(13, 38);
                }

                c.Stroke(foot, 0xBF0A080E, 11, round: true);
                c.Stroke(foot, s.A, 5.5, round: true);
            }

            using (var line = Morph(ClipShape, CapsuleShape, bend, Ease(Part(t, 0, 0.55))))
            {
                Glowing(c, s, line, -46, 46);
            }

            if (struck > 0)
            {
                using var slash = new ToastPath().Move(-32, -40).Line(Mix(-32, 32, struck), Mix(-40, 34, struck));
                c.Stroke(slash, 0xE60A080E, 15, round: true);
                c.Stroke(slash, White, 6.5, round: true);
            }
        });
    }

    /// <summary>Kopf eines Mikrofons in einem Strich.</summary>
    private static readonly (double X, double Y)[] CapsuleShape = Trace(
        [(13, -24), (13, 2), .. Arc(0, 2, 13, 0, Math.PI), (-13, -24), .. Arc(0, -24, 13, Math.PI, Tau)]);

    private static void MicBadge(ToastCanvas c, ToastScene s, double size, double back) => c.At(26, 26, size, 0, () =>
    {
        Disc(c, 22, back > 0.5 ? MicGreen : s.A);
        Microphone(c, 0, 1.5, 0.5, 1 - back, s.A, back > 0.5 ? MicGreen : White, MicDark);
    });

    private static void MicBack(ToastCanvas c, double t, double d, ToastScene s)
    {
        var pop = 1 + 0.18 * Math.Sin(Part(t, 0.1, 0.4) * Math.PI);
        MicBadge(c, s, pop * (1 - EaseIn(Part(t, d - 0.3, 0.3))), Ease(Part(t, 0.1, 0.3)));
    }
}
