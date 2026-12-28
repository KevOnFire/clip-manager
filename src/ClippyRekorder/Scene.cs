using System.Text.Json.Nodes;
using ClippyRekorder.Native;

namespace ClippyRekorder;

/// <summary>
/// Das Bild: die Spielaufnahme, darunter auf Wunsch der Bildschirm. Zu sehen ist immer nur eins davon. Dazu der Ton des Spiels, aber nur,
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

    public Scene(Settings settings, VideoSize size)
    {
        _scene = Obs.obs_scene_create("Clippy");
        if (settings.Picture != Picture.Game)
        {
            var options = (JsonObject)settings.MonitorSettings.DeepClone();
            options["monitor_id"] = settings.Monitor.Length > 0 ? settings.Monitor : Screen.PrimaryId();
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
    public bool IsGameHooked
    {
        get
        {
            var hooked = false;
            if (Game != 0)
            {
                Obs.Call(Obs.obs_source_get_proc_handler(Game), "get_hooked", (ref Obs.CallData data) => hooked = Obs.AnswerBool(ref data, "hooked"));
            }

            return hooked;
        }
    }

    /// <summary>Ist das Spiel im Bild, muss der Bildschirm darunter nicht auch noch aufgenommen werden.</summary>
    public void ShowMonitor(bool show)
    {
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
        Obs.obs_wait_for_destroy_queue();
    }
}

/// <summary>Zum Testen läuft die Aufnahme auch unter Linux, dort heißen die Quellen anders.</summary>
internal static class Platform
{
    public static string MonitorCapture => OperatingSystem.IsWindows() ? "monitor_capture" : "xshm_input";

    /// <summary>Unter Linux gibt es keine Spielaufnahme, dort steht ein Fensterfoto dafür.</summary>
    public static string GameCapture => OperatingSystem.IsWindows() ? "game_capture" : "xcomposite_input";

    public static string ProgramSound => OperatingSystem.IsWindows() ? "wasapi_process_output_capture" : "pulse_output_capture";
}
