using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using ClippyRekorder.Native;

namespace ClippyRekorder;

/// <summary>
/// Hält die Aufnahme am Laufen: Einstellungen anwenden, Spiele suchen, Clips speichern, nach Abbrüchen neu starten.
/// Alles passiert auf einem Thread, der dazwischen schläft. Meldungen von OBS und aus Clippy reihen sich über <see cref="Post"/> ein.
/// </summary>
internal sealed class Engine
{
    /// <summary>Damit endet das Programm, wenn es gleich nochmal gestartet werden soll (neue Ton-Grundwerte).</summary>
    public const int ExitRestart = 10;

    private const int TickMs = 1000;

    /// <summary>So viele Bilder pro Sekunde, solange kein Spiel da ist. Reicht, damit OBS neue Spiele findet, und kostet fast nichts.</summary>
    private const int IdleFps = 5;

    private const int ClipHotkey = 1, PauseHotkey = 2;
    private static readonly int[] RetrySeconds = [2, 5, 10, 30, 60];
    private static readonly TimeSpan SaveTimeout = TimeSpan.FromSeconds(60);

    private readonly BlockingCollection<Action> _queue = [];
    private readonly StatusFile _status = new();
    private readonly PauseNote _pauseNote = new(Files.Pause);
    private readonly Mixer _mixer = new();
    private readonly GameWatch _games = new();
    private readonly MicWatch _mic = new();
    private readonly Usage _usage = new();
    private readonly List<(string Path, string Game, long Until)> _renames = [];

    private Settings _settings;
    private Scene? _scene;
    private Buffer? _buffer;
    private VideoSize _size;
    private bool _fast, _paused, _obsRuns, _quit;
    private int _exitCode;

    /// <summary>Das weiß das Tray-Programm schon (für sein Symbol und das Menü).</summary>
    private (nint Window, string State, string? Game, string Error) _told;
    private nuint _clipKey, _pauseKey;

    private long _bufferSince, _retryAt;
    private int _failures;
    private string _error = "";

    private SaveJob? _save;
    private string _clipPath = "", _clipError = "";
    private long _clipAt, _clipBytes;

    private long _lastTick = Environment.TickCount64, _wokeAt;
    private int _ticks;

    /// <summary>Wird gerade ein Clip geschrieben, steht hier, wovon.</summary>
    private sealed record SaveJob(string? Game, string? Title, long Started);

    /// <param name="paused">War vor einem Neustart pausiert, dann bleibt es dabei.</param>
    public Engine(Settings settings, bool paused)
    {
        (_settings, _saved, _paused) = (settings, settings, paused || _pauseNote.IsSet);
        if (_paused)
        {
            Log.Write("Pause von vorher gilt weiter");
        }
    }

    private const int TestMs = 120_000;

    /// <summary>So steht es in der Datei. <see cref="_settings"/> weicht nur während eines Test-Clips davon ab.</summary>
    private Settings _saved;
    private long _testUntil;

    /// <summary>Clippy fragt gerade eine neue Taste ab: Beim Einstellen drückt man vielleicht die alte.</summary>
    public volatile bool HotkeysOff;

    /// <summary>Es schaut jemand auf die Pegel.</summary>
    public volatile bool LevelsWanted;

    /// <summary>Reiht etwas in den Aufnahme-Thread ein, von überall.</summary>
    public void Post(Action action)
    {
        try
        {
            _queue.Add(action);
        }
        catch (InvalidOperationException)
        {
            // Schon am Beenden
        }
    }

    /// <summary>Läuft, bis das Programm zu soll. Ergebnis ist der Rückgabewert des Programms.</summary>
    public int Run()
    {
        WriteStatus(starting: true);
        try
        {
            ObsCore.Start(Language.ObsLocale);
            ObsCore.SetAudio(_settings);
            _size = VideoSize.For(_settings, Screen.SizeOf(_settings.Monitor), EncoderChoice.IsH264(_settings.Encoder));
            ObsCore.SetVideo(_size, _settings, IdleFps, 1);
            ObsCore.LoadModules();
            RegisterHotkeys();
        }
        catch (Exception ex)
        {
            // Ohne Kern geht nichts (direkt nach dem Hochfahren fehlt manchmal noch die Grafikkarte).
            // Den Grund stehen lassen, das Tray-Programm versucht es später nochmal
            Fail(ex);
            WriteStatus();
            return 1;
        }

        Guard(Rebuild);

        while (!_quit || _save is not null)
        {
            if (_queue.TryTake(out var action, (int)Math.Max(0, TickMs - (Environment.TickCount64 - _lastTick))))
            {
                Guard(action);
            }

            if (Environment.TickCount64 - _lastTick >= TickMs)
            {
                Guard(Tick);
            }
        }

        Close();
        return _exitCode;
    }

    /// <summary>Beendet das Programm. Ein Clip, der gerade geschrieben wird, wird vorher noch fertig.</summary>
    public void Quit(int exitCode = 0) => (_quit, _exitCode) = (true, exitCode);

    /// <summary>Ein Fehler an einer Stelle soll nicht die ganze Aufnahme beenden.</summary>
    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    // ---------- Einstellungen ----------

    /// <summary>Clippy hat die Einstellungen geändert.</summary>
    public void Reload()
    {
        if (Settings.Load() is { } settings)
        {
            _saved = settings;
            Take(_testUntil > 0 ? settings.ForTest() : settings);
        }
    }

    /// <summary>Test-Clip im Einrichtungs-Assistenten: kurz auch ohne Spiel aufnehmen. Hört spätestens nach zwei Minuten von selbst auf.</summary>
    public void SetTest(bool on)
    {
        if (on == _testUntil > 0)
        {
            return;
        }

        _testUntil = on ? Environment.TickCount64 + TestMs : 0;
        Take(on ? _saved.ForTest() : _saved);
    }

    private void Take(Settings settings)
    {
        var old = _settings;
        _settings = settings;
        if (settings.NeedsRestart(old))
        {
            Log.Write("Ton-Grundwerte geändert, Neustart");
            Quit(ExitRestart);
            return;
        }

        BindHotkeys();
        if (settings.NeedsNewBuffer(old) || _scene is null)
        {
            Log.Write("Neue Einstellungen, der Puffer fängt neu an");
            _failures = 0;
            Rebuild();
            return;
        }

        ApplySound(_scene);
        if (settings.ClipFolder != old.ClipFolder)
        {
            _buffer?.SetFolder(settings.ClipFolder);
        }

        _failures = 0;
        _retryAt = 0;
        Update();
    }

    /// <summary>Baut Bild und Ton neu auf. Was im Puffer war, ist weg.</summary>
    private void Rebuild()
    {
        if (_save is not null)
        {
            // Nicht mitten im Speichern den Puffer wegziehen, Tick versucht es wieder
            _rebuild = true;
            return;
        }

        // Klappt es nicht, bleibt es vorgemerkt
        _rebuild = true;
        _retryAt = 0;
        _error = "";
        StopBuffer(slowDown: false); // Erst die Quellen weg, dann die Bildrate, siehe Scene.WaitUntilGone
        _mixer.Apply([], 0);
        _scene?.Dispose();
        _scene = null;
        _size = VideoSize.For(_settings, Screen.SizeOf(_settings.Monitor), EncoderChoice.IsH264(_settings.Encoder));
        _fast = true;
        SetSpeed(fast: false);
        _scene = new Scene(_settings, _size);
        ApplySound(_scene);
        _games.Forget();
        _rebuild = false;
        Update();
    }

    private bool _rebuild;
    private long _trimAt;

    private void ApplySound(Scene scene)
    {
        VstGuard.Forget(_settings);
        MixerEntry.Hide(_settings.Sources);
        scene.SetSound(_settings);
        ConnectSound(scene);
    }

    private void ConnectSound(Scene scene)
    {
        _mixer.Apply(_settings.Sources, scene.GameSound);
        scene.DropUnusedSound();
        MeasureOnlyIfWanted();
    }

    private void SetSpeed(bool fast)
    {
        if (_fast != fast)
        {
            ObsCore.SetVideo(_size, _settings, fast ? _settings.FpsNum : IdleFps, fast ? _settings.FpsDen : 1);
            _fast = fast;
        }
    }

    // ---------- Puffer ----------

    /// <summary>Soll gerade aufgenommen werden? Bei „nur Spiel“ oder wenn es so eingestellt ist, ruht die Aufnahme, solange keins da ist.</summary>
    private bool IsWanted => !_paused && !_obsRuns && !_quit && _scene is not null
        && (!NeedsGame || _games.IsHooked || _games.InBuffer(_settings.ClipSeconds) && _buffer is not null);

    private bool NeedsGame => _settings.OnlyWithGame || _scene is not { GameOnly: false };

    private void Update()
    {
        if (_buffer is { IsActive: false } && _save is null)
        {
            Log.Write("Die Aufnahme ist stehen geblieben");
            StopBuffer();
            Retry(Tr("Die Aufnahme wurde unterbrochen, sie startet gleich neu.", "The recording was interrupted, it will restart in a moment."));
        }

        if (IsWanted && _buffer is null && Environment.TickCount64 >= _retryAt)
        {
            StartBuffer();
        }
        else if (!IsWanted && _buffer is not null && _save is null)
        {
            Log.Write("Nichts aufzunehmen, die Aufnahme ruht");
            StopBuffer();
            _trimAt = Environment.TickCount64 + 3000;
        }

        WriteStatus();
    }

    private void StartBuffer()
    {
        try
        {
            if (_settings.ClipFolder.Length == 0)
            {
                throw new RecorderException(Tr("Es ist kein Clip-Ordner eingestellt.", "No clip folder is set."));
            }

            Directory.CreateDirectory(_settings.ClipFolder);
            SetSpeed(fast: true);
            _buffer = Buffer.Start(_settings, ok => Post(() => OnSaved(ok)));
            _bufferSince = Environment.TickCount64;
            _error = "";
            foreach (var mic in _mixer.Microphones)
            {
                mic.Measure(true);
            }
        }
        catch (Exception ex)
        {
            SetSpeed(fast: false);
            Fail(ex);
            Retry(_error);
        }
    }

    private void Retry(string error)
    {
        _error = error;
        _retryAt = Environment.TickCount64 + RetrySeconds[Math.Min(_failures, RetrySeconds.Length - 1)] * 1000L;
        if (_failures++ == 2)
        {
            // Niemand schaut immer in Clippy nach: Klappt es öfter nicht, einmal neben der Uhr melden
            TrayLink.Send("problem", text: error);
        }
    }

    private void StopBuffer(bool slowDown = true)
    {
        if (_buffer is null)
        {
            return;
        }

        _buffer.Dispose();
        _buffer = null;
        if (slowDown)
        {
            SetSpeed(fast: false);
        }

        MeasureOnlyIfWanted();
        SendMic(_mic.Stop());
    }

    /// <summary>„Pause“ in Clippy, am Symbol neben der Uhr oder per Taste.</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        Log.Write((paused ? "Pause" : "Weiter") + (_pauseNote.Set(paused) ? "" : ", ließ sich für den nächsten Start nicht merken"));
        Update();
    }

    public bool IsPaused => _paused;

    /// <summary>„Nochmal versuchen“ in Clippy.</summary>
    public void TryAgain()
    {
        _failures = 0;
        _retryAt = 0;
        if (_buffer is null)
        {
            Rebuild();
        }
    }

    // ---------- Clip speichern ----------

    public void SaveClip()
    {
        if (_save is not null)
        {
            return; // Läuft schon
        }

        if (_buffer is not { IsActive: true })
        {
            ClipFailed(_paused ? Tr("Die Aufnahme ist pausiert.", "The recording is paused.") : _obsRuns ? Tr("OBS läuft gerade, solange ruht die Aufnahme hier.",
                "OBS is running, so recording rests here meanwhile.")
                : _error.Length > 0 ? _error : Tr("Es läuft gerade kein Spiel.", "No game is running right now."));
            return;
        }

        var game = _games.InClip(_settings.ClipSeconds);
        _save = new SaveJob(game?.Name, game?.Title, Environment.TickCount64);
        _buffer.Save();
        WriteStatus();
    }

    private void OnSaved(bool ok)
    {
        if (_save is not { } job)
        {
            return;
        }

        _save = null;
        var path = ok ? _buffer?.LastFile ?? "" : "";
        try
        {
            if (!File.Exists(path) || Path.GetExtension(path) != ".mkv" && !Mp4File.IsComplete(path))
            {
                if (path.Length > 0)
                {
                    Clips.TryDelete(path);
                }

                ClipFailed(Tr("Die Datei ließ sich nicht schreiben. Ist der Datenträger voll oder der Ordner gesperrt?",
                    "The file couldn't be written. Is the drive full or the folder locked?"));
                return;
            }

            if (_settings.NameByGame && job.Game is { } game)
            {
                if (Clips.NameAfter(path, game) is { } renamed)
                {
                    path = renamed;
                }
                else
                {
                    _renames.Add((path, game, Environment.TickCount64 + 20000));
                }
            }

            (_clipPath, _clipError, _clipAt, _clipBytes) = (path, "", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), new FileInfo(path).Length);
            Log.Write($"Clip gespeichert: {Path.GetFileName(path)}, {_clipBytes / 1024} KB in {Environment.TickCount64 - job.Started} ms");
            TrayLink.Send("clip", job.Game, job.Title, path);
        }
        finally
        {
            WriteStatus();
        }
    }

    private void ClipFailed(string reason)
    {
        Log.Write($"Clip nicht gespeichert: {reason}");
        (_clipPath, _clipError, _clipAt, _clipBytes) = ("", reason, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 0);

        // Im Spiel sieht man nichts davon: Ohne Ton glaubt man, der Clip wäre da
        TrayLink.Send("cliperror", text: reason);
        WriteStatus();
    }

    // ---------- Takt ----------

    private void Tick()
    {
        var now = Environment.TickCount64;
        var asleep = now - _lastTick > 15000;
        _lastTick = now;
        _ticks++;
        VstGuard.Settle();
        if (_ticks % 5 == 0)
        {
            MixerEntry.Hide(_settings.Sources);
        }

        if (_trimAt > 0 && now > _trimAt)
        {
            // Bis zum nächsten Spiel kann es Stunden dauern, solange braucht der Speicher vom Puffer niemand
            _trimAt = 0;
            if (_buffer is null && OperatingSystem.IsWindows())
            {
                GC.Collect();
                Win32.TrimMemory();
            }
        }

        if (_testUntil > 0 && now > _testUntil)
        {
            Log.Write("Der Test-Clip dauert zu lange, wieder wie eingestellt");
            SetTest(false);
        }

        if (asleep)
        {
            // Der PC hat geschlafen. Grafikkarte und Tongeräte fehlen direkt danach oft noch
            Log.Write("PC ist aufgewacht");
            _wokeAt = now + 8000;
        }

        if (_wokeAt > 0 && now > _wokeAt)
        {
            _wokeAt = 0;
            Rebuild();
        }

        if (_save is { } save && now - save.Started > SaveTimeout.TotalMilliseconds)
        {
            _save = null;
            _buffer?.ForceStop();
            ClipFailed(Tr("Das Speichern hat zu lange gedauert. Die Aufnahme startet neu.", "Saving took too long. The recording is restarting."));
        }

        if (_rebuild && now >= _retryAt)
        {
            try
            {
                Rebuild();
            }
            catch (Exception ex)
            {
                Fail(ex);
                Retry(_error);
            }
        }

        for (var i = _renames.Count - 1; i >= 0; i--)
        {
            if (Clips.NameAfter(_renames[i].Path, _renames[i].Game) is not null || now > _renames[i].Until)
            {
                _renames.RemoveAt(i);
            }
        }

        if (_ticks % 3 == 1)
        {
            CheckObs();
            if (!TrayLink.IsRunning && ++_alone >= 5)
            {
                Log.Write("Das Tray-Programm ist weg, die Aufnahme geht auch zu");
                Quit();
                return;
            }

            if (TrayLink.IsRunning)
            {
                _alone = 0;
            }
        }

        if (_buffer is { IsActive: true } && now - _bufferSince > 60000)
        {
            _failures = 0; // Läuft stabil
        }

        if (_scene is not null && !_paused && !_obsRuns)
        {
            _games.Look(_settings, _scene);
            if (_scene.SoundChanged)
            {
                ConnectSound(_scene);
            }

            _scene.CheckPicture(_settings, _buffer is { IsActive: true }, now);
            _scene.ShowMonitor(!(_games.IsHooked && _scene.Game != 0) && (_buffer is not null || !NeedsGame || _games.IsHooked));
        }

        Update();
        if (_buffer is not null)
        {
            if (_games.Announce(now) is { } started)
            {
                TrayLink.Send("start", started.Name, started.Title);
            }

            SendMic(_mic.Check(_mixer.Microphones, now));
        }
    }

    private int _alone;

    private void SendMic((string Event, int Seconds)? message)
    {
        if (message is { } m)
        {
            TrayLink.Send(m.Event, title: _games.Target?.Title, seconds: m.Seconds);
        }
    }

    /// <summary>OBS legt diesen Namen beim Start an, so muss nicht jedes Mal die Liste aller Programme durchsucht werden.</summary>
    private void CheckObs()
    {
        var runs = false;
        if (_settings.PauseWhenObsRuns && OperatingSystem.IsWindows())
        {
            try
            {
                if (Mutex.TryOpenExisting("OBSStudioCore", out var mutex))
                {
                    mutex.Dispose();
                    runs = true;
                }
            }
            catch (UnauthorizedAccessException)
            {
                runs = true; // Es gibt ihn, OBS läuft nur als Administrator
            }
            catch (IOException)
            {
                // Dann eben nicht
            }
        }

        if (runs != _obsRuns)
        {
            _obsRuns = runs;
            Log.Write(runs ? "OBS läuft, die Aufnahme ruht solange" : "OBS ist zu, die Aufnahme geht weiter");
            if (runs)
            {
                // Pro Spiel kommt nur eine Aufnahme an das Bild: hier loslassen
                _games.Forget();
                if (_scene is not null)
                {
                    _scene.SetWindow(_settings, null);
                    ConnectSound(_scene);
                }
            }
        }
    }

    // ---------- Tasten ----------

    private static Engine? _current;

    private unsafe void RegisterHotkeys()
    {
        _current = this;
        _clipKey = Obs.obs_hotkey_register_frontend("clippy_clip", Tr("Clip speichern", "Save clip"), &OnHotkey, ClipHotkey);
        _pauseKey = Obs.obs_hotkey_register_frontend("clippy_pause", Tr("Aufnahme pausieren", "Pause recording"), &OnHotkey, PauseHotkey);
        BindHotkeys();
    }

    private void BindHotkeys()
    {
        Bind(_clipKey, _settings.ClipKey);
        Bind(_pauseKey, _settings.PauseKey);
    }

    private static unsafe void Bind(nuint id, Hotkey? key)
    {
        if (key is null)
        {
            Obs.obs_hotkey_load_bindings(id, null, 0);
            return;
        }

        var keys = new Obs.KeyCombination
        {
            Key = Obs.obs_key_from_name(key.Key),
            Modifiers = (key.Shift ? 1u << 1 : 0) | (key.Ctrl ? 1u << 2 : 0) | (key.Alt ? 1u << 3 : 0) | (key.Win ? 1u << 7 : 0),
        };
        Obs.obs_hotkey_load_bindings(id, &keys, 1);
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnHotkey(nint which, nuint id, nint key, byte pressed)
    {
        // Gleich hier prüfen, danach ist die Abfrage in Clippy schon vorbei
        if (pressed == 0 || _current is not { HotkeysOff: false } engine)
        {
            return;
        }

        engine.Post(which == ClipHotkey ? engine.SaveClip : () => engine.SetPaused(!engine.IsPaused));
    }

    // ---------- Für die Seite in Clippy ----------

    /// <summary>Regler und Stumm-Knopf wirken sofort, während man zieht. In die Datei schreibt Clippy es danach.</summary>
    public void SetVolume(string key, float volume, bool muted) =>
        _mixer.Strips.FirstOrDefault(s => s.Wanted.Key == key)?.SetVolume(Math.Clamp(volume, 0, 20), muted);

    public void MeasureOnlyIfWanted()
    {
        foreach (var strip in _mixer.Strips)
        {
            strip.Measure(LevelsWanted || _buffer is not null && _mixer.Microphones.Contains(strip));
        }
    }

    /// <summary>Pegel aller Quellen, Werte in dB: <c>[Spitze links, rechts, Mittel links, rechts]</c>.</summary>
    public JsonObject Levels()
    {
        var all = new JsonObject();
        foreach (var strip in _mixer.Strips)
        {
            strip.Measure(true);
            var (peak, average) = strip.Meter!.Take();
            all[strip.Wanted.Key] = new JsonArray(Round(peak[0]), Round(peak[1]), Round(average[0]), Round(average[1]));
        }

        return all;

        static JsonNode Round(float db) => JsonValue.Create(Math.Round(Math.Max(db, Meter.Silence), 1));
    }

    public JsonObject State()
    {
        var video = Obs.obs_get_video();
        var (cpu, memory) = _usage.Measure();
        return new JsonObject
        {
            ["recording"] = _buffer is { IsActive: true },
            ["encoder"] = _buffer?.EncoderName ?? "",
            ["encoderId"] = _buffer?.EncoderId ?? "",
            ["width"] = _size.Width, ["height"] = _size.Height,
            ["cpu"] = Math.Round(cpu, 1),
            ["memory"] = memory,
            ["lagged"] = _fast ? Obs.obs_get_lagged_frames() : 0,
            ["skipped"] = video != 0 && _fast ? Obs.video_output_get_skipped_frames(video) : 0,
            ["frames"] = video != 0 && _fast ? Obs.video_output_get_total_frames(video) : 0,
            ["buffered"] = _buffer is null ? 0 : (int)Math.Min(_settings.ClipSeconds, (Environment.TickCount64 - _bufferSince) / 1000),
        };
    }

    private void Fail(Exception ex)
    {
        Log.Write($"Fehler: {ex}");

        // Eigene Meldungen sind schon verständlich, die von Windows und OBS stehen nur im Protokoll
        _error = ex is RecorderException ? ex.Message
            : ex is IOException or UnauthorizedAccessException ? Tr("Der Clip-Ordner ist gerade nicht erreichbar oder gesperrt.",
                "The clip folder can't be reached or is locked right now.")
            : Tr("Da ist etwas schiefgegangen. Genaueres steht im Protokoll.", "Something went wrong. Details are in the log.");
    }

    private void WriteStatus(bool starting = false)
    {
        var hooked = _games.IsHooked;
        var target = _games.Target;
        var error = _buffer is null ? _error : "";
        var state = starting ? "starting" : _paused ? "paused" : _obsRuns ? "obs" : error.Length > 0 ? "failed"
            : _buffer is not null ? hooked || !NeedsGame ? "capturing" : "ending" : "idle";
        var told = (TrayLink.Window, state, hooked ? target?.Name : null, error);
        if (told != _told)
        {
            _told = told;
            TrayLink.Send("state", told.Item3, error, text: state);
        }

        _status.Write(
        [
            ("state", hooked ? "capturing" : "idle"),
            ("exe", hooked ? target?.Exe : ""),
            ("title", hooked ? target?.Title : ""),
            ("signal", 1),
            ("start", 1),
            ("mic", _buffer is null ? "idle" : _mic.State),
            ("recorder", state),
            ("game", target?.Name),
            ("picture", target is null || hooked || !_games.IsWaitingLong ? 1 : 0),
            ("source", _settings.Picture switch { Picture.Game => "game", Picture.Monitor => "monitor", _ => "gameOrMonitor" }),
            ("error", error),
            ("encoder", _buffer?.EncoderName),
            ("since", _buffer is null ? 0 : DateTimeOffset.UtcNow.ToUnixTimeSeconds() - (Environment.TickCount64 - _bufferSince) / 1000),
            ("length", _settings.ClipSeconds),
            ("saving", _save is null ? 0 : 1),
            ("clip", _clipPath),
            ("cliptime", _clipAt),
            ("clipbytes", _clipBytes),
            ("cliperror", _clipError),
            ("pid", Environment.ProcessId),
            ("admin", OperatingSystem.IsWindows() && Win32.HasExtraRights ? 1 : 0),
        ]);
    }

    /// <summary>Räumt auf. Danach gibt Windows die Dateien frei, der Installer wartet darauf.</summary>
    private void Close()
    {
        _queue.CompleteAdding();
        _current = null;
        try
        {
            StopBuffer();
            _mixer.Dispose();
            _scene?.Dispose();
            VstGuard.Settle(always: true);
            ObsCore.Stop();
        }
        catch (Exception ex)
        {
            Log.Write($"OBS nicht sauber beendet: {ex}");
        }

        _status.Write([("state", "closed"), ("recorder", "closed")]);
        Log.Write("Beendet");
    }
}

/// <summary>
/// Prozessor und Speicher des Aufnahme-Programms, wie im Taskmanager: nur der eigene Teil, der wirklich im Arbeitsspeicher liegt.
/// „Privater Speicher“ in .NET zählt auch alles, was der Grafiktreiber nur vorgemerkt hat, das ist etwa doppelt so viel.
/// </summary>
internal sealed class Usage
{
    private TimeSpan _cpu;
    private long _at;

    public (double Percent, long Bytes) Measure()
    {
        using var process = Process.GetCurrentProcess();
        var (cpu, now) = (process.TotalProcessorTime, Stopwatch.GetTimestamp());
        var elapsed = _at == 0 ? 0 : Stopwatch.GetElapsedTime(_at, now).TotalMilliseconds;
        var percent = elapsed <= 0 ? 0 : (cpu - _cpu).TotalMilliseconds / elapsed / Environment.ProcessorCount * 100;
        (_cpu, _at) = (cpu, now);
        return (percent, OperatingSystem.IsWindows() ? Win32.PrivateMemory() ?? process.WorkingSet64 : process.WorkingSet64);
    }
}
