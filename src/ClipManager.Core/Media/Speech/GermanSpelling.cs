namespace ClipManager.Core.Media.Speech;

/// <summary>
/// Das deutsche Whisper-Modell schreibt manchmal Schweizer Rechtschreibung („Spass“, „dreissig“, „Scheisse“), weil es auch
/// mit Schweizer Texten trainiert ist. Hier werden bekannte Wörter auf „ß“ zurückgesetzt. Nur ganze Wörter aus der Liste,
/// damit nichts Richtiges kaputtgeht („muss“, „dass“, „Boss“ bleiben).
/// </summary>
public static class GermanSpelling
{
    private static readonly Dictionary<string, string> Words = Build(
        "spaß spaßes spaßig späße spaßen dreißig dreißigste dreißigsten "
        + "groß große großen großer großes größer größere größeren größte größten größe großartig großartige großteil großbritannien "
        + "heiß heiße heißen heißer heißt hieß weiß weiße weißen weißer weißt "
        + "straße straßen außer außerdem außen draußen äußerst äußern "
        + "schließlich schließen schließt fuß füße fußball gruß grüße grüßen bloß "
        + "schieß schießen schießt erschießen erschießt abschießen "
        + "gießen genießen fließen fließt beißen beißt reißen reißt zerreißen "
        + "scheiß scheiße scheißegal süß süße süßen maßnahme maßnahmen regelmäßig mäßig gemäß "
        + "stoßen ließ ließen verließ stieß fleiß fleißig spieß soße schweiß kloß");

    private static Dictionary<string, string> Build(string list)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var word in list.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Contains('ß'))
            {
                map[word.Replace("ß", "ss")] = word;
            }
        }

        return map;
    }

    /// <summary>Ein Wort (mit Satzzeichen) korrigieren; Groß-/Kleinschreibung am Anfang bleibt.</summary>
    public static string Fix(string word)
    {
        var a = 0;
        var b = word.Length;
        while (a < b && !char.IsLetter(word[a]))
        {
            a++;
        }

        while (b > a && !char.IsLetter(word[b - 1]))
        {
            b--;
        }

        if (b - a < 4)
        {
            return word;
        }

        var core = word[a..b];
        if (!core.Contains("ss", StringComparison.OrdinalIgnoreCase) || !Words.TryGetValue(core.ToLowerInvariant(), out var fixedCore))
        {
            return word;
        }

        if (core.All(c => !char.IsLetter(c) || char.IsUpper(c)))
        {
            return word; // GANZ GROSS geschrieben: so lassen
        }

        if (char.IsUpper(core[0]))
        {
            fixedCore = char.ToUpperInvariant(fixedCore[0]) + fixedCore[1..];
        }

        return word[..a] + fixedCore + word[b..];
    }

    /// <summary>Alle Wörter eines erkannten Stücks korrigieren (nur bei Deutsch).</summary>
    public static void Apply(IEnumerable<Editing.CaptionWord> words)
    {
        foreach (var w in words)
        {
            w.Text = Fix(w.Text);
        }
    }
}
