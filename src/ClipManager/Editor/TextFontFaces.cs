using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClipManager.Core;
using ClipManager.Core.Editing;

namespace ClipManager.Editor;

/// <summary>Schriften für Text-Objekte: mitgelieferte (Fonts/ in der exe) und eigene Dateien. Vorschau, Auswahl und Export nehmen dieselben.</summary>
internal static class TextFontFaces
{
    private sealed record Face(string Name, FontFamily Family, FontWeight Weight, FontStyle Style, FontStretch Stretch);

    private static readonly Dictionary<string, Face?> Faces = new();
    private static readonly Face Standard = new("Segoe UI", new FontFamily("Segoe UI"), FontWeights.Bold, FontStyles.Normal, FontStretches.Normal);

    /// <summary>Ordner für die Kopien eigener Schriften.</summary>
    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager", "Schriften");

    public static void Apply(TextBlock text, string? id)
    {
        var face = Find(id) ?? Standard;
        text.FontFamily = face.Family;
        text.FontWeight = face.Weight;
        text.FontStyle = face.Style;
        text.FontStretch = face.Stretch;
    }

    public static string NameOf(string? id) => (Find(id) ?? Standard).Name;

    /// <summary>Lässt sich die Schrift laden (Datei da und in Ordnung)?</summary>
    public static bool Exists(string id) => Find(id) != null;

    private static Face? Find(string? id)
    {
        if (id == null)
        {
            return null;
        }

        if (!Faces.TryGetValue(id, out var face))
        {
            face = TextFonts.Find(id) is { } font
                ? new Face(font.Name, new FontFamily(new Uri("pack://application:,,,/"), "./Fonts/#" + font.Family), FontWeights.Normal, FontStyles.Normal, FontStretches.Normal)
                : LoadCustom(id);
            Faces[id] = face;
        }

        return face;
    }

    private static Face? LoadCustom(string id)
    {
        if (TextFonts.CustomFile(id) is not { } file)
        {
            return null;
        }

        var path = Path.Combine(Folder, file);
        try
        {
            if (!File.Exists(path))
            {
                Log.Info($"Eigene Schrift fehlt: {file}");
                return null;
            }

            // Dicke und Neigung aus der Datei, sonst macht WPF eine schon fette Schrift dünn oder noch fetter
            var glyphs = new GlyphTypeface(new Uri(path));
            var name = English(glyphs.FamilyNames);
            var family = new FontFamily(new Uri(Folder + "/"), "./" + file + "#" + name);
            var style = English(glyphs.FaceNames);
            var shown = style is "" or "Regular" or "Normal" ? name : $"{name} {style}";
            return new Face(shown, family, glyphs.Weight, glyphs.Style, glyphs.Stretch);
        }
        catch (Exception ex)
        {
            // Kaputte Schriftdateien werfen je nach Fehler ganz verschiedene Ausnahmen
            Log.Error($"Eigene Schrift \"{file}\" konnte nicht geladen werden", ex);
            return null;
        }
    }

    private static string English(IDictionary<CultureInfo, string> names) =>
        names.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out var name) ? name : names.Values.FirstOrDefault() ?? "";

    /// <summary>Datei übernehmen. Null, wenn es keine brauchbare Schrift ist (die Kopie kommt dann wieder weg).</summary>
    public static string? Import(string file)
    {
        var id = TextFonts.Import(file, Folder);
        Faces.Remove(id);
        if (Exists(id))
        {
            return id;
        }

        try
        {
            File.Delete(Path.Combine(Folder, TextFonts.CustomFile(id)!));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Kaputte Schrift konnte nicht gelöscht werden", ex);
        }

        return null;
    }
}
