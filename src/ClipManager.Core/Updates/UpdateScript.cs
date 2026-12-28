namespace ClipManager.Core.Updates;

/// <summary>
/// Baut das kleine Windows-Skript, das nach dem Beenden des Programms die neuen Dateien
/// über den Programmordner kopiert und das Programm neu startet.
/// (Ein laufendes Programm kann sich unter Windows nicht selbst überschreiben.)
/// </summary>
public static class UpdateScript
{
    /// <summary>So lange darf Clippy zum Beenden brauchen. Alles ist da längst gespeichert, danach hängt es wirklich (z. B. an einem Ton-Treiber).</summary>
    private const int PatienceSeconds = 30;

    /// <summary>
    /// Wartet, bis das Programm zu ist, und beendet es nach <paramref name="seconds"/> hart. Vorher wartete das Update ewig, und Clippy ließ sich
    /// auch nicht neu starten. Immer Nummer und Name zusammen: Windows vergibt Nummern neu, und ein fremdes Programm darf es nie treffen.
    /// </summary>
    private static string WaitForEnd(int processId, string exeName, int seconds)
    {
        var clippy = $"/FI \"PID eq {processId}\" /FI \"IMAGENAME eq {exeName}\"";
        return string.Join("\r\n",
            "set waited=0",
            ":wait",
            $"tasklist {clippy} 2>nul | find \"{processId}\" >nul",
            "if errorlevel 1 goto closed",
            "set /a waited+=1",
            $"if %waited% gtr {seconds + 10} goto closed",
            $"if %waited% gtr {seconds} taskkill /F {clippy} >nul 2>&1",
            "ping -n 2 127.0.0.1 >nul", // eine Sekunde
            "goto wait",
            ":closed");
    }

    public static string Build(int processId, string stagingDirectory, string appDirectory, string exeName, int patience = PatienceSeconds)
    {
        var staging = stagingDirectory.TrimEnd('\\', '/');
        var app = appDirectory.TrimEnd('\\', '/');
        return string.Join("\r\n", new[]
        {
            "@echo off",
            "chcp 65001 >nul",
            WaitForEnd(processId, exeName, patience),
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
    public static string BuildSetup(int processId, string setupPath, string exeName = "ClipManager.exe", int patience = PatienceSeconds)
    {
        return string.Join("\r\n", new[]
        {
            "@echo off",
            "chcp 65001 >nul",
            WaitForEnd(processId, exeName, patience),
            $"\"{setupPath}\" {SetupArguments}",
            $"del \"{setupPath}\" >nul 2>&1",
            "(goto) 2>nul & del \"%~f0\"",
            string.Empty,
        });
    }

    /// <summary>Schalter für den Installer: Fortschritt zeigen, sonst nichts fragen, Update-Modus, Sprache wie Clippy (siehe installer/Clippy.iss).</summary>
    public static string SetupArguments => "/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /UPDATE /LANG=" + (Translation.English ? "en" : "de");
}
