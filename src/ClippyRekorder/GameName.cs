using System.Text;
using System.Text.RegularExpressions;

namespace ClippyRekorder;

/// <summary>
/// Macht aus dem, was ein Programm über sich verrät, einen kurzen Namen für die Clips. Emulatoren schreiben zum Beispiel alles Mögliche
/// in den Fenstertitel: „Eden | v0.2.1 | Clang 22.1.4 | Mario Kart 8 Deluxe (64-bit) | 4.0.0“ soll einfach „Eden“ heißen, egal was läuft.
/// </summary>
internal static partial class GameName
{
    private const int Longest = 60, LongestGuess = 40;

    /// <summary>Unbekanntes Programm: Name aus den Datei-Eigenschaften, sonst Fenstertitel, sonst exe (ohne Endung).</summary>
    public static string Guess(string? product, string title, string exe) =>
        Short(product is null || EngineNames().IsMatch(product) ? null : product) ?? Short(title) ?? Clean(ExeEndings().Replace(exe, "").Replace('_', ' ')) ?? exe;

    /// <summary>Nur der Anfang bis zum ersten Trenner, ohne Klammern, Versionsnummer und Technik-Zusätze. null = nichts übrig.</summary>
    private static string? Short(string? text)
    {
        if (text is null)
        {
            return null;
        }

        // Erst aufteilen: Clean macht aus „|“ ein Leerzeichen, danach sieht man die Teile nicht mehr
        foreach (var part in Separators().Split(text))
        {
            var name = Version().Replace(Brackets().Replace(part, " "), "");
            if (Clean(TechnicalEnd().Replace(name, "")) is { } clean && clean.Any(char.IsLetterOrDigit))
            {
                return Cut(clean, LongestGuess);
            }
        }

        return null;
    }

    /// <summary>Macht daraus einen Namen, der auch als Dateiname geht.</summary>
    public static string? Clean(string? name)
    {
        if (name is null)
        {
            return null;
        }

        var text = new StringBuilder();
        foreach (var letter in name)
        {
            if (letter is not ('®' or '™' or '©'))
            {
                text.Append(char.IsControl(letter) || "<>:\"/\\|?*".Contains(letter) ? ' ' : letter);
            }
        }

        var clean = Spaces().Replace(text.ToString(), " ").Trim(' ', '.');
        return clean.Length == 0 ? null : Cut(clean, Longest);
    }

    /// <summary>Zu lang: am letzten ganzen Wort aufhören.</summary>
    private static string Cut(string name, int longest)
    {
        if (name.Length <= longest)
        {
            return name;
        }

        var space = name.LastIndexOf(' ', longest);
        var end = space > longest / 2 ? space : char.IsHighSurrogate(name[longest - 1]) ? longest - 1 : longest;
        return name[..end].Trim(' ', '.');
    }

    // Steht in den Datei-Eigenschaften, wenn der Entwickler nichts eingetragen hat
    [GeneratedRegex("Unreal|UE4|UE5|BootstrapPackagedGame|Unity|Java|Electron|Godot|Windows", RegexOptions.IgnoreCase)]
    private static partial Regex EngineNames();

    // Nur mit Leerzeichen davor und dahinter, „Half-Life“ und „NieR:Automata“ bleiben ganz. Bei „|“ reicht das Zeichen
    [GeneratedRegex(@"\s*\|\s*|\s+[-–—:·•]\s+")]
    private static partial Regex Separators();

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")]
    private static partial Regex Brackets();

    // „Minecraft 1.21.4 …“, „Spiel v2.0-beta …“: ab der Versionsnummer kommt nichts Brauchbares mehr. Steht sie ganz vorne, bleibt sie
    [GeneratedRegex(@"(?<=\w\W*)\s(v|ver|version)?[. ]?\d+\.\d\S*.*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Version();

    [GeneratedRegex(@"([\s,]+(dx ?\d\d|directx ?\d\d|d3d\d\d|vulkan|opengl|x64|x86|(64|32)[- ]?bit))+\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex TechnicalEnd();

    [GeneratedRegex(@"([-_.](Win64|Win32|WinGDK|Shipping|x64|x86|dx11|dx12|vulkan))+$", RegexOptions.IgnoreCase)]
    private static partial Regex ExeEndings();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
