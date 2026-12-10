using System.Globalization;

namespace ClipManager.Core.Settings;

/// <summary>
/// Akzentfarbe des Programms: aus dem eigenen Farbverlauf abgeleitet, die Windows-Farbe oder eine eigene.
/// Rechnet auch die helleren Abstufungen aus, die WPF-UI braucht (Knöpfe, Ränder, Text in Akzentfarbe).
/// </summary>
public static class AccentColors
{
    public const string Auto = "auto";
    public const string Windows = "windows";

    /// <summary>Kräftige Farben zur Auswahl in den Einstellungen.</summary>
    public static readonly IReadOnlyList<string> Choices = new[]
    {
        "#FF4D5E", "#FF7A3D", "#FFC83D", "#3DDC84", "#2BD4C8", "#3DA5FF", "#6C7BFF", "#A66BFF", "#FF5FB0", "#E8E8F0",
    };

    /// <summary>Abstufungen für WPF-UI: System (dunkelste) … Tertiary (hellste, für Text). Secondary ist die meistgenutzte.</summary>
    public sealed record Shades(string System, string Primary, string Secondary, string Tertiary);

    /// <summary>
    /// Welche Farbe gilt: "#RRGGBB", oder null = Windows-Farbe benutzen.
    /// </summary>
    public static string? Resolve(AppSettings settings)
    {
        var mode = settings.AccentColor?.Trim();
        if (AppSettings.IsHexColor(mode))
        {
            return mode!.ToUpperInvariant();
        }

        if (string.Equals(mode, Windows, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return settings.Theme.Enabled ? FromGradient(settings.Theme.ValidColors()) : null;
    }

    /// <summary>
    /// Grundfarben: bei „passend zum Design“ alle Farben des Verlaufs (Ränder bekommen dann einen Farbverlauf wie im
    /// Hintergrund, Knöpfe die bunteste davon), sonst eine Farbe. <paramref name="windowsHex"/> = Akzentfarbe von Windows.
    /// </summary>
    public static IReadOnlyList<string> Stops(AppSettings settings, string windowsHex)
    {
        var mode = settings.AccentColor?.Trim();
        if (AppSettings.IsHexColor(mode))
        {
            return new[] { mode!.ToUpperInvariant() };
        }

        if (!string.Equals(mode, Windows, StringComparison.OrdinalIgnoreCase) && settings.Theme.Enabled)
        {
            return settings.Theme.ValidColors().Select(c => c.ToUpperInvariant()).ToList();
        }

        return new[] { AppSettings.IsHexColor(windowsHex) ? windowsHex.ToUpperInvariant() : "#3DA5FF" };
    }

    /// <summary>Alle Abstufungen für die Grundfarben (gleiche Reihenfolge wie die Farben).</summary>
    public sealed record Palette(IReadOnlyList<Shades> Stops, Shades Main)
    {
        public IReadOnlyList<string> Systems => Stops.Select(s => s.System).ToList();

        public IReadOnlyList<string> Primaries => Stops.Select(s => s.Primary).ToList();

        public IReadOnlyList<string> Secondaries => Stops.Select(s => s.Secondary).ToList();

        public IReadOnlyList<string> Tertiaries => Stops.Select(s => s.Tertiary).ToList();

        /// <summary>Schrift auf Akzent-Flächen dunkel (bei sehr hellen Farben wie Gelb), sonst weiß.</summary>
        public bool DarkText => Luminance(Main.Primary) > 0.4;

        /// <summary>Erkennungszeichen: gleiche Farben = gleiche Palette (dann muss nichts neu gesetzt werden).</summary>
        public string Signature => Main.Primary + "|" + string.Join(",", Stops.Select(s => s.Primary));
    }

    /// <summary>
    /// Leucht-Abstufungen aller Grundfarben (für Ränder mit Verlauf, <see cref="GlowOf"/>) und <see cref="Palette.Main"/>: die eine feste
    /// Akzentfarbe für Knöpfe, Schalter, Haken usw. = bunteste Farbe des Verlaufs (bei eigener Farbe oder
    /// Windows-Farbe genau diese).
    /// </summary>
    public static Palette PaletteOf(IReadOnlyList<string> stops)
    {
        var valid = stops.Where(AppSettings.IsHexColor).DefaultIfEmpty("#3DA5FF").ToList();
        return new(valid.Select(GlowOf).ToList(), ShadesOf(FromGradient(valid)));
    }

    /// <summary>Wahrgenommene Helligkeit (0 = schwarz, 1 = weiß), wie bei WCAG.</summary>
    public static double Luminance(string hex)
    {
        var (r, g, b) = Parse(hex);
        static double Lin(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }

    /// <summary>
    /// Nimmt die bunteste Farbe des Verlaufs (größter Abstand zwischen hellstem und dunkelstem Farbanteil).
    /// </summary>
    public static string FromGradient(IReadOnlyList<string> colors)
    {
        string? best = null;
        var bestChroma = -1.0;
        foreach (var hex in colors.Where(AppSettings.IsHexColor))
        {
            var (r, g, b) = Parse(hex);
            var chroma = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            if (chroma > bestChroma)
            {
                bestChroma = chroma;
                best = hex;
            }
        }

        return (best ?? "#3DA5FF").ToUpperInvariant();
    }

    /// <summary>
    /// Abstufungen einer Farbe für Knöpfe, Schalter, Haken: Primary ist genau die gewählte Farbe (auch dunkel, Kev
    /// 10.12.: dunkles Rot wurde sonst immer knallrot), Secondary etwas heller (Maus drüber), System etwas dunkler,
    /// Tertiary hell genug für Schrift auf dunklem Grund. Farbton und Sättigung bleiben (Rot wird nicht rosa).
    /// </summary>
    public static Shades ShadesOf(string hex)
    {
        var (h, s, l) = ToHsl(Parse(hex));
        var main = Math.Clamp(l, 0.14, 0.86);
        return new Shades(
            FromHsl(h, s, Math.Max(0.08, main - 0.06)),
            FromHsl(h, s, main),
            FromHsl(h, s, Math.Min(0.92, main + 0.06)),
            FromHsl(h, s, Math.Clamp(main + 0.2, 0.62, 0.9)));
    }

    /// <summary>
    /// Leucht-Abstufungen für Ränder und Ringe: folgen der Helligkeit der Farbe, bleiben aber auf dem dunklen
    /// Hintergrund sichtbar (Secondary mindestens L 0,42). Graue Farben bleiben grau.
    /// </summary>
    public static Shades GlowOf(string hex)
    {
        var (h, s, l) = ToHsl(Parse(hex));
        var sat = s < 0.08 ? s : Math.Max(s, 0.55);
        var glow = Math.Clamp(l + 0.18, 0.42, 0.72);
        return new Shades(
            FromHsl(h, sat, glow - 0.16),
            FromHsl(h, sat, glow - 0.08),
            FromHsl(h, sat, glow),
            FromHsl(h, sat, Math.Min(0.9, glow + 0.14)));
    }

    private static (double R, double G, double B) Parse(string hex)
    {
        var v = hex.TrimStart('#');
        return (
            int.Parse(v[..2], NumberStyles.HexNumber) / 255.0,
            int.Parse(v[2..4], NumberStyles.HexNumber) / 255.0,
            int.Parse(v[4..6], NumberStyles.HexNumber) / 255.0);
    }

    private static (double H, double S, double L) ToHsl((double R, double G, double B) c)
    {
        var max = Math.Max(c.R, Math.Max(c.G, c.B));
        var min = Math.Min(c.R, Math.Min(c.G, c.B));
        var l = (max + min) / 2;
        if (max - min < 1e-9)
        {
            return (0, 0, l);
        }

        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h;
        if (max == c.R)
        {
            h = (c.G - c.B) / d + (c.G < c.B ? 6 : 0);
        }
        else if (max == c.G)
        {
            h = (c.B - c.R) / d + 2;
        }
        else
        {
            h = (c.R - c.G) / d + 4;
        }

        return (h * 60, s, l);
    }

    private static string FromHsl(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = (h % 360) switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return $"#{Byte(r + m):X2}{Byte(g + m):X2}{Byte(b + m):X2}";
    }
}
