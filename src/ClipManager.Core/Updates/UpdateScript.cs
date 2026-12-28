namespace ClipManager.Core.Updates;

/// <summary>
/// Baut das kleine Windows-Skript, das nach dem Beenden des Programms die neuen Dateien
/// über den Programmordner kopiert und das Programm neu startet.
/// (Ein laufendes Programm kann sich unter Windows nicht selbst überschreiben.)
/// </summary>
public static class UpdateScript
{
    public static string Build(int processId, string stagingDirectory, string appDirectory, string exeName)
    {
        var staging = stagingDirectory.TrimEnd('\\', '/');
        var app = appDirectory.TrimEnd('\\', '/');
        return string.Join("\r\n", new[]
        {
            "@echo off",
            "chcp 65001 >nul",
            ":wait",
            $"tasklist /FI \"PID eq {processId}\" 2>nul | find \"{processId}\" >nul",
            "if not errorlevel 1 (",
            "  timeout /t 1 /nobreak >nul",
            "  goto wait",
            ")",
            // Mini-Programm der Clip-Einblendung zumachen, sonst ist seine exe gesperrt (Clippy startet es wieder)
            $"if exist \"{app}\\ClippyMini.exe\" start \"\" /wait \"{app}\\ClippyMini.exe\" --beenden",
            // Dann die eingebaute Aufnahme. Diese Reihenfolge, weil das Mini-Programm sie sonst wieder startet
            $"if exist \"{app}\\rekorder\\ClippyRekorder.exe\" start \"\" /wait \"{app}\\rekorder\\ClippyRekorder.exe\" --beenden",
            $"robocopy \"{staging}\" \"{app}\" /E /R:10 /W:1 /NFL /NDL /NJH /NJS /NP >nul",
            $"start \"\" \"{app}\\{exeName}\"",
            $"rmdir /S /Q \"{staging}\" >nul 2>&1",
            "(goto) 2>nul & del \"%~f0\"",
            string.Empty,
        });
    }

    /// <summary>
    /// Für installierte Versionen: wartet, bis das Programm zu ist, und startet dann den neuen Installer
    /// unsichtbar im Update-Modus (gleicher Ordner, gleiche Rechte, Verknüpfungen bleiben). Der Installer
    /// startet Clippy danach selbst wieder. Liegt Clippy unter "Programme", fragt Windows einmal nach Adminrechten.
    /// </summary>
    public static string BuildSetup(int processId, string setupPath)
    {
        return string.Join("\r\n", new[]
        {
            "@echo off",
            "chcp 65001 >nul",
            ":wait",
            $"tasklist /FI \"PID eq {processId}\" 2>nul | find \"{processId}\" >nul",
            "if not errorlevel 1 (",
            "  timeout /t 1 /nobreak >nul",
            "  goto wait",
            ")",
            $"\"{setupPath}\" {SetupArguments}",
            $"del \"{setupPath}\" >nul 2>&1",
            "(goto) 2>nul & del \"%~f0\"",
            string.Empty,
        });
    }

    /// <summary>Schalter für den Installer: Fortschritt zeigen, sonst nichts fragen, Update-Modus, Sprache wie Clippy (siehe installer/Clippy.iss).</summary>
    public static string SetupArguments => "/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /UPDATE /LANG=" + (Translation.English ? "en" : "de");
}
