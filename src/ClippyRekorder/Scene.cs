using System.Text.Json.Nodes;
using ClippyRekorder.Native;

namespace ClippyRekorder;

/// <summary>
/// Das Bild: die Spielaufnahme, darunter auf Wunsch der Bildschirm, zur Not darüber das Fenster des Spiels. Zu sehen ist immer nur eins davon. Dazu der Ton des Spiels, aber nur,
/// wenn er im Mixer steht: Wer ihn in OBS nicht aufnimmt, soll ihn auch hier nicht plötzlich im Clip haben.
/// </summary>
internal sealed class Scene : IDisposable
{
    private const int ScaleInner = 2;

    /// <summary>Ganz hinten, damit er den Quellen aus dem Mixer nicht in die Quere kommt.</summary>
    private const uint SoundChannel = 63;

    private readonly nint _scene;
    private nint _monitor, _monitorItem, _gameItem, _sound;
    private readonly List<nint> _oldSounds = [];
    private bool _monitorShown, _wantsSound;
    private string _window = "";

    private readonly VideoSize _size;
    private readonly JsonObject _monitorOptions = [];
    private readonly MonitorGuard? _monitorGuard;
    private readonly GameGuard _gameGuard = new();
    private readonly Peek _monitorPeek = new(), _gamePeek = new(), _windowPeek = new();

    /// <summary>Das Fenster des Spiels, 0 = wird nicht gebraucht, siehe <see cref="GameGuard"/>.</summary>
    private nint _gameWindow, _gameWindowItem;
    private bool _gameWindowSeen;

    /// <summary>Statt des Fensters der Monitor, auf dem das Spiel ist: So kommt es ohne gelben Rahmen aus, siehe <see cref="Border"/>.</summary>
    private string _gameScreen = "";
    private readonly Blackout _gameScreenBlack = new(long.MaxValue);
    private bool _gameScreenShown;
    private Obs.Crop _gameScreenCrop;

    /// <summary>Das Fenster des Spiels, solange man es sieht, siehe <see cref="GameFinder.VisibleWindow"/>.</summary>
    private nint _gameSeen;

    /// <summary>DXGI hatte auf diesem PC schon ein Bild. Dann kommt nie etwas mit gelbem Rahmen, auch wenn es zwischendurch schwarz ist.</summary>
    private static bool s_dxgiWorks;
    private Game? _game;

    /// <summary>Zweite Aufnahme des Bildschirms per DXGI, nur kurz da, um zu sehen, ob das wieder geht. 0 = gerade keine.</summary>
    private nint _probe, _probeItem;
    private long _probeSince;
    private int _probeGood;
    private readonly Peek _probePeek = new();
    private const long ProbeFor = 6000;

    /// <summary>Spielaufnahme hinter dem Bildschirm, siehe <see cref="DirectGuard"/>. 0 = wird nicht gebraucht.</summary>
    private nint _direct, _directItem;
    private readonly DirectGuard _directGuard = new();
    private readonly Peek _directPeek = new();

    public Scene(Settings settings, VideoSize size)
    {
        _size = size;
        _scene = Obs.obs_scene_create("Clippy");
        if (settings.Picture != Picture.Game)
        {
            var options = (JsonObject)settings.MonitorSettings.DeepClone();
            options["monitor_id"] = settings.Monitor.Length > 0 ? settings.Monitor : Screen.PrimaryId();
            _monitorOptions = options;
            _monitorGuard = new MonitorGuard(options["method"] is JsonValue m && m.TryGetValue(out int method) ? method : 0, Border.ShowsUp, s_dxgiWorks);
            options["method"] = _monitorGuard.Method;
            _monitor = Create(Platform.MonitorCapture, Tr("Bildschirm", "Screen"), options);
            _monitorItem = Add(_monitor, size);
            _monitorShown = true;
        }

        if (settings.Picture != Picture.Monitor)
        {
            Game = Create(Platform.GameCapture, Tr("Spiel", "Game"), GameOptions(settings));

            // Neue Quellen liegen in OBS auf allen Spuren. Welche es sein sollen, sagt der Mixer
            Obs.obs_source_set_audio_mixers(Game, 0);
            _gameItem = Add(Game, size);
        }

        SetSound(settings);
        GameOnly = settings.Picture == Picture.Game;
        Obs.obs_set_output_source(0, Obs.obs_scene_get_source(_scene));
    }

    /// <summary>Die Spielaufnahme, 0 = nur der Bildschirm.</summary>
    public nint Game { get; private set; }

    /// <summary>Von hier kommt der Ton des Spiels, 0 = wird nicht aufgenommen oder beim ganzen Bildschirm läuft gerade kein Spiel.</summary>
    public nint GameSound => !_wantsSound ? 0 : Game != 0 ? Game : _sound;

    /// <summary>Ohne Spiel gibt es gar kein Bild.</summary>
    public bool GameOnly { get; }

    /// <summary>
    /// Bewusst nicht „jede Vollbildanwendung“: Damit nimmt OBS auch Browser, Videoplayer und Clippy selbst auf.
    /// Das Fenster sucht <see cref="GameFinder"/> aus.
    /// </summary>
    private JsonObject GameOptions(Settings settings)
    {
        var options = (JsonObject)settings.GameSettings.DeepClone();
        options["capture_mode"] = "window";
        options["window"] = _window;
        options["priority"] = 2; // Findet das Fenster über die exe, der Titel darf sich ändern
        options["capture_audio"] = _wantsSound;
        return options;
    }

    /// <summary>
    /// Steht der Ton des Spiels im Mixer? Die Spielaufnahme bringt ihn selbst mit. Beim ganzen Bildschirm gibt es keine, dort kommt er wie
    /// der von Discord direkt vom Programm.
    /// </summary>
    public void SetSound(Settings settings)
    {
        var wanted = settings.Sources.Any(s => s.IsGame);
        if (wanted == _wantsSound)
        {
            return;
        }

        _wantsSound = wanted;
        if (Game != 0)
        {
            Update(Game, GameOptions(settings));
        }
        else
        {
            RenewSound();
        }
    }

    /// <summary>
    /// Für jedes Spiel eine neue Quelle, ohne Spiel gar keine. Eine, die leer wartet und dann das Fenster gesagt bekommt, probiert es in OBS
    /// alle 3 Sekunden vergeblich und hängt sich danach zweimal direkt hintereinander an den Ton des Spiels.
    /// </summary>
    private void RenewSound()
    {
        if (_sound != 0)
        {
            Obs.obs_set_output_source(SoundChannel, 0);
            _oldSounds.Add(_sound);
            _sound = 0;
        }

        SoundChanged = true;
        if (!_wantsSound || _window.Length == 0)
        {
            return;
        }

        var data = ObsCore.Data(new JsonObject { ["window"] = _window, ["priority"] = 2 });
        _sound = Obs.obs_source_create(Platform.ProgramSound, "Spiel (Ton)", data, 0);
        Obs.obs_data_release(data);
        if (_sound == 0)
        {
            // Erst ab Windows 10 2004
            Log.Write("Den Ton einzelner Programme kann dieses Windows nicht aufnehmen");
            return;
        }

        Obs.obs_source_set_audio_mixers(_sound, 0);
        Obs.obs_set_output_source(SoundChannel, _sound);
    }

    /// <summary>Der Ton des Spiels kommt jetzt von woanders, der Mixer muss <see cref="GameSound"/> neu holen.</summary>
    public bool SoundChanged { get; private set; }

    /// <summary>Der Mixer hat die alten Quellen losgelassen und braucht sie nicht mehr.</summary>
    public void DropUnusedSound()
    {
        foreach (var old in _oldSounds)
        {
            Obs.obs_source_release(old);
        }

        _oldSounds.Clear();
        SoundChanged = false;
    }

    private static void Update(nint source, JsonObject options)
    {
        var data = ObsCore.Data(options);
        Obs.obs_source_update(source, data);
        Obs.obs_data_release(data);
    }

    public void SetWindow(Settings settings, Game? game)
    {
        var window = game is null ? "" : $"{Encode(game.Title)}:{Encode(game.WindowClass)}:{Encode(game.Exe)}";
        if (window == _window)
        {
            return;
        }

        _window = window;
        (_game, _gameSeen) = (game, 0);
        _gameGuard.Forget();
        _gamePeek.Forget();
        DropGameWindow();
        _directGuard.Forget();
        DropDirect();
        if (Game != 0)
        {
            Update(Game, GameOptions(settings));
        }
        else if (_wantsSound)
        {
            RenewSound();
        }
    }

    /// <summary>So schreibt OBS Fenster auf („Titel:Klasse:exe“).</summary>
    private static string Encode(string text) => text.Replace("#", "#22").Replace(":", "#3A");

    /// <summary>Hat OBS gerade wirklich das Bild vom Spiel?</summary>
    public bool IsGameHooked => IsHooked(Game);

    private static bool IsHooked(nint source)
    {
        var hooked = false;
        if (source != 0)
        {
            Obs.Call(Obs.obs_source_get_proc_handler(source), "get_hooked", (ref Obs.CallData data) => hooked = Obs.AnswerBool(ref data, "hooked"));
        }

        return hooked;
    }

    /// <summary>
    /// Etwa jede Sekunde: Kommt überhaupt etwas an? Schwarze Clips merkt man sonst erst hinterher.
    /// </summary>
    /// <param name="recording">Es wird gerade aufgenommen.</param>
    public void CheckPicture(Settings settings, bool recording, long now)
    {
        if (Game != 0 && _window.Length > 0 && OperatingSystem.IsWindows())
        {
            CheckGame(settings, now);
        }

        var direct = Game == 0 && _monitorGuard is not null && OperatingSystem.IsWindows() && FillsScreen();
        if (_direct != 0 && CheckDirect(direct, now))
        {
            _monitorGuard!.Forget();
            _monitorPeek.Forget();
            DropProbe();
            return;
        }

        if (_monitorGuard is null || !_monitorShown || !recording)
        {
            _monitorPeek.Forget();
            DropProbe();
            return;
        }

        if (Border.IsScreenLocked())
        {
            _monitorGuard.Forget();
            _monitorPeek.Forget();
            DropProbe();
            return;
        }

        var black = _monitorPeek.IsBlack(_monitor);
        if (direct && _directGuard.Start(black, _monitorGuard.Method == MonitorGuard.Wgc))
        {
            Log.Write("Im Vollbild kommt das Bild direkt vom Spiel, sonst fehlt dort der Mauszeiger");
            StartDirect(settings);
            return;
        }

        var tried = _monitorGuard.IsTrying;
        var restart = _monitorGuard.Look(black, now, black == true && ScreenLook.ShowsMonitor(Text(_monitorOptions["monitor_id"])));
        s_dxgiWorks |= _monitorGuard.DxgiWorks;
        if (restart)
        {
            Log.Write($"Der Bildschirm ist schwarz, Versuch mit {(_monitorGuard.Method == MonitorGuard.Wgc ? "Windows Graphics Capture" : "DXGI")}");
            _monitorOptions["method"] = _monitorGuard.Method;
            DropProbe();
            Update(_monitor, _monitorOptions);
            _monitorPeek.Forget();
            return;
        }

        if (tried && !_monitorGuard.IsTrying)
        {
            Log.Write("Bild vom Bildschirm ist wieder da");
        }

        Probe(now);
    }

    /// <summary>Ein Spiel, das <see cref="DirectGuard"/> braucht, füllt gerade den Monitor, der aufgenommen wird.</summary>
    private bool FillsScreen()
    {
        if (_game is not { } game || !DirectGuard.Fits(game.WindowClass, game.Exe))
        {
            return false;
        }

        _gameSeen = GameFinder.VisibleWindow(game, _gameSeen);
        var (all, content) = (Screen.AreaOf(Text(_monitorOptions["monitor_id"])), Screen.ContentOf(_gameSeen));
        return _gameSeen != 0 && content.Width > 0 && Math.Abs(all.Left - content.Left) <= 2 && Math.Abs(all.Top - content.Top) <= 2
            && Math.Abs(all.Right - content.Right) <= 2 && Math.Abs(all.Bottom - content.Bottom) <= 2;
    }

    private void StartDirect(Settings settings)
    {
        var options = GameOptions(settings);
        options["capture_audio"] = false; // Der Ton kommt schon vom Programm, siehe RenewSound
        options["capture_cursor"] = _monitorOptions["capture_cursor"]?.DeepClone() ?? true;
        _direct = Create(Platform.GameCapture, Tr("Spiel", "Game"), options);
        Obs.obs_source_set_audio_mixers(_direct, 0);
        _directItem = Add(_direct, _size);
        Obs.obs_sceneitem_set_order_position(_directItem, 0);
    }

    /// <returns>Das Bild kommt vom Spiel oder gleich, um den Bildschirm muss sich gerade niemand kümmern.</returns>
    private bool CheckDirect(bool front, long now)
    {
        var covered = _directGuard.Covers;
        var hooked = IsHooked(_direct);
        var black = front && hooked ? _directPeek.IsBlack(_direct) : null;
        if (!_directGuard.Look(front, hooked, black, black == true && SeesGame(), now))
        {
            Log.Write("Direkt vom Spiel kommt kein Bild, also doch der Bildschirm");
            DropDirect();
            return false;
        }

        if (_directGuard.Covers && !covered)
        {
            Log.Write("Das Bild kommt jetzt direkt vom Spiel");
        }

        return front;
    }

    private void DropDirect()
    {
        if (_direct != 0)
        {
            _directPeek.Forget();
            Obs.obs_sceneitem_remove(_directItem);
            Obs.obs_source_release(_direct);
            (_direct, _directItem) = (0, 0);
            WaitUntilGone();
        }
    }

    /// <summary>
    /// Sieht mit einer zweiten Aufnahme hinter der ersten nach, ob DXGI wieder ein Bild hat, und tauscht sie erst dann aus. Direkt umstellen
    /// hieße jedes Mal bis zu 3 Sekunden Schwarz im Clip.
    /// </summary>
    private void Probe(long now)
    {
        if (_probe == 0)
        {
            if (!_monitorGuard!.ShouldProbe(now))
            {
                return;
            }

            var options = (JsonObject)_monitorOptions.DeepClone();
            options["method"] = MonitorGuard.Dxgi;
            _probe = Create(Platform.MonitorCapture, Tr("Bildschirm", "Screen"), options);
            _probeItem = Add(_probe, _size);
            Obs.obs_sceneitem_set_order_position(_probeItem, 0);
            (_probeSince, _probeGood) = (now, 0);
            return;
        }

        _probeGood = _probePeek.IsBlack(_probe) == false ? _probeGood + 1 : 0;
        if (_probeGood >= 2)
        {
            Obs.obs_sceneitem_remove(_monitorItem);
            Obs.obs_source_release(_monitor);
            (_monitor, _monitorItem, _probe, _probeItem) = (_probe, _probeItem, 0, 0);
            if (_directItem != 0)
            {
                Obs.obs_sceneitem_set_order_position(_directItem, 0); // Der neue Bildschirm lag bis eben ganz hinten
            }

            _monitorOptions["method"] = MonitorGuard.Dxgi;
            _monitorGuard!.Probed(true, now);
            _monitorPeek.Forget();
            _probePeek.Forget();
            WaitUntilGone();
            Log.Write("Der Bildschirm kommt wieder über DXGI");
        }
        else if (now - _probeSince >= ProbeFor)
        {
            DropProbe();
            _monitorGuard!.Probed(false, now);
        }
    }

    private void DropProbe()
    {
        if (_probe != 0)
        {
            _probePeek.Forget();
            Obs.obs_sceneitem_remove(_probeItem);
            Obs.obs_source_release(_probe);
            (_probe, _probeItem) = (0, 0);
            WaitUntilGone();
        }
    }

    private void CheckGame(Settings settings, long now)
    {
        var hooked = IsGameHooked;

        // Ist der Bildschirm da, springt er schon ein, solange die Spielaufnahme nicht am Spiel hängt
        if (!hooked && !GameOnly)
        {
            if (_gameWindow != 0)
            {
                _gameGuard.Forget();
                DropGameWindow();
            }

            return;
        }

        _gameSeen = _game is { } game ? GameFinder.VisibleWindow(game, _gameSeen) : 0;
        if (Border.ShowsUp && _gameWindow == 0 && _gameSeen == 0)
        {
            return; // Vom Monitor gäbe es jetzt nur, was vor dem Spiel liegt
        }

        // Ohne gelben Rahmen gibt es nichts zu verlieren, dann muss auch niemand nachsehen
        var black = hooked ? _gamePeek.IsBlack(Game) : null;
        var seen = _gameWindow == 0 && (!hooked || black == true) && (Border.ShowsUp || SeesGame());
        if (!_gameGuard.Look(hooked, black, now, seen))
        {
            if (_gameWindow != 0 && _gameScreen.Length > 0)
            {
                CheckGameScreen(now);
            }

            return;
        }

        if (!_gameGuard.UsesWindow)
        {
            Log.Write("Die Spielaufnahme hat jetzt ein Bild");
            DropGameWindow();
            return;
        }

        Log.Write(hooked ? "Die Spielaufnahme liefert nur Schwarz, stattdessen kommt das Fenster des Spiels"
            : "Die Spielaufnahme kommt nicht an das Spiel (Adminrechte oder Anti-Cheat), stattdessen kommt sein Fenster");
        ShowGameWindow(Border.ShowsUp ? Screen.IdOfWindow(_gameSeen) : "");

        // Hing sie schon einmal am Spiel, hat sie danach auch den Ton losgelassen
        Update(Game, GameOptions(settings));
    }

    /// <summary>Man sieht das Fenster des Spiels, und dort ist auf dem echten Bildschirm auch etwas zu sehen.</summary>
    private bool SeesGame() => _gameSeen != 0 && ScreenLook.ShowsWindow(_gameSeen);

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : "";

    /// <param name="screen">Kennung des Monitors, auf dem das Spiel ist, "" = sein Fenster aufnehmen.</param>
    private void ShowGameWindow(string screen)
    {
        DropGameWindow();
        _gameScreen = screen;
        _gameScreenBlack.Reset();
        (_gameScreenShown, _gameScreenCrop) = (true, default);
        _gameWindow = screen.Length > 0
            ? Create(Platform.MonitorCapture, "Spiel (Monitor)", new JsonObject
            {
                ["monitor_id"] = screen, ["method"] = MonitorGuard.Dxgi, ["capture_cursor"] = true,
            })
            : Create(Platform.WindowCapture, "Spiel (Fenster)", new JsonObject
            {
                ["window"] = _window, ["priority"] = 2, ["method"] = 2, ["client_area"] = true, ["cursor"] = true,
            });
        _gameWindowItem = Add(_gameWindow, _size);
        if (screen.Length > 0)
        {
            CropToGame();
            Log.Write("Das Bild vom Spiel kommt vom Monitor, so gibt es keinen gelben Rahmen");
        }
    }

    /// <summary>Vom Monitor nur den Teil, auf dem das Spiel ist. Im Vollbild ist das alles.</summary>
    private void CropToGame()
    {
        var (all, game) = (Screen.AreaOf(_gameScreen), Screen.ContentOf(_gameSeen));
        if (game.Width <= 0 || game.Height <= 0)
        {
            return;
        }

        var crop = new Obs.Crop(Math.Max(0, game.Left - all.Left), Math.Max(0, game.Top - all.Top), Math.Max(0, all.Right - game.Right),
            Math.Max(0, all.Bottom - game.Bottom));
        if (crop != _gameScreenCrop && crop.Left + crop.Right < all.Width && crop.Top + crop.Bottom < all.Height)
        {
            _gameScreenCrop = crop;
            Obs.obs_sceneitem_set_crop(_gameWindowItem, ref crop);
        }
    }

    /// <summary>
    /// Der Ausschnitt folgt dem Spiel. Liegt etwas anderes davor, wird der Monitor ausgeblendet: Wer nur Spiele aufnimmt, will seinen
    /// Desktop nicht im Clip haben.
    /// </summary>
    private void CheckGameScreen(long now)
    {
        var show = _gameSeen != 0;
        if (_gameScreenShown != show)
        {
            _gameScreenShown = show;
            Obs.obs_sceneitem_set_visible(_gameWindowItem, show);
            _windowPeek.Forget();
        }

        if (!show)
        {
            _gameScreenBlack.Reset();
            return;
        }

        if (Screen.IdOfWindow(_gameSeen) is { Length: > 0 } screen && screen != _gameScreen)
        {
            ShowGameWindow(screen);
            return;
        }

        CropToGame();
        var black = Border.IsScreenLocked() ? null : _windowPeek.IsBlack(_gameWindow);
        s_dxgiWorks |= black == false;
        if (black != true)
        {
            _gameScreenBlack.Reset();
        }
        else if (_gameScreenBlack.Look(SeesGame(), now, 15000))
        {
            Log.Write($"Der Monitor bleibt beim Spiel schwarz, {(s_dxgiWorks ? "neuer Versuch" : "dann eben sein Fenster")}");
            ShowGameWindow(s_dxgiWorks ? _gameScreen : "");
        }
    }

    private void DropGameWindow()
    {
        if (_gameWindow != 0)
        {
            _windowPeek.Forget();
            Obs.obs_sceneitem_remove(_gameWindowItem);
            Obs.obs_source_release(_gameWindow);
            (_gameWindow, _gameWindowItem, _gameWindowSeen) = (0, 0, false);
            WaitUntilGone();
        }
    }

    /// <summary>Statt der Spielaufnahme kommt das Bild vom Fenster des Spiels, und es ist auch wirklich eins da.</summary>
    public bool HasGameWindow
    {
        get
        {
            // War einmal etwas zu sehen, darf es zwischendurch auch schwarz werden (Ladebildschirm)
            _gameWindowSeen |= _gameWindow != 0 && !_gameWindowSeen && _windowPeek.IsBlack(_gameWindow) == false;
            return _gameWindowSeen && (_gameScreen.Length > 0 || Obs.obs_source_get_width(_gameWindow) > 0);
        }
    }

    /// <summary>Ist das Spiel im Bild, muss der Bildschirm darunter nicht auch noch aufgenommen werden.</summary>
    public void ShowMonitor(bool show)
    {
        show &= !_directGuard.Covers;
        if (_monitorItem != 0 && _monitorShown != show)
        {
            _monitorShown = show;
            Obs.obs_sceneitem_set_visible(_monitorItem, show);
        }
    }

    private static nint Create(string id, string name, JsonObject options)
    {
        var data = ObsCore.Data(options);
        var source = Obs.obs_source_create(id, name, data, 0);
        Obs.obs_data_release(data);
        return source != 0 ? source : throw new RecorderException(Tr("Der Aufnahme-Kern ist unvollständig. Installier Clippy bitte neu.",
            "The recording core is incomplete. Please reinstall Clippy."));
    }

    private nint Add(nint source, VideoSize size)
    {
        var item = Obs.obs_scene_add(_scene, source);
        var bounds = new Obs.Vec2 { X = size.BaseWidth, Y = size.BaseHeight };
        Obs.obs_sceneitem_set_bounds_type(item, ScaleInner);
        Obs.obs_sceneitem_set_bounds(item, ref bounds);
        return item;
    }

    public void Dispose()
    {
        Obs.obs_set_output_source(0, 0);
        DropGameWindow();
        DropProbe();
        DropDirect();
        _directPeek.Dispose();
        _probePeek.Dispose();
        _monitorPeek.Dispose();
        _gamePeek.Dispose();
        _windowPeek.Dispose();
        foreach (var item in new[] { _gameItem, _monitorItem })
        {
            if (item != 0)
            {
                Obs.obs_sceneitem_remove(item);
            }
        }

        _wantsSound = false;
        RenewSound();
        DropUnusedSound();
        Obs.obs_scene_release(_scene);
        foreach (var source in new[] { Game, _monitor })
        {
            if (source != 0)
            {
                Obs.obs_source_release(source);
            }
        }

        (Game, _monitor, _gameItem, _monitorItem) = (0, 0, 0, 0);

        // Ohne Warten hält der alte Spiel-Haken das Spiel noch fest, und der neue kommt nicht dran
        WaitUntilGone();
    }

    /// <summary>
    /// Wartet, bis OBS die Quellen wirklich losgelassen hat. Stellt man vorher die Bildrate um, baut OBS die Aufnahme eines Fensters neu auf,
    /// das es vielleicht schon nicht mehr gibt (Spiel gerade beendet), und kann dabei abstürzen.
    /// </summary>
    private static void WaitUntilGone()
    {
        // Das Aufräumen reiht in OBS noch einen Schritt auf dem Bild-Thread ein, erst das zweite Warten schließt ihn mit ein
        Obs.obs_wait_for_destroy_queue();
        Obs.obs_wait_for_destroy_queue();
    }
}

/// <summary>Zum Testen läuft die Aufnahme auch unter Linux, dort heißen die Quellen anders.</summary>
internal static class Platform
{
    public static string MonitorCapture => OperatingSystem.IsWindows() ? "monitor_capture" : "xshm_input";

    /// <summary>Unter Linux gibt es keine Spielaufnahme, dort steht ein Fensterfoto dafür.</summary>
    public static string GameCapture => OperatingSystem.IsWindows() ? "game_capture" : "xcomposite_input";

    public static string WindowCapture => OperatingSystem.IsWindows() ? "window_capture" : "xcomposite_input";

    public static string ProgramSound => OperatingSystem.IsWindows() ? "wasapi_process_output_capture" : "pulse_output_capture";
}
