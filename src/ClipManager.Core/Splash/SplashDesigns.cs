using ClipManager.Core.Settings;

namespace ClipManager.Core.Splash;

/// <summary>Ein Startbildschirm zur Auswahl. <paramref name="Colors"/> = Farben, solange man keine eigenen gewählt hat (oben nach unten).</summary>
public sealed record SplashDesign(string Id, string Name, string Hint, IReadOnlyList<string> Colors);

/// <summary>Eine fertige Farbmischung zum Anklicken.</summary>
public sealed record SplashPreset(string Name, IReadOnlyList<string> Colors);

/// <summary>Alle Startbildschirme (Auswahl von Kev, 23.12.2026; „Aufgewacht“ 25.12.2026; Origami bis Synthwave 30.12.2026).</summary>
public static class SplashDesigns
{
    public const string Build = "baukasten";
    public const string Neon = "neon";
    public const string Fill = "tank";
    public const string Sticker = "sticker";
    public const string Line = "strich";
    public const string Awake = "aufgewacht";
    public const string Origami = "origami";
    public const string Watercolor = "wasserfarbe";
    public const string Scales = "schuppen";
    public const string Ribbons = "baender";
    public const string Fire = "feuer";
    public const string Rain = "zeichenregen";
    public const string Bars = "equalizer";
    public const string Waves = "klangwellen";
    public const string Synthwave = "synthwave";
    public const string Card = "karte";

    /// <summary>Statt einer Kennung: bei jedem Start ein anderer.</summary>
    public const string Random = "zufall";

    public const string Default = Fill;

    private static readonly string[] Clippy = { "#8B6CFF", "#C564CB", "#FF5C9A" };

    public static readonly IReadOnlyList<SplashDesign> All = new SplashDesign[]
    {
        new(Build, Tr("Baukasten", "Building blocks"), Tr("Das Logo fliegt in Einzelteilen rein und rastet Stück für Stück ein.",
            "The logo flies in piece by piece and snaps into place."), Clippy),
        new(Neon, Tr("Neonschild", "Neon sign"), Tr("Leuchtröhren gehen flackernd an, eine nach der anderen.", "Neon tubes flicker on, one after the other."), Clippy),
        new(Fill, Tr("Vollgetankt", "Filled up"), Tr("Der Wolf ist aus Glas und füllt sich beim Laden mit leuchtender Flüssigkeit.",
            "The wolf is made of glass and fills with glowing liquid while loading."), new[] { "#7CF5D9", "#19B8E0", "#2456E8" }),
        new(Sticker, Tr("Holo-Sticker", "Holo sticker"), Tr("Ein Glitzer-Sticker wird direkt auf den Bildschirm geklebt.",
            "A glitter sticker gets stuck right onto the screen."), Clippy),
        new(Line, Tr("Ein Strich", "One line"), Tr("Eine einzige leuchtende Linie zeichnet den Wolf.", "A single glowing line draws the wolf."), Clippy),
        new(Awake, Tr("Aufgewacht", "Woken up"), Tr("Klein und ruhig: Hinter dem dösenden Wolf läuft der Film, am Ende macht er das Auge auf.",
            "Small and calm: film runs behind the dozing wolf, and at the end it opens its eye."), Clippy),
        new(Origami, "Origami", Tr("Der Wolf faltet sich aus Papier auf, Dreieck für Dreieck.", "The wolf unfolds from paper, triangle by triangle."), Clippy),
        new(Watercolor, Tr("Wasserfarbe", "Watercolor"), Tr("Farbtropfen fallen auf einen Wolf aus Papier und verlaufen ineinander.",
            "Drops of paint fall onto a paper wolf and run into each other."), Clippy),
        new(Scales, Tr("Schuppen", "Scales"), Tr("Hunderte Plättchen drehen sich in einer Welle auf ihre bunte Seite und glitzern am Ende.",
            "Hundreds of tiles flip to their colorful side in a wave and glitter at the end."), Clippy),
        new(Ribbons, Tr("Bänder", "Ribbons"), Tr("Farbige Bänder kommen von links und rechts und legen sich zum Wolf zusammen.",
            "Colored ribbons come in from left and right and form the wolf."), Clippy),
        new(Fire, Tr("Feuer", "Fire"), Tr("Der Wolf fängt von unten Feuer, am Ende steht er komplett in Flammen.",
            "The wolf catches fire from below and is fully ablaze at the end."), Clippy),
        new(Rain, Tr("Zeichenregen", "Letter rain"), Tr("Leuchtende Buchstaben regnen herunter und bleiben dort stehen, wo der Wolf ist.",
            "Glowing letters rain down and stick where the wolf is."), Clippy),
        new(Bars, "Equalizer", Tr("Bunte Balken tanzen wie zur Musik und wachsen zum Wolf zusammen.", "Colorful bars dance as if to music and grow into the wolf."), Clippy),
        new(Waves, Tr("Klangwellen", "Sound waves"), Tr("Viele feine Linien wölben sich zum Wolf auf, wie auf einem Plattencover.",
            "Many fine lines rise up into the wolf, like on an album cover."), Clippy),
        new(Synthwave, "Synthwave", Tr("Achtziger pur: Neon-Gitter, gestreifte Sonne, und der Wolf geht mit ihr auf.",
            "Pure eighties: neon grid, striped sun, and the wolf rises with it."), Clippy),
        new(Card, Tr("Karte", "Card"), Tr("Der bisherige Startbildschirm mit Logo und Ladebalken.", "The previous splash screen with logo and loading bar."), new[] { "#6B4FD8", "#9A7BFF", "#D26BB0" }),
    };

    public static readonly IReadOnlyList<SplashPreset> Presets = new SplashPreset[]
    {
        new("Clippy", Clippy),
        new(Tr("Ozean", "Ocean"), new[] { "#7CF5D9", "#19B8E0", "#2456E8" }),
        new("Lava", new[] { "#FFD23F", "#FF7A18", "#D7263D" }),
        new(Tr("Gift", "Poison"), new[] { "#D9FF4A", "#4CD964", "#0B8F6A" }),
        new(Tr("Eis", "Ice"), new[] { "#FFFFFF", "#A9E4FF", "#5B9DFF" }),
        new(Tr("Regenbogen", "Rainbow"), new[] { "#FF4D5E", "#FF9F1C", "#FFE14D", "#3DDC84", "#3DA5FF", "#A06CFF" }),
    };

    /// <summary>Design zur Kennung; unbekannt oder leer = Standard.</summary>
    public static SplashDesign Find(string? id) =>
        All.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All.First(d => d.Id == Default);

    /// <summary>Welcher bei diesem Start gezeigt wird. „Zufällig“ wechselt zwischen den angehakten und nimmt nie zweimal
    /// hintereinander denselben (außer es ist nur einer angehakt).</summary>
    public static SplashDesign Pick(SplashSettings settings, Random random)
    {
        if (!settings.IsRandom)
        {
            return Find(settings.Design);
        }

        var chosen = RandomChoices(settings);
        var choices = chosen.Count == 1 ? chosen : chosen.Where(d => d.Id != settings.LastRandom).ToList();
        return choices[random.Next(choices.Count)];
    }

    /// <summary>Zwischen welchen „Zufällig“ wechselt; ist nichts (Bekanntes) angehakt, sind es alle.</summary>
    public static IReadOnlyList<SplashDesign> RandomChoices(SplashSettings settings)
    {
        var chosen = All.Where(settings.IsInRandom).ToList();
        return chosen.Count > 0 ? chosen : All;
    }

    /// <summary>
    /// Farbe an der Stelle <paramref name="position"/> (0 = oben/erste, 1 = unten/letzte) des Verlaufs aus <paramref name="colors"/>.
    /// </summary>
    public static string ColorAt(IReadOnlyList<string> colors, double position)
    {
        if (colors.Count == 1)
        {
            return colors[0];
        }

        var x = Math.Clamp(position, 0, 1) * (colors.Count - 1);
        var i = Math.Min((int)x, colors.Count - 2);
        return Mix(colors[i], colors[i + 1], x - i);
    }

    /// <summary>Mischt zwei Farben "#RRGGBB" (0 = erste, 1 = zweite).</summary>
    public static string Mix(string from, string to, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        int Channel(string hex, int at) => Convert.ToInt32(hex.Substring(at, 2), 16);
        int Blend(int at) => (int)Math.Round(Channel(from, at) + ((Channel(to, at) - Channel(from, at)) * amount));
        return $"#{Blend(1):X2}{Blend(3):X2}{Blend(5):X2}";
    }
}
