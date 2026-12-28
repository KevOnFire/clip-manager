using System.IO;

namespace ClipManager;

/// <summary>
/// Clippys Eintrag im Startmenü. Erst damit kennt Windows Clippy als Programm: Die Suche findet „Clippy“ statt nur der Datei,
/// und im Rechtsklick-Menü gibt es „An Start anheften“. Anheften selbst darf ein Programm nicht, das macht nur der Nutzer.
/// Name und Ort sind dieselben wie beim Installer (installer/Clippy.iss), damit es nie zwei Einträge gibt.
/// </summary>
internal static class StartMenu
{
    private const string FileName = "Clippy.lnk";

    private static string UserShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), FileName);

    private static string CommonShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), FileName);

    /// <summary>Vom Installer „für alle Benutzer“ angelegt: braucht Adminrechte, lässt sich hier also nicht ausschalten.</summary>
    public static bool IsForAllUsers => File.Exists(CommonShortcut);

    public static bool IsEnabled => IsForAllUsers || File.Exists(UserShortcut);

    public static void Set(bool on)
    {
        if (!on)
        {
            File.Delete(UserShortcut);
            return;
        }

        var exe = Environment.ProcessPath ?? throw new InvalidOperationException(Tr("Der Ort von Clippy ist nicht bekannt.",
            "The location of Clippy is unknown."));
        Directory.CreateDirectory(Path.GetDirectoryName(UserShortcut)!);
        ShellFiles.CreateShortcut(UserShortcut, exe, Tr("Clips anschauen, schneiden und exportieren", "Watch, cut and export clips"));
    }
}
