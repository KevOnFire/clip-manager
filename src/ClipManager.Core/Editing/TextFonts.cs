using System.Security.Cryptography;

namespace ClipManager.Core.Editing;

/// <summary>Gruppe in der Schrift-Auswahl.</summary>
public enum TextFontGroup
{
    Clean,
    Bold,
    Comic,
    Gaming,
    Pixel,
    Handwriting,
    Horror,
}

/// <summary>
/// Eine mitgelieferte Schrift. Family = Name in der Schriftdatei (Dateien: src/ClipManager/Fonts),
/// Scale = Ausgleich für die Auswahl, weil manche Schriften bei gleicher Größe viel kleiner wirken.
/// </summary>
public sealed record TextFont(string Id, string Name, string Family, TextFontGroup Group, double Scale = 1);

/// <summary>Schriften für Text-Objekte (alle frei: SIL OFL oder Apache 2.0, siehe lizenzen/schriften).</summary>
public static class TextFonts
{
    public static readonly IReadOnlyList<TextFont> All =
    [
        new("inter", "Inter", "Clippy Inter", TextFontGroup.Clean),
        new("montserrat", "Montserrat", "Clippy Montserrat", TextFontGroup.Clean, 0.95),
        new("oswald", "Oswald", "Clippy Oswald", TextFontGroup.Clean, 1.1),
        new("teko", "Teko", "Clippy Teko", TextFontGroup.Clean, 1.35),
        new("archivo", "Archivo Black", "Archivo Black", TextFontGroup.Clean, 0.95),
        new("anton", "Anton", "Anton", TextFontGroup.Bold, 1.1),
        new("bebas", "Bebas Neue", "Bebas Neue", TextFontGroup.Bold, 1.3),
        new("bowlby", "Bowlby One", "Bowlby One SC", TextFontGroup.Bold, 0.85),
        new("rubikmono", "Rubik Mono", "Rubik Mono One", TextFontGroup.Bold, 0.75),
        new("bungee", "Bungee", "Bungee", TextFontGroup.Bold, 0.8),
        new("bangers", "Bangers", "Bangers", TextFontGroup.Comic, 1.2),
        new("luckiest", "Luckiest Guy", "Luckiest Guy", TextFontGroup.Comic, 0.95),
        new("lilita", "Lilita One", "Lilita One", TextFontGroup.Comic, 1.05),
        new("titan", "Titan One", "Titan One", TextFontGroup.Comic, 0.9),
        new("fredoka", "Fredoka", "Clippy Fredoka", TextFontGroup.Comic),
        new("michroma", "Michroma", "Michroma", TextFontGroup.Gaming, 0.75),
        new("audiowide", "Audiowide", "Audiowide", TextFontGroup.Gaming, 0.85),
        new("russo", "Russo One", "Russo One", TextFontGroup.Gaming, 0.95),
        new("blackops", "Black Ops One", "Black Ops One", TextFontGroup.Gaming, 0.95),
        new("righteous", "Righteous", "Righteous", TextFontGroup.Gaming),
        new("pressstart", "Press Start 2P", "Press Start 2P", TextFontGroup.Pixel, 0.55),
        new("silkscreen", "Silkscreen", "Silkscreen", TextFontGroup.Pixel, 0.8),
        new("vt323", "VT323", "VT323", TextFontGroup.Pixel, 1.4),
        new("marker", "Permanent Marker", "Permanent Marker", TextFontGroup.Handwriting, 0.95),
        new("caveat", "Caveat Brush", "Caveat Brush", TextFontGroup.Handwriting, 1.25),
        new("pacifico", "Pacifico", "Pacifico", TextFontGroup.Handwriting, 0.9),
        new("creepster", "Creepster", "Creepster", TextFontGroup.Horror, 1.15),
        new("nosifer", "Nosifer", "Nosifer", TextFontGroup.Horror, 0.65),
    ];

    public static string GroupName(TextFontGroup group) => group switch
    {
        TextFontGroup.Clean => Tr("Schlicht", "Clean"),
        TextFontGroup.Bold => Tr("Fett", "Bold"),
        TextFontGroup.Handwriting => Tr("Handschrift", "Handwriting"),
        _ => group.ToString(),
    };

    /// <summary>Mitgelieferte Schrift zur Id, null = Standard-Schrift, eigene Datei oder unbekannt.</summary>
    public static TextFont? Find(string? id) => All.FirstOrDefault(f => f.Id == id);

    // ---------- Eigene Schriften ----------

    public static readonly string[] Extensions = [".ttf", ".otf"];

    private const string CustomPrefix = "datei:";

    /// <summary>Id einer eigenen Schrift: „datei:“ + Dateiname der Kopie im Schriften-Ordner.</summary>
    public static string CustomId(string fileName) => CustomPrefix + Path.GetFileName(fileName);

    /// <summary>Dateiname der Kopie, null = keine eigene Schrift.</summary>
    public static string? CustomFile(string? id)
    {
        if (id == null || !id.StartsWith(CustomPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        // Nur ein Dateiname, nie ein Weg aus dem Ordner heraus
        var name = id[CustomPrefix.Length..];
        return name.Length > 0 && name == Path.GetFileName(name) && !name.Contains('\\') && IsSupported(name) ? name : null;
    }

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Kopiert die Schriftdatei (Name = Prüfsumme) und gibt ihre Id zurück.</summary>
    public static string Import(string source, string folder)
    {
        Directory.CreateDirectory(folder);
        string hash;
        using (var stream = File.OpenRead(source))
        {
            hash = Convert.ToHexString(SHA256.HashData(stream))[..40].ToLowerInvariant();
        }

        var name = hash + Path.GetExtension(source).ToLowerInvariant();
        var target = Path.Combine(folder, name);
        if (!File.Exists(target))
        {
            File.Copy(source, target);
        }

        return CustomId(name);
    }

    /// <summary>Text für die Kacheln der Auswahl: der eigene, gekürzt auf ein paar Zeichen, sonst ein Beispiel.</summary>
    public static string Sample(string? text)
    {
        text = text?.Trim() ?? "";
        if (text.Length == 0 || text == "Text")
        {
            return "Clutch!";
        }

        if (text.Length <= 9)
        {
            return text;
        }

        // Lieber das erste Wort ganz als mitten im Wort abgeschnitten
        var word = text.Split(' ', 2)[0];
        if (word.Length <= 9)
        {
            return word;
        }

        var cut = char.IsHighSurrogate(text[7]) ? 7 : 8;
        return text[..cut] + "…";
    }
}
