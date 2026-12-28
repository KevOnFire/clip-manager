namespace ClipManager.Core.Toast;

/// <summary>
/// „Mit Adminrechten aufnehmen“: Läuft ein Spiel als Administrator, lässt Windows normale Programme nicht an sein Bild. Dann startet das
/// Mini-Programm die Aufnahme über eine Windows-Aufgabe mit Adminrechten, die Clippy einmal anlegt.
/// Was so startet, darf kein normales Programm austauschen können. Deshalb liegt dafür eine Kopie der Aufnahme unter „Programme“.
/// Clippy selbst, das Mini-Programm und die Einblendungen bleiben immer ohne Adminrechte.
/// </summary>
public static class RecorderAdmin
{
    /// <summary>Aufruf von <c>ClipManager.exe</c>, dahinter <c>an</c> und die Kennung (SID) des Benutzers, oder <c>aus</c> (Deinstallieren).</summary>
    public const string Argument = "--aufnahme-admin";

    /// <summary>Prüfsumme über den Quelltext der Aufnahme, schreibt der Build. So ist nur nach echten Änderungen eine neue Kopie nötig.</summary>
    public const string StampFile = "stand.txt";

    /// <summary>Alle Dateien der Aufnahme mit Prüfsummen, oben steht „build=“ und die Nummer. Schreibt der Build.</summary>
    public const string ListFile = "dateien.txt";

    /// <summary>GitHubs Bescheinigung, dass die Liste aus Clippys Build stammt. Prüfen tut sie die Kopie selbst.</summary>
    public const string ProofFile = "herkunft.json";

    /// <summary>Darin sagt das Mini-Programm der Kopie, wo die neue Aufnahme liegt.</summary>
    public static string SourceFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager", "aufnahme-quelle.txt");

    public const string ExeName = "ClippyRekorder.exe";

    public const string TaskFolder = "Clippy";

    private const string TaskPrefix = "Aufnahme ";

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Clippy Aufnahme");

    /// <summary>Jeder Benutzer am PC hat seine eigene Aufgabe.</summary>
    public static string TaskName(string sid) => $@"{TaskFolder}\{TaskPrefix}{sid}";

    public static bool IsTaskFile(string fileName) => fileName.StartsWith(TaskPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Ist die Kopie da und genauso neu wie die Aufnahme, die mit Clippy kam?</summary>
    public static bool IsReady(string recorderFolder) => IsReady(recorderFolder, Folder);

    public static bool IsReady(string recorderFolder, string adminFolder)
    {
        try
        {
            var stamp = Stamp(recorderFolder);
            return stamp.Length > 0 && stamp == Stamp(adminFolder) && File.Exists(Path.Combine(adminFolder, ExeName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Die Kopie ist zu alt, kann sich die neue Aufnahme beim Start aber selbst holen, ohne dass Windows nachfragt. Das können Kopien, die
    /// eine Dateiliste haben, und sie nehmen nur bescheinigte und nie ältere Versionen.
    /// </summary>
    public static bool CanRenew(string recorderFolder) => CanRenew(recorderFolder, Folder);

    public static bool CanRenew(string recorderFolder, string adminFolder)
    {
        try
        {
            return File.Exists(Path.Combine(adminFolder, ExeName)) && File.Exists(Path.Combine(recorderFolder, ProofFile))
                && BuildOf(adminFolder) is { } old && BuildOf(recorderFolder) is { } fresh && fresh >= old;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int? BuildOf(string folder)
    {
        var file = Path.Combine(folder, ListFile);
        return File.Exists(file) && File.ReadLines(file).FirstOrDefault() is { } line && line.StartsWith("build=", StringComparison.Ordinal)
            && int.TryParse(line[6..], out var build) ? build : null;
    }

    private static string Stamp(string folder)
    {
        var file = Path.Combine(folder, StampFile);
        return File.Exists(file) ? File.ReadAllText(file).Trim() : "";
    }
}
