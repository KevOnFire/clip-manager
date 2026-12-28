using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ClipManager.Core;
using ClipManager.Core.Obs;
using ClipManager.Core.Toast;

namespace ClipManager.Recording;

/// <summary>
/// Richtet „Mit Adminrechten aufnehmen“ ein und wieder aus (<see cref="RecorderAdmin"/>). Dafür startet Clippy sich selbst einmal mit
/// Adminrechten, macht nur das und geht wieder zu.
/// </summary>
internal static class AdminSetup
{
    private const int Cancelled = 1223;

    /// <summary>Eingeschaltet und eingerichtet.</summary>
    public static bool IsReady => RecorderAdmin.IsReady(Path.GetDirectoryName(OwnRecorder.ExePath)!);

    /// <summary>Nach einem Update holt sich die Kopie die neue Aufnahme beim nächsten Start selbst, ohne Nachfrage.</summary>
    public static bool RenewsItself => RecorderAdmin.CanRenew(Path.GetDirectoryName(OwnRecorder.ExePath)!);

    /// <summary>
    /// Nur Konten mit Adminrechten, bei denen Windows normalerweise trotzdem nachfragt. Sonst gibt es nichts zu gewinnen: Entweder dürfen
    /// Programme sowieso schon alles, oder die Aufgabe bekäme auch keine Adminrechte.
    /// </summary>
    public static bool IsPossible { get; } = ElevationType() is 2 or 3;

    /// <summary>
    /// Einschalten, nach einem Update auffrischen oder ausschalten. Beim Ausschalten fragt Windows nicht: Aufgabe und Kopie bleiben liegen,
    /// tun aber nichts mehr, weg kommen sie mit Clippy.
    /// </summary>
    /// <param name="again">Auf jeden Fall neu einrichten, auch wenn alles da zu sein scheint.</param>
    /// <returns>Was schiefging, null = hat geklappt.</returns>
    public static async Task<string?> SetAsync(bool on, bool again)
    {
        using var me = WindowsIdentity.GetCurrent();
        var sid = me.User?.Value;
        if (sid is null)
        {
            return Tr("Windows verrät gerade nicht, wer angemeldet ist.", "Windows isn't telling who is signed in right now.");
        }

        // Die laufende Aufnahme sperrt ihre Dateien. Das Mini-Programm beendet sie und schreibt einen Clip noch zu Ende
        var wasRunning = ToastMini.IsRunning;
        ToastMini.Stop();
        try
        {
            await Task.Run(WaitUntilStopped);
            if (on && (again || !IsReady && !RenewsItself))
            {
                var start = new ProcessStartInfo(Environment.ProcessPath!, $"{RecorderAdmin.Argument} an {sid}") { UseShellExecute = true, Verb = "runas" };
                using var helper = Process.Start(start);
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                await helper!.WaitForExitAsync(limit.Token);
                if (helper.ExitCode != 0 || !IsReady)
                {
                    return Tr("Das Einrichten hat nicht geklappt. Mehr dazu steht im Fehler-Log.",
                        "The setup didn't work. There's more about it in the error log.");
                }
            }

            ToastConfig.Update(ToastConfig.DefaultPath, c => c.RecordingAdmin = on);
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Cancelled)
        {
            return Tr("Ohne dein „Ja“ bei der Windows-Nachfrage geht es nicht. Es bleibt alles, wie es war.",
                "It doesn't work without your “Yes” to the Windows prompt. Everything stays as it was.");
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Log.Error("Aufnahme mit Adminrechten", ex);
            return ex is OperationCanceledException ? Tr("Windows hat zu lange gebraucht. Probier es bitte nochmal.",
                "Windows took too long. Please try again.") : ex.Message;
        }
        finally
        {
            if (wasRunning || ToastMini.Load().Active)
            {
                ToastMini.Start();
            }
        }
    }

    private static void WaitUntilStopped()
    {
        for (var i = 0; i < 100 && (ToastMini.IsRunning || IsRecording()); i++)
        {
            Thread.Sleep(100);
        }
    }

    private static bool IsRecording()
    {
        try
        {
            if (!Mutex.TryOpenExisting(@"Local\ClippyRekorder", out var running))
            {
                return false;
            }

            running.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // läuft gerade mit Adminrechten
        }
    }

    // ---------- Ab hier mit Adminrechten ----------

    /// <summary>Wurde Clippy nur dafür gestartet? Dann erledigen, der Rückgabewert ist der des Programms.</summary>
    public static int? RunIfAsked(string[] args)
    {
        if (args is not [RecorderAdmin.Argument, "an" or "aus", ..])
        {
            return null;
        }

        try
        {
            if (args[1] == "an")
            {
                Install(new SecurityIdentifier(args[2]).Value);
            }
            else
            {
                Remove();
            }

            Log.Info($"Aufnahme mit Adminrechten: {args[1]}");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Aufnahme mit Adminrechten einrichten", ex);
            return 1;
        }
    }

    private static void Install(string sid)
    {
        var target = RecorderAdmin.Folder;
        var exe = Path.Combine(target, RecorderAdmin.ExeName);
        StopCopy(exe);
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        // Der Stand kommt zuletzt: Erst damit gilt die Kopie als fertig
        var source = Path.GetDirectoryName(OwnRecorder.ExePath)!;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).OrderBy(f => Path.GetFileName(f) == RecorderAdmin.StampFile))
        {
            var copy = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        // Auch die Beschreibung der Aufgabe liegt nur kurz da, wo kein normales Programm sie ändern kann
        var xml = Path.Combine(target, "aufgabe.xml");
        File.WriteAllText(xml, ObsTask.Xml(exe, "", target, sid, atLogon: false, Tr("Startet Clippys Aufnahme mit Adminrechten (eingerichtet von Clippy).",
            "Starts Clippy's recording with admin rights (set up by Clippy)."), priority: 5), System.Text.Encoding.Unicode);
        try
        {
            Schedule("/Create", "/TN", RecorderAdmin.TaskName(sid), "/XML", xml, "/F");
        }
        finally
        {
            File.Delete(xml);
        }
    }

    /// <summary>Beim Deinstallieren: Aufgaben und Kopie weg.</summary>
    private static void Remove()
    {
        var tasks = Path.Combine(Environment.SystemDirectory, "Tasks", RecorderAdmin.TaskFolder);
        if (Directory.Exists(tasks))
        {
            foreach (var task in Directory.GetFiles(tasks).Select(f => Path.GetFileName(f)).Where(RecorderAdmin.IsTaskFile))
            {
                Schedule("/Delete", "/TN", $@"{RecorderAdmin.TaskFolder}\{task}", "/F");
            }
        }

        if (Directory.Exists(RecorderAdmin.Folder))
        {
            StopCopy(Path.Combine(RecorderAdmin.Folder, RecorderAdmin.ExeName));
            Directory.Delete(RecorderAdmin.Folder, recursive: true);
        }
    }

    private static void StopCopy(string exe)
    {
        if (File.Exists(exe))
        {
            using var process = Process.Start(new ProcessStartInfo(exe, "--beenden") { UseShellExecute = false, CreateNoWindow = true });
            process!.WaitForExit(40000);
        }
    }

    private static void Schedule(params string[] arguments)
    {
        // Mit vollem Pfad: Hier läuft alles mit Adminrechten
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"schtasks {arguments[0]}: {error.Trim()}");
        }
    }

    /// <summary>1 = kein Unterschied zwischen normal und Administrator, 2 = läuft gerade als Administrator, 3 = könnte, ist aber normal gestartet.</summary>
    private static int ElevationType()
    {
        using var me = WindowsIdentity.GetCurrent();
        return GetTokenInformation(me.Token, 18, out var type, sizeof(int), out _) ? type : 1;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int needed);
}
