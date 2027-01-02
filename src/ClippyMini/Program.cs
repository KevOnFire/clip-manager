using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using ClipManager.Core.Toast;
using static ClippyMini.Win32;

namespace ClippyMini;

/// <summary>
/// Clippys Mini-Programm im Tray. Wartet auf Nachrichten des OBS-Skripts oder der eigenen Aufnahme („Clip gespeichert“, „Spiel gestartet“,
/// „Mikro ist still“) und zeigt dann kurz die Einblendung. Nimmt Clippy ohne OBS auf, startet es die Aufnahme (<see cref="Recorder"/>). Dazwischen schläft es (0 % CPU, nur nach der eigenen Aufnahme schaut
/// es alle 30 Sekunden), alles fürs Zeichnen wird erst dann geladen
/// und danach wieder weggeworfen.
/// Aufruf: ohne alles = starten, <c>--ton</c> = nur den Clip-Ton spielen (siehe <see cref="ClipSound"/>), <c>--beenden</c> = das laufende beenden (Update, Installer), <c>--einmal</c> = nur für einen
/// Test aus den Einstellungen, danach geht es wieder zu (Einblendung ist noch ausgeschaltet).
/// </summary>
internal static unsafe class Program
{
    private const uint MsgTray = WmApp + 1, MsgShow = WmApp + 2, MsgPicture = WmApp + 3, MsgRecorder = WmApp + 4;
    private const nuint TimerTray = 1, TimerOnce = 3, TimerMic = 4, TimerRecorder = 5, TimerAlive = 6, TimerWatch = 7, TimerLogo = 8;
    private const int CmdOpen = 1, CmdTest = 2, CmdShow = 3, CmdAutostart = 4, CmdQuit = 5, CmdClip = 6, CmdPause = 7;

    /// <summary>So lange wartet das Design „Vorschaubild“ höchstens auf sein Bild, bevor es losgeht.</summary>
    private const double PictureWait = 1.2;

    private const double FrameSeconds = 1 / 60.0;

    /// <summary>So lange nach der letzten Meldung gilt „Mikro still“ noch (das Skript meldet sich alle 10 s, außer OBS ist abgestürzt).</summary>
    private const uint MicSignalTimeout = 40000;

    private static readonly List<Popup> Popups = [];

    /// <summary>Kleines Symbol nach der Mikro-Warnung. Steht still, die Schleife unten hat damit nichts zu tun.</summary>
    private static readonly List<Popup> Symbol = [];

    /// <summary>Was nach der laufenden Einblendung noch kommt (nur beim Testen der Mikro-Warnung).</summary>
    private static readonly Queue<string> Next = new();

    /// <summary>„Recording: Spiel“ wartet, bis die laufende Einblendung fertig ist. Bleibt auch nach einem Clip dazwischen, denn das Skript meldet es nur einmal.</summary>
    private static ToastSignal? _nextStart;

    /// <summary>
    /// Spiel in Java, dessen Logo erst noch kommen kann: Mit Mods hat das Fenster beim Start manchmal noch keins oder antwortet nicht.
    /// Die Einblendung wartet kurz darauf (<see cref="_logoWaits"/>), danach wird es fürs nächste Mal gemerkt.
    /// </summary>
    private static ToastSignal? _logoGame;
    private static IntPtr _logoWindow;
    private static long _logoSince;
    private static bool _logoWaits;

    /// <summary>So lange wartet „Recording: Minecraft“ höchstens auf das Logo, und so lange wird danach noch nachgesehen.</summary>
    private const long LogoWait = 15000, LogoWatch = 600000;

    /// <summary>So lange darf das Fenster beim Laden durch ein neues ersetzt werden.</summary>
    private const long LogoNewWindow = 180000;
    private static readonly Stopwatch Clock = new();
    private static IntPtr _window, _icon, _recordIcon, _pauseIcon, _frameTimer;
    private static uint _taskbarCreated;
    private static int _trayTries;
    private static long _lastClip, _lastStart;
    private static string _lastGame = "";
    private static ToastGraphics? _graphics;
    private static ToastImage? _wolf, _shot, _logo;
    private static ClipPicture? _picture;

    /// <summary>Angekommen, aber noch nicht dran. Clip und Mikro können sich gleichzeitig melden.</summary>
    private static readonly Queue<ToastSignal> Waiting = new();
    private static double _duration;
    private static bool _waitingForPicture, _once, _micWarned;
    private static string _micTitle = "", _symbolLook = "";
    private static int _pictureNumber;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var config = ToastConfig.Load(ToastConfig.DefaultPath);
            if (args.Contains("--ton"))
            {
                return ClipSound.Play(config);
            }

            Translation.Use(config.Language);
            return args.Contains("--beenden") ? StopRunning() : Run(args.Contains("--einmal"));
        }
        catch (Exception ex)
        {
            Log.Write("Abgebrochen: " + ex);
            return 1;
        }
    }

    private static int StopRunning()
    {
        var running = FindWindowW(ToastSignal.WindowClass, null);
        if (running == IntPtr.Zero)
        {
            return 0;
        }

        uint pid;
        GetWindowThreadProcessId(running, &pid);
        var process = OpenProcess(0x100000, 0, pid);
        PostMessageW(running, WmClose, 0, 0);
        var ok = process == IntPtr.Zero || WaitForSingleObject(process, 5000) == 0;
        if (process != IntPtr.Zero)
        {
            CloseHandle(process);
        }

        return ok ? 0 : 2;
    }

    private static int Run(bool once)
    {
        if (!once && !ToastConfig.Load(ToastConfig.DefaultPath).Active)
        {
            return 0; // ausgeschaltet, nur der Autostart-Eintrag war noch da
        }

        _once = once;
        for (var i = 0; ; i++)
        {
            var mutex = CreateMutexW(IntPtr.Zero, 0, "Local\\ClippyMini");
            if (Marshal.GetLastPInvokeError() != 183)
            {
                break;
            }

            // Läuft schon. Ohne Fenster macht das andere gerade zu (oder startet erst): kurz abwarten
            if (i >= 60 || FindWindowW(ToastSignal.WindowClass, null) != IntPtr.Zero)
            {
                return 0;
            }

            CloseHandle(mutex);
            Thread.Sleep(50);
        }

        // Echte Pixel auf jedem Monitor, sonst wäre die Einblendung bei 125 % Skalierung unscharf und verrutscht
        SetProcessDpiAwarenessContext(-4);
        Register(ToastSignal.WindowClass, &WndProc);
        Register(Popup.ClassName, &PopupProc);
        Register(TrayMenu.ClassName, &MenuProc);

        // Unsichtbares, aber normales Fenster: reine Nachrichten-Fenster findet FindWindow aus dem OBS-Skript nicht
        _window = CreateWindowExW(0x80, ToastSignal.WindowClass, "Clippy Einblendung", 0x80000000, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");

        if (IsElevated())
        {
            // Clippy (und damit dieses Programm) läuft als Admin, OBS und Windows selbst aber nicht
            ChangeWindowMessageFilterEx(_window, WmCopyData, 1, IntPtr.Zero);
            ChangeWindowMessageFilterEx(_window, _taskbarCreated, 1, IntPtr.Zero);
            ChangeWindowMessageFilterEx(_window, WmClose, 1, IntPtr.Zero);
        }

        _icon = LoadImageW(GetModuleHandleW(null), 32512, 1, GetSystemMetrics(49), GetSystemMetrics(50), 0);
        AddTray();
        if (!once)
        {
            ApplyRecording();
        }

        // 2 = genauer Takt (ab Windows 10 1803), sonst der normale
        _frameTimer = CreateWaitableTimerExW(IntPtr.Zero, null, 2, 0x1F0003);
        if (_frameTimer == IntPtr.Zero)
        {
            _frameTimer = CreateWaitableTimerExW(IntPtr.Zero, null, 0, 0x1F0003);
        }

        if (once)
        {
            // Kommt kein Test an, nicht ewig stehen bleiben
            SetTimer(_window, TimerOnce, 10000, IntPtr.Zero);
        }

        TrimMemory();
        Loop();
        if (Recorder.Wanted)
        {
            Recorder.Stop();
        }

        ClipSound.Stop();
        TrayMenu.Current?.Dispose();
        Next.Clear();
        _nextStart = null;
        _micWarned = false;
        HideSymbol();
        EndToast();
        Tray(2);
        return 0;
    }

    private static bool IsElevated()
    {
        IntPtr token;
        if (OpenProcessToken(GetCurrentProcess(), 0x8, &token) == 0)
        {
            return false;
        }

        uint elevated = 0, needed;
        GetTokenInformation(token, 20, &elevated, sizeof(uint), &needed);
        CloseHandle(token);
        return elevated != 0;
    }

    private static void Register(string name, delegate* unmanaged<IntPtr, uint, IntPtr, IntPtr, IntPtr> proc)
    {
        fixed (char* p = name)
        {
            var wc = new WndClassEx { Size = (uint)sizeof(WndClassEx), WndProc = proc, Instance = GetModuleHandleW(null), Cursor = LoadCursorW(IntPtr.Zero, 32512), ClassName = p };
            RegisterClassExW(&wc);
        }
    }

    private static void Loop()
    {
        Msg msg;
        while (true)
        {
            if (Popups.Count == 0)
            {
                // Nichts zu tun: schlafen, bis eine Nachricht kommt
                if (GetMessageW(&msg, IntPtr.Zero, 0, 0) <= 0)
                {
                    return;
                }

                TranslateMessage(&msg);
                DispatchMessageW(&msg);
                continue;
            }

            while (PeekMessageW(&msg, IntPtr.Zero, 0, 0, 1) != 0)
            {
                if (msg.Message == 0x12)
                {
                    return;
                }

                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }

            var began = Clock.Elapsed.TotalSeconds;
            Tick();
            if (Popups.Count == 0)
            {
                continue;
            }

            var wait = Math.Max(0.001, FrameSeconds - (Clock.Elapsed.TotalSeconds - began));
            var due = -(long)(wait * 10_000_000);
            var timer = _frameTimer;
            SetWaitableTimer(timer, &due, 0, IntPtr.Zero, IntPtr.Zero, 0);
            MsgWaitForMultipleObjectsEx(1, &timer, 100, 0x4FF, 4);
        }
    }

    /// <summary>Nächstes Bild der Animation.</summary>
    private static void Tick()
    {
        if (Popups.Count == 0)
        {
            return;
        }

        var t = Clock.Elapsed.TotalSeconds;
        if (_waitingForPicture)
        {
            if (t < PictureWait)
            {
                return;
            }

            _waitingForPicture = false;
            Clock.Restart();
            t = 0;
        }

        if (t >= _duration)
        {
            EndToast();
            return;
        }

        try
        {
            foreach (var p in Popups)
            {
                p.Draw(t);
            }
        }
        catch (Exception ex)
        {
            Log.Write("Zeichnen: " + ex.Message);
            EndToast();
        }
    }

    // ---------- Einblendung ----------

    private static void ShowToast(ToastSignal signal)
    {
        var config = ToastConfig.Load(ToastConfig.DefaultPath);
        if (signal.Event == ToastSignal.Clip)
        {
            // Manche haben das Skript doppelt in OBS: nur einmal zeigen
            var now = Environment.TickCount64;
            var twice = _lastClip != 0 && now - _lastClip < 700;
            _lastClip = now;
            if (!twice && signal.FromRecorder)
            {
                ClipSound.Start(config);
            }

            if (twice || config.Paused || !config.Enabled)
            {
                return;
            }
        }

        Next.Clear();
        if (_micWarned && IsWarning)
        {
            // Der Clip geht vor. Die Warnung war kaum zu sehen, sie kommt mit der nächsten Meldung nochmal
            _micWarned = false;
            KillTimer(_window, TimerMic);
        }

        var game = signal.Event == ToastSignal.Test && signal.Game.Length == 0 ? Tr("Dein Spiel", "Your game") : signal.Game;
        Play(config, config.SubLine(game, DateTime.Now), signal.Title, signal.Path);
    }

    /// <summary>Einblendung starten. Eine laufende und das Mikro-Symbol machen Platz, sie sitzen an derselben Stelle.</summary>
    private static void Play(ToastConfig config, string sub, string title, string clip = "", bool start = false, bool sample = false)
    {
        EndToast(trim: false);
        HideSymbol();
        try
        {
            _graphics = new ToastGraphics();
            _wolf = LoadWolf();
            var (a, b) = config.Colors();
            var scene = new ToastScene(a, b, config.DisplayText, sub, _wolf, null, "", 0, 0);
            if (start && (config.StartLogo || ToastDesigns.UsesGameColors(config.Design)))
            {
                _logo = GameLogo.Load(sub, title);
                // Beim Test soll man auch ohne bekanntes Icon sehen, wo es sitzt
                scene = scene with { Logo = _logo ?? (sample ? _wolf : null) };
            }

            foreach (var monitor in Monitors.Pick(config.Monitor, title))
            {
                Popups.Add(new Popup(config, monitor, scene));
            }

            _duration = Popups.Count > 0 ? Popups[0].Renderer.Seconds : 0;
            _waitingForPicture = false;
            if (Popups.Count > 0 && Popups[0].Renderer.Design.HasPicture && clip.Length > 0)
            {
                StartPicture(config, clip);
            }

            Clock.Restart();
        }
        catch (Exception ex)
        {
            Log.Write("Einblendung: " + ex);
            EndToast();
        }
    }

    // ---------- „Recording: Spiel“ ----------

    private static void StartSignal(ToastSignal signal)
    {
        var config = ToastConfig.Load(ToastConfig.DefaultPath);
        var test = signal.Event == ToastSignal.StartTest;
        if (!test)
        {
            // Manche haben das Skript doppelt in OBS: nur einmal zeigen
            var now = Environment.TickCount64;
            var twice = _lastStart != 0 && now - _lastStart < 3000 && signal.Game == _lastGame;
            (_lastStart, _lastGame) = (now, signal.Game);
            if (twice || config.Paused || !config.StartEnabled || signal.Game.Length == 0)
            {
                return;
            }

            if (WatchLogo(config.ForStart(), signal))
            {
                return;
            }
        }

        ShowStart(config, signal, test);
    }

    /// <summary>Nach dem Logo eines Java-Spiels sehen. Wahr = die Einblendung kommt erst, wenn es da ist (<see cref="LookForLogo"/>).</summary>
    private static bool WatchLogo(ToastConfig config, ToastSignal signal)
    {
        KillTimer(_window, TimerLogo);
        _logoGame = null;
        if (!config.StartLogo && !ToastDesigns.UsesGameColors(config.Design))
        {
            return false;
        }

        try
        {
            _logoWindow = GameLogo.JavaWindow(signal.Game, signal.Title);
            if (_logoWindow == IntPtr.Zero)
            {
                return false;
            }

            _logoWaits = !GameLogo.Remember(signal.Game, _logoWindow) && !GameLogo.IsKnown(signal.Game);
        }
        catch (Exception ex)
        {
            Log.Write("Spiel-Logo vom Fenster: " + ex.Message);
            return false;
        }

        (_logoGame, _logoSince) = (signal, Environment.TickCount64);
        SetTimer(_window, TimerLogo, _logoWaits ? 500u : 10000u, IntPtr.Zero);
        return _logoWaits;
    }

    private static void LookForLogo()
    {
        if (_logoGame is not { } signal)
        {
            KillTimer(_window, TimerLogo);
            return;
        }

        var age = Environment.TickCount64 - _logoSince;
        var (found, gone) = (false, false);
        try
        {
            // Manche Mod-Lader machen beim Laden ein neues Fenster auf
            if (IsWindow(_logoWindow) == 0)
            {
                _logoWindow = age > LogoNewWindow ? IntPtr.Zero : GameLogo.JavaWindow(signal.Game, signal.Title);
            }

            gone = _logoWindow == IntPtr.Zero;
            found = !gone && GameLogo.Remember(signal.Game, _logoWindow);
        }
        catch (Exception ex)
        {
            Log.Write("Spiel-Logo vom Fenster: " + ex.Message);
            gone = true;
        }

        if (_logoWaits && (found || age > LogoWait))
        {
            _logoWaits = false;
            SetTimer(_window, TimerLogo, 10000, IntPtr.Zero);
            var config = ToastConfig.Load(ToastConfig.DefaultPath);
            if (config.StartEnabled && !config.Paused)
            {
                ShowStart(config, signal, test: false);
            }
        }
        else if (!_logoWaits && (age > LogoWatch || (gone && age > LogoNewWindow)))
        {
            KillTimer(_window, TimerLogo);
            _logoGame = null;
        }
    }

    private static void ShowStart(ToastConfig config, ToastSignal signal, bool test)
    {
        if (Popups.Count > 0 && !test)
        {
            // Läuft gerade etwas anderes, kommt es gleich danach
            _nextStart = signal;
            return;
        }

        Next.Clear();
        Play(config.ForStart(), signal.Game.Length > 0 ? signal.Game : Tr("Dein Spiel", "Your game"), signal.Title, start: true, sample: test);
    }

    // ---------- Eigene Aufnahme ----------

    /// <summary>Startet oder beendet die Aufnahme, so wie es in Clippy eingestellt ist.</summary>
    private static void ApplyRecording()
    {
        var wanted = ToastConfig.Load(ToastConfig.DefaultPath).Recording;
        if (wanted == Recorder.Wanted)
        {
            return;
        }

        KillTimer(_window, TimerRecorder);
        if (wanted)
        {
            _once = false;
            RetryRecorder(Recorder.Start(_window, MsgRecorder));
            SetTimer(_window, TimerAlive, 30000, IntPtr.Zero);
        }
        else
        {
            KillTimer(_window, TimerAlive);
            KillTimer(_window, TimerWatch);
            Recorder.Stop();
            Tray(1);
        }
    }

    private static void RetryRecorder(uint wait)
    {
        if (Recorder.ViaTask)
        {
            SetTimer(_window, TimerWatch, 4000, IntPtr.Zero);
        }

        if (wait > 0)
        {
            SetTimer(_window, TimerRecorder, wait, IntPtr.Zero);
            if (Recorder.IsBroken)
            {
                Balloon(Tr("Die Aufnahme läuft nicht", "Not recording"), Recorder.State.Error);
            }
        }

        Tray(1);
    }

    /// <summary>Stand der Aufnahme oder etwas, das schiefging.</summary>
    private static void RecorderSignal(ToastSignal signal)
    {
        switch (signal.Event)
        {
            case ToastSignal.State:
                Recorder.State = (signal.Text, signal.Game, signal.Title);
                Recorder.StateChanged();
                Tray(1);
                TrayMenu.Current?.Refresh();
                break;
            case ToastSignal.Problem:
                Balloon(Tr("Die Aufnahme läuft nicht", "Not recording"), signal.Text);
                break;
            case ToastSignal.ClipError:
                ClipFailed(signal.Text);
                break;
        }
    }

    private static void ClipFailed(string reason)
    {
        ClipSound.Failed();
        var config = ToastConfig.Load(ToastConfig.DefaultPath);
        if (config is { Enabled: true, Paused: false } && !ToastGifs.IsGifId(config.Design))
        {
            (config.Text, config.Color) = (Tr("Kein Clip", "No clip"), "#E5484D");
            Next.Clear();
            Play(config, reason, "");
        }
        else
        {
            Balloon(Tr("Kein Clip gespeichert", "No clip saved"), reason);
        }
    }

    // ---------- Mikro-Warnung ----------

    private static bool IsWarning => Popups.Count > 0 && ToastDesigns.Mic.Contains(Popups[0].Renderer.Design);

    private static void MicSignal(ToastSignal signal)
    {
        var config = ToastConfig.Load(ToastConfig.DefaultPath);
        if (signal.Event == ToastSignal.MicTest)
        {
            Next.Clear();
            Play(config.ForMic(config.MicDesign), "", "");
            if (config.MicSymbol)
            {
                Next.Enqueue(ToastDesigns.MicSymbolId);
            }

            Next.Enqueue(ToastDesigns.MicBackId);
            return;
        }

        if (signal.Event != ToastSignal.MicSilent || config.Paused || !config.MicEnabled)
        {
            MicOver(signal.Event == ToastSignal.MicBack && !config.Paused && config.MicEnabled ? config : null);
            return;
        }

        _micTitle = signal.Title;
        if (_micWarned)
        {
            SetTimer(_window, TimerMic, MicSignalTimeout, IntPtr.Zero);
            foreach (var p in Symbol)
            {
                // Manche Spiele schieben sich nach vorne
                p.BringToTop();
            }

            // Symbol, Platz oder Größe in den Einstellungen geändert
            if (Popups.Count == 0 && (config.MicSymbol != Symbol.Count > 0 || (config.MicSymbol && _symbolLook != config.Serialize())))
            {
                ShowSymbol();
            }
        }
        else if (signal.Seconds >= config.MicMinutes * 60 && Popups.Count == 0)
        {
            // Läuft gerade „Clip gespeichert“, kommt die Warnung mit der nächsten Meldung
            _micWarned = true;
            SetTimer(_window, TimerMic, MicSignalTimeout, IntPtr.Zero);
            Play(config.ForMic(config.MicDesign), "", _micTitle);
        }
    }

    /// <summary>Nichts mehr zu warnen. Mit Einstellungen: Das Mikro ist wieder da, das wird kurz gezeigt.</summary>
    private static void MicOver(ToastConfig? back)
    {
        if (!_micWarned)
        {
            return;
        }

        _micWarned = false;
        KillTimer(_window, TimerMic);
        Next.Clear();
        var warning = IsWarning;
        if (back is not null && (Popups.Count == 0 || warning))
        {
            Play(back.ForMic(ToastDesigns.MicBackId), "", _micTitle);
            return;
        }

        HideSymbol();
        if (warning)
        {
            EndToast();
        }
    }

    private static void ShowSymbol()
    {
        HideSymbol();
        var config = ToastConfig.Load(ToastConfig.DefaultPath);
        if (!_micWarned || !config.MicSymbol || !config.MicEnabled || config.Paused)
        {
            return;
        }

        ToastGraphics? graphics = null;
        try
        {
            graphics = new ToastGraphics();
            _symbolLook = config.Serialize();
            var symbol = config.ForMic(ToastDesigns.MicSymbolId);
            var (a, b) = symbol.Colors();
            foreach (var monitor in Monitors.Pick(symbol.Monitor, _micTitle))
            {
                var popup = new Popup(symbol, monitor, new ToastScene(a, b, "", "", null, null, "", 0, 0));
                Symbol.Add(popup);
                popup.Draw(0);
                popup.FreeDrawing();
            }
        }
        catch (Exception ex)
        {
            Log.Write("Mikro-Symbol: " + ex);
            HideSymbol();
        }
        finally
        {
            graphics?.Dispose();
        }
    }

    private static void HideSymbol()
    {
        foreach (var p in Symbol)
        {
            p.Dispose();
        }

        Symbol.Clear();
    }

    private static void StartPicture(ToastConfig config, string clip)
    {
        var ffmpeg = config.Ffmpeg.Length > 0 && File.Exists(config.Ffmpeg)
            ? config.Ffmpeg
            : Path.Combine(AppFolder, "ffmpeg", "ffmpeg.exe");
        if (!File.Exists(ffmpeg) || !File.Exists(clip))
        {
            return;
        }

        var scale = Popups.Max(p => p.Renderer.Layout.Scale);
        _waitingForPicture = true;
        var number = ++_pictureNumber;
        _picture = ClipPicture.Start(ffmpeg, clip, (int)Math.Ceiling(164 * scale), (int)Math.Ceiling(92 * scale),
            () => PostMessageW(_window, MsgPicture, number, 0));
    }

    private static void PictureReady(int number)
    {
        // Gehört zu einer Einblendung, die schon weg ist
        if (Popups.Count == 0 || number != _pictureNumber || _picture is not { } picture)
        {
            return;
        }

        if (picture.Pixels is { } pixels && _shot is null)
        {
            _shot = new ToastImage(pixels, picture.Width, picture.Height);
            foreach (var p in Popups)
            {
                p.Renderer.SetShot(_shot, picture.Length);
            }
        }

        if (_waitingForPicture)
        {
            _waitingForPicture = false;
            Clock.Restart();
        }
    }

    private static ToastImage LoadWolf()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("wolf.png")!;
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return new ToastImage(data);
    }

    private static void EndToast(bool trim = true)
    {
        if (_graphics is null)
        {
            return;
        }

        foreach (var p in Popups)
        {
            p.Dispose();
        }

        Popups.Clear();
        _picture = null;
        _shot?.Dispose();
        _shot = null;
        _wolf?.Dispose();
        _wolf = null;
        _logo?.Dispose();
        _logo = null;
        _graphics.Dispose();
        _graphics = null;
        if (trim)
        {
            if (Next.TryDequeue(out var design))
            {
                Play(ToastConfig.Load(ToastConfig.DefaultPath).ForMic(design), "", "");
                return;
            }

            if (_nextStart is { } start)
            {
                _nextStart = null;
                var config = ToastConfig.Load(ToastConfig.DefaultPath);
                if (config.StartEnabled && !config.Paused)
                {
                    Play(config.ForStart(), start.Game, start.Title, start: true);
                    return;
                }
            }

            ShowSymbol();
            CloseIfOnce();
            TrimMemory();
        }
    }

    /// <summary>Nur für einen Test gestartet: wieder zumachen, außer die Einblendung wurde inzwischen eingeschaltet.</summary>
    private static void CloseIfOnce()
    {
        if (_once && !(_once = !ToastConfig.Load(ToastConfig.DefaultPath).Active))
        {
            KillTimer(_window, TimerOnce);
        }
        else if (_once && Waiting.Count == 0)
        {
            // Sofort zu statt per Nachricht: In der Zwischenzeit käme sonst noch ein Test an, den keiner mehr zeigt
            DestroyWindow(_window);
        }
    }

    /// <summary>Speicher zurückgeben: Bis zum nächsten Clip kann es Stunden dauern.</summary>
    private static void TrimMemory()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    // ---------- Tray ----------

    private static string AppFolder => Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    private static void AddTray()
    {
        // Direkt nach dem Anmelden ist die Taskleiste manchmal noch nicht da
        if (Tray(0) || ++_trayTries > 10)
        {
            KillTimer(_window, TimerTray);
        }
        else
        {
            SetTimer(_window, TimerTray, 2000, IntPtr.Zero);
        }
    }

    /// <summary>Mit rotem Punkt, solange aufgenommen wird, mit gelbem in der Pause.</summary>
    private static IntPtr TrayIcon()
    {
        if (!Recorder.Wanted)
        {
            return _icon;
        }

        return Recorder.State.Name switch
        {
            "capturing" or "ending" => Dotted(ref _recordIcon, "aufnahme"),
            "paused" or "obs" or "failed" => Dotted(ref _pauseIcon, "pause"),
            _ => _icon,
        };
    }

    private static IntPtr Dotted(ref IntPtr icon, string name)
    {
        if (icon == IntPtr.Zero)
        {
            var wanted = GetSystemMetrics(49);
            var size = new[] { 16, 20, 24, 32, 40, 48 }.FirstOrDefault(s => s >= wanted, 48);
            using var stream = typeof(Program).Assembly.GetManifestResourceStream($"{name}-{size}")!;
            var png = new byte[stream.Length];
            stream.ReadExactly(png);
            fixed (byte* data = png)
            {
                icon = CreateIconFromResourceEx(data, (uint)png.Length, 1, 0x30000, wanted, wanted, 0);
            }
        }

        return icon != IntPtr.Zero ? icon : _icon;
    }

    /// <summary>Hinweis neben der Uhr. Über einem Spiel im Vollbild zeigt Windows ihn erst danach.</summary>
    private static void Balloon(string title, string text)
    {
        var data = new NotifyIconData { Size = (uint)sizeof(NotifyIconData), Hwnd = _window, Id = 1, Flags = 0x10, InfoFlags = 2 };
        title.AsSpan(0, Math.Min(title.Length, 63)).CopyTo(new Span<char>(data.InfoTitle, 63));
        text.AsSpan(0, Math.Min(text.Length, 255)).CopyTo(new Span<char>(data.Info, 255));
        Shell_NotifyIconW(1, &data);
    }

    /// <param name="action">0 = hinzufügen, 1 = Symbol und Text ändern, 2 = weg.</param>
    private static bool Tray(uint action)
    {
        var data = new NotifyIconData
        {
            Size = (uint)sizeof(NotifyIconData), Hwnd = _window, Id = 1, Flags = 1 | 2 | 4, CallbackMessage = MsgTray, Icon = TrayIcon(),
        };
        var tip = Recorder.Wanted ? "Clippy: " + Recorder.Describe() : "Clippy (Clip-Einblendung)";
        tip.AsSpan(0, Math.Min(tip.Length, 127)).CopyTo(new Span<char>(data.Tip, 127));
        return Shell_NotifyIconW(action, &data) != 0;
    }

    private static void ShowMenu()
    {
        var (accent, _) = ToastConfig.Load(ToastConfig.DefaultPath).Colors();
        _ = new TrayMenu(accent, LoadWolf, MenuContent, RunCommand);
    }

    private static (IReadOnlyList<TrayItem> Items, string Status, uint Dot) MenuContent()
    {
        var config = ToastConfig.Load(ToastConfig.DefaultPath);
        var state = Recorder.State.Name;
        var recording = state is "capturing" or "ending";
        var items = new List<TrayItem>();
        if (Recorder.Wanted)
        {
            items.Add(new TrayItem(CmdClip, TrayIconKind.Clip, Tr("Clip speichern", "Save clip"), Enabled: recording, Main: true));
            items.Add(state == "paused"
                ? new TrayItem(CmdPause, TrayIconKind.Resume, Tr("Aufnahme fortsetzen", "Resume recording"))
                : new TrayItem(CmdPause, TrayIconKind.Pause, Tr("Aufnahme pausieren", "Pause recording")));
        }

        items.Add(new TrayItem(CmdOpen, TrayIconKind.Open, Tr("Clippy öffnen", "Open Clippy")));
        items.Add(new TrayItem(0));
        items.Add(new TrayItem(CmdTest, TrayIconKind.Test, Tr("Einblendung testen", "Test pop-up")));
        items.Add(new TrayItem(CmdShow, TrayIconKind.Toast, Tr("Einblendungen zeigen", "Show pop-ups"), On: !config.Paused));
        items.Add(new TrayItem(CmdAutostart, TrayIconKind.Power, Tr("Mit Windows starten", "Start with Windows"), On: config.Autostart));
        items.Add(new TrayItem(0));
        items.Add(new TrayItem(CmdQuit, TrayIconKind.Quit, Recorder.Wanted ? Tr("Beenden (auch die Aufnahme)", "Quit (also stops recording)") : Tr("Beenden", "Quit")));
        var dot = !Recorder.Wanted ? 0xFF4CC38Au : recording ? 0xFFFF4D52u : state is "paused" or "obs" or "failed" ? 0xFFF5B83Du : 0xFF8F8A96u;
        return (items, Recorder.Wanted ? Recorder.Describe() : Tr("Wartet auf Clips aus OBS", "Waiting for clips from OBS"), dot);
    }

    private static void RunCommand(int command)
    {
        switch (command)
        {
            case CmdOpen:
                OpenClippy();
                break;
            case CmdClip:
                Recorder.Send("""{"cmd":"clip"}""");
                break;
            case CmdPause:
                Recorder.Send(Recorder.State.Name == "paused" ? """{"cmd":"pause","on":false}""" : """{"cmd":"pause","on":true}""");
                break;
            case CmdTest:
                ShowToast(new ToastSignal(ToastSignal.Test));
                break;
            case CmdShow:
                var paused = !ToastConfig.Load(ToastConfig.DefaultPath).Paused;
                if (Change(c => c.Paused = paused) && paused)
                {
                    MicOver(null);
                }

                break;
            case CmdAutostart:
                var autostart = !ToastConfig.Load(ToastConfig.DefaultPath).Autostart;
                if (Change(c => c.Autostart = autostart))
                {
                    ToastAutostart.Set(autostart, Environment.ProcessPath!);
                }

                break;
            case CmdQuit:
                DestroyWindow(_window);
                break;
        }
    }

    [UnmanagedCallersOnly]
    private static IntPtr MenuProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        try
        {
            var menu = TrayMenu.Current;
            if (menu?.Handle(hwnd, msg, w, l) == true)
            {
                if (TrayMenu.Current is null && Popups.Count == 0)
                {
                    TrimMemory();
                }

                return 0;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Menü: " + ex);
            TrayMenu.Current?.Dispose();
            return 0;
        }

        return DefWindowProcW(hwnd, msg, w, l);
    }

    /// <summary>Nur diesen einen Wert ändern: Clippy kann die Datei geändert haben, während das Menü offen war.</summary>
    private static bool Change(Action<ToastConfig> change)
    {
        try
        {
            ToastConfig.Update(ToastConfig.DefaultPath, change);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Speichern: " + ex.Message);
            return false;
        }
    }

    private static void OpenClippy()
    {
        // Läuft Clippy schon, holt der zweite Start das offene Fenster nach vorne; dafür darf es das auch
        AllowSetForegroundWindow(-1);
        ShellExecuteW(IntPtr.Zero, "open", Path.Combine(AppFolder, "ClipManager.exe"), null, AppFolder, 1);
    }

    // ---------- Nachrichten ----------

    private static void Receive(CopyData* data)
    {
        if (data->Id != ToastSignal.CopyDataId || data->Bytes is 0 or > ToastSignal.MaxBytes)
        {
            return;
        }

        if (ToastSignal.Parse(Encoding.UTF8.GetString(data->Data, (int)data->Bytes)) is { } signal)
        {
            // Nur merken: OBS soll nicht warten, bis die Einblendung fertig geladen ist
            Waiting.Enqueue(signal);
            PostMessageW(_window, MsgShow, 0, 0);
        }
    }

    [UnmanagedCallersOnly]
    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        try
        {
            switch (msg)
            {
                case WmCopyData:
                    Receive((CopyData*)l);
                    return 1;
                case MsgShow when Waiting.TryDequeue(out var signal):
                    if (signal.Event is ToastSignal.Clip or ToastSignal.Test)
                    {
                        ShowToast(signal);
                    }
                    else if (signal.Event is ToastSignal.Start or ToastSignal.StartTest)
                    {
                        StartSignal(signal);
                    }
                    else if (signal.Event is ToastSignal.State or ToastSignal.Problem or ToastSignal.ClipError)
                    {
                        RecorderSignal(signal);
                    }
                    else if (signal.Event == ToastSignal.Config)
                    {
                        ApplyRecording();
                    }
                    else
                    {
                        MicSignal(signal);
                    }

                    return 0;
                case MsgPicture:
                    PictureReady((int)w);
                    return 0;
                case MsgRecorder:
                    RetryRecorder(Recorder.Ended());
                    return 0;
                case WmTimer when (nuint)w == TimerLogo:
                    LookForLogo();
                    return 0;
                case WmTimer when (nuint)w == TimerRecorder:
                    KillTimer(_window, TimerRecorder);
                    RetryRecorder(Recorder.Launch());
                    return 0;
                case WmTimer when (nuint)w == TimerAlive:
                    Recorder.CheckAlive();
                    return 0;
                case WmTimer when (nuint)w == TimerWatch:
                    var again = Recorder.Watch();
                    if (!Recorder.ViaTask)
                    {
                        KillTimer(_window, TimerWatch);
                        RetryRecorder(again);
                    }

                    return 0;
                case MsgTray when (uint)l == WmRButtonUp:
                    ShowMenu();
                    return 0;
                case MsgTray when (uint)l == WmLButtonDblClk:
                    OpenClippy();
                    return 0;
                case WmTimer when (nuint)w == TimerTray:
                    AddTray();
                    return 0;
                case WmTimer when (nuint)w == TimerOnce:
                    if (Popups.Count == 0)
                    {
                        CloseIfOnce();
                    }

                    return 0;
                case WmTimer when (nuint)w == TimerMic:
                    MicOver(null);
                    return 0;
                case WmDisplayChange when Symbol.Count > 0:
                    // Andere Auflösung oder Monitor weg: Symbol neu hinsetzen
                    ShowSymbol();
                    return 0;
                case WmDestroy:
                    PostQuitMessage(0);
                    return 0;
            }

            if (msg == _taskbarCreated && msg != 0)
            {
                _trayTries = 0;
                AddTray();
                return 0;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Nachricht: " + ex);
            return 0;
        }

        return DefWindowProcW(hwnd, msg, w, l);
    }

    [UnmanagedCallersOnly]
    private static IntPtr PopupProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l) => DefWindowProcW(hwnd, msg, w, l);
}
