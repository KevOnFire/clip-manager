using System.Runtime.InteropServices;
using System.Text;
using ClipManager.Core.Toast;
using static ClippyMini.Win32;

namespace ClippyMini;

/// <summary>
/// Startet Clippys eigene Aufnahme (<c>rekorder\ClippyRekorder.exe</c>, ein eigenes Programm ohne Fenster) und passt auf, dass sie läuft:
/// Geht sie kaputt, kommt sie von selbst wieder. Gesprochen wird über eine benannte Pipe, zurück kommen Nachrichten (<see cref="ClipManager.Core.Toast.ToastSignal"/>).
/// </summary>
internal static unsafe class Recorder
{
    /// <summary>Rückgabewerte der Aufnahme: „gleich nochmal starten“ und „läuft schon“.</summary>
    private const int ExitRestart = 10, ExitRunning = 3;

    private static readonly uint[] RetryMs = [2000, 5000, 15000, 60000];

    private static IntPtr _process, _wait, _window;
    private static uint _doneMessage;
    private static int _failures, _busy, _silent;
    private static long _started;
    private static DateTime _alive;

    // Mit Adminrechten startet eine Windows-Aufgabe die Aufnahme. Das Programm selbst dürfen wir dann nicht anfassen, nur nachsehen, ob es da ist
    private static bool _viaTask, _seen, _taskFailed, _pauseAgain;

    // Nach einem Update holt sich die Kopie mit Adminrechten beim Start selbst die neue Fassung und geht dann zu. Einmal probieren reicht
    private static bool _renewing, _renewTried;

    /// <summary>So lange darf die Aufgabe brauchen, bis die Aufnahme da ist.</summary>
    private const int TaskStartMs = 15000;

    /// <summary>Dort schreibt die Aufnahme alle paar Sekunden, dass sie noch lebt.</summary>
    private static readonly string StatusFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager", "aufnahme-stand.txt");

    private static string Exe => Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, "rekorder", "ClippyRekorder.exe");

    /// <summary>Die Aufnahme soll laufen.</summary>
    public static bool Wanted { get; private set; }

    /// <summary>Letzter gemeldeter Stand (capturing, idle, paused …) und das Spiel dazu.</summary>
    public static (string Name, string Game, string Error) State { get; set; } = ("", "", "");

    /// <param name="doneMessage">Diese Nachricht bekommt das Fenster, wenn sich die Aufnahme beendet hat.</param>
    /// <returns>Wie <see cref="Launch"/>.</returns>
    public static uint Start(IntPtr window, uint doneMessage)
    {
        (Wanted, _window, _doneMessage) = (true, window, doneMessage);
        (_failures, _busy, _taskFailed, _renewTried) = (0, 0, false, false);
        return Launch();
    }

    /// <summary>Beendet die Aufnahme. Ein Clip, der gerade geschrieben wird, wird noch fertig, darauf wartet hier aber niemand.</summary>
    public static void Stop()
    {
        Wanted = false;
        State = ("", "", "");
        var quit = OpenEventW(0x2, 0, "Local\\ClippyRekorderBeenden");
        if (quit != IntPtr.Zero)
        {
            SetEvent(quit);
            CloseHandle(quit);
        }
        else
        {
            // Läuft vielleicht als Administrator
            Send("""{"cmd":"quit"}""");
        }

        Release();
    }

    /// <summary>
    /// Alle 30 Sekunden: Lebt sie noch? Hängt sie im Grafiktreiber fest, merkt das sonst niemand, bis der wichtige Clip fehlt. Verglichen wird nur,
    /// ob sich die Datei seit dem letzten Mal geändert hat, so stört es nicht, wenn der PC geschlafen hat.
    /// </summary>
    public static void CheckAlive()
    {
        if (_process == IntPtr.Zero && !(_viaTask && _seen))
        {
            return;
        }

        var written = File.GetLastWriteTimeUtc(StatusFile);
        _silent = written == _alive ? _silent + 1 : 0;
        _alive = written;
        if (_silent >= 3)
        {
            Log.Write("Die Aufnahme antwortet nicht mehr und wird neu gestartet");
            _silent = 0;
            if (_viaTask)
            {
                Schedule("/End");
            }
            else
            {
                TerminateProcess(_process, 1);
            }
        }
    }

    /// <returns>0 = läuft, sonst in so vielen Millisekunden nochmal versuchen.</returns>
    public static uint Launch()
    {
        if (!Wanted || _process != IntPtr.Zero || _viaTask)
        {
            return 0;
        }

        if (!File.Exists(Exe))
        {
            Log.Write("Aufnahme fehlt: " + Exe);
            State = ("failed", "", Tr("Das Aufnahme-Programm fehlt. Installier Clippy bitte neu.",
                "The recording program is missing. Please reinstall Clippy."));
            return 0;
        }

        // Geht das Erneuern der Kopie nach einem Update nicht, läuft es normal weiter, bis man in Clippy einmal bestätigt hat
        if (!_taskFailed && ToastConfig.Load(ToastConfig.DefaultPath).RecordingAdmin && (IsCopyReady || PrepareRenewal()) && LaunchTask())
        {
            return 0;
        }

        var info = new StartupInfo { Size = (uint)sizeof(StartupInfo) };
        ProcessInfo process;

        // Nach einem Neustart soll sie nicht von selbst wieder loslegen, wenn man sie angehalten hatte
        var line = $"\"{Exe}\"{(State.Name == "paused" ? " --pausiert" : "")}\0".ToCharArray();
        fixed (char* p = line)
        {
            // 0x08000000 = ohne Konsole, 0x20 = normale Priorität
            if (CreateProcessW(Exe, p, IntPtr.Zero, IntPtr.Zero, 0, 0x08000020, IntPtr.Zero, Path.GetDirectoryName(Exe), &info, &process) == 0)
            {
                Log.Write($"Aufnahme startet nicht: {Marshal.GetLastPInvokeError()}");
                State = ("failed", "", Tr("Das Aufnahme-Programm lässt sich nicht starten. Blockiert es vielleicht der Virenschutz?",
                    "The recording program can't be started. Is your antivirus blocking it?"));
                return Retry();
            }
        }

        CloseHandle(process.Thread);
        _process = process.Process;
        (_started, _silent) = (Environment.TickCount64, 0);
        IntPtr wait;
        RegisterWaitForSingleObject(&wait, _process, &OnExit, IntPtr.Zero, 0xFFFFFFFF, 8);
        _wait = wait;
        return 0;
    }

    /// <summary>Läuft über die Aufgabe, <see cref="Watch"/> muss regelmäßig nachsehen.</summary>
    public static bool ViaTask => _viaTask;

    private static bool IsCopyReady => RecorderAdmin.IsReady(Path.GetDirectoryName(Exe)!);

    private static bool PrepareRenewal()
    {
        var folder = Path.GetDirectoryName(Exe)!;
        if (_renewTried || !RecorderAdmin.CanRenew(folder))
        {
            return false;
        }

        _renewTried = true;
        try
        {
            File.WriteAllText(RecorderAdmin.SourceFile, folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Neue Aufnahme nicht angeboten: {ex.Message}");
            return false;
        }

        Log.Write("Die Aufnahme mit Adminrechten holt sich die neue Fassung");
        return _renewing = true;
    }

    private static bool LaunchTask()
    {
        // Noch eine von vorher da? Dann einfach die weiter beobachten
        if (!IsRunning() && !Schedule("/Run"))
        {
            _taskFailed = true;
            return false;
        }

        (_viaTask, _seen, _silent, _started) = (true, false, 0, Environment.TickCount64);
        _pauseAgain = State.Name == "paused";
        return true;
    }

    /// <summary>Alle paar Sekunden, solange <see cref="ViaTask"/>: Ist die Aufnahme mit Adminrechten noch da?</summary>
    /// <returns>Wie <see cref="Launch"/>.</returns>
    public static uint Watch()
    {
        if (!_viaTask)
        {
            return 0;
        }

        if (IsRunning())
        {
            _seen = true;
            return 0;
        }

        if (_renewing && IsCopyReady)
        {
            // Erneuert und dafür zugegangen, jetzt richtig starten
            (_renewing, _viaTask) = (false, false);
            return Launch();
        }

        if (!_seen && Environment.TickCount64 - _started < TaskStartMs)
        {
            return 0;
        }

        _viaTask = false;
        if (_renewing)
        {
            Log.Write("Die neue Fassung ließ sich nicht übernehmen, dann ohne Adminrechte");
            _renewing = false;
            _taskFailed = true;
            return Launch();
        }

        if (!_seen)
        {
            Log.Write("Die Aufnahme mit Adminrechten ist nicht gestartet, dann eben normal");
            _taskFailed = true;
            return Launch();
        }

        if (!Wanted)
        {
            return 0;
        }

        Log.Write("Aufnahme mit Adminrechten beendet");
        return Retry();
    }

    /// <summary>Nach einem Neustart mit Adminrechten soll sie nicht von selbst loslegen, wenn man sie angehalten hatte.</summary>
    public static void StateChanged()
    {
        // Wer sich meldet, ist auch gestartet, selbst wenn sie gleich danach abstürzt
        _seen = true;
        if (_pauseAgain && State.Name != "paused")
        {
            Send("""{"cmd":"pause","on":true}""");
        }

        _pauseAgain = false;
    }

    private static bool IsRunning()
    {
        var mutex = OpenMutexW(0x100000, 0, "Local\\ClippyRekorder");
        if (mutex == IntPtr.Zero)
        {
            return Marshal.GetLastPInvokeError() == 5; // gibt es, gehört aber einem Programm mit mehr Rechten
        }

        CloseHandle(mutex);
        return true;
    }

    private static bool Schedule(string action)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
        var info = new StartupInfo { Size = (uint)sizeof(StartupInfo) };
        ProcessInfo process;
        fixed (char* line = $"\"{exe}\" {action} /TN \"{RecorderAdmin.TaskName(User)}\"\0".ToCharArray())
        {
            if (CreateProcessW(exe, line, IntPtr.Zero, IntPtr.Zero, 0, 0x08000000, IntPtr.Zero, null, &info, &process) == 0)
            {
                Log.Write($"schtasks {action} startet nicht: {Marshal.GetLastPInvokeError()}");
                return false;
            }
        }

        // Dauert normalerweise unter einer Zehntelsekunde
        uint code = 1;
        if (WaitForSingleObject(process.Process, 5000) == 0)
        {
            GetExitCodeProcess(process.Process, &code);
        }

        CloseHandle(process.Thread);
        CloseHandle(process.Process);
        if (code != 0)
        {
            Log.Write($"schtasks {action}: Code {code}");
        }

        return code == 0;
    }

    [UnmanagedCallersOnly]
    private static void OnExit(IntPtr context, byte timedOut) => PostMessageW(_window, _doneMessage, 0, 0);

    /// <summary>Die Aufnahme hat sich beendet. Ergebnis: in so vielen Millisekunden neu starten, 0 = gar nicht.</summary>
    public static uint Ended()
    {
        if (_process == IntPtr.Zero)
        {
            return 0;
        }

        uint code;
        GetExitCodeProcess(_process, &code);
        Release();
        if (!Wanted)
        {
            return 0;
        }

        if (code == ExitRestart)
        {
            return 1;
        }

        if (code == ExitRunning)
        {
            // Übrig von einem früheren Mini-Programm, oder gerade aus- und wieder eingeschaltet und die alte schreibt noch ihren Clip fertig.
            // Sobald sie weg ist, übernimmt unsere
            return _busy++ < 5 ? 2000u : 20000u;
        }

        _busy = 0;

        Log.Write($"Aufnahme beendet, Code 0x{code:X}");
        if (State.Name == "paused")
        {
            return Retry();
        }

        State = ("failed", "", State.Error.Length > 0 ? State.Error : Tr("Die Aufnahme hat sich beendet und startet gleich neu.",
            "The recording stopped and will restart in a moment."));
        return Retry();
    }

    private static uint Retry()
    {
        if (Environment.TickCount64 - _started > 120000)
        {
            _failures = 0;
        }

        return RetryMs[Math.Min(_failures++, RetryMs.Length - 1)];
    }

    /// <summary>Lief sie öfter hintereinander nicht an? Dann soll es der Nutzer einmal erfahren.</summary>
    public static bool IsBroken => _failures == 3;

    private static void Release()
    {
        (_viaTask, _renewing) = (false, false);
        if (_process != IntPtr.Zero)
        {
            UnregisterWaitEx(_wait, IntPtr.Zero);
            CloseHandle(_process);
            (_process, _wait) = (IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>Befehl an die Aufnahme (JSON-Zeile). Eine Antwort braucht hier niemand.</summary>
    public static bool Send(string line)
    {
        // 0x110000: Die andere Seite darf sehen, wer wir sind, aber nichts in unserem Namen tun
        var pipe = CreateFileW(PipeName, 0x40000000 | 0x80000000, 0, IntPtr.Zero, 3, 0x110000, IntPtr.Zero);
        if (pipe == new IntPtr(-1))
        {
            return false;
        }

        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        uint written;
        fixed (byte* data = bytes)
        {
            WriteFile(pipe, data, (uint)bytes.Length, &written, IntPtr.Zero);
        }

        CloseHandle(pipe);
        return written == bytes.Length;
    }

    /// <summary>Kennung (SID) des angemeldeten Benutzers.</summary>
    private static readonly string User = ReadUser();

    /// <summary>Die Pipe heißt für jeden Benutzer und jede Anmeldung anders.</summary>
    private static readonly string PipeName = ReadPipeName();

    private static string ReadPipeName()
    {
        uint session = 0;
        ProcessIdToSessionId(GetCurrentProcessId(), &session);
        return $@"\\.\pipe\ClippyRekorder-{session}-{User}";
    }

    private static string ReadUser()
    {
        uint needed;
        var user = "";
        IntPtr token;
        if (OpenProcessToken(GetCurrentProcess(), 0x8, &token) != 0)
        {
            // TokenUser: ein Zeiger auf die Kennung, dahinter liegt sie selbst
            var data = stackalloc byte[256];
            char* text;
            if (GetTokenInformation(token, 1, data, 256, &needed) != 0 && ConvertSidToStringSidW(*(IntPtr*)data, &text) != 0)
            {
                user = new string(text);
                LocalFree((IntPtr)text);
            }

            CloseHandle(token);
        }

        return user;
    }

    /// <summary>So steht es im Menü und am Symbol neben der Uhr.</summary>
    public static string Describe() => State.Name switch
    {
        "capturing" when State.Game.Length > 0 => Tr($"Nimmt {State.Game} auf", $"Recording {State.Game}"),
        "capturing" => Tr("Nimmt den Desktop auf", "Recording the desktop"),
        "ending" => Tr("Spiel ist zu, letzter Clip geht noch", "Game is closed, you can still save one last clip"),
        "idle" => Tr("Wartet auf ein Spiel", "Waiting for a game"),
        "paused" => Tr("Aufnahme pausiert", "Recording paused"),
        "obs" => Tr("Pausiert, solange OBS läuft", "Paused while OBS is running"),
        "failed" => Tr("Aufnahme geht gerade nicht", "Can't record right now"),
        _ => Tr("Aufnahme startet …", "Recording is starting …"),
    };
}
