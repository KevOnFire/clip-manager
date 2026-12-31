using ClipManager.Core.Splash;

namespace ClipManager.Core.Settings;

/// <summary>Welcher Startbildschirm kommt und in welchen Farben.</summary>
public sealed class SplashSettings
{
    public const int MinColors = 1;
    public const int MaxColors = 8;

    /// <summary>Kennung aus <see cref="SplashDesigns"/> oder <see cref="SplashDesigns.Random"/>, null = nie gewählt, dann gilt der Standard.</summary>
    /// <remarks>Heißt in der Datei anders als in der ersten Beta: die hat dort den alten Standard (Baukasten) festgeschrieben.</remarks>
    [System.Text.Json.Serialization.JsonPropertyName("Chosen")]
    public string? Design { get; set; }

    /// <summary>Eigene Farben je Design ("#RRGGBB", oben nach unten). Fehlt eins, gelten seine Standardfarben.</summary>
    public Dictionary<string, List<string>> Colors { get; set; } = new();

    /// <summary>Bei „Zufällig“: welcher zuletzt dran war (kommt nicht gleich nochmal).</summary>
    public string? LastRandom { get; set; }

    /// <summary>
    /// Bei „Zufällig“: zwischen diesen wird gewechselt (Kennungen). Null = zwischen allen, auch denen, die später dazukommen.
    /// Leer (alle abgewählt) zählt wie alle, damit immer einer kommt.
    /// </summary>
    public List<string>? RandomFrom { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsRandom => string.Equals(Design, SplashDesigns.Random, StringComparison.OrdinalIgnoreCase);

    /// <summary>Ist das Design bei „Zufällig“ angehakt?</summary>
    public bool IsInRandom(SplashDesign design) => RandomFrom?.Contains(design.Id, StringComparer.OrdinalIgnoreCase) ?? true;

    /// <summary>Haken bei „Zufällig“ setzen oder wegnehmen.</summary>
    public void SetInRandom(SplashDesign design, bool on)
    {
        var chosen = SplashDesigns.All.Where(d => d == design ? on : IsInRandom(d)).Select(d => d.Id).ToList();
        RandomFrom = chosen.Count == SplashDesigns.All.Count ? null : chosen;
    }

    /// <summary>Farben eines Designs: eigene (nur gültige, höchstens <see cref="MaxColors"/>), sonst seine Standardfarben.</summary>
    public IReadOnlyList<string> ColorsFor(SplashDesign design)
    {
        if (Colors is { } all && all.TryGetValue(design.Id, out var own) && own != null)
        {
            var valid = own.Where(AppSettings.IsHexColor).Take(MaxColors).ToList();
            if (valid.Count >= MinColors)
            {
                return valid;
            }
        }

        return design.Colors;
    }

    /// <summary>Hat das Design eigene Farben, die von seinen Standardfarben abweichen?</summary>
    public bool HasOwnColors(SplashDesign design) =>
        !ColorsFor(design).SequenceEqual(design.Colors, StringComparer.OrdinalIgnoreCase);

    public void SetColors(SplashDesign design, IEnumerable<string> colors)
    {
        Colors ??= new();
        var list = colors.Where(AppSettings.IsHexColor).Take(MaxColors).ToList();
        if (list.Count >= MinColors)
        {
            Colors[design.Id] = list;
        }
    }

    public void ResetColors(SplashDesign design) => Colors?.Remove(design.Id);

    /// <summary>Schiebt die Farbe an Platz <paramref name="from"/> auf Platz <paramref name="to"/>, die anderen rücken nach.</summary>
    public static List<string> Move(IReadOnlyList<string> colors, int from, int to)
    {
        var list = colors.ToList();
        if (from < 0 || from >= list.Count)
        {
            return list;
        }

        var color = list[from];
        list.RemoveAt(from);
        list.Insert(Math.Clamp(to, 0, list.Count), color);
        return list;
    }
}
