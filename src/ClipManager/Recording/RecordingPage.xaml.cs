using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClipManager.Core;
using ClipManager.Core.Obs;
using ClipManager.Core.Recording;

namespace ClipManager.Recording;

/// <summary>
/// Einstellungen → Aufnahme: umschalten zwischen Clippys eigener Aufnahme und OBS, dazu alles zur eigenen Aufnahme. Die Seite spricht nur mit
/// der laufenden Aufnahme, solange man sie sieht.
/// </summary>
public partial class RecordingPage : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private JsonObject? _catalog;
    private bool _busy;
    private string _tab = "SoundTab";
    private DateTime _pressed;

    public RecordingPage()
    {
        InitializeComponent();
        PrepareTracks();
        _timer.Tick += (_, _) => ShowStatus();
        IsVisibleChanged += (_, _) => SetActive(IsVisible && OwnRecorder.IsOn);
        PrepareForms();
    }

    /// <summary>Umgeschaltet: Die Einstellungen zeigen dann die passende Seite.</summary>
    public event Action? ModeChanged;

    private static RecordingConfig Config => OwnRecorder.Config!;

    /// <summary>Beim Öffnen der Einstellungen.</summary>
    public void Refresh()
    {
        var own = OwnRecorder.IsOn && OwnRecorder.Config is not null;
        OwnTile.IsChecked = own || OwnRecorder.IsChosen;
        ObsTile.IsChecked = OwnTile.IsChecked != true;
        FirstSetupBox.Visibility = !own && OwnRecorder.IsChosen ? Visibility.Visible : Visibility.Collapsed;
        var possible = own || OwnRecorder.IsAvailable;
        OwnTile.IsEnabled = possible;
        OwnTileHint.Text = possible ? Tr("OBS muss nicht laufen. Kleines Symbol neben der Uhr, sonst nichts.",
            "OBS doesn't have to run. A small icon next to the clock, nothing else.")
            : Tr("Fehlt in dieser Version. Installier Clippy bitte neu.", "Missing in this version. Please reinstall Clippy.");
        OwnPage.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        if (own)
        {
            ShowMixer();
            ShowTracks();
            ShowPicture();
            ShowClip();
            ShowGames();
            ShowStart();
            ShowStatus();
        }

        SetActive(IsVisible && own);
    }

    // ---------- Verbindung zur Aufnahme ----------

    private void SetActive(bool on)
    {
        if (!on)
        {
            _timer.Stop();
            OwnRecorder.Flush();
            var old = OwnRecorder.Link;
            OwnRecorder.Link = null;
            if (old is not null)
            {
                _ = old.DisposeAsync().AsTask();
            }

            return;
        }

        _timer.Start();
        if (OwnRecorder.Link is not null)
        {
            return;
        }

        var link = new RecorderLink();
        link.Connected += there => Dispatcher.BeginInvoke(async () =>
        {
            if (OwnRecorder.Link == link)
            {
                await ConnectedAsync(there);
            }
        });
        link.Levels += OnLevels;
        OwnRecorder.Link = link;
        _ = link.ShowLevelsAsync(_tab == "SoundTab");
        link.Start();
    }

    private async Task ConnectedAsync(bool there)
    {
        if (!there || OwnRecorder.Link is not { } link)
        {
            ShowStatus();
            return;
        }

        var answer = await link.AskAsync("catalog");
        if (answer?["data"] is not JsonObject catalog)
        {
            return;
        }

        _catalog = catalog;
        if (Config.Encoder.Id.Length == 0 && BestEncoder() is { } best)
        {
            // Neu ohne OBS eingerichtet: Erst jetzt steht fest, was die Grafikkarte kann
            Config.Encoder = RecordingPresets.Encoder(RecordingPresets.QualityOf(Config.Encoder) ?? ObsQuality.Medium, best);
            OwnRecorder.Save();
        }

        ShowPicture();
        await ShowFormsAsync();
        ShowStatus();
    }

    private IEnumerable<(string Id, string Name)> Encoders(bool video) => ((_catalog?["encoders"] as JsonArray)?.OfType<JsonObject>() ?? [])
        .Where(e => ObsValue.Flag(e["video"]) == video).Select(e => (ObsValue.Text(e["id"]) ?? "", ObsValue.Text(e["name"]) ?? ""));

    private string? BestEncoder()
    {
        var there = Encoders(true).Select(e => e.Id).ToHashSet();
        return new[] { "obs_nvenc_h264_tex", "h264_texture_amf", "obs_qsv11_v2", "obs_x264" }.FirstOrDefault(there.Contains);
    }

    // ---------- Stand ----------

    private async void ShowStatus()
    {
        if (OwnRecorder.Config is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var status = OwnRecorder.Status();
        var state = OwnRecorder.Link is { IsConnected: true } link ? (await link.AskAsync("state"))?["data"] as JsonObject : null;
        if (!OwnRecorder.IsOn || OwnRecorder.Config is null)
        {
            return;
        }

        var seconds = Config.Clip.Seconds;
        var buffered = (int)Math.Round(status.Fill(now) * status.ClipSeconds);
        StatusTitle.Text = status.IsRunning ? status.Headline : Tr("Aufnahme startet …", "Recording is starting …");
        StatusIcon.Content = status.Game.Length > 0 ? Views.GameIcons.Get(status.Game) : null;
        RingText.Text = Time(buffered);
        RingOf.Text = Tr("von ", "of ") + Time(seconds);
        Ring.Data = Arc(status.Fill(now));
        var key = Config.Hotkeys.Clip is { Key.Length: > 0 } hotkey ? hotkey.Text : null;
        StatusSub.Text = status.State switch
        {
            "capturing" or "ending" when status.Saving => Tr("Clip wird gespeichert …", "Saving clip …"),
            "capturing" or "ending" => key is null ? Tr($"„Clip speichern“ sichert die letzten {Words(seconds)}.",
                $"“Save clip” keeps the last {Words(seconds)}.") : Tr($"Drück {key}, dann sind die letzten {Words(seconds)} ein Clip.",
                $"Press {key} and the last {Words(seconds)} become a clip."),
            "idle" => Tr("Sobald du ein Spiel startest, geht es von selbst los.", "As soon as you start a game, it begins by itself."),
            "paused" => Tr("Gerade wird nichts aufgenommen.", "Nothing is being recorded right now."),
            "obs" => Tr("Solange OBS läuft, überlässt Clippy ihm das Spiel. Mach OBS zu, dann geht es hier weiter.",
                "While OBS is running, Clippy leaves the game to it. Close OBS and it continues here."),
            "failed" => Tr("Clippy versucht es gleich von selbst nochmal.", "Clippy will try again by itself in a moment."),
            _ => Tr("Einen Moment …", "One moment …"),
        };

        var facts = new List<string>();
        var encoder = ObsValue.Text(state?["encoder"]) is { Length: > 0 } e ? e : status.Encoder;
        if (encoder.Length > 0)
        {
            facts.Add(Tr($"Kodierer: {encoder}", $"Encoder: {encoder}"));
        }

        if (state is not null)
        {
            var (width, height) = (ObsValue.Number(state["width"]), ObsValue.Number(state["height"]));
            if (width > 0 && status.State is "capturing" or "ending")
            {
                facts.Add(Tr($"Bild: {width} × {height}, {Config.Video.Fps.ToString("0.##", Translation.Culture)} FPS",
                    $"Video: {width} × {height}, {Config.Video.Fps.ToString("0.##", Translation.Culture)} FPS"));
            }

            facts.Add(Tr(string.Create(Translation.Culture, $"Prozessor: {ObsValue.Number(state["cpu"]) ?? 0:0.0} %"),
                string.Create(Translation.Culture, $"Processor: {ObsValue.Number(state["cpu"]) ?? 0:0.0}%")));
            facts.Add(Tr($"Arbeitsspeicher: {(ObsValue.Number(state["memory"]) ?? 0) / 1048576:0} MB",
                $"Memory: {(ObsValue.Number(state["memory"]) ?? 0) / 1048576:0} MB"));
            if (status.IsAdmin)
            {
                facts.Add(Tr("mit Adminrechten", "with admin rights"));
            }

            facts.Add(Tr($"Verlorene Bilder: {(ObsValue.Number(state["lagged"]) ?? 0) + (ObsValue.Number(state["skipped"]) ?? 0):0}",
                $"Lost frames: {(ObsValue.Number(state["lagged"]) ?? 0) + (ObsValue.Number(state["skipped"]) ?? 0):0}"));
        }

        StatusFacts.Text = string.Join("   ·   ", facts.Select(f => f.Replace(' ', '\u00A0')));
        StatusFacts.Visibility = facts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClipButton.IsEnabled = status.CanSave;
        PauseButton.IsEnabled = status.IsRunning;
        PauseButton.Content = status.State == "paused" ? Tr("Weiter", "Next") : "Pause";
        ShowProblem(status);
        if (Window.GetWindow(this)?.WindowState is { } window && OwnRecorder.Link is { } levels)
        {
            // Minimiert braucht niemand Pegel
            var want = _tab == "SoundTab" && window != WindowState.Minimized;
            if (want != _levelsOn)
            {
                _levelsOn = want;
                _ = levels.ShowLevelsAsync(want);
            }
        }
    }

    private bool _levelsOn = true;

    private void ShowProblem(RecordingStatus status)
    {
        var retry = false;
        string? text = null;
        if (!OwnRecorder.IsAvailable)
        {
            text = Tr("Das Aufnahme-Programm fehlt. Vielleicht hat ein Virenscanner es gelöscht. Installier Clippy bitte neu.",
                "The recording program is missing. Maybe an antivirus deleted it. Please reinstall Clippy.");
        }
        else if (!status.IsRunning && DateTime.UtcNow - _pressed > TimeSpan.FromSeconds(15))
        {
            text = ToastMini.IsRunning ? Tr("Die Aufnahme antwortet nicht. Clippys Symbol neben der Uhr startet sie gleich nochmal.",
                "The recording isn't responding. Clippy's icon next to the clock will restart it in a moment.")
                : Tr("Die Aufnahme läuft gerade nicht.", "The recording isn't running right now.");
            retry = !ToastMini.IsRunning;
        }
        else if (status.State == "failed" || status.Error.Length > 0)
        {
            text = status.Error.Length > 0 ? status.Error : Tr("Die Aufnahme geht gerade nicht.", "Recording doesn't work right now.");
            retry = true;
        }
        else if (status.NoPicture)
        {
            text = Tr($"{status.Game} läuft, aber Clippy bekommt kein Bild davon. ",
                $"{status.Game} is running, but Clippy gets no picture from it. ")
                + (status.IsAdmin ? Tr("Wahrscheinlich verhindert es ein Anti-Cheat.", "An anti-cheat is probably preventing it.") : Tr("Läuft das Spiel als Administrator? Dann schalt unter „Start und Leistung“ „Mit Adminrechten aufnehmen“ ein. Sonst verhindert es ein Anti-Cheat.",
                    "Is the game running as administrator? Then turn on “Record with admin rights” under “Startup and performance”. Otherwise an " +
                    "anti-cheat is preventing it."))
                + Tr(" Unter „Spiele“ kannst du stattdessen den ganzen Desktop aufnehmen.",
                    " Under “Games” you can record the whole desktop instead.");
        }
        else if (status.LastClipError.Length > 0)
        {
            text = Tr("Der letzte Clip wurde nicht gespeichert: ", "The last clip wasn't saved: ") + status.LastClipError;
        }

        ProblemBox.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        ProblemText.Text = text ?? "";
        RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        _pressed = DateTime.UtcNow;
        if (ToastMini.IsRunning)
        {
            _ = OwnRecorder.Link?.SendAsync("retry");
        }
        else
        {
            ToastMini.Start();
        }

        ShowStatus();
    }

    private async void Clip_Click(object sender, RoutedEventArgs e)
    {
        ClipButton.IsEnabled = false;
        if (OwnRecorder.Link is { } link)
        {
            await link.AskAsync("clip");
        }
    }

    private async void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (OwnRecorder.Link is { } link)
        {
            await link.AskAsync("pause", new JsonObject { ["on"] = OwnRecorder.Status().State != "paused" });
            await Task.Delay(150);
            ShowStatus();
        }
    }

    private static Geometry Arc(double part)
    {
        const double Middle = 43, Radius = 40;
        if (part <= 0.001)
        {
            return Geometry.Empty;
        }

        var angle = Math.Min(part, 0.9999) * 2 * Math.PI;
        var figure = new PathFigure { StartPoint = new Point(Middle, Middle - Radius) };
        figure.Segments.Add(new ArcSegment(new Point(Middle + Radius * Math.Sin(angle), Middle - Radius * Math.Cos(angle)), new Size(Radius, Radius), 0,
            part > 0.5, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    private static string Time(int seconds) => $"{seconds / 60}:{seconds % 60:00}";

    /// <summary>„2 Minuten“, „90 Sekunden“.</summary>
    internal static string Words(int seconds) => seconds == 60 ? Tr("60 Sekunden", "60 seconds") : seconds % 60 == 0 ? Tr($"{seconds / 60} Minuten",
        $"{seconds / 60} minutes") : Tr($"{seconds} Sekunden",
        $"{seconds} seconds");

    // ---------- Umschalten ----------

    private void OwnTile_Pressed(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SwitchTo(true);
    }

    private void ObsTile_Pressed(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SwitchTo(false);
    }

    /// <summary>Erst fragen, dann umschalten: Pfeiltasten allein wechseln hier nichts.</summary>
    private void Mode_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            e.Handled = true;
            SwitchTo(sender == OwnTile);
        }
        else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            e.Handled = true;
            (sender == OwnTile ? ObsTile : OwnTile).Focus();
        }
    }

    private async void SwitchTo(bool own)
    {
        if (_busy || own == OwnRecorder.IsOn && (own ? OwnRecorder.Config is not null : !OwnRecorder.IsChosen))
        {
            return;
        }

        if (!own && !OwnRecorder.IsOn)
        {
            // Clippy war nur ausgewählt und noch nicht eingerichtet: Es hört nichts auf, also auch keine Frage
            OwnRecorder.Choose(obs: true);
            Refresh();
            ModeChanged?.Invoke();
            return;
        }

        _busy = true;
        try
        {
            string? hint;
            if (own)
            {
                if (!OwnRecorder.IsAvailable || Choose() is not { } choice)
                {
                    return;
                }

                if (choice.Config is null)
                {
                    // Noch nie eingerichtet: Der Assistent schaltet am Ende selbst ein
                    RunSetup(choice.StopObsAutostart);
                    return;
                }

                OwnRecorder.Use(choice.Config);
                IsEnabled = false;
                _pressed = DateTime.UtcNow;
                hint = await Task.Run(() => OwnRecorder.StopObsAutostart(choice.StopObsAutostart));
                OwnRecorder.TurnOn(choice.ClipSound, choice.ClipSoundVolume);
            }
            else
            {
                if (!await Dialogs.ConfirmAsync(Tr("Wirklich zu OBS wechseln?", "Really switch to OBS?"),
                    Tr("Clippy nimmt dann nicht mehr selbst auf. Clips gibt es erst wieder, wenn OBS läuft und sein Replaypuffer an ist.\n\nDeine Einstellungen hier bleiben gespeichert, du kannst jederzeit zurück.",
                        "Clippy will then stop recording by itself. You'll only get clips again when OBS is running with its replay buffer on.\n\nYour " +
                        "settings here are kept, you can switch back at any time."),
                    Tr("Zu OBS wechseln", "Switch to OBS")))
                {
                    return;
                }

                IsEnabled = false;
                OwnRecorder.TurnOff();
                hint = await Task.Run(OwnRecorder.BringObsAutostartBack);
            }

            SwitchHint.Text = hint ?? "";
            SwitchHint.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
            Refresh();
            ModeChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error("Aufnahme umschalten", ex);
            await Dialogs.ErrorAsync(Tr("Umschalten hat nicht geklappt: ", "Switching didn't work: ") + ex.Message);
        }
        finally
        {
            IsEnabled = true;
            _busy = false;
        }
    }

    /// <summary>Wunsch „Clippy selbst“ aus der leeren Bibliothek: gleich loslegen.</summary>
    public void Start() => SwitchTo(true);

    private void FirstSetup_Click(object sender, RoutedEventArgs e) => SwitchTo(true);

    private void Setup_Click(object sender, RoutedEventArgs e) => RunSetup(false);

    private void RunSetup(bool stopObsAutostart)
    {
        OwnRecorder.Flush();
        var window = new RecordingSetupWindow(stopObsAutostart) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
        if (!window.Applied)
        {
            return;
        }

        SwitchHint.Text = window.Hint ?? "";
        SwitchHint.Visibility = window.Hint is null ? Visibility.Collapsed : Visibility.Visible;
        (_source, _filter) = (null, null);
        _pressed = DateTime.UtcNow;
        Refresh();
        _ = ShowFormsAsync();
        ModeChanged?.Invoke();
    }

    /// <param name="Config">null = noch nichts da, erst einrichten.</param>
    private sealed record StartChoice(RecordingConfig? Config, bool StopObsAutostart, string? ClipSound, int ClipSoundVolume);

    /// <summary>Woher kommen die Einstellungen? null = abgebrochen.</summary>
    private StartChoice? Choose()
    {
        var root = ObsConfigWriter.DefaultConfigRoot;
        if (ObsConfigReader.ListProfiles(root).Count == 0 || ObsConfigReader.ListSceneCollections(root).Count == 0)
        {
            return new StartChoice(OwnRecorder.Config, false, null, 100);
        }

        var window = new RecordingImportWindow(switching: true) { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true)
        {
            return null;
        }

        return window.Import is { } import
            ? new StartChoice(import.Config.KeepFrom(OwnRecorder.Config), window.StopObsAutostart, Sound(import), import.ClipSoundVolume)
            : new StartChoice(OwnRecorder.Config, window.StopObsAutostart, null, 100);
    }

    /// <summary>Clip-Ton wie in OBS: Gab es dort keinen, gibt es hier auch keinen. Fehlt nur die Datei, kommt Clippys Ton.</summary>
    private static string Sound(ObsImportResult import) => import.ClipSound is not { } sound ? ""
        : File.Exists(sound) ? sound : ObsScripts.ClipSound(ObsScripts.DefaultTarget);

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var window = new RecordingImportWindow(switching: false) { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true || window.Import is not { } import)
        {
            return;
        }

        OwnRecorder.Use(import.Config.KeepFrom(Config));
        ToastMini.Change(c => (c.ClipSound, c.ClipSoundVolume) = (Sound(import), import.ClipSoundVolume));
        _source = null;
        _filter = null;
        Refresh();
        _ = ShowFormsAsync();
    }

    // ---------- Reiter ----------

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (StartTab is null || sender is not RadioButton { Uid: { Length: > 0 } tab })
        {
            return; // noch beim Laden
        }

        _tab = tab;
        foreach (var panel in new FrameworkElement[] { SoundTab, PictureTab, ClipTab, GamesTab, StartTab })
        {
            var show = panel.Name == tab;
            if (show && panel.Visibility != Visibility.Visible)
            {
                Views.Motion.FadeIn(panel, 10, 220, 0);
            }

            panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        _levelsOn = tab == "SoundTab";
        _ = OwnRecorder.Link?.ShowLevelsAsync(_levelsOn);
        _ = ShowFormsAsync();
    }

    /// <summary>Einstellseiten aus OBS für alles, was gerade zu sehen ist.</summary>
    private async Task ShowFormsAsync()
    {
        if (OwnRecorder.Config is null || _catalog is null)
        {
            return;
        }

        switch (_tab)
        {
            case "SoundTab":
                await ShowSourceFormsAsync();
                break;
            case "PictureTab" when EncoderExpander.IsExpanded:
                await ShowEncoderFormAsync();
                break;
            case "GamesTab" when GameExpander.IsExpanded:
                await GameForm.ShowAsync("input", "game_capture", Config.Video.GameSettings);
                await MonitorForm.ShowAsync("input", "monitor_capture", Config.Video.MonitorSettings);
                break;
        }
    }

    private void PrepareForms()
    {
        foreach (var form in new[] { FilterForm, SourceForm, MoreForm, EncoderForm, GameForm, MonitorForm })
        {
            form.Changed += OwnRecorder.Save;
        }

        EncoderForm.Changed += ShowQuality;
        GameForm.Hidden.UnionWith(["capture_mode", "window", "priority", "capture_audio"]);
        MonitorForm.Hidden.UnionWith(["monitor_id", "monitor", "capture_audio"]);
        FilterForm.EmptyText = Tr("Dieser Filter hat nichts zum Einstellen.", "This filter has nothing to adjust.");
        SourceForm.EmptyText = "";
        MoreForm.EmptyText = "";

        // Braucht kaum jemand, steht deshalb unter „Mehr“
        SourceForm.Hidden.UnionWith(["use_device_timing", "priority"]);
        MoreForm.Only.UnionWith(SourceForm.Hidden);
    }

    private void Encoder_Expanded(object sender, RoutedEventArgs e) => _ = ShowFormsAsync();

    private void Game_Expanded(object sender, RoutedEventArgs e) => _ = ShowFormsAsync();

    private void License_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Path.GetDirectoryName(OwnRecorder.ExePath)!, "LIESMICH.txt")) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Lizenz öffnen", ex);
        }
    }
}
