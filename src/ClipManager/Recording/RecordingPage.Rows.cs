using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ClipManager.Core.Obs;
using ClipManager.Core.Recording;
using ClipManager.ObsSetup;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.Recording;

// Reiter „Bild und Qualität“, „Clip“, „Spiele“, „Start und Leistung“
public partial class RecordingPage
{
    // ---------- Bild und Qualität ----------

    private void ShowPicture()
    {
        ShowQuality();
        ShowEncoderRows();
        ShowPictureRows();
    }

    private void ShowQuality()
    {
        QualityTiles.Children.Clear();
        var own = Config.FromObs?.Encoder;
        var asObs = own is not null && own.Id == Config.Encoder.Id && System.Text.Json.Nodes.JsonNode.DeepEquals(own.Settings, Config.Encoder.Settings);
        if (own is not null)
        {
            var name = Config.FromObs!.Profile;
            ChoiceTile.Add(QualityTiles, Tr("Quali", "Quality"), Tr("Wie in OBS", "Same as in OBS"), name.Length > 0 ? Tr($"Genau deine Werte aus „{name}“",
                $"Exactly your values from “{name}”") : Tr("Genau deine Werte",
                "Exactly your values"), RecordingPresets.Describe(own) + Size(own), asObs, () =>
            {
                Config.Encoder = new RecordingEncoder { Id = own.Id, Settings = (System.Text.Json.Nodes.JsonObject)own.Settings.DeepClone() };
                EncoderChanged();
            });
        }

        var quality = asObs ? null : RecordingPresets.QualityOf(Config.Encoder);
        var hints = new Dictionary<ObsQuality, (string Name, string Hint)>
        {
            [ObsQuality.Small] = (Tr("Spart Platz", "Saves space"), Tr("Reicht für die meisten Clips", "Enough for most clips")),
            [ObsQuality.Medium] = (Tr("Mittel", "Medium"), Tr("Empfohlen, gute Qualität", "Recommended, good quality")),
            [ObsQuality.High] = (Tr("Hoch", "High"), Tr("Für 1440p und schnelle Spiele", "For 1440p and fast games")),
        };
        foreach (var preset in ObsSetupPlan.Presets)
        {
            var encoder = RecordingPresets.Encoder(preset.Quality, Config.Encoder.Id.Length > 0 ? Config.Encoder.Id : BestEncoder() ?? "obs_x264");
            var (name, hint) = hints[preset.Quality];
            ChoiceTile.Add(QualityTiles, Tr("Quali", "Quality"), name, hint, $"{preset.Bitrate / 1000} Mbit/s{Size(encoder)}", quality == preset.Quality, () =>
            {
                Config.Encoder = encoder;
                EncoderChanged();
            });
        }
    }

    /// <summary>„, etwa 75 MB pro Minute“, nur wenn die Bitrate feststeht.</summary>
    private static string Size(RecordingEncoder encoder)
    {
        var rate = ObsValue.Text(encoder.Settings["rate_control"])?.ToUpperInvariant();
        return rate is "VBR" or "CBR" or "ABR" && ObsValue.Number(encoder.Settings["bitrate"]) is { } bitrate ? Tr($", etwa {bitrate * 60 / 8 / 1000:0} MB pro Minute",
            $", about {bitrate * 60 / 8 / 1000:0} MB per minute") : "";
    }

    private void EncoderChanged()
    {
        OwnRecorder.Save();
        ShowPicture();
        EncoderForm.Clear();
        _ = ShowFormsAsync();
    }

    private void ShowEncoderRows()
    {
        EncoderRows.Children.Clear();
        var encoders = Encoders(true).ToList();
        if (Config.Encoder.Id.Length > 0 && encoders.All(e => e.Id != Config.Encoder.Id))
        {
            encoders.Insert(0, (Config.Encoder.Id, _catalog is null ? Config.Encoder.Id : Tr($"{Config.Encoder.Id} (geht auf diesem PC nicht)",
                $"{Config.Encoder.Id} (doesn't work on this PC)")));
        }

        EncoderRows.Children.Add(ObsForm.Row(Tr("Kodierer", "Encoder"), Combo(encoders.Select(e => (e.Name, e.Id)), Config.Encoder.Id, id =>
        {
            // Jeder Kodierer hat eigene Werte, deshalb mit der passenden Stufe anfangen
            Config.Encoder = RecordingPresets.Encoder(RecordingPresets.QualityOf(Config.Encoder) ?? ObsQuality.Medium, id);
            Dispatcher.BeginInvoke(EncoderChanged);
        })));
        EncoderRows.Children.Add(ObsForm.Row(Tr("Ton-Kodierer", "Audio encoder"), Combo(
            Encoders(false).Where(e => e.Id != "ffmpeg_aac").Select(e => (e.Name, e.Id)).Prepend((Tr("AAC (Standard, geht überall)",
                "AAC (default, works everywhere)"), "")), Config.Audio.Encoder, id => Config.Audio.Encoder = id)));
        EncoderRows.Children.Add(ObsForm.Row(Tr("Abtastrate", "Sample rate"), Combo([("48 kHz", 48000), ("44,1 kHz", 44100)], Config.Audio.SampleRate, rate => Config.Audio.SampleRate = rate)));
        EncoderRows.Children.Add(ObsForm.Row(Tr("Kanäle", "Channels"), Combo(new[] { "Mono", "Stereo", "2.1", "4.0", "4.1", "5.1", "7.1" }.Select(s => (s, s)), Config.Audio.Speakers, s => Config.Audio.Speakers = s)));
    }

    private async Task ShowEncoderFormAsync()
    {
        if (Config.Encoder.Id.Length > 0)
        {
            await EncoderForm.ShowAsync("encoder", Config.Encoder.Id, Config.Encoder.Settings);
        }
    }

    private void ShowPictureRows()
    {
        var video = Config.Video;
        PictureRows.Children.Clear();
        var monitors = ObsInstall.Monitors();
        var choices = monitors.Select(m => (m.Name, Id: m.Id)).Prepend((Tr("Immer der Hauptmonitor", "Always the main monitor"), "")).ToList();
        if (choices.All(c => c.Item2 != video.MonitorId))
        {
            choices.Add((Tr("Monitor von OBS (gerade nicht angeschlossen)", "Monitor from OBS (not connected right now)"), video.MonitorId));
        }

        PictureRows.Children.Add(ObsForm.Row("Monitor", Combo(choices, video.MonitorId, id =>
        {
            video.MonitorId = id;
            Dispatcher.BeginInvoke(ShowPictureRows);
        })));

        var monitor = monitors.FirstOrDefault(m => m.Id == video.MonitorId) ?? monitors.FirstOrDefault(m => m.Primary);
        var (width, height) = monitor is null ? (1920, 1080) : (monitor.Width, monitor.Height);
        PictureRows.Children.Add(ObsForm.Row(Tr("Leinwand", "Canvas"), Combo(
            Sizes(width, height, (video.BaseWidth, video.BaseHeight), Tr($"Wie der Monitor ({width}×{height})",
                $"Same as the monitor ({width}×{height})")), (video.BaseWidth, video.BaseHeight), size =>
            {
                (video.BaseWidth, video.BaseHeight) = size;
                Dispatcher.BeginInvoke(ShowPictureRows);
            })));
        if (video.BaseWidth > 0)
        {
            (width, height) = (video.BaseWidth, video.BaseHeight);
        }

        PictureRows.Children.Add(ObsForm.Row(Tr("Aufnahme-Auflösung", "Recording resolution"), Combo(
            Sizes(width, height, (video.OutputWidth, video.OutputHeight), Tr($"Wie die Leinwand ({width}×{height})",
                $"Same as the canvas ({width}×{height})")), (video.OutputWidth, video.OutputHeight), size =>
                (video.OutputWidth, video.OutputHeight) = size)));

        var rates = new[] { (30, 1), (48, 1), (50, 1), (60000, 1001), (60, 1), (75, 1), (90, 1), (120, 1), (144, 1), (165, 1), (240, 1) };
        PictureRows.Children.Add(ObsForm.Row(Tr("Bilder pro Sekunde", "Frames per second"), Combo(
            rates.Append((video.FpsNum, video.FpsDen)).Distinct().OrderBy(r => (double)r.Item1 / r.Item2).Select(r => ($"{(double)r.Item1 / r.Item2:0.##}", r)), (video.FpsNum, video.FpsDen),
            rate => (video.FpsNum, video.FpsDen) = rate)));
        PictureRows.Children.Add(ObsForm.Row(Tr("Skalierung", "Scaling"), Combo(
            Known([(Tr("Bilinear (schnell, etwas unscharf)", "Bilinear (fast, slightly blurry)"), "bilinear"), (Tr("Fläche", "Area"), "area"), (Tr("Bikubisch (Standard)", "Bicubic (default)"), "bicubic"), (Tr("Lanczos (am schärfsten)",
                "Lanczos (sharpest)"), "lanczos")], video.Scale),
            video.Scale, v => video.Scale = v)));
        PictureRows.Children.Add(ObsForm.Row(Tr("Farbformat", "Color format"), Combo(
            Known([(Tr("NV12 (8 Bit, Standard)", "NV12 (8-bit, default)"), "NV12"), (Tr("I420 (8 Bit)", "I420 (8-bit)"), "I420"), (Tr("I444 (8 Bit, volle Farbe)", "I444 (8-bit, full color)"), "I444"), (Tr("P010 (10 Bit, für HDR)",
                "P010 (10-bit, for HDR)"), "P010"), ("RGB", "RGB")], video.Format),
            video.Format, v => video.Format = v)));
        PictureRows.Children.Add(ObsForm.Row(Tr("Farbraum", "Color space"), Combo(
            Known([(Tr("Rec. 709 (Standard)", "Rec. 709 (default)"), "709"), ("sRGB", "sRGB"), ("Rec. 601", "601"), (Tr("Rec. 2100 (PQ, für HDR)", "Rec. 2100 (PQ, for HDR)"), "2100PQ"), ("Rec. 2100 (HLG)", "2100HLG")], video.Space),
            video.Space, v => video.Space = v)));
        PictureRows.Children.Add(ObsForm.Row(Tr("Farbbereich", "Color range"), Combo(Known([(Tr("Begrenzt (Standard)", "Limited (default)"), "Partial"), (Tr("Voll", "Full"), "Full")], video.Range), video.Range, v => video.Range = v)));
    }

    /// <summary>Was in OBS eingestellt war, taucht immer auf, auch wenn Clippy es sonst nicht anbietet.</summary>
    private static List<(string, string)> Known(List<(string Text, string Value)> choices, string current)
    {
        if (choices.All(c => c.Value != current))
        {
            choices.Add((current, current));
        }

        return choices;
    }

    private static IEnumerable<(string Text, (int, int) Value)> Sizes(int width, int height, (int Width, int Height) current, string same)
    {
        yield return (same, (0, 0));
        var sizes = new[] { 2160, 1440, 1080, 900, 720, 480 }.Where(h => h <= height)
            .Select(h => ((int)Math.Round((double)width / height * h / 2) * 2, h)).Append((width, height)).Append(current)
            .Where(s => s.Item1 > 0).Distinct().OrderByDescending(s => s.Item2);
        foreach (var size in sizes)
        {
            yield return ($"{size.Item1}×{size.Item2}", size);
        }
    }

    // ---------- Clip ----------

    private void ShowClip()
    {
        var clip = Config.Clip;
        ClipRows.Children.Clear();

        var seconds = Number(5, 3600, 0, "s", clip.Seconds, v =>
        {
            clip.Seconds = (int)v;
            OwnRecorder.Save();
            ShowClip();
            ShowStatus();
        });
        seconds.ToolTip = Tr("Eigene Länge in Sekunden", "Custom length in seconds");
        seconds.Margin = new Thickness(10, 0, 0, 0);
        seconds.HorizontalAlignment = HorizontalAlignment.Stretch;
        var length = Combo(new[] { 15, 30, 60, 90, 120, 180, 300, 600 }.Append(clip.Seconds).Distinct().Order().Select(s => (Words(s), s)), clip.Seconds, s =>
        {
            clip.Seconds = s;
            seconds.Value = s;
            Dispatcher.BeginInvoke(ShowStatus);
        });
        var both = new DockPanel();
        DockPanel.SetDock(seconds, Dock.Right);
        both.Children.Add(seconds);
        both.Children.Add(length);
        ClipRows.Children.Add(ObsForm.Row(Tr("Länge", "Length"), both));

        ClipRows.Children.Add(ObsForm.Row(Tr("Clip-Taste", "Clip hotkey"), Hotkey(Config.Hotkeys.Clip, k => Config.Hotkeys.Clip = k, key => key.SameKeysAs(Config.Hotkeys.Pause) ? Tr("Pausen-Taste", "pause hotkey") : null)));
        ClipRows.Children.Add(ObsForm.Row(Tr("Taste für Pause", "Hotkey for pause"), Hotkey(Config.Hotkeys.Pause, k => Config.Hotkeys.Pause = k, key => key.SameKeysAs(Config.Hotkeys.Clip) ? Tr("Clip-Taste", "clip hotkey") : null)));

        var folder = new TextBlock { Text = clip.Folder.Length > 0 ? clip.Folder : Tr("noch keiner", "none yet"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = clip.Folder };
        var pick = new Button { Content = Tr("Ändern …", "Change …"), Margin = new Thickness(10, 0, 0, 0) };
        pick.Click += (_, _) =>
        {
            var dialog = new OpenFolderDialog { Title = Tr("Wohin sollen die Clips?", "Where should the clips go?"), InitialDirectory = Directory.Exists(clip.Folder) ? clip.Folder : "" };
            if (dialog.ShowDialog() == true)
            {
                clip.Folder = dialog.FolderName;
                OwnRecorder.Save();
                App.Settings.AddClipFolder(clip.Folder);
                App.SaveSettings();
                ShowClip();
            }
        };
        var folderRow = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        folderRow.Children.Add(pick);
        folderRow.Children.Add(folder);
        ClipRows.Children.Add(ObsForm.Row(Tr("Ordner", "Folder"), folderRow));
        ClipRows.Children.Add(ObsForm.Row("Format", Combo([(Tr("MP4 (Standard, genau wie Clips aus OBS)", "MP4 (default, just like clips from OBS)"), "mp4"), ("MKV", "mkv"), ("MOV", "mov")], clip.Extension, v => clip.Extension = v)));
        ClipRows.Children.Add(Dim(Tr("„Hybrid MP4“ gibt es in OBS nur für lange Aufnahmen. Clips aus dem Replaypuffer waren auch dort schon immer normale MP4.",
            "“Hybrid MP4” only exists in OBS for long recordings. Clips from the replay buffer have always been normal MP4 there too.")));
        ShowSound();

        NameSwitch.IsChecked = clip.NameByGame;
        ToastSwitch.IsChecked = ToastMini.Load().Enabled;
    }

    private static HotkeyBox Hotkey(RecordingHotkey? current, Action<RecordingHotkey?> changed, Func<RecordingHotkey, string?> usedBy)
    {
        var box = new HotkeyBox { Hotkey = current, UsedBy = usedBy, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = Tr("Anklicken und Taste drücken, auch mit Strg, Shift, Alt oder einer Maustaste. Esc = abbrechen, Entf = keine Taste.",
            "Click and press a key, also with Ctrl, Shift, Alt or a mouse button. Esc = cancel, Del = no key.") };
        box.Edited += key =>
        {
            changed(key);
            OwnRecorder.Save();
        };
        return box;
    }

    private void ShowSound()
    {
        var mini = ToastMini.Load();
        var sounds = ClipSounds.List(mini.ClipSound.Length > 0 ? mini.ClipSound : null);
        sounds.Insert(sounds.Count - 1, new ClipSoundChoice("", Tr("Kein Ton", "No sound")));
        var volume = new Slider { Minimum = 0, Maximum = 100, Value = mini.ClipSoundVolume, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(volume, Tr("Lautstärke vom Clip-Ton", "Volume of the clip sound"));
        var combo = new ComboBox { ItemsSource = sounds, DisplayMemberPath = "Name", MaxDropDownHeight = 420 };
        combo.SelectedItem = sounds.FirstOrDefault(s => mini.ClipSound.Length == 0 ? s.Path == "" : ClipSounds.SamePath(s.Path, mini.ClipSound));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not ClipSoundChoice choice)
            {
                return;
            }

            var path = choice.Path;
            if (path is null)
            {
                var dialog = new OpenFileDialog { Title = Tr("Clip-Ton auswählen", "Choose clip sound"), Filter = Tr("WAV-Dateien (*.wav)|*.wav", "WAV files (*.wav)|*.wav") };
                path = dialog.ShowDialog() == true ? dialog.FileName : null;
            }

            if (path is not null)
            {
                ToastMini.Change(c => c.ClipSound = path);
                ClipSounds.Play(path, volume.Value / 100);
            }

            if (choice.Path is null)
            {
                Dispatcher.BeginInvoke(ShowClip);
            }
        };

        var play = new Button { Content = Tr("Anhören", "Listen"), Icon = new SymbolIcon(SymbolRegular.Play24), Margin = new Thickness(10, 0, 0, 0) };
        play.Click += (_, _) => ClipSounds.Play((combo.SelectedItem as ClipSoundChoice)?.Path, volume.Value / 100);
        var row = new DockPanel();
        DockPanel.SetDock(play, Dock.Right);
        row.Children.Add(play);
        row.Children.Add(combo);
        ClipRows.Children.Add(ObsForm.Row(Tr("Clip-Ton", "Clip sound"), row));

        var save = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        save.Tick += (_, _) =>
        {
            save.Stop();
            ToastMini.Change(c => c.ClipSoundVolume = Math.Round(volume.Value));
        };
        var percent = new TextBlock { Width = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = $"{volume.Value:0} %" };
        volume.ValueChanged += (_, _) =>
        {
            percent.Text = $"{volume.Value:0} %";
            save.Stop();
            save.Start();
        };
        var loud = new DockPanel();
        DockPanel.SetDock(percent, Dock.Right);
        loud.Children.Add(percent);
        loud.Children.Add(volume);
        ClipRows.Children.Add(ObsForm.Row(Tr("Lautstärke vom Clip-Ton", "Volume of the clip sound"), loud));
    }

    private void Name_Click(object sender, RoutedEventArgs e)
    {
        Config.Clip.NameByGame = NameSwitch.IsChecked == true;
        OwnRecorder.Save();
    }

    private void Toast_Click(object sender, RoutedEventArgs e) => ToastMini.Change(c => (c.Enabled, c.Paused) = (ToastSwitch.IsChecked == true, false));

    // ---------- Spiele ----------

    private void ShowGames()
    {
        PictureTiles.Children.Clear();
        void Add(string source, string name, string hint, string extra) => ChoiceTile.Add(PictureTiles, Tr("Quelle", "Source"), name, hint, extra, Config.Video.Source == source, () =>
        {
            Config.Video.Source = source;
            OwnRecorder.Save();
            ShowOnlyGame();
        });
        Add(RecordingPicture.Game, Tr("Nur das Spiel", "Game only"), Tr("Dein Desktop landet nie im Clip", "Your desktop never ends up in the clip"), Tr("Empfohlen", "Recommended"));
        Add(RecordingPicture.GameOrMonitor, Tr("Spiel, sonst Desktop", "Game, otherwise desktop"), Tr("Ohne Spiel wird der Desktop aufgenommen",
            "Without a game, the desktop is recorded"), "");
        Add(RecordingPicture.Monitor, Tr("Ganzer Desktop", "Whole desktop"), Tr("Nimmt immer alles auf, was auf dem Monitor ist",
            "Always records everything on the monitor"), "");
        ShowOnlyGame();
        UnknownSwitch.IsChecked = Config.UnknownFullscreen;
        ShowPrograms(AlwaysPanel, Config.AlwaysGames, Config.NotGames);
        ShowPrograms(NeverPanel, Config.NotGames, Config.AlwaysGames);
    }

    private void ShowOnlyGame()
    {
        OnlyGamePanel.Visibility = Config.Video.Source == RecordingPicture.Game ? Visibility.Collapsed : Visibility.Visible;
        OnlyGameSwitch.IsChecked = Config.OnlyWithGame;
    }

    private void OnlyGame_Click(object sender, RoutedEventArgs e)
    {
        Config.OnlyWithGame = OnlyGameSwitch.IsChecked == true;
        OwnRecorder.Save();
    }

    private void Unknown_Click(object sender, RoutedEventArgs e)
    {
        Config.UnknownFullscreen = UnknownSwitch.IsChecked == true;
        OwnRecorder.Save();
    }

    /// <summary>Liste mit Programmen. Was hier dazukommt, verschwindet aus der anderen.</summary>
    private void ShowPrograms(StackPanel panel, List<string> list, List<string> other)
    {
        panel.Children.Clear();
        foreach (var exe in list.Order(StringComparer.OrdinalIgnoreCase))
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            var remove = Small(SymbolRegular.Dismiss24, Tr($"{exe} entfernen", $"Remove {exe}"), () =>
            {
                list.Remove(exe);
                OwnRecorder.Save();
                ShowGames();
            });
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = exe, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            panel.Children.Add(row);
        }

        void Take(string exe)
        {
            other.RemoveAll(o => o.Equals(exe, StringComparison.OrdinalIgnoreCase));
            if (!list.Contains(exe, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(exe);
            }

            OwnRecorder.Save();
            ShowGames();
        }

        var add = new Button { Content = Tr("+ Programm", "+ Program"), Margin = new Thickness(0, 4, 0, 0) };
        add.Click += async (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = add, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var program in await ProgramsAsync())
            {
                Item(menu, $"{program.Name} ({program.Exe})", () => Take(program.Exe));
            }

            Item(menu, Tr("Datei auswählen …", "Choose file …"), () =>
            {
                var dialog = new OpenFileDialog { Title = Tr("Programm auswählen", "Choose program"), Filter = Tr("Programme", "Programs") + " (*.exe)|*.exe" };
                if (dialog.ShowDialog() == true)
                {
                    Take(Path.GetFileName(dialog.FileName));
                }
            });
            menu.IsOpen = true;
        };
        panel.Children.Add(add);
    }

    // ---------- Start und Leistung ----------

    private void ShowStart()
    {
        AutostartSwitch.IsChecked = ToastMini.Load().Autostart;
        ObsPauseSwitch.IsChecked = Config.PauseWhenObsRuns;
        SaveGpuSwitch.IsChecked = Config.SaveGpu;
        ShowAdmin();
        StartRows.Children.Clear();
        StartRows.Children.Add(ObsForm.Row(Tr("Speicher für den Puffer", "Memory for the buffer"), Combo(
            new[] { 0, 512, 1024, 2048, 4096, 8192, 16384 }.Append(Config.Clip.MaxMegabytes).Distinct().Order().Select(m => (m == 0 ? Tr("So viel wie nötig",
                "As much as needed") : m >= 1024 ? Tr($"höchstens {m / 1024.0:0.#} GB",
                $"at most {m / 1024.0:0.#} GB") : Tr($"höchstens {m} MB",
                $"at most {m} MB"), m)),
            Config.Clip.MaxMegabytes, m => Config.Clip.MaxMegabytes = m)));
        StartRows.Children.Add(Dim(Tr("Die letzten Minuten liegen im Arbeitsspeicher, nicht auf der Festplatte. Reicht die Grenze nicht, werden die Clips kürzer.",
            "The last minutes are kept in memory, not on the drive. If the limit isn't enough, clips get shorter.")));
    }

    private void Autostart_Click(object sender, RoutedEventArgs e) => ToastMini.Change(c => c.Autostart = AutostartSwitch.IsChecked == true);

    private void SaveGpu_Click(object sender, RoutedEventArgs e)
    {
        Config.SaveGpu = SaveGpuSwitch.IsChecked == true;
        OwnRecorder.Save();
    }

    private void ObsPause_Click(object sender, RoutedEventArgs e)
    {
        Config.PauseWhenObsRuns = ObsPauseSwitch.IsChecked == true;
        OwnRecorder.Save();
    }
}
