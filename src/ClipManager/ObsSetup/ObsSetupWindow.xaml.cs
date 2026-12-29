using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClipManager.Core;
using ClipManager.Core.Media;
using ClipManager.Core.Obs;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.ObsSetup;

/// <summary>
/// Einrichtungs-Assistent: führt in 4 Schritten durch (OBS finden, Qualität, Ton, Taste/Start) und schreibt
/// dann Profil + Szenensammlung „Clippy“ für OBS. Spur-Namen und Clip-Ordner landen auch in Clippys Einstellungen.
/// </summary>
public partial class ObsSetupWindow : FluentWindow
{
    private static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x43, 0xD9, 0xA3));
    private static readonly Brush Yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xC2, 0x4A));
    private static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x6C));

    private sealed record Choice<T>(T Value, string Text)
    {
        public override string ToString() => Text;
    }

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<RadioButton> _qualityButtons = new();
    private ObsInstall? _obs;
    private IReadOnlyList<ObsApp> _mediaApps = Array.Empty<ObsApp>();

    // Clip-Taste: gewählt (_hotkey + Strg/Shift/Alt) und gerade beim Aufnehmen (_recording, _pending)
    private ObsKey _hotkey = ObsHotkeys.Default;
    private bool _ctrl, _shift, _alt;
    private bool _recording;
    private (ObsKey Key, bool Ctrl, bool Shift, bool Alt)? _pending;
    private string _clipFolder;
    // Bisherige Einrichtung: was in OBS steht, ergänzt um Clippys gemerkte Auswahl
    private readonly ObsSetupOptions? _previous = ObsConfigReader.Read(ObsConfigWriter.DefaultConfigRoot, App.Settings.ObsSetup) ?? App.Settings.ObsSetup;
    private IReadOnlyList<MonitorChoice> _monitors = Array.Empty<MonitorChoice>();
    private string? _soundPath;
    private int _step;
    private bool _done;

    /// <summary>True, wenn OBS eingerichtet wurde (Einstellungen neu anzeigen).</summary>
    public bool Applied { get; private set; }

    public ObsSetupWindow()
    {
        InitializeComponent();

        var settings = App.Settings;
        _clipFolder = _previous?.ClipFolder is { Length: > 0 } prevFolder ? prevFolder
            : settings.ClipFolders.FirstOrDefault()
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "OBS Clips");

        // Qualität: drei Karten, „Mittel“ vorgewählt
        foreach (var preset in ObsSetupPlan.Presets)
        {
            var content = new StackPanel { Margin = new Thickness(4, 0, 0, 0) };
            content.Children.Add(new TextBlock { Text = preset.Label, FontWeight = FontWeights.SemiBold });
            content.Children.Add(new TextBlock
            {
                Text = Tr($"{preset.Bitrate / 1000} Mbit · ~{preset.MegabytesPerMinute} MB pro Minute",
                    $"{preset.Bitrate / 1000} Mbit · ~{preset.MegabytesPerMinute} MB per minute"),
                FontSize = 12,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(new TextBlock { Text = preset.Description, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
            var radio = new RadioButton
            {
                GroupName = "Quality",
                Content = content,
                Tag = preset.Quality,
                IsChecked = preset.Quality == (_previous?.Quality ?? ObsQuality.Medium),
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(6, 8, 6, 8),
                VerticalContentAlignment = VerticalAlignment.Top,
            };
            _qualityButtons.Add(radio);
            QualityGrid.Children.Add(new Border
            {
                Background = (Brush)FindResource("CardBackgroundFillColorDefaultBrush"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 8, 0),
                Child = radio,
            });
        }

        EncoderCombo.ItemsSource = new[]
        {
            new Choice<ObsEncoderKind>(ObsEncoderKind.Nvidia, "NVIDIA NVENC H.264"),
            new Choice<ObsEncoderKind>(ObsEncoderKind.Amd, "AMD AMF H.264"),
            new Choice<ObsEncoderKind>(ObsEncoderKind.Cpu, Tr("Prozessor (x264)", "Processor (x264)")),
        };
        EncoderCombo.SelectedIndex = 0;
        EncoderHint.Text = Tr("Grafikkarte wird geprüft …", "Checking graphics card …");

        LengthCombo.ItemsSource = new[] { 30, 60, 90, 120, 180, 300 }
            .Select(s => new Choice<int>(s, s < 120 ? Tr($"{s} Sekunden", $"{s} seconds") : Tr($"{s / 60} Minuten", $"{s / 60} minutes")))
            .ToList();
        LengthCombo.SelectedIndex = 1;
        Select(LengthCombo, _previous?.ClipSeconds);

        FpsCombo.ItemsSource = new[] { new Choice<int>(60, "60"), new Choice<int>(30, "30") };
        FpsCombo.SelectedIndex = 0;
        Select(FpsCombo, _previous?.Fps);
        FolderText.Text = _clipFolder;

        // Monitore: zuletzt gewählter, sonst Hauptmonitor; Auflösung hängt am Monitor
        _monitors = ObsInstall.Monitors();
        MonitorCombo.ItemsSource = _monitors;
        MonitorCombo.SelectedItem = _monitors.FirstOrDefault(m => m.Id == _previous?.MonitorId) ?? _monitors.FirstOrDefault();

        var mics = ObsInstall.Microphones();
        MicCombo.ItemsSource = mics;
        MicCombo.SelectedItem = _previous is null
            ? mics.ElementAtOrDefault(1) ?? mics[0]
            : mics.FirstOrDefault(m => m.Id == _previous.MicrophoneId) ?? mics.ElementAtOrDefault(1) ?? mics[0];

        var hasDiscord = ObsInstall.HasDiscord();
        DiscordSwitch.IsChecked = _previous?.Discord ?? hasDiscord;
        DiscordText.Text = hasDiscord ? Tr("Gefunden, kommt auf eine eigene Spur", "Found, gets its own track") : Tr("Nicht gefunden (trotzdem einschalten geht)",
            "Not found (you can still turn it on)");

        // Spotify (auch wenn nicht gefunden: ist schnell nachinstalliert) + alle installierten Browser auf einer Spur
        _mediaApps = new[] { ObsSetupPlan.Spotify }.Concat(ObsInstall.InstalledBrowsers()).ToList();
        MediaSwitch.IsChecked = _previous is null || _previous.MediaApps.Count > 0;
        MediaText.Text = (ObsInstall.HasSpotify() ? "" : Tr("Spotify nicht gefunden, wird trotzdem eingerichtet. ",
            "Spotify not found, will be set up anyway. "))
            + Tr("Zusammen auf einer Spur: ", "Together on one track: ") + string.Join(", ", _mediaApps.Select(a => a.Name));

        if (_previous is not null && !string.IsNullOrWhiteSpace(_previous.Hotkey))
        {
            _hotkey = new ObsKey(_previous.Hotkey, _previous.HotkeyLabel ?? ObsHotkeys.LabelOf(_previous.Hotkey));
            (_ctrl, _shift, _alt) = (_previous.HotkeyCtrl, _previous.HotkeyShift, _previous.HotkeyAlt);
        }

        ShowHotkey();
        AutostartSwitch.IsChecked = _previous?.AutostartWithWindows ?? true;
        TraySwitch.IsChecked = _previous?.StartInTray ?? true;
        AdminSwitch.IsChecked = _previous?.RunAsAdmin ?? false;
        ReplaySwitch.IsChecked = _previous?.StartReplayBuffer ?? true;

        // Clip-Ton: zuletzt gewählter, sonst der Clippy-Ton
        ObsScripts.Sync(Path.Combine(App.AppDirectory, "obs"), ObsScripts.DefaultTarget);
        _soundPath = _previous?.ClipSound ?? ObsScripts.ClipSound(ObsScripts.DefaultTarget);
        FillSounds();

        _timer.Tick += (_, _) => RefreshObsState();
        Loaded += async (_, _) =>
        {
            RefreshObsState();
            _timer.Start();
            await DetectEncoderAsync(_previous is null);
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            ClipSounds.Stop();
        };

        ShowTracks();
        ShowStep(0);
    }

    /// <summary>Welche Grafikkarte? Nimmt das Ergebnis von Clippys GPU-Test (NVIDIA vor AMD vor Prozessor).</summary>
    private async Task DetectEncoderAsync(bool select)
    {
        try
        {
            var status = await App.GetFfmpegStatusAsync();
            var kind = status.Nvidia == GpuEncoderState.Available ? ObsEncoderKind.Nvidia
                : status.Amd == GpuEncoderState.Available ? ObsEncoderKind.Amd
                : ObsEncoderKind.Cpu;
            EncoderCombo.SelectedIndex = select ? (int)kind : (int)_previous!.Encoder;
            EncoderHint.Text = kind switch
            {
                ObsEncoderKind.Nvidia => Tr("Erkannt: NVIDIA-Grafikkarte. OBS nimmt damit über NVENC auf, das kostet im Spiel kaum Leistung.",
                    "Detected: NVIDIA graphics card. OBS records with it via NVENC, which costs hardly any performance in games."),
                ObsEncoderKind.Amd => Tr("Erkannt: AMD-Grafikkarte. OBS nimmt damit über AMF auf, das kostet im Spiel kaum Leistung.",
                    "Detected: AMD graphics card. OBS records with it via AMF, which costs hardly any performance in games."),
                _ => Tr("Keine passende Grafikkarte gefunden, OBS nimmt mit dem Prozessor auf. Das kann im Spiel etwas Leistung kosten.",
                    "No suitable graphics card found, OBS records with the processor. That can cost some performance in games."),
            };
        }
        catch (Exception ex)
        {
            Log.Error("Grafikkarte für OBS erkennen", ex);
            EncoderHint.Text = Tr("Grafikkarte konnte nicht geprüft werden. Wähl unten selbst aus.",
                "The graphics card couldn't be checked. Please choose below.");
        }
    }

    private void RefreshObsState()
    {
        _obs ??= ObsInstall.Find();
        var running = ObsInstall.IsRunning();

        FoundDot.Fill = _obs is null ? Red : Green;
        FoundTitle.Text = _obs is null ? Tr("OBS nicht gefunden", "OBS not found") : $"OBS Studio {_obs.VersionText}";
        FoundText.Text = _obs is null
            ? Tr("Installier OBS kurz (kostenlos) und starte es einmal, dann geht es hier weiter.",
                "Install OBS (free) and start it once, then continue here.")
            : _obs.Executable;
        DownloadButton.Visibility = _obs is null ? Visibility.Visible : Visibility.Collapsed;

        RunningDot.Fill = running ? Yellow : Green;
        RunningTitle.Text = running ? Tr("OBS läuft gerade", "OBS is running") : Tr("OBS ist zu", "OBS is closed");
        RunningText.Text = running
            ? Tr("OBS muss für die Einrichtung kurz zu sein, sonst überschreibt es die Einstellungen beim Beenden.",
                "OBS has to be closed briefly for the setup, otherwise it overwrites the settings when it exits.")
            : Tr("Gut, so kann Clippy die Einstellungen schreiben.", "Good, now Clippy can write the settings.");
        CloseObsButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

        if (ObsConfigWriter.HasClippyProfile(ObsConfigWriter.DefaultConfigRoot))
        {
            ProfileTitle.Text = Tr("Clippy-Profil gibt es schon", "Clippy profile already exists");
            ProfileText.Text = Tr("Es wird mit deinen neuen Angaben aktualisiert. Die alte Fassung kommt vorher in eine Sicherung.",
                "It will be updated with your new choices. The old version is backed up first.");
        }

        UpdateButtons();
    }

    private bool CanWrite => _obs is not null && !ObsInstall.IsRunning();

    private void ShowStep(int step)
    {
        _step = step;
        var panels = new[] { Step0, Step1, Step2, Step3 };
        var chips = new[] { Chip0, Chip1, Chip2, Chip3 };
        var texts = new[] { ChipText0, ChipText1, ChipText2, ChipText3 };
        var accent = (Brush)FindResource("AccentFillColorDefaultBrush");
        for (var i = 0; i < panels.Length; i++)
        {
            panels[i].Visibility = i == step ? Visibility.Visible : Visibility.Collapsed;
            chips[i].BorderBrush = i == step ? accent : (Brush)FindResource("ControlStrokeColorDefaultBrush");
            texts[i].Opacity = i <= step ? 1 : 0.6;
            texts[i].FontWeight = i == step ? FontWeights.SemiBold : FontWeights.Normal;
        }

        if (step == 3 && !_done)
        {
            DoneBox.Visibility = Visibility.Collapsed;
        }

        UpdateButtons();
    }

    private void UpdateButtons()
    {
        BackButton.Visibility = _step > 0 && !_done ? Visibility.Visible : Visibility.Hidden;
        CancelButton.Content = _done ? Tr("Schließen", "Close") : Tr("Abbrechen", "Cancel");
        if (_done)
        {
            NextButton.Content = Tr("OBS starten", "Start OBS");
            NextButton.IsEnabled = _obs is not null && !ObsInstall.IsRunning();
        }
        else if (_step == 3)
        {
            NextButton.Content = Tr("Einrichten", "Set up");
            NextButton.IsEnabled = CanWrite;
        }
        else
        {
            NextButton.Content = Tr("Weiter", "Next");
            NextButton.IsEnabled = _step != 0 || CanWrite;
        }
    }

    private ObsSetupOptions Options()
    {
        var quality = _qualityButtons.FirstOrDefault(b => b.IsChecked == true)?.Tag as ObsQuality? ?? ObsQuality.Medium;
        var scripts = ObsScripts.DefaultTarget;
        var hasScripts = File.Exists(Path.Combine(scripts, "clip-ton.lua"));
        var sound = ObsScripts.ClipSound(scripts);
        return new ObsSetupOptions
        {
            Quality = quality,
            Encoder = (EncoderCombo.SelectedItem as Choice<ObsEncoderKind>)?.Value ?? ObsEncoderKind.Cpu,
            ObsMajorVersion = _obs?.MajorVersion ?? 31,
            ClipSeconds = (LengthCombo.SelectedItem as Choice<int>)?.Value ?? 60,
            Fps = (FpsCombo.SelectedItem as Choice<int>)?.Value ?? 60,
            ClipFolder = _clipFolder,
            MicrophoneId = (MicCombo.SelectedItem as MicrophoneChoice)?.Id,
            Discord = DiscordSwitch.IsChecked == true,
            MediaApps = MediaSwitch?.IsChecked == true ? _mediaApps : Array.Empty<ObsApp>(),
            Hotkey = _hotkey.ObsName,
            HotkeyCtrl = _ctrl,
            HotkeyShift = _shift,
            HotkeyAlt = _alt,
            ScriptsFolder = hasScripts ? scripts : null,
            ClipSound = _soundPath is not null && File.Exists(_soundPath) ? _soundPath : File.Exists(sound) ? sound : null,
            HotkeyLabel = _hotkey.Label,
            MicrophoneName = (MicCombo.SelectedItem as MicrophoneChoice)?.Id is null ? null : (MicCombo.SelectedItem as MicrophoneChoice)?.Name,
            MonitorId = (MonitorCombo.SelectedItem as MonitorChoice)?.Id,
            MonitorName = (MonitorCombo.SelectedItem as MonitorChoice)?.Name,
            BaseWidth = (MonitorCombo.SelectedItem as MonitorChoice)?.Width ?? 0,
            BaseHeight = (MonitorCombo.SelectedItem as MonitorChoice)?.Height ?? 0,
            OutputHeight = (ResolutionCombo.SelectedItem as Choice<int>)?.Value ?? 0,
            AutostartWithWindows = AutostartSwitch.IsChecked == true,
            StartInTray = TraySwitch.IsChecked == true,
            RunAsAdmin = AdminSwitch.IsChecked == true,
            StartReplayBuffer = ReplaySwitch.IsChecked == true,
        };
    }

    /// <summary>Spuren als kleine farbige Kästchen (gleiche Farben wie im Editor).</summary>
    private void ShowTracks()
    {
        if (TrackList is null)
        {
            return;
        }

        TrackList.ItemsSource = ObsSetupPlan.Tracks(Options()).Select(t => Recording.TrackChip.Create(t.Number - 1, t.Name)).ToList();
    }

    private void Audio_Changed(object sender, RoutedEventArgs e) => ShowTracks();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    private static void Select(ComboBox combo, int? value)
    {
        if (value is null)
        {
            return;
        }

        foreach (var item in combo.Items)
        {
            if (item is Choice<int> c && c.Value == value)
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    /// <summary>Monitor gewechselt: Auflösungen bis zur Monitorhöhe anbieten.</summary>
    private void MonitorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var monitor = MonitorCombo.SelectedItem as MonitorChoice;
        var height = monitor?.Height ?? 0;
        var choices = ObsSetupPlan.OutputHeights(height)
            .Select(h => new Choice<int>(h, h == 0
                ? monitor is null ? Tr("Wie der Monitor", "Same as the monitor") : Tr($"Wie der Monitor ({monitor.Width}×{monitor.Height})",
                    $"Same as the monitor ({monitor.Width}×{monitor.Height})")
                : $"{ObsSetupPlan.OutputSize(monitor?.Width ?? h * 16 / 9, height > 0 ? height : h, h).Width}×{h}"))
            .ToList();
        var old = (ResolutionCombo.SelectedItem as Choice<int>)?.Value ?? _previous?.OutputHeight ?? 0;
        ResolutionCombo.ItemsSource = choices;
        ResolutionCombo.SelectedItem = choices.FirstOrDefault(c => c.Value == old) ?? choices[0];
    }

    // ---------- Clip-Ton ----------

    private bool _fillingSounds;

    private void FillSounds()
    {
        _fillingSounds = true;
        var list = ClipSounds.List(_soundPath);
        SoundCombo.ItemsSource = list;
        SoundCombo.SelectedItem = list.FirstOrDefault(c => ClipSounds.SamePath(c.Path, _soundPath)) ?? list[0];
        _fillingSounds = false;
    }

    private void SoundCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingSounds || SoundCombo.SelectedItem is not ClipSoundChoice choice)
        {
            return;
        }

        if (choice.Path is null)
        {
            var dialog = new OpenFileDialog { Filter = Tr("WAV-Dateien (*.wav)|*.wav", "WAV files (*.wav)|*.wav"), Title = Tr("Eigenen Clip-Ton wählen",
                "Choose your own clip sound") };
            if (dialog.ShowDialog(this) == true)
            {
                _soundPath = dialog.FileName;
            }

            FillSounds();
            return;
        }

        _soundPath = choice.Path;
        ClipSounds.Play(_soundPath);
    }

    private void PlaySound_Click(object sender, RoutedEventArgs e) => ClipSounds.Play(_soundPath);

    // ---------- Clip-Taste aufnehmen ----------

    private void ShowHotkey()
    {
        if (!_recording)
        {
            HotkeyButton.Content = ObsHotkeys.Describe(_hotkey.Label, _ctrl, _shift, _alt);
        }
        else if (_pending is { } p)
        {
            HotkeyButton.Content = ObsHotkeys.Describe(p.Key.Label, p.Ctrl, p.Shift, p.Alt) + Tr("   ✓ klicken", "   click ✓");
        }
        else
        {
            HotkeyButton.Content = Tr("Drück jetzt deine Taste …", "Press your key now …");
        }

        HotkeyButton.Appearance = _recording ? ControlAppearance.Primary : ControlAppearance.Secondary;
    }

    private void StartRecording()
    {
        _recording = true;
        _pending = null;
        HotkeyButton.Focus();
        ShowHotkey();
    }

    private void StopRecording(bool keep)
    {
        if (keep && _pending is { } p)
        {
            (_hotkey, _ctrl, _shift, _alt) = (p.Key, p.Ctrl, p.Shift, p.Alt);
        }

        _recording = false;
        _pending = null;
        ShowHotkey();
    }

    /// <summary>Mit Tastatur (Leertaste/Enter) aufs Feld: Aufnahme starten.</summary>
    private void HotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_recording)
        {
            StartRecording();
        }
    }

    /// <summary>
    /// Maus auf dem Feld: links = Aufnahme starten bzw. gedrückte Taste übernehmen, rechts = abbrechen,
    /// Mitte/Seitentasten = diese Maustaste als Clip-Taste.
    /// </summary>
    private void HotkeyButton_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ChangedButton == System.Windows.Input.MouseButton.Left)
        {
            if (!_recording)
            {
                StartRecording();
            }
            else if (_pending is not null)
            {
                StopRecording(true);
            }

            return;
        }

        if (!_recording)
        {
            return;
        }

        if (e.ChangedButton == System.Windows.Input.MouseButton.Right)
        {
            StopRecording(false);
            return;
        }

        if (ObsHotkeys.FromWpf(e.ChangedButton.ToString()) is { } key)
        {
            var m = System.Windows.Input.Keyboard.Modifiers;
            _pending = (key, m.HasFlag(System.Windows.Input.ModifierKeys.Control), m.HasFlag(System.Windows.Input.ModifierKeys.Shift), m.HasFlag(System.Windows.Input.ModifierKeys.Alt));
            ShowHotkey();
        }
    }

    /// <summary>Während der Aufnahme landet jede Taste im Feld (auch Alt/F10, die Windows sonst fürs Menü nimmt).</summary>
    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_recording)
        {
            return;
        }

        e.Handled = true;
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (key == System.Windows.Input.Key.Escape)
        {
            StopRecording(false);
            return;
        }

        var m = System.Windows.Input.Keyboard.Modifiers;
        bool ctrl = m.HasFlag(System.Windows.Input.ModifierKeys.Control), shift = m.HasFlag(System.Windows.Input.ModifierKeys.Shift), alt = m.HasFlag(System.Windows.Input.ModifierKeys.Alt);
        if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
            or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
            or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt)
        {
            // Nur Zusatztaste gedrückt: schon mal anzeigen
            _pending = null;
            HotkeyButton.Content = ObsHotkeys.Describe("…", ctrl, shift, alt);
            return;
        }

        if (ObsHotkeys.FromWpf(key.ToString()) is { } obsKey)
        {
            // Sondertasten: Zeichen anzeigen, das auf dieser Tastatur wirklich draufsteht (z.B. Ü)
            if (key.ToString().StartsWith("Oem", StringComparison.Ordinal))
            {
                var ch = MapVirtualKey((uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key), 2) & 0x7FFF;
                if (ch > 32)
                {
                    obsKey = obsKey with { Label = char.ToUpper((char)ch).ToString() };
                }
            }

            _pending = (obsKey, ctrl, shift, alt);
            ShowHotkey();
        }
        else
        {
            _pending = null;
            HotkeyButton.Content = Tr("Die Taste geht nicht, nimm eine andere", "That key doesn't work, use another one");
        }
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_done)
        {
            StartObs();
            return;
        }

        if (_step < 3)
        {
            ShowStep(_step + 1);
            return;
        }

        Apply();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_step > 0)
        {
            ShowStep(_step - 1);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Download_Click(object sender, RoutedEventArgs e) => OpenUrl(ObsInstall.DownloadUrl);

    private void CloseObs_Click(object sender, RoutedEventArgs e)
    {
        ObsInstall.RequestClose();
        RefreshObsState();
    }

    private void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Tr("Wo sollen die Clips landen?", "Where should the clips go?") };
        if (Directory.Exists(_clipFolder))
        {
            dialog.InitialDirectory = _clipFolder;
        }

        if (dialog.ShowDialog(this) == true)
        {
            _clipFolder = dialog.FolderName;
            FolderText.Text = _clipFolder;
        }
    }

    /// <summary>Schreibt alles. Bei Fehlern bleibt der Assistent offen und sagt, was los ist.</summary>
    private void Apply()
    {
        if (_obs is null || ObsInstall.IsRunning())
        {
            RefreshObsState();
            ShowStep(0);
            return;
        }

        var options = Options();
        try
        {
            ObsScripts.Sync(Path.Combine(App.AppDirectory, "obs"), ObsScripts.DefaultTarget);
            Directory.CreateDirectory(_clipFolder);

            var backupRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager", "OBS-Sicherung");
            var result = ObsConfigWriter.Write(ObsConfigWriter.DefaultConfigRoot, options, backupRoot, DateTime.Now);

            var startProblem = _obs.ApplyStartOptions(options);

            ObsSetupPlan.ApplyToClippy(App.Settings, result.Tracks, _clipFolder);
            // Ging die Admin-Aufgabe nicht weg oder nicht an, merken, was wirklich gilt.
            App.Settings.ObsSetup = startProblem is null ? options : ObsInstall.Effective(options, App.Settings.ObsSetup);
            App.Settings.RecordWithObs = true;
            App.SaveSettings();
            Applied = true;

            Log.Info($"OBS eingerichtet: {result.ProfileFolder}, Spuren {string.Join(", ", result.Tracks.Select(t => t.Name))}, Sicherung {result.BackupFolder ?? "–"}");

            var key = ObsHotkeys.Describe(_hotkey.Label, _ctrl, _shift, _alt);
            DoneText.Text =
                Tr($"Profil und Szenensammlung „Clippy“ sind angelegt, {result.Tracks.Count} Tonspuren, Clip-Ton und Spiel-Erfassung sind eingebunden. "
                + $"Clips landen in {_clipFolder}. Zum Clippen {key} drücken.",
                    $"Profile and scene collection “Clippy” are created, {result.Tracks.Count} audio tracks, clip sound and game detection are included. " +
                    $"Clips go to {_clipFolder}. Press {key} to clip.")
                + (options.ScriptsFolder is null ? Tr("\nHinweis: Die Skripte wurden nicht gefunden und fehlen deshalb.",
                    "\nNote: The scripts weren't found and are therefore missing.") : "")
                + (startProblem is null ? "" : "\n" + startProblem);
            DoneBox.Visibility = Visibility.Visible;
            _done = true;
            UpdateButtons();
        }
        catch (Exception ex)
        {
            Log.Error("OBS einrichten", ex);
            DoneText.Text = Tr("Das hat nicht geklappt: ", "That didn't work: ") + ex.Message;
            DoneBox.Visibility = Visibility.Visible;
        }
    }

    private void StartObs()
    {
        try
        {
            _obs?.Start(Options());
            Close();
        }
        catch (Exception ex)
        {
            Log.Error("OBS starten", ex);
            DoneText.Text = Tr("OBS ließ sich nicht starten: ", "OBS couldn't be started: ") + ex.Message;
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Link öffnen", ex);
        }
    }
}
