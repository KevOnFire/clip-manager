using ClipManager.Core.Settings;

namespace ClipManager.Core.Splash;

/// <summary>Ein Startbildschirm zur Auswahl. <paramref name="Colors"/> = Farben, solange man keine eigenen gewählt hat (oben nach unten).</summary>
public sealed record SplashDesign(string Id, string Name, string Hint, IReadOnlyList<string> Colors);

/// <summary>Eine fertige Farbmischung zum Anklicken.</summary>
public sealed record SplashPreset(string Name, IReadOnlyList<string> Colors);

/// <summary>Alle Startbildschirme (Auswahl von Kev, 23.12.2026; „Aufgewacht“ 25.12.2026).</summary>
public static class SplashDesigns
{
    public const string Build = "baukasten";
    public const string Neon = "neon";
    public const string Fill = "tank";
    public const string Sticker = "sticker";
    public const string Line = "strich";
    public const string Awake = "aufgewacht";
    public const string Card = "karte";

    /// <summary>Statt einer Kennung: bei jedem Start ein anderer.</summary>
    public const string Random = "zufall";

    public const string Default = Fill;

    private static readonly string[] Clippy = { "#8B6CFF", "#C564CB", "#FF5C9A" };

    public static readonly IReadOnlyList<SplashDesign> All = new SplashDesign[]
    {
        new(Build, "Baukasten", "Das Logo fliegt in Einzelteilen rein und rastet Stück für Stück ein.", Clippy),
        new(Neon, "Neonschild", "Leuchtröhren gehen flackernd an, eine nach der anderen.", Clippy),
        new(Fill, "Vollgetankt", "Der Wolf ist aus Glas und füllt sich beim Laden mit leuchtender Flüssigkeit.", new[] { "#7CF5D9", "#19B8E0", "#2456E8" }),
        new(Sticker, "Holo-Sticker", "Ein Glitzer-Sticker wird direkt auf den Bildschirm geklebt.", Clippy),
        new(Line, "Ein Strich", "Eine einzige leuchtende Linie zeichnet den Wolf.", Clippy),
        new(Awake, "Aufgewacht", "Klein und ruhig: Hinter dem dösenden Wolf läuft der Film, am Ende macht er das Auge auf.", Clippy),
        new(Card, "Karte", "Der bisherige Startbildschirm mit Logo und Ladebalken.", new[] { "#6B4FD8", "#9A7BFF", "#D26BB0" }),
    };

    public static readonly IReadOnlyList<SplashPreset> Presets = new SplashPreset[]
    {
        new("Clippy", Clippy),
        new("Ozean", new[] { "#7CF5D9", "#19B8E0", "#2456E8" }),
        new("Lava", new[] { "#FFD23F", "#FF7A18", "#D7263D" }),
        new("Gift", new[] { "#D9FF4A", "#4CD964", "#0B8F6A" }),
        new("Eis", new[] { "#FFFFFF", "#A9E4FF", "#5B9DFF" }),
        new("Regenbogen", new[] { "#FF4D5E", "#FF9F1C", "#FFE14D", "#3DDC84", "#3DA5FF", "#A06CFF" }),
    };

    /// <summary>Design zur Kennung; unbekannt oder leer = Standard.</summary>
    public static SplashDesign Find(string? id) =>
        All.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All.First(d => d.Id == Default);

    /// <summary>Welcher bei diesem Start gezeigt wird. „Zufällig“ nimmt nie zweimal hintereinander denselben.</summary>
    public static SplashDesign Pick(SplashSettings settings, Random random)
    {
        if (!settings.IsRandom)
        {
            return Find(settings.Design);
        }

        var choices = All.Where(d => d.Id != settings.LastRandom).ToList();
        return choices[random.Next(choices.Count)];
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
