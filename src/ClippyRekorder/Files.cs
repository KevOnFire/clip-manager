namespace ClippyRekorder;

/// <summary>Wo alles liegt. Clippy, das Tray-Programm und die Aufnahme sind eigene Programme und treffen sich nur an diesen Dateien.</summary>
internal static class Files
{
    /// <summary>Nur zum Testen: anderer Ordner statt %AppData%\ClipManager.</summary>
    private static readonly string? Test = Environment.GetEnvironmentVariable("CLIPPY_REKORDER_DATEN");

    private static readonly string Shared = Test ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager");

    private static readonly string Own = Test ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipManager", "aufnahme");

    /// <summary>Schreibt Clippy, die Aufnahme liest nur.</summary>
    public static string Settings { get; } = Path.Combine(Shared, "aufnahme.json");

    /// <summary>Schreibt Clippy fürs Tray-Programm. Hier zählt nur die gewählte Sprache.</summary>
    public static string ToastSettings { get; } = Path.Combine(Shared, "einblendung.txt");

    /// <summary>Schreibt die Aufnahme, Clippy und das Tray-Programm lesen nur.</summary>
    public static string Status { get; } = Path.Combine(Shared, "aufnahme-stand.txt");

    /// <summary>Liegt da, solange pausiert ist, siehe <see cref="PauseNote"/>. Clippy löscht sie, wenn man die Aufnahme neu einschaltet.</summary>
    public static string Pause { get; } = Path.Combine(Shared, "aufnahme-pause.txt");

    /// <summary>Schreibt das Tray-Programm für die Kopie mit Adminrechten: wo Clippys Aufnahme liegt, siehe <see cref="Renewal"/>.</summary>
    public static string NewVersion { get; } = Path.Combine(Shared, "aufnahme-quelle.txt");

    /// <summary>Dorthin legt Clippy die Kopie, die mit Adminrechten läuft.</summary>
    public static string AdminCopy { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Clippy Aufnahme");

    public static string LogFolder => Own;

    /// <summary>Geräte, bei denen die Aufnahme im Lautstärkemixer stehen bleibt, siehe <see cref="MixerEntry"/>.</summary>
    public static string MixerVisible { get; } = Path.Combine(Own, "mixer-sichtbar.txt");

    public static string Program { get; } = AppContext.BaseDirectory;

    /// <summary>
    /// Absichtlich ein Pfad, den es nie geben kann, denn der „Ordner“ davor ist eine Datei. OBS-Module bekommen ihn als Platz für eigene
    /// Dateien. Das Modul für die Spielaufnahme fragt sonst bei jedem Start bei obsproject.com nach einer neuen Liste mit Spiele-Problemen.
    /// Ohne Platz dafür fängt es gar nicht erst an. Die Liste, die OBS mitbringt, benutzt es trotzdem.
    /// </summary>
    public static string NoModuleFolder => (Environment.ProcessPath ?? Path.Combine(Program, "obs.dll")) + "/kein-ordner";
}
