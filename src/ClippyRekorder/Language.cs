using System.Globalization;
using System.Runtime.InteropServices;

namespace ClippyRekorder;

/// <summary>
/// Sprache der Meldungen und der Einstellseiten von OBS: Deutsch bei deutschem Windows, sonst Englisch. Wer in Clippy eine Sprache fest
/// gewählt hat, bekommt sie auch hier (Zeile <c>sprache=</c> in <c>einblendung.txt</c>). Gilt bis zum nächsten Start der Aufnahme.
/// </summary>
internal static partial class Language
{
    private static bool _english;

    /// <summary>Name der Sprachdatei in OBS.</summary>
    public static string ObsLocale => _english ? "en-US" : "de-DE";

    public static string Tr(string german, string english) => _english ? english : german;

    public static void Load() => _english = ReadChoice() switch
    {
        "de" => false,
        "en" => true,
        _ => !WindowsIsGerman(),
    };

    private static string ReadChoice()
    {
        try
        {
            const string Key = "sprache=";
            using var reader = new StreamReader(new FileStream(Files.ToastSettings, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith(Key, StringComparison.Ordinal))
                {
                    return line[Key.Length..].Trim();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dann eben wie Windows
        }

        return "";
    }

    private static bool WindowsIsGerman() => OperatingSystem.IsWindows()
        ? (GetUserDefaultUILanguage() & 0x3FF) == 0x07
        : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();
}
