using System.Diagnostics;
using ClippyRekorder.Native;

namespace ClippyRekorder;

internal static class Program
{
    /// <summary>Daran erkennen auch Installer und Update, ob die Aufnahme noch läuft.</summary>
    private const string MutexName = @"Local\ClippyRekorder";

    private const int AlreadyRunning = 3;

    private const string QuitName = @"Local\ClippyRekorderBeenden";

    /// <summary>
    /// Ohne alles = aufnehmen, bis das Tray-Programm weg ist. Startet es selbst.
    /// <c>--pausiert</c> = genauso, aber erstmal mit Pause.
    /// <c>--beenden</c> = laufende Aufnahme schließen und warten, bis sie zu ist (Installer und Update). Ein Clip, der gerade geschrieben wird, wird noch fertig.
    /// </summary>
    private static int Main(string[] args)
    {
        Mutex mutex;
        try
        {
            mutex = new Mutex(false, MutexName);
        }
        catch (UnauthorizedAccessException)
        {
            // Es läuft eine als Administrator, die dürfen wir nicht anfassen. Ist ihr Tray-Programm zu, geht sie von selbst zu
            return AlreadyRunning;
        }

        using var _ = mutex;
        if (args.Contains("--beenden"))
        {
            return StopRunning(mutex);
        }

        if (!Take(mutex, TimeSpan.FromSeconds(1)))
        {
            return AlreadyRunning;
        }

        Language.Load();
        Log.Start();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Absturz: {e.ExceptionObject}");
        if (OperatingSystem.IsWindows() && string.Equals(Path.TrimEndingDirectorySeparator(Files.Program), Files.AdminCopy, StringComparison.OrdinalIgnoreCase)
            && Renewal.Run(Files.AdminCopy, Files.NewVersion))
        {
            // Der OBS-Kern ist hier noch nicht geladen. Das Tray-Programm startet gleich die neue
            return Engine.ExitRestart;
        }

        if (Settings.Load() is not { } settings)
        {
            Log.Write("Keine Einstellungen da, Clippy legt sie beim Einschalten an");
            return 2;
        }

        if (OperatingSystem.IsWindows())
        {
            Win32.PrepareForRecording();
        }

        var engine = new Engine(settings, args.Contains("--pausiert"));
        using var quit = OperatingSystem.IsWindows() ? new EventWaitHandle(false, EventResetMode.AutoReset, QuitName) : new EventWaitHandle(false, EventResetMode.AutoReset);
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => engine.Post(() => engine.Quit()), null, -1, false);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log.Write("Programmende");
        new Pipe(engine).Start();
        return engine.Run();
    }

    private static int StopRunning(Mutex mutex)
    {
        try
        {
            if (OperatingSystem.IsWindows() && EventWaitHandle.TryOpenExisting(QuitName, out var quit))
            {
                using (quit)
                {
                    quit.Set();
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            return 1;
        }

        var closed = Take(mutex, TimeSpan.FromSeconds(30));
        if (!closed)
        {
            // Hängt. Sonst käme der Installer nicht an die Dateien
            KillOthers();
            closed = Take(mutex, TimeSpan.FromSeconds(5));
        }

        // Danach gibt Windows die Dateien erst kurz später frei
        Thread.Sleep(300);
        return closed ? 0 : 1;
    }

    /// <summary>Nur Aufnahmen aus genau diesem Ordner.</summary>
    private static void KillOthers()
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath)))
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && string.Equals(process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                    {
                        process.Kill();
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // Gerade zugegangen oder gehört jemand anderem
                }
            }
        }
    }

    private static bool Take(Mutex mutex, TimeSpan wait)
    {
        try
        {
            return mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            return true; // Die andere Aufnahme ist abgestürzt, jetzt gehört der Name uns
        }
    }
}
