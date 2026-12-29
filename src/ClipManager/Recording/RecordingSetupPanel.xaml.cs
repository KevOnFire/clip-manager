using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClipManager.Core.Obs;
using ClipManager.Core.Recording;
using ClipManager.ObsSetup;
using Microsoft.Win32;

namespace ClipManager.Recording;

/// <summary>
/// Die drei Schritte zum Einrichten der Aufnahme ohne OBS: Bild, Ton mit eigenen Spuren, Clip-Taste und Ordner. Benutzt vom Assistenten
/// (<see cref="RecordingSetupWindow"/>) und von der Einrichtung beim ersten Start. Was die Wahl für die
/// Einstellungen heißt, steht in <see cref="RecordingSetup"/>. Wer schon eingerichtet hat, findet seine Werte vorausgewählt.
/// </summary>
public partial class RecordingSetupPanel : UserControl
{
    private sealed record Choice<T>(T Value, string Text)
    {
        public override string ToString() => Text;
    }

    private RecordingConfig? _before = OwnRecorder.Config?.Copy();
    private readonly IReadOnlyList<MonitorChoice> _monitors = ObsInstall.Monitors();
    private readonly IReadOnlyList<ObsApp> _mediaApps = [ObsSetupPlan.Spotify, .. ObsInstall.InstalledBrowsers()];
    private readonly DispatcherTimer _micTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly bool _filled;
    private string _picture;
    private ObsQuality? _quality;
    private string _folder;
    private string _clipSound;

    // Mikro-Test
    private MicTest? _mic;
    private DateTime _micSince;
    private double _micBest;

    public RecordingSetupPanel()
    {
        InitializeComponent();

        // Größere Bilder als 1080p kosten viel Platz und bringen in Discord nichts, deshalb nur auf Wunsch
        var start = _before is null ? new RecordingSetup { OutputHeight = Monitor("").Height > 1080 ? 1080 : 0, Discord = ObsInstall.HasDiscord() }
            : RecordingSetup.From(_before, Monitor(_before.Video.MonitorId).Height, _mediaApps);
        (_picture, _quality) = (start.Picture, start.Quality);

        AddPictures();
        AddQualities();
        var monitors = _monitors.Select(m => new Choice<string>(m.Id, m.Name)).Prepend(new Choice<string>("", Tr("Immer der Hauptmonitor",
            "Always the main monitor"))).ToList();
        if (monitors.All(m => m.Value != start.MonitorId))
        {
            monitors.Add(new Choice<string>(start.MonitorId, Tr("Bisheriger (gerade nicht angeschlossen)", "Previous one (not connected right now)")));
        }

        Fill(MonitorCombo, monitors, start.MonitorId);
        MonitorRow.Visibility = monitors.Count > 2 ? Visibility.Visible : Visibility.Collapsed;
        FillSizes(start.OutputHeight);
        Fill(FpsCombo, new[] { (60, 1), (30, 1), start.Fps }.Distinct().Select(f => new Choice<(int, int)>(f, ((double)f.Item1 / f.Item2).ToString("0.##", Translation.Culture))), start.Fps);

        var microphones = ObsInstall.Microphones().Select(m => new Choice<string?>(m.Id, m.Name)).ToList();
        var microphone = _before is null && microphones.Count <= 2 ? null : start.Microphone;
        if (microphones.All(m => m.Value != microphone))
        {
            microphones.Add(new Choice<string?>(microphone, Tr("Bisheriges (gerade nicht angeschlossen)", "Previous one (not connected right now)")));
        }

        Fill(MicCombo, microphones, microphone);
        DiscordSwitch.IsChecked = start.Discord;
        DiscordText.Text = ObsInstall.HasDiscord() ? Tr("Was die anderen sagen, auf einer eigenen Spur.", "What the others say, on its own track.") : Tr("Auf diesem PC nicht gefunden. Du kannst es trotzdem einschalten.",
            "Not found on this PC. You can still turn it on.");
        MediaSwitch.IsChecked = start.Media;
        MediaText.Text = Tr("Zusammen auf einer Spur: ", "Together on one track: ") + string.Join(", ", _before is not null && start.Media
            ? RecordingSetup.MediaSources(_before, _mediaApps).Select(s => s.Name) : _mediaApps.Select(a => a.Name));

        HotkeyBox.Hotkey = start.Hotkey;
        HotkeyBox.UsedBy = key => key.SameKeysAs(_before?.Hotkeys.Pause) ? Tr("Pausen-Taste", "pause hotkey") : null;
        Fill(LengthCombo, new[] { 15, 30, 60, 90, 120, 180, 300, start.Seconds }.Distinct().Order().Select(s => new Choice<int>(s, RecordingPage.Words(s))), start.Seconds);
        _folder = start.Folder.Length > 0 ? start.Folder : App.Settings.ClipFolders.FirstOrDefault(Directory.Exists)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Clips");
        FolderText.Text = _folder;
        var mini = ToastMini.Load();
        _clipSound = _before is null ? ObsScripts.ClipSound(ObsScripts.DefaultTarget) : mini.ClipSound;
        FillSounds();
        ToastSwitch.IsChecked = mini.Enabled;

        _filled = true;
        _micTimer.Tick += (_, _) => ShowMic();
        ShowScreens();
        ShowStep(-1);
        Unloaded += (_, _) => Stop();
    }

    /// <summary>Was gerade zu sehen ist: 0 Bild, 1 Ton, 2 Clip, sonst nichts davon.</summary>
    public int Step { get; private set; }

    /// <summary>Kleine Bilder dazu zeigen (beim ersten Start ist Platz dafür).</summary>
    public ImageSource? GamePicture
    {
        set
        {
            GameScreen.Background = new ImageBrush(value) { Stretch = Stretch.UniformToFill };
            Screens.Visibility = Tail.Visibility = Visibility.Visible;
        }
    }

    public void ShowStep(int step)
    {
        Step = step;
        foreach (var (index, panel) in new[] { Step0, Step1, Step2 }.Index())
        {
            panel.Visibility = index == step ? Visibility.Visible : Visibility.Collapsed;
        }

        ClipSounds.Stop();
        ListenToMic();
        if (step == 1)
        {
            ShowTracks();
        }
        else if (step == 2)
        {
            ShowLength();
        }
    }

    /// <summary>Mikro loslassen und Töne beenden, wenn das Fenster zugeht.</summary>
    public void Stop()
    {
        _micTimer.Stop();
        _mic?.Dispose();
        _mic = null;
        ClipSounds.Stop();
    }

    /// <summary>Alles übernehmen und die Aufnahme einschalten. Ergebnis: Hinweis, wenn dabei etwas nicht ging.</summary>
    /// <param name="stopObsAutostart">OBS nicht mehr mit Windows starten.</param>
    public async Task<string?> ApplyAsync(bool stopObsAutostart)
    {
        Directory.CreateDirectory(_folder);

        // Fällt eine Spur weg, rutschen im Editor auch Farbe und an/aus mit auf. Bei einem zweiten Versuch ist das schon passiert
        OwnRecorder.Use(Build(App.Settings.RemoveTrack));
        _before = OwnRecorder.Config!.Copy();
        var toast = ToastSwitch.IsChecked == true;
        if (OwnRecorder.IsOn)
        {
            ToastMini.Change(c => (c.Enabled, c.ClipSound) = (toast, _clipSound));
            return null;
        }

        // Einblendung und Aufnahme zusammen ändern: Ginge erst die Einblendung aus, würde sich das Mini-Programm beenden
        var hint = await Task.Run(() => OwnRecorder.StopObsAutostart(stopObsAutostart));
        OwnRecorder.TurnOn(_clipSound, null, toast);
        return hint;
    }

    /// <summary>Die Wahl in Worten.</summary>
    public void Describe(SummaryRows rows, bool stopObsAutostart)
    {
        rows.Clear();
        var config = Build();
        var (video, seconds) = (config.Video, config.Clip.Seconds);
        var (width, height) = video.OutputWidth > 0 ? (video.OutputWidth, video.OutputHeight) : video.BaseWidth > 0 ? (video.BaseWidth, video.BaseHeight) : Monitor(video.MonitorId);
        rows.Add(Tr("Aufnahme", "Recording"), video.Source switch
        {
            RecordingPicture.Game => Tr("nur das Spiel", "only the game"),
            RecordingPicture.Monitor => Tr("der ganze Desktop", "the whole desktop"),
            _ => Tr("das Spiel, sonst der Desktop", "the game, otherwise the desktop"),
        });
        rows.Add(Tr("Bild", "Video"), Tr($"{width}×{height}, {video.Fps.ToString("0.##", Translation.Culture)} Bilder pro Sekunde",
            $"{width}×{height}, {video.Fps.ToString("0.##", Translation.Culture)} frames per second"));
        rows.Add(Tr("Qualität", "Quality"), _quality is { } quality ? ObsSetupPlan.PresetFor(quality).Label : Tr("wie bisher", "as before"));
        rows.Add(Tr("Tonspuren", "Audio tracks"), string.Join(", ", config.Audio.Tracks.Select((t, i) => $"{i + 1} {t.Name}")));
        rows.Add(Tr("Clip-Taste", "Clip hotkey"), config.Hotkeys.Clip is { Key.Length: > 0 } key ? Tr($"{key.Text}, speichert die letzten {RecordingPage.Words(seconds)}",
            $"{key.Text}, saves the last {RecordingPage.Words(seconds)}") : Tr("keine, Clips gehen nur über das Symbol neben der Uhr",
            "none, clips only work via the icon next to the clock"));
        rows.Add(Tr("Clip-Ordner", "Clip folder"), config.Clip.Folder);
        if (stopObsAutostart && OwnRecorder.ObsStartsWithWindows)
        {
            rows.Add("OBS", Tr("startet nicht mehr mit Windows", "no longer starts with Windows"));
        }
    }

    // ---------- Auswahl ----------

    private void AddPictures()
    {
        void Add(string source, string name, string hint, string extra) => ChoiceTile.Add(PictureTiles, "EinrichtenBild", name, hint, extra, _picture == source, () =>
        {
            _picture = source;
            ShowScreens();
        });
        Add(RecordingPicture.Game, Tr("Nur das Spiel", "Game only"), Tr("Dein Desktop landet nie im Clip", "Your desktop never ends up in the clip"), "");
        Add(RecordingPicture.GameOrMonitor, Tr("Spiel, sonst Desktop", "Game, otherwise desktop"), Tr("Ohne Spiel wird der Desktop aufgenommen",
            "Without a game, the desktop is recorded"), "");
        Add(RecordingPicture.Monitor, Tr("Ganzer Desktop", "Whole desktop"), Tr("Nimmt immer alles auf, was auf dem Monitor ist",
            "Always records everything on the monitor"), Tr("Empfohlen", "Recommended"));
    }

    private void AddQualities()
    {
        if (_quality is null && _before is not null)
        {
            ChoiceTile.Add(QualityTiles, "EinrichtenQualität", Tr("Wie bisher", "As before"), Tr("Deine eigenen Werte bleiben", "Your own values stay"), RecordingPresets.Describe(_before.Encoder), true, () => _quality = null);
        }

        foreach (var preset in ObsSetupPlan.Presets)
        {
            ChoiceTile.Add(QualityTiles, "EinrichtenQualität", preset.Label, preset.Description, Tr($"etwa {preset.MegabytesPerMinute} MB pro Minute",
                $"about {preset.MegabytesPerMinute} MB per minute"), _quality == preset.Quality,
                () => _quality = preset.Quality);
        }
    }

    private static void Fill<T>(ComboBox combo, IEnumerable<Choice<T>> choices, T selected)
    {
        var list = choices.ToList();
        combo.ItemsSource = list;
        combo.SelectedItem = list.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, selected)) ?? list.FirstOrDefault();
    }

    private static T? Chosen<T>(ComboBox combo) => combo.SelectedItem is Choice<T> choice ? choice.Value : default;

    private (int Width, int Height) Monitor(string id)
    {
        var monitor = _monitors.FirstOrDefault(m => m.Id == id) ?? _monitors.FirstOrDefault(m => m.Primary);
        return monitor is null ? (1920, 1080) : (monitor.Width, monitor.Height);
    }

    private void FillSizes(int selected)
    {
        var (width, height) = Monitor(Chosen<string>(MonitorCombo) ?? "");
        Fill(SizeCombo, ObsSetupPlan.OutputHeights(height).Append(selected < height ? selected : 0).Distinct().OrderByDescending(h => h == 0 ? int.MaxValue : h).Select(h =>
        {
            var size = ObsSetupPlan.OutputSize(width, height, h);
            return new Choice<int>(h, h == 0 ? Tr($"Wie der Monitor ({width}×{height})", $"Same as the monitor ({width}×{height})") : $"{size.Width}×{size.Height}");
        }), selected);
    }

    private void Monitor_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filled)
        {
            FillSizes(Chosen<int>(SizeCombo));
        }
    }

    private RecordingSetup Setup() => new()
    {
        Picture = _picture,
        Quality = _quality,
        MonitorId = Chosen<string>(MonitorCombo) ?? "",
        OutputHeight = Chosen<int>(SizeCombo),
        Fps = Chosen<(int, int)>(FpsCombo),
        Microphone = Chosen<string?>(MicCombo),
        Discord = DiscordSwitch.IsChecked == true,
        Media = MediaSwitch.IsChecked == true,
        Seconds = Chosen<int>(LengthCombo),
        Folder = _folder,
        Hotkey = HotkeyBox.Hotkey,
    };

    private RecordingConfig Build(Action<int, int>? trackRemoved = null)
    {
        var setup = Setup();
        return setup.Apply(_before, Monitor(setup.MonitorId), _mediaApps, trackRemoved);
    }

    private void Sound_Changed(object sender, RoutedEventArgs e) => ShowTracks();

    private void ShowTracks()
    {
        TrackPanel.Children.Clear();
        foreach (var (index, track) in Build().Audio.Tracks.Index())
        {
            TrackPanel.Children.Add(TrackChip.Create(index, track.Name));
        }
    }

    private void Length_Changed(object sender, SelectionChangedEventArgs e) => ShowLength();

    private void ShowLength()
    {
        var seconds = Chosen<int>(LengthCombo);
        ShowTail(seconds);
        LengthText.Text = Tr("So viel vor dem Drücken landet im Clip.", "This much before the key press ends up in the clip.")
            + (_quality is { } quality ? Tr($" Ein Clip hat dann etwa {Math.Max(1, ObsSetupPlan.PresetFor(quality).MegabytesPerMinute * seconds / 60)} MB.",
                $" A clip is then about {Math.Max(1, ObsSetupPlan.PresetFor(quality).MegabytesPerMinute * seconds / 60)} MB.") : "");
    }

    /// <summary>Balken über der Clip-Taste: das helle Stück rechts ist der Clip (nicht maßstäblich, sonst wären 15 Sekunden nicht zu sehen).</summary>
    private void ShowTail(int seconds)
    {
        var share = Math.Clamp(Math.Sqrt(seconds / 300.0) * 0.88, 0.09, 0.88);
        TailClip.Width = new GridLength(share, GridUnitType.Star);
        TailRest.Width = new GridLength(1 - share, GridUnitType.Star);
        TailText.Text = Tr($"{RecordingPage.Words(seconds)} = dein Clip", $"{RecordingPage.Words(seconds)} = your clip");
    }

    private void ShowScreens() => NoDesktop.Visibility = _picture == RecordingPicture.Game ? Visibility.Visible : Visibility.Collapsed;

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Tr("Wohin sollen die Clips?", "Where should the clips go?"), InitialDirectory = Directory.Exists(_folder) ? _folder : "" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            _folder = dialog.FolderName;
            FolderText.Text = _folder;
        }
    }

    // ---------- Clip-Ton ----------

    private bool _fillingSounds;

    private void FillSounds()
    {
        _fillingSounds = true;
        var sounds = ClipSounds.List(_clipSound.Length > 0 ? _clipSound : null);
        sounds.Insert(sounds.Count - 1, new ClipSoundChoice("", Tr("Kein Ton", "No sound")));
        SoundCombo.ItemsSource = sounds;
        SoundCombo.SelectedItem = sounds.FirstOrDefault(s => _clipSound.Length == 0 ? s.Path == "" : ClipSounds.SamePath(s.Path, _clipSound));
        _fillingSounds = false;
    }

    private void ClipSound_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingSounds || SoundCombo.SelectedItem is not ClipSoundChoice choice)
        {
            return;
        }

        if (choice.Path is null)
        {
            var dialog = new OpenFileDialog { Title = Tr("Clip-Ton auswählen", "Choose clip sound"), Filter = Tr("WAV-Dateien (*.wav)|*.wav", "WAV files (*.wav)|*.wav") };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            {
                _clipSound = dialog.FileName;
            }

            // Nicht mitten im Auswählen die Liste tauschen
            Dispatcher.BeginInvoke(FillSounds);
            return;
        }

        _clipSound = choice.Path;
        ClipSounds.Play(_clipSound);
    }

    private void PlaySound_Click(object sender, RoutedEventArgs e) => ClipSounds.Play(_clipSound);

    // ---------- Mikro ----------

    private void Mic_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filled)
        {
            ShowTracks();
            ListenToMic();
        }
    }

    /// <summary>Nur solange man den Schritt sieht.</summary>
    private void ListenToMic()
    {
        _micTimer.Stop();
        _mic?.Dispose();
        _mic = null;
        MicLevel.Clear();
        var id = Chosen<string?>(MicCombo);
        MicPanel.Visibility = id is null ? Visibility.Collapsed : Visibility.Visible;
        if (Step != 1 || id is null)
        {
            return;
        }

        try
        {
            _mic = new MicTest(id);
            (_micSince, _micBest) = (DateTime.UtcNow, -100);
            _micTimer.Start();
            ShowMic();
        }
        catch (Exception ex)
        {
            Log.Error("Mikro testen", ex);
            MicText.Text = ex is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80070005)
                ? Tr("Windows lässt Clippy nicht ans Mikro. Erlaub es in den Windows-Einstellungen unter Datenschutz und Sicherheit → Mikrofon → Desktop-Apps.",
                    "Windows doesn't let Clippy use the mic. Allow it in Windows Settings under Privacy & security → Microphone → desktop apps.")
                : Tr("Dieses Mikro antwortet gerade nicht. Ist es angeschlossen? Sonst nimm ein anderes.",
                    "This mic isn't responding right now. Is it plugged in? Otherwise use another one.");
        }
    }

    private void ShowMic()
    {
        if (_mic is null)
        {
            return;
        }

        var peak = _mic.TakePeak();
        MicLevel.Show(peak);
        _micBest = Math.Max(_micBest, peak);
        MicText.Text = _micBest > -40 ? Tr("Passt, Clippy hört dich.", "Good, Clippy can hear you.")
            : DateTime.UtcNow - _micSince < TimeSpan.FromSeconds(6) ? Tr("Sag mal was, dann muss sich der Balken bewegen.",
                "Say something, then the bar has to move.")
            : _micBest <= -90 ? Tr("Hier kommt gar nichts an. Ist das Mikro stumm geschaltet oder das falsche ausgewählt?",
                "Nothing is coming in here. Is the mic muted or the wrong one selected?")
            : Tr("Noch sehr leise. Red mal normal, sonst nimm oben ein anderes Mikro.",
                "Still very quiet. Talk normally, otherwise choose another mic above.");
    }
}
