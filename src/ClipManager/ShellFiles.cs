using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace ClipManager;

/// <summary>Windows-Funktionen rund um Dateien: Papierkorb, Explorer, Standard-Player.</summary>
internal static class ShellFiles
{
    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;

    /// <summary>Windows fragt nach, wenn die Datei nicht in den Papierkorb passt und ganz weg wäre.</summary>
    private const ushort FofWantNukeWarning = 0x4000;
    private const int ErrorCancelled = 1223;
    private const int DeOpCancelled = 0x75;

    /// <summary>Die Nachfrage von Windows („endgültig löschen?“) wurde abgelehnt, die Datei ist noch da.</summary>
    public sealed class RecycleCanceledException : IOException
    {
        public RecycleCanceledException()
            : base(Tr("Nichts gelöscht, die Datei ist noch da.", "Nothing deleted, the file is still there."))
        {
        }
    }

    /// <summary>
    /// Wie <see cref="MoveToRecycleBin"/>, probiert es aber kurz weiter: Player und FFmpeg brauchen manchmal einen Moment,
    /// bis die Datei wirklich frei ist.
    /// </summary>
    public static async Task MoveToRecycleBinWithRetryAsync(string path, int attempts = 8)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                MoveToRecycleBin(path);
                return;
            }
            catch (IOException ex) when (attempt < attempts && ex is not RecycleCanceledException)
            {
                await Task.Delay(400);
            }
        }
    }

    /// <summary>
    /// Verschiebt eine Datei in den Papierkorb (wiederherstellbar). Geht das nicht (Netzlaufwerk, USB-Stick, Datei zu groß,
    /// Papierkorb aus), fragt Windows vorher, ob sie endgültig weg soll.
    /// </summary>
    public static void MoveToRecycleBin(string path)
    {
        var op = new ShFileOpStruct
        {
            hwnd = GetActiveWindow(),
            wFunc = FoDelete,
            pFrom = path + "\0\0",
            fFlags = (ushort)(FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi | FofWantNukeWarning),
        };

        var result = SHFileOperation(ref op);
        // Abgebrochen meldet Windows auch, wenn es selbst aufgibt, weil die Datei noch offen ist. Das ist kein „Nein“:
        // dann unten der normale Fehler, damit es nochmal probiert und gemeldet wird.
        var aborted = result is ErrorCancelled or DeOpCancelled || (result == 0 && op.fAnyOperationsAborted);
        if (aborted && IsFree(path))
        {
            throw new RecycleCanceledException();
        }

        if (result != 0 || op.fAnyOperationsAborted)
        {
            throw new IOException(Tr($"Die Datei konnte nicht in den Papierkorb verschoben werden (Fehler {result}). Ist sie noch in einem anderen Programm offen?",
                $"The file couldn't be moved to the Recycle Bin (error {result}). Is it still open in another program?"));
        }
    }

    /// <summary>True, wenn die Datei da ist und kein anderes Programm sie offen hat.</summary>
    private static bool IsFree(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void ShowInExplorer(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });

    public static void OpenWithDefaultApp(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            ShowInExplorer(path);
        }
    }

    /// <summary>Legt eine Windows-Verknüpfung (.lnk) an oder überschreibt sie. windowStyle: 1 = normal, 7 = minimiert.</summary>
    public static void CreateShortcut(
        string shortcut, string target, string description, string arguments = "", string? workingDirectory = null, int windowStyle = 1)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException(Tr("Windows-Verknüpfungen gehen hier nicht.",
            "Windows shortcuts don't work here."));
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(shortcut);
            link.TargetPath = target;
            link.Arguments = arguments;
            link.WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(target) ?? string.Empty;
            link.Description = description;
            link.IconLocation = target + ",0";
            link.WindowStyle = windowStyle;
            link.Save();
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct lpFileOp);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }
}
