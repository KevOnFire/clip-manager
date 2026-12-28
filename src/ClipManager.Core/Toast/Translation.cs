using System.Globalization;
using System.Runtime.InteropServices;

namespace ClipManager.Core;

/// <summary>
/// Sprache der Oberfläche: Deutsch, wenn Windows auf Deutsch steht, sonst Englisch (Kev 28.12.2026). In den Einstellungen lässt sie sich
/// auch fest wählen. Beide Texte stehen im Code nebeneinander: <c>Tr("Ton", "Audio")</c>, in XAML <c>{l:Tr 'Ton', 'Audio'}</c>.
/// Liegt im Ordner Toast, weil das Mini-Programm nur den mitbenutzt.
/// </summary>
public static partial class Translation
{
    public const string German = "de";
    public const string EnglishCode = "en";

    /// <summary>
    /// Gilt ab <see cref="Use"/> bis zum Ende des Programms. Ohne Aufruf (Tests) ist es Deutsch. Muss feststehen, bevor irgendein Text
    /// gebraucht wird, denn manche Listen werden nur einmal angelegt.
    /// </summary>
    public static bool English { get; private set; }

    /// <summary>So werden Zahlen und Datum geschrieben: „1,2 GB“ oder „1.2 GB“.</summary>
    public static CultureInfo Culture => _culture ??= CultureInfo.GetCultureInfo(English ? "en-US" : "de-DE");

    // Erst bei Bedarf: Das Mini-Programm ist ohne Sprachdaten gebaut und bekäme hier einen Fehler
    private static CultureInfo? _culture;

    /// <param name="choice">"de", "en" oder leer = wie Windows.</param>
    public static void Use(string? choice)
    {
        English = IsEnglish(choice, WindowsIsGerman);
        _culture = null;
    }

    public static bool IsEnglish(string? choice, Func<bool> windowsIsGerman) => choice?.Trim().ToLowerInvariant() switch
    {
        German => false,
        EnglishCode => true,
        _ => !windowsIsGerman(),
    };

    public static string Tr(string german, string english) => English ? english : german;

    /// <summary>Anzeigesprache von Windows (auch Österreich und Schweiz), nicht das Zahlenformat.</summary>
    public static bool WindowsIsGerman() => OperatingSystem.IsWindows() && (GetUserDefaultUILanguage() & 0x3FF) == 0x07;

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();
}
