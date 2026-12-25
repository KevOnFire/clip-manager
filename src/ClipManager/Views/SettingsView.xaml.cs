using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ClipManager.Core;
using ClipManager.Core.Discord;
using ClipManager.Core.Media;
using ClipManager.Core.Media.Ai;
using ClipManager.Core.Obs;
using ClipManager.ObsSetup;
using ClipManager.Core.Settings;
using ClipManager.Core.Updates;
using Microsoft.Win32;

namespace ClipManager.Views;

public partial class SettingsView : UserControl
{
    private bool _loading;
    private bool _ffmpegChecked;
    private ReleaseInfo? _release;

    // Zuletzt offener Bereich (bleibt beim Hin- und Herwechseln erhalten).
    private static int _lastSection;

    /// <summary>„Alle als gelesen markieren“ geklickt (die Clips kennt die Bibliothek).</summary>
    public event EventHandler? MarkAllSeenRequested;

    public SettingsView()
    {
        InitializeComponent();
        SectionList.SelectedIndex = _lastSection;
        SplashCard.OpenColorWheel = OpenColorWheel;
        ToastSettings.OpenColorWheel = (anchor, start, changed, closed) => OpenColorWheel(anchor, start, changed, closed);
        AppUpdater.BetaStatusChanged += (_, _) => Dispatcher.BeginInvoke(new Action(ShowBetaState));
    }

    /// <summary>Links einen Bereich gewählt: nur diesen rechts anzeigen.</summary>
    private void SectionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SectionList.SelectedItem is not ListBoxItem { Tag: string name })
        {
            return;
        }

        _lastSection = SectionList.SelectedIndex;
        foreach (var section in new[] { SecGeneral, SecExport, SecTracks, SecDesign, SecObs, SecToast, SecApp })
        {
            var show = section.Name == name;
            var wasVisible = section.Visibility == Visibility.Visible;
            section.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && !wasVisible)
            {
                AnimateSection(section);
            }
        }

        SectionScroller.ScrollToTop();
    }

    /// <summary>Überschrift und Karten des gewählten Bereichs erscheinen kurz nacheinander (beim Öffnen der Einstellungen).</summary>
    public void AnimateIn()
    {
        foreach (var section in new[] { SecGeneral, SecExport, SecTracks, SecDesign, SecObs, SecToast, SecApp })
        {
            if (section.Visibility == Visibility.Visible)
            {
                AnimateSection(section);
            }
        }
    }

    /// <summary>Überschrift und Karten erscheinen kurz nacheinander und gleiten dabei leicht hoch.</summary>
    private static void AnimateSection(StackPanel section)
    {
        var delay = 0;
        foreach (UIElement child in section.Children)
        {
            if (child.Visibility != Visibility.Visible)
            {
                continue;
            }

            Motion.FadeIn(child, 14, 280, delay);
            delay = Math.Min(delay + 55, 400);
        }
    }

    /// <summary>Überträgt die gespeicherten Einstellungen in die Felder.</summary>
    public void Refresh()
    {
        _loading = true;
        try
        {
            var s = App.Settings;
            FolderList.ItemsSource = null;
            FolderList.ItemsSource = s.ClipFolders.ToList();
            SubfoldersSwitch.IsChecked = s.ScanSubfolders;
            MarkAllSeenStatus.Visibility = Visibility.Collapsed;
            BetaSwitch.IsChecked = s.BetaUpdates;
            VideoColorsSwitch.IsChecked = s.CorrectVideoColors;
            VstSwitch.IsChecked = s.VstPlugins;
            Sam2Switch.IsChecked = s.Sam2Tracking && Sam2Models.IsInstalled(App.Sam2Folder);
            ShowSam2State();
            AudioCacheLimitSlider.Value = Math.Clamp(s.AudioCacheMaxGb, 1, 50);
            AudioCacheLimitText.Text = $"{AudioCacheLimitSlider.Value:0} GB";
            ShowCacheFolder();
            DiskWarningSwitch.IsChecked = s.DiskWarningEnabled;
            DiskWarningSlider.Value = Math.Clamp(s.DiskWarningPercent, 50, 99);
            ShowDiskWarning();
            ThemeSwitch.IsChecked = s.Theme.Enabled;
            ThemeAngleSlider.Value = s.Theme.Angle;
            ThemeStrengthSlider.Value = s.Theme.ValidStrength();
            ShowTheme();

            FreeLimitBox.Text = s.LimitFor(DiscordTier.Free).ToString();
            BasicLimitBox.Text = s.LimitFor(DiscordTier.NitroBasic).ToString();
            NitroLimitBox.Text = s.LimitFor(DiscordTier.Nitro).ToString();
            FillTierCombo();
            DiscordNameBox.Text = s.DiscordName ?? string.Empty;
            FillDiscordChannels();
            FillTrackNames();
            ShowObs();
            ToastSettings.Refresh();

            ExportFolderText.Text = App.ExportFolder;
            ResetExportFolderButton.IsEnabled = !string.IsNullOrWhiteSpace(s.ExportFolder);
            if (_release == null)
            {
                UpdateStatusText.Text = $"Installiert: Version {AppUpdater.CurrentVersionText}";
            }

            ShowBetaCard();
        }
        finally
        {
            _loading = false;
        }

        if (!_ffmpegChecked)
        {
            _ffmpegChecked = true;
            _ = CheckFfmpegAsync();
        }
    }

    /// <summary>Eingerichtete Discord-Channels mit „Bearbeiten“ und „Entfernen“.</summary>
    private void FillDiscordChannels()
    {
        DiscordList.Children.Clear();
        foreach (var channel in DiscordChannels.All)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var remove = new Wpf.Ui.Controls.Button { Content = "Entfernen", Margin = new Thickness(8, 0, 0, 0) };
            remove.Click += async (_, _) =>
            {
                if (await DiscordChannels.RemoveAsync(channel))
                {
                    FillDiscordChannels();
                }
            };
            var edit = new Wpf.Ui.Controls.Button { Content = "Bearbeiten", Margin = new Thickness(8, 0, 0, 0) };
            edit.Click += (_, _) =>
            {
                DiscordChannels.Edit(channel, Window.GetWindow(this));
                FillDiscordChannels();
            };
            DockPanel.SetDock(remove, Dock.Right);
            DockPanel.SetDock(edit, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(edit);
            var server = channel.Server.Length > 0 ? $" · {channel.Server}" : string.Empty;
            var text = new TextBlock
            {
                Text = $"{channel.Label}{server} · max. {channel.ExportLimitMb} MB",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            row.Children.Add(text);
            DiscordList.Children.Add(row);
        }
    }

    private void DiscordName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading)
        {
            App.Settings.DiscordName = string.IsNullOrWhiteSpace(DiscordNameBox.Text) ? null : DiscordNameBox.Text.Trim();
        }

        DiscordNameHint.Visibility = DiscordSender.IsNameAllowed(DiscordChannels.SenderName) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void DiscordName_LostFocus(object sender, RoutedEventArgs e) => DiscordChannels.Save();

    private void AddDiscord_Click(object sender, RoutedEventArgs e)
    {
        DiscordChannels.Add(Window.GetWindow(this));
        FillDiscordChannels();
    }

    private void FillTierCombo()
    {
        var s = App.Settings;
        TierCombo.ItemsSource = new[]
        {
            new TierItem(DiscordTier.Free, $"Kein Nitro ({s.LimitFor(DiscordTier.Free)} MB)"),
            new TierItem(DiscordTier.NitroBasic, $"Nitro Basic ({s.LimitFor(DiscordTier.NitroBasic)} MB)"),
            new TierItem(DiscordTier.Nitro, $"Nitro ({s.LimitFor(DiscordTier.Nitro)} MB)"),
        };
        TierCombo.DisplayMemberPath = nameof(TierItem.Label);
        TierCombo.SelectedIndex = (int)s.Tier;
    }

    private void TierCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || TierCombo.SelectedItem is not TierItem item)
        {
            return;
        }

        App.Settings.Tier = item.Tier;
        App.SaveSettings();
    }

    private void LimitBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var s = App.Settings;
        Apply(FreeLimitBox, DiscordTier.Free);
        Apply(BasicLimitBox, DiscordTier.NitroBasic);
        Apply(NitroLimitBox, DiscordTier.Nitro);
        App.SaveSettings();

        _loading = true;
        try
        {
            FillTierCombo();
        }
        finally
        {
            _loading = false;
        }

        void Apply(TextBox box, DiscordTier tier)
        {
            if (int.TryParse(box.Text.Trim(), out var mb) && mb is > 0 and <= 100_000)
            {
                s.TierLimitsMb[tier] = mb;
            }

            box.Text = s.LimitFor(tier).ToString();
        }
    }

    private void MarkAllSeen_Click(object sender, RoutedEventArgs e)
    {
        MarkAllSeenRequested?.Invoke(this, EventArgs.Empty);
        MarkAllSeenStatus.Visibility = Visibility.Visible;
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FolderPicker.AddClipFolders() > 0)
        {
            Refresh();
        }
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FolderList.SelectedItem is not string folder)
        {
            return;
        }

        App.Settings.RemoveClipFolder(folder);
        App.SaveSettings();
        Refresh();
    }

    private void SubfoldersSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        App.Settings.ScanSubfolders = SubfoldersSwitch.IsChecked == true;
        App.SaveSettings();
    }

    private void VideoColorsSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        App.Settings.CorrectVideoColors = VideoColorsSwitch.IsChecked == true;
        App.SaveSettings();
    }

    private void VstSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        App.Settings.VstPlugins = VstSwitch.IsChecked == true;
        App.SaveSettings();
    }

    // ---------- KI fürs Verfolgen (SAM 2) ----------

    private CancellationTokenSource? _sam2Download;

    private const string Sam2Explanation =
        "SAM 2 ist eine KI von Meta, die Objekte in Videos sehr genau erkennt. Sie sieht das ganze Objekt als Form " +
        "und findet es auch wieder, wenn es kurz verdeckt war, sich dreht oder schnell fliegt.\n\n" +
        "Dafür lädt Clippy einmalig ca. 190 MB herunter (Lizenz: Apache 2.0, frei nutzbar). " +
        "Mit einer Grafikkarte dauert das Verfolgen ein paar Sekunden, ohne starke Grafikkarte kann es bei langen Stellen mehrere Minuten dauern.\n\n" +
        "Ausschalten geht jederzeit, dann nimmt Clippy wieder die kleine, schnelle KI. Die Dateien kannst du hier auch wieder löschen.";

    private void ShowSam2State()
    {
        var installed = Sam2Models.IsInstalled(App.Sam2Folder);
        Sam2RemoveButton.Visibility = installed && _sam2Download == null ? Visibility.Visible : Visibility.Collapsed;
        if (_sam2Download != null)
        {
            return;
        }

        Sam2Progress.Visibility = Visibility.Collapsed;
        Sam2StatusText.Visibility = Visibility.Visible;
        Sam2StatusText.Text = App.Settings.Sam2Tracking && installed
            ? "SAM 2 ist an. Beim Verfolgen nimmt Clippy jetzt SAM 2."
            : installed
                ? "SAM 2 ist heruntergeladen, aber aus. Verfolgt wird mit der kleinen KI."
                : "Verfolgt wird mit der kleinen, schnellen KI.";
    }

    private async void Sam2Info_Click(object sender, RoutedEventArgs e) =>
        await Dialogs.InfoAsync("Was ist SAM 2?", Sam2Explanation);

    private async void Sam2Switch_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (Sam2Switch.IsChecked != true)
        {
            _sam2Download?.Cancel();
            App.Settings.Sam2Tracking = false;
            App.SaveSettings();
            ShowSam2State();
            return;
        }

        if (!Sam2Models.IsInstalled(App.Sam2Folder))
        {
            // Erst erklären, dann laden (Kev 13.12.2026)
            var ok = await Dialogs.ConfirmAsync("SAM 2 einschalten?", Sam2Explanation, "Herunterladen und einschalten");
            if (!ok)
            {
                SetSam2Switch(false);
                return;
            }

            if (!await DownloadSam2Async())
            {
                SetSam2Switch(false);
                return;
            }
        }

        App.Settings.Sam2Tracking = true;
        App.SaveSettings();
        ShowSam2State();
    }

    private void SetSam2Switch(bool on)
    {
        _loading = true;
        Sam2Switch.IsChecked = on;
        _loading = false;
        ShowSam2State();
    }

    private async Task<bool> DownloadSam2Async()
    {
        using var cts = new CancellationTokenSource();
        _sam2Download = cts;
        Sam2RemoveButton.Visibility = Visibility.Collapsed;
        Sam2Progress.Visibility = Visibility.Visible;
        Sam2Progress.Value = 0;
        Sam2StatusText.Visibility = Visibility.Visible;
        var totalMb = Sam2Models.TotalBytes / 1024.0 / 1024;
        Sam2StatusText.Text = "Lade SAM 2 …";
        var progress = new Progress<double>(p =>
        {
            Sam2Progress.Value = p;
            Sam2StatusText.Text = $"Lade SAM 2 … {p * totalMb:0} von {totalMb:0} MB (Schalter aus = abbrechen)";
        });
        try
        {
            await Task.Run(() => Sam2Models.DownloadAsync(App.Sam2Folder, AppUpdater.Http, progress, cts.Token));
            Log.Info("SAM 2 heruntergeladen nach " + App.Sam2Folder);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("SAM 2 herunterladen fehlgeschlagen", ex);
            await Dialogs.ErrorAsync("SAM 2 konnte nicht heruntergeladen werden: " + ex.Message);
            return false;
        }
        finally
        {
            _sam2Download = null;
            ShowSam2State();
        }
    }

    private async void Sam2Remove_Click(object sender, RoutedEventArgs e)
    {
        if (!await Dialogs.ConfirmAsync("SAM 2 löschen?", "Die SAM-2-Dateien (~190 MB) werden gelöscht. Verfolgt wird dann wieder mit der kleinen KI. Du kannst SAM 2 jederzeit wieder einschalten.", "Löschen"))
        {
            return;
        }

        try
        {
            AiTracking.ReleaseSam2();
            Sam2Models.Remove(App.Sam2Folder);
        }
        catch (Exception ex)
        {
            Log.Error("SAM 2 löschen fehlgeschlagen", ex);
            await Dialogs.ErrorAsync("SAM 2 konnte nicht ganz gelöscht werden: " + ex.Message);
        }

        App.Settings.Sam2Tracking = false;
        App.SaveSettings();
        SetSam2Switch(false);
    }

    // ---------- Zwischenspeicher ----------

    private async void ShowCacheFolder()
    {
        var root = App.CacheRoot;
        CacheFolderText.Text = string.IsNullOrWhiteSpace(App.Settings.CacheFolder) ? $"{root} (Standard)" : root;
        ResetCacheButton.IsEnabled = !string.IsNullOrWhiteSpace(App.Settings.CacheFolder);
        CacheSizeText.Text = "Belegt: wird berechnet …";
        var (audio, thumbs) = await Task.Run(() => (
            Core.Storage.CacheFolder.Size(Path.Combine(root, Core.Storage.CacheFolder.AudioFolder)),
            Core.Storage.CacheFolder.Size(Path.Combine(root, Core.Storage.CacheFolder.ThumbsFolder))));
        CacheSizeText.Text = $"Belegt: {Core.Storage.DiskUsage.FormatBytes(audio + thumbs)} " +
            $"(Tonspuren {Core.Storage.DiskUsage.FormatBytes(audio)}, Bilder {Core.Storage.DiskUsage.FormatBytes(thumbs)})";
    }

    private async void ChangeCacheFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Ordner für den Zwischenspeicher auswählen" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await MoveCacheAsync(Core.Storage.CacheFolder.FromPicked(dialog.FolderName));
    }

    private async void ResetCacheFolder_Click(object sender, RoutedEventArgs e) => await MoveCacheAsync(null);

    /// <summary>Zwischenspeicher umziehen: Dateien mitnehmen, danach Clippy auf den neuen Ort umstellen.</summary>
    private async Task MoveCacheAsync(string? newCustom)
    {
        var oldRoot = App.CacheRoot;
        var newRoot = Core.Storage.CacheFolder.Resolve(newCustom, App.DefaultCacheRoot);
        ChangeCacheButton.IsEnabled = ResetCacheButton.IsEnabled = ClearCacheButton.IsEnabled = false;
        CacheSizeText.Text = "Verschiebe Dateien …";
        try
        {
            var (moved, skipped) = await Task.Run(() =>
            {
                Directory.CreateDirectory(newRoot);
                return Core.Storage.CacheFolder.Move(oldRoot, newRoot);
            });
            App.Settings.CacheFolder = newCustom;
            App.SaveSettings();
            App.ApplyCacheRoot();
            Log.Info($"Zwischenspeicher von \"{oldRoot}\" nach \"{newRoot}\" umgezogen ({moved} Dateien, {skipped} übersprungen)");
            if (skipped > 0)
            {
                await Dialogs.ErrorAsync($"{skipped} Dateien waren gerade in Benutzung und sind noch im alten Ordner. Die kannst du dort einfach löschen:\n{oldRoot}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Error("Zwischenspeicher konnte nicht umziehen", ex);
            await Dialogs.ErrorAsync($"Der Ordner kann nicht benutzt werden:\n{ex.Message}");
        }
        finally
        {
            ChangeCacheButton.IsEnabled = ClearCacheButton.IsEnabled = true;
            ShowCacheFolder();
        }
    }

    private void OpenCacheFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = App.CacheRoot;
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private async void ClearAudioCache_Click(object sender, RoutedEventArgs e)
    {
        ClearCacheButton.IsEnabled = false;
        var dir = Path.Combine(App.CacheRoot, Core.Storage.CacheFolder.AudioFolder);
        await Task.Run(() => Core.Storage.CacheFolder.Clear(dir));
        ClearCacheButton.IsEnabled = true;
        ShowCacheFolder();
    }

    private void AudioCacheLimit_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AudioCacheLimitText == null)
        {
            return;
        }

        AudioCacheLimitText.Text = $"{AudioCacheLimitSlider.Value:0} GB";
        if (_loading || !IsLoaded)
        {
            return;
        }

        App.Settings.AudioCacheMaxGb = (int)Math.Round(AudioCacheLimitSlider.Value);
        App.SaveSettings();
        App.AudioTracks.MaxBytes = App.Settings.AudioCacheMaxBytes();
        _cacheTrim?.Stop();
        _cacheTrim ??= CreateCacheTrimTimer();
        _cacheTrim.Start();
    }

    private System.Windows.Threading.DispatcherTimer? _cacheTrim;

    /// <summary>Nach dem Ziehen am Regler (kurz gewartet) gleich aufräumen.</summary>
    private System.Windows.Threading.DispatcherTimer CreateCacheTrimTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            var cache = App.AudioTracks;
            await Task.Run(cache.Cleanup);
            ShowCacheFolder();
        };
        return timer;
    }

    private void DiskWarningSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => DiskWarning_Changed(sender, e);

    private void DiskWarning_Changed(object sender, RoutedEventArgs e)
    {
        ShowDiskWarning();
        if (_loading || !IsLoaded)
        {
            return;
        }

        App.Settings.DiskWarningEnabled = DiskWarningSwitch.IsChecked == true;
        App.Settings.DiskWarningPercent = (int)Math.Round(DiskWarningSlider.Value);
        App.SaveSettings();
        // Nur die Anzeige oben auffrischen, nicht mitten beim Ziehen eine Warnung aufpoppen lassen.
        (Window.GetWindow(this) as MainWindow)?.RefreshDisk(warn: false);
    }

    private void ShowDiskWarning()
    {
        if (DiskWarningText == null || DiskWarningRow == null)
        {
            return;
        }

        DiskWarningText.Text = $"{DiskWarningSlider.Value:0} % voll";
        DiskWarningRow.IsEnabled = DiskWarningSwitch.IsChecked == true;
        DiskWarningRow.Opacity = DiskWarningRow.IsEnabled ? 1 : 0.5;
    }

    private void ChangeExportFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Export-Ordner auswählen" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        App.Settings.ExportFolder = dialog.FolderName;
        App.SaveSettings();
        Refresh();
    }

    private void ResetExportFolder_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.ExportFolder = null;
        App.SaveSettings();
        Refresh();
    }

    private void OpenExportFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = App.ExportFolder;
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(App.LogFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{App.LogFolder}\"") { UseShellExecute = true });
    }

    private async void CheckFfmpeg_Click(object sender, RoutedEventArgs e) => await CheckFfmpegAsync();

    private async Task CheckFfmpegAsync()
    {
        CheckFfmpegButton.IsEnabled = false;
        FfmpegStatusText.Text = "Wird geprüft …";
        FfmpegPathText.Text = string.Empty;
        NvidiaText.Text = "…";
        AmdText.Text = "…";

        try
        {
            var paths = App.LocateFfmpeg();
            var status = await new FfmpegProbe(App.ProcessRunner).CheckAsync(paths);

            FfmpegStatusText.Text = status.Found
                ? $"✓ Gefunden, Version {status.Version}"
                : App.RunsFromTempFolder
                    ? "✗ Das Programm wurde direkt aus der ZIP-Datei gestartet. Bitte die ZIP erst komplett entpacken (Rechtsklick → Alle extrahieren) und dann die ClipManager.exe im entpackten Ordner starten."
                    : $"✗ {status.Error} Im Ordner \"{App.AppDirectory}\" muss ein Unterordner \"ffmpeg\" mit ffmpeg.exe liegen.";
            FfmpegPathText.Text = status.Paths?.Ffmpeg ?? "–";
            NvidiaText.Text = Describe(status.Nvidia);
            AmdText.Text = Describe(status.Amd);
        }
        finally
        {
            CheckFfmpegButton.IsEnabled = true;
        }
    }

    private static string Describe(GpuEncoderState state) => state switch
    {
        GpuEncoderState.Available => "✓ Funktioniert",
        GpuEncoderState.Unavailable => "✗ Keine passende Grafikkarte gefunden",
        _ => "✗ Nicht in diesem FFmpeg enthalten",
    };

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "Suche nach Updates …";
        try
        {
            _release = await AppUpdater.CheckAsync();
            UpdateStatusText.Text = _release == null
                ? AppUpdater.LastError ?? $"Du hast die neueste Version ({AppUpdater.CurrentVersionText})."
                : $"Version {BetaChoice.Display(_release)} ist verfügbar (installiert: {AppUpdater.CurrentVersionText}).";
            InstallUpdateButton.Visibility = _release == null ? Visibility.Collapsed : Visibility.Visible;
            (Application.Current.MainWindow as MainWindow)?.ShowUpdate(_release);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void BetaSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        App.Settings.BetaUpdates = BetaSwitch.IsChecked == true;
        App.SaveSettings();
        ShowBetaCard();
        CheckUpdate_Click(sender, e);
    }

    // ---------- Betas per Häkchen ----------

    /// <summary>Eine offene Beta (PR) in der Liste.</summary>
    private sealed class BetaRow
    {
        public required int Number { get; init; }
        public required string Heading { get; init; }
        public required string Details { get; init; }
        public required string Tag { get; init; }
        public bool IsChecked { get; set; }
    }

    private bool _loadingBetas;

    private void ShowBetaCard()
    {
        var on = App.Settings.BetaUpdates;
        BetaCard.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on)
        {
            _ = LoadBetasAsync();
        }
    }

    private async Task LoadBetasAsync()
    {
        if (_loadingBetas)
        {
            return;
        }

        _loadingBetas = true;
        BetaListStatus.Visibility = Visibility.Visible;
        BetaListStatus.Text = "Lade offene Betas …";
        try
        {
            var releases = await AppUpdater.GetReleasesAsync();
            var betas = AppUpdater.Betas();
            var prs = await betas.GetOpenPullRequestsAsync();
            if (prs == null)
            {
                BetaListStatus.Text = betas.LastError ?? "GitHub hat keine Betas geliefert.";
                BetaList.ItemsSource = null;
                return;
            }

            // Was steckt in der Version, die gerade läuft?
            var current = releases.FirstOrDefault(AppUpdater.IsCurrent);
            var running = new HashSet<int>();
            if (current != null && BetaChoice.PrNumberOf(current) is { } single)
            {
                running.Add(single);
            }
            else if (current != null && BetaChoice.ParseKombi(current.Notes) is { } kombi)
            {
                running.UnionWith(kombi.Shas.Keys);
            }

            var selection = App.Settings.BetaSelection;
            BetaList.ItemsSource = prs.Select(pr =>
            {
                var beta = UpdateChecker.Newest(releases.Where(r => BetaChoice.PrNumberOf(r) == pr.Number), includeBeta: true);
                var lines = beta == null ? new List<string>() : Changelog.CleanNotes(beta.Notes).Take(4).ToList();
                return new BetaRow
                {
                    Number = pr.Number,
                    Heading = $"PR #{pr.Number} · {pr.Title}",
                    Details = lines.Count > 0 ? string.Join("\n", lines) : beta == null ? "Beta wird noch gebaut" : "",
                    Tag = running.Contains(pr.Number) ? "hast du gerade" : beta == null ? "wird gebaut" : $"Beta {beta.Version.ToString(3)}",
                    IsChecked = selection?.Contains(pr.Number) ?? running.Contains(pr.Number),
                };
            }).ToList();
            BetaListStatus.Text = "Gerade gibt es keine offenen Betas.";
            BetaListStatus.Visibility = prs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _loadingBetas = false;
            UpdateBetaSummary();
            ShowBetaState();
        }
    }

    private List<int> CheckedBetas() =>
        (BetaList.ItemsSource as IEnumerable<BetaRow> ?? Enumerable.Empty<BetaRow>()).Where(r => r.IsChecked).Select(r => r.Number).ToList();

    private void BetaRow_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingBetas)
        {
            UpdateBetaSummary();
        }
    }

    private void UpdateBetaSummary()
    {
        var count = CheckedBetas().Count;
        BetaSummaryText.Text = count switch
        {
            0 => "Nichts angehakt = normale Version",
            1 => "Eine Beta: wird direkt installiert",
            _ => $"{count} Betas: GitHub baut sie zusammen (ca. 10 Min)",
        };
        BetaInstallButton.Content = count > 1 ? "Zusammen bauen und installieren" : "Installieren";
    }

    /// <summary>Stand (Kombi wird gebaut / Schlüssel fehlt / Hinweis) anzeigen.</summary>
    private void ShowBetaState()
    {
        var hasToken = AppUpdater.GetToken() != null;
        BetaBuildPanel.Visibility = AppUpdater.KombiBuilding ? Visibility.Visible : Visibility.Collapsed;
        if (AppUpdater.KombiBuilding)
        {
            var since = App.Settings.KombiRequestedAt is { } at ? (int)Math.Max(0, (DateTimeOffset.Now - at).TotalMinutes) : 0;
            BetaBuildText.Text = $"{AppUpdater.BetaStatus} Läuft seit {since} Min, dauert meistens ca. 10 Min. " +
                "Du kannst die Einstellungen zumachen und weiter Clips schneiden: Wenn sie fertig ist, kommt unten „Update auf …“.";
        }

        TokenPanel.Visibility = AppUpdater.KombiNeedsToken && !hasToken ? Visibility.Visible : Visibility.Collapsed;
        TokenRemoveButton.Visibility = hasToken ? Visibility.Visible : Visibility.Collapsed;

        var missing = AppUpdater.LastPlan is { Release: { } kombi } && BetaChoice.ParseKombi(kombi.Notes) is { } info
            ? info.Missing.ToList()
            : new List<int>();
        var note = !AppUpdater.KombiBuilding && !AppUpdater.KombiNeedsToken ? AppUpdater.BetaStatus : null;
        if (missing.Count > 0)
        {
            note = (note == null ? "" : note + "\n") +
                $"{string.Join(", ", missing.Select(n => $"PR #{n}"))} passt gerade nicht mit den anderen zusammen (ändern dieselbe Stelle) und ist erstmal nicht mit drin.";
        }

        BetaConflictText.Text = note ?? "";
        BetaConflictText.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void BetaInstall_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.BetaSelection = CheckedBetas();
        App.SaveSettings();
        BetaInstallButton.IsEnabled = false;
        try
        {
            var release = await AppUpdater.CheckAsync();
            var window = Application.Current.MainWindow as MainWindow;
            window?.ShowUpdate(release);
            ShowBetaState();
            if (release != null && window != null)
            {
                await window.InstallUpdateAsync(release, chosenVersion: true);
            }
            else if (AppUpdater.LastPlan is { Release: { } same } && AppUpdater.IsCurrent(same))
            {
                BetaConflictText.Text = "Genau die hast du schon drauf.";
                BetaConflictText.Visibility = Visibility.Visible;
            }
            else if (AppUpdater.BetaStatus == null && AppUpdater.LastError is { } error)
            {
                BetaConflictText.Text = error;
                BetaConflictText.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            BetaInstallButton.IsEnabled = true;
        }
    }

    private void TokenOpenGitHub_Click(object sender, RoutedEventArgs e) =>
        ShellFiles.OpenWithDefaultApp(GitHubBetas.NewTokenPage);

    private async void TokenSave_Click(object sender, RoutedEventArgs e)
    {
        var token = TokenBox.Password.Trim();
        if (token.Length == 0)
        {
            TokenStatusText.Text = "Erst den Schlüssel einfügen.";
            return;
        }

        TokenSaveButton.IsEnabled = false;
        TokenStatusText.Text = "Prüfe …";
        try
        {
            var betas = AppUpdater.Betas(token);
            if (!await betas.CheckTokenAsync())
            {
                TokenStatusText.Text = betas.LastError ?? "Der Schlüssel klappt nicht.";
                return;
            }

            AppUpdater.SetToken(token);
            TokenBox.Clear();
            TokenStatusText.Text = "";
            TokenPanel.Visibility = Visibility.Collapsed;
            BetaInstall_Click(sender, e);
        }
        finally
        {
            TokenSaveButton.IsEnabled = true;
        }
    }

    private void TokenRemove_Click(object sender, RoutedEventArgs e)
    {
        AppUpdater.SetToken(null);
        ShowBetaState();
    }

    private async void Changelog_Click(object sender, RoutedEventArgs e)
    {
        ChangelogButton.IsEnabled = false;
        try
        {
            var releases = await AppUpdater.GetReleasesAsync();
            await Dialogs.ShowChangelogAsync("Changelog", Changelog.All(releases, App.Settings.BetaUpdates || AppUpdater.IsBetaBuild));
        }
        finally
        {
            ChangelogButton.IsEnabled = true;
        }
    }

    private void GitHub_Click(object sender, RoutedEventArgs e) =>
        ShellFiles.OpenWithDefaultApp(UpdateChecker.RepositoryPage);

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_release != null && Application.Current.MainWindow is MainWindow window)
        {
            await window.InstallUpdateAsync(_release);
        }
    }

    // ---------- Andere Version installieren ----------

    private sealed record VersionItem(ReleaseInfo Release, string Label);

    private async void OtherVersion_Click(object sender, RoutedEventArgs e)
    {
        if (OtherVersionPanel.Visibility == Visibility.Visible)
        {
            OtherVersionPanel.Visibility = Visibility.Collapsed;
            return;
        }

        OtherVersionButton.IsEnabled = false;
        try
        {
            var releases = await AppUpdater.GetReleasesAsync();
            var current = UpdateChecker.Normalize(AppUpdater.CurrentVersion);
            var items = UpdateChecker.InstallChoices(releases, App.Settings.BetaUpdates || AppUpdater.IsBetaBuild)
                .Select(r => new VersionItem(r, VersionLabel(r, current)))
                .ToList();
            if (items.Count == 0)
            {
                UpdateStatusText.Text = AppUpdater.LastError ?? "GitHub hat keine Versionen geliefert.";
                return;
            }

            OtherVersionCombo.ItemsSource = items;
            // Vorauswahl: die Version direkt unter der installierten
            OtherVersionCombo.SelectedItem = items.FirstOrDefault(i => UpdateChecker.Normalize(i.Release.Version) < current) ?? items[0];
            OtherVersionPanel.Visibility = Visibility.Visible;
        }
        finally
        {
            OtherVersionButton.IsEnabled = true;
        }
    }

    private static string VersionLabel(ReleaseInfo r, Version current)
    {
        var label = BetaChoice.Display(r);
        if (r.PublishedAt is { } date)
        {
            label += $"  ·  {date.ToLocalTime():dd.MM.yyyy}";
        }

        if (UpdateChecker.Normalize(r.Version) == current && r.IsBeta == AppUpdater.IsBetaBuild)
        {
            label += "  (installiert)";
        }

        return label;
    }

    private void OtherVersionCombo_Changed(object sender, SelectionChangedEventArgs e) =>
        InstallOtherVersionButton.IsEnabled = OtherVersionCombo.SelectedItem is VersionItem;

    private async void InstallOtherVersion_Click(object sender, RoutedEventArgs e)
    {
        if (OtherVersionCombo.SelectedItem is VersionItem item && Application.Current.MainWindow is MainWindow window)
        {
            await window.InstallUpdateAsync(item.Release, chosenVersion: true);
        }
    }

    private sealed record TierItem(DiscordTier Tier, string Label);

    // ---------- Tonspur-Namen ----------

    private List<TrackNameRow> _trackNames = new();

    private void FillTrackNames()
    {
        var names = App.Settings.TrackNames;
        var colors = App.Settings.TrackColors;
        var enabled = App.Settings.TrackEnabledByDefault;
        var count = names.Keys.Concat(colors.Keys).Concat(enabled.Keys).DefaultIfEmpty(-1).Max() + 1;
        count = Math.Max(count, 1);
        var rule = Core.Export.ExportPlanner.DefaultAudioTracks(count);
        _trackNames = Enumerable.Range(0, count)
            .Select(i => new TrackNameRow(
                i,
                names.TryGetValue(i, out var n) ? n : string.Empty,
                colors.TryGetValue(i, out var c) && AppSettings.IsHexColor(c) ? c : null)
            {
                Enabled = enabled.TryGetValue(i, out var on) ? on : rule.Contains(i),
                EnabledChosen = enabled.ContainsKey(i),
            })
            .ToList();
        ShowTrackNames();
    }

    private void ShowTrackNames()
    {
        for (var i = 0; i < _trackNames.Count; i++)
        {
            _trackNames[i].IsLast = i == _trackNames.Count - 1 && _trackNames.Count > 1;
        }

        TrackNameList.ItemsSource = null;
        TrackNameList.ItemsSource = _trackNames;
    }

    private void SaveTrackNames()
    {
        App.Settings.TrackNames = _trackNames
            .Where(r => !string.IsNullOrWhiteSpace(r.Name))
            .ToDictionary(r => r.Index, r => r.Name.Trim());
        App.Settings.TrackColors = _trackNames
            .Where(r => r.Color != null)
            .ToDictionary(r => r.Index, r => r.Color!);
        // Nur merken, was wirklich umgestellt wurde. Sonst schaltete schon eine neue Farbe die Spur mit dem Mix
        // für alle Clips ein, und der Ton war doppelt.
        App.Settings.TrackEnabledByDefault = _trackNames.Where(r => r.EnabledChosen).ToDictionary(r => r.Index, r => r.Enabled);
        App.SaveSettings();
    }

    private void AddTrackName_Click(object sender, RoutedEventArgs e)
    {
        _trackNames.Add(new TrackNameRow(_trackNames.Count, string.Empty, null) { Enabled = true, EnabledChosen = true });
        // Mit mehreren Spuren ist die erste normalerweise der Mix und bleibt aus.
        var rule = Core.Export.ExportPlanner.DefaultAudioTracks(_trackNames.Count);
        foreach (var row in _trackNames.Where(r => !r.EnabledChosen))
        {
            row.Enabled = rule.Contains(row.Index);
        }

        ShowTrackNames();
    }

    private void RemoveTrackName_Click(object sender, RoutedEventArgs e)
    {
        if (_trackNames.Count > 1)
        {
            _trackNames.RemoveAt(_trackNames.Count - 1);
            ShowTrackNames();
            SaveTrackNames();
        }
    }

    private void TrackName_LostFocus(object sender, RoutedEventArgs e) => SaveTrackNames();

    private void TrackEnabled_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrackNameRow row })
        {
            row.EnabledChosen = true;
        }

        SaveTrackNames();
    }

    /// <summary>Klick aufs Farbfeld: Menü mit Farben zur Auswahl.</summary>
    private void TrackColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TrackNameRow row } button)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var swatches = new WrapPanel { Width = 6 * 32 };
        foreach (var hex in AppSettings.Palette)
        {
            var swatch = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(3),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = hex,
                Template = SwatchTemplate(ToBrush(hex), hex == row.CurrentColor),
            };
            swatch.Click += (_, _) =>
            {
                row.Color = hex == AppSettings.DefaultTrackColor(row.Index) ? null : hex;
                menu.IsOpen = false;
                ShowTrackNames();
                SaveTrackNames();
            };
            swatches.Children.Add(swatch);
        }

        menu.Items.Add(new MenuItem { Header = swatches, StaysOpenOnClick = true });
        if (row.Color != null)
        {
            var reset = new MenuItem { Header = "Standardfarbe" };
            reset.Click += (_, _) =>
            {
                row.Color = null;
                ShowTrackNames();
                SaveTrackNames();
            };
            menu.Items.Add(reset);
        }

        menu.IsOpen = true;
    }

    // ---------- Design (Farbverlauf) ----------

    private System.Windows.Threading.DispatcherTimer? _themeSaveTimer;

    private void ThemeSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        App.Settings.Theme.Enabled = ThemeSwitch.IsChecked == true;
        ThemeChanged(saveNow: true);
    }

    private void ThemeSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsLoaded)
        {
            return;
        }

        App.Settings.Theme.Angle = Math.Round(ThemeAngleSlider.Value);
        App.Settings.Theme.Strength = Math.Round(ThemeStrengthSlider.Value, 2);
        ThemeChanged(saveNow: false);
    }

    /// <summary>Vorschau und Fenster sofort anpassen; beim Ziehen am Regler erst kurz danach speichern.</summary>
    private void ThemeChanged(bool saveNow)
    {
        ShowTheme();
        (Window.GetWindow(this) as MainWindow)?.ApplyTheme();
        _themeSaveTimer?.Stop();
        if (saveNow)
        {
            App.SaveSettings();
            return;
        }

        _themeSaveTimer ??= CreateThemeSaveTimer();
        _themeSaveTimer.Start();
    }

    private System.Windows.Threading.DispatcherTimer CreateThemeSaveTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            App.SaveSettings();
        };
        return timer;
    }

    /// <summary>Auswahl der Akzentfarbe: passend zum Design, Windows-Farbe oder eine feste/eigene Farbe.</summary>
    private void ShowAccent()
    {
        var current = App.Settings.AccentColor?.Trim() ?? AccentColors.Auto;
        var isWindows = string.Equals(current, AccentColors.Windows, StringComparison.OrdinalIgnoreCase);
        var isOwn = AppSettings.IsHexColor(current);
        var isAuto = !isWindows && !isOwn;

        AccentModeList.Children.Clear();
        AccentModeList.Children.Add(AccentChip("Passend zum Design", isAuto, AccentColors.Auto,
            App.Settings.Theme.Enabled ? "Knöpfe in der kräftigsten Farbe deines Designs, Ränder mit seinem Farbverlauf" : "Ohne eigenes Design wird die Windows-Farbe genommen"));
        AccentModeList.Children.Add(AccentChip("Windows-Farbe", isWindows, AccentColors.Windows, "Akzentfarbe aus den Windows-Einstellungen"));

        AccentColorList.Children.Clear();
        var choices = App.Settings.AccentChoiceList();
        foreach (var hex in choices)
        {
            AccentColorList.Children.Add(AccentSwatch(hex, isOwn && string.Equals(hex, current, StringComparison.OrdinalIgnoreCase)));
        }

        // Gewählte Farbe, die (nicht mehr) in der Auswahl ist, trotzdem zeigen
        if (isOwn && !choices.Contains(current, StringComparer.OrdinalIgnoreCase))
        {
            AccentColorList.Children.Add(AccentSwatch(current.ToUpperInvariant(), true));
        }

        var custom = new Button
        {
            Height = 36,
            Margin = new Thickness(4, 0, 0, 8),
            Content = "+ Farbe",
            Style = (Style)FindResource("ChipButtonAdd"),
            ToolTip = "Eigene Akzentfarbe im Farbkreis aussuchen. Sie bleibt in der Auswahl gespeichert.",
        };
        custom.Click += (_, _) =>
        {
            var before = App.Settings.AccentColor;
            var start = AppSettings.IsHexColor(before) ? before : AccentColors.PaletteOf(AccentColors.Stops(App.Settings, "#3DA5FF")).Main.Primary;
            var picked = (string?)null;
            OpenColorWheel(
                custom,
                start,
                hex =>
                {
                    picked = hex;
                    App.Settings.AccentColor = hex;
                    QueueAccent();
                },
                () =>
                {
                    if (picked != null)
                    {
                        // Neue Farbe bleibt in der Auswahl und ist gleich gewählt
                        App.Settings.AddAccentChoice(picked);
                        App.ApplyAccent();
                        App.SaveSettings();
                    }

                    ShowAccent();
                });
        };
        AccentColorList.Children.Add(custom);

        // Standardfarben zurückholen, wenn die Auswahl verändert wurde
        if (App.Settings.AccentChoices != null && !choices.SequenceEqual(AccentColors.Choices, StringComparer.OrdinalIgnoreCase))
        {
            var reset = new Button
            {
                Height = 36,
                Margin = new Thickness(4, 0, 0, 8),
                Content = "Standardfarben",
                Style = (Style)FindResource("ChipButton"),
                ToolTip = "Auswahl auf die Standardfarben zurücksetzen (eigene Farben fallen weg)",
            };
            reset.Click += (_, _) =>
            {
                App.Settings.ResetAccentChoices();
                App.SaveSettings();
                ShowAccent();
            };
            AccentColorList.Children.Add(reset);
        }
    }

    private Button AccentChip(string text, bool active, string value, string tip)
    {
        var chip = new Button
        {
            Height = 32,
            Margin = new Thickness(0, 0, 8, 0),
            Content = text,
            ToolTip = tip,
            Style = (Style)FindResource(active ? "ChipButtonActive" : "ChipButton"),
        };
        chip.Click += (_, _) => SetAccent(value);
        return chip;
    }

    private Button AccentSwatch(string hex, bool selected)
    {
        var swatch = new Button
        {
            Width = 36,
            Height = 36,
            Margin = new Thickness(0, 0, 8, 8),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = $"{hex} (Rechtsklick: entfernen)",
            Template = RoundSwatchTemplate(ToBrush(hex), selected),
        };
        swatch.Click += (_, _) => SetAccent(hex);

        // Rechtsklick = aus der Auswahl entfernen (wie bei den Kategorien)
        var remove = new MenuItem
        {
            Header = "Farbe entfernen",
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Delete24 },
        };
        remove.Click += (_, _) =>
        {
            var wasCurrent = string.Equals(App.Settings.AccentColor?.Trim(), hex, StringComparison.OrdinalIgnoreCase);
            App.Settings.RemoveAccentChoice(hex);
            if (wasCurrent)
            {
                ThemeChanged(saveNow: true);
            }
            else
            {
                App.SaveSettings();
                ShowAccent();
            }
        };
        swatch.ContextMenu = new ContextMenu { Items = { remove } };
        return swatch;
    }

    private void SetAccent(string value)
    {
        if (string.Equals(App.Settings.AccentColor, value, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        App.Settings.AccentColor = value;
        ThemeChanged(saveNow: true);
    }

    /// <summary>Runder Farbknopf; gewählt = weißer Ring mit Abstand.</summary>
    private static ControlTemplate RoundSwatchTemplate(System.Windows.Media.Brush brush, bool selected)
    {
        var ring = new FrameworkElementFactory(typeof(Border));
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(18));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        ring.SetValue(Border.PaddingProperty, new Thickness(selected ? 3 : 0));
        ring.SetValue(Border.BorderBrushProperty, selected ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.Transparent);
        var dot = new FrameworkElementFactory(typeof(Border));
        dot.SetValue(Border.BackgroundProperty, brush);
        dot.SetValue(Border.CornerRadiusProperty, new CornerRadius(selected ? 13 : 16));
        ring.AppendChild(dot);
        return new ControlTemplate(typeof(Button)) { VisualTree = ring };
    }

    private void ShowTheme()
    {
        ShowAccent();
        var theme = App.Settings.Theme;
        ThemePanel.Visibility = theme.Enabled ? Visibility.Visible : Visibility.Collapsed;
        ThemePreview.Background = ThemeBrush.Create(theme);

        ThemePresetList.Children.Clear();
        foreach (var preset in ThemeSettings.Presets)
        {
            var button = new Button
            {
                Margin = new Thickness(0, 0, 8, 8),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = preset.Name,
                Template = PresetTemplate(ThemeBrush.Create(preset.Colors, preset.Angle), preset.Name),
            };
            button.Click += (_, _) =>
            {
                theme.Colors = preset.Colors.ToList();
                theme.Angle = preset.Angle;
                _loading = true;
                ThemeAngleSlider.Value = preset.Angle;
                _loading = false;
                ThemeChanged(saveNow: true);
            };
            ThemePresetList.Children.Add(button);
        }

        ThemeColorList.Children.Clear();
        var colors = theme.ValidColors().ToList();
        for (var i = 0; i < colors.Count; i++)
        {
            var index = i;
            var swatch = new Button
            {
                Width = 40,
                Height = 40,
                Margin = new Thickness(0, 0, 8, 8),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = colors[i],
                Template = SwatchTemplate(ToBrush(colors[i]), false),
            };
            swatch.Click += (_, _) => OpenThemeColorWheel(swatch, colors, index);
            ThemeColorList.Children.Add(swatch);
        }

        if (colors.Count < ThemeSettings.MaxColors)
        {
            var add = new Wpf.Ui.Controls.Button
            {
                Height = 40,
                Margin = new Thickness(0, 0, 8, 8),
                Content = "Farbe",
                Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Add24 },
                ToolTip = "Weitere Farbe zum Verlauf hinzufügen",
            };
            add.Click += (_, _) =>
            {
                // Neue Farbe anhängen und gleich im Farbkreis aussuchen lassen
                colors.Add(colors[^1]);
                theme.Colors = colors;
                ThemeChanged(saveNow: true);
                var swatches = ThemeColorList.Children.OfType<Button>().Where(b => b is not Wpf.Ui.Controls.Button).ToList();
                if (swatches.Count == colors.Count)
                {
                    var newColors = theme.ValidColors().ToList();
                    Dispatcher.BeginInvoke(
                        new Action(() => OpenThemeColorWheel(swatches[^1], newColors, newColors.Count - 1)),
                        System.Windows.Threading.DispatcherPriority.Loaded);
                }
            };
            ThemeColorList.Children.Add(add);
        }
    }

    /// <summary>Farbe des Verlaufs per Farbkreis ändern: Hintergrund ändert sich live, gespeichert wird beim Schließen.</summary>
    private void OpenThemeColorWheel(Button swatch, List<string> colors, int index)
    {
        var theme = App.Settings.Theme;
        Action? remove = null;
        if (colors.Count > ThemeSettings.MinColors)
        {
            remove = () =>
            {
                colors.RemoveAt(index);
                theme.Colors = colors;
            };
        }

        OpenColorWheel(
            swatch,
            colors[index],
            hex =>
            {
                colors[index] = hex;
                theme.Colors = colors;
                swatch.Template = SwatchTemplate(ToBrush(hex), false);
                swatch.ToolTip = hex;
                ThemePreview.Background = ThemeBrush.Create(theme);
                (Window.GetWindow(this) as MainWindow)?.ApplyTheme(updateAccent: false);
                QueueAccent();
            },
            () => ThemeChanged(saveNow: true),
            remove);
    }

    /// <summary>
    /// Farbkreis in einem kleinen Fenster unter <paramref name="anchor"/>. <paramref name="changed"/> kommt bei jeder Bewegung,
    /// <paramref name="closed"/> beim Schließen. Mit <paramref name="remove"/> gibt es darunter „Farbe entfernen“.
    /// </summary>
    private void OpenColorWheel(FrameworkElement anchor, string startHex, Action<string> changed, Action closed, Action? remove = null)
    {
        var wheel = new Editor.ColorWheel(Editor.OverlayVisuals.ParseColor(startHex));
        var content = new StackPanel();
        content.Children.Add(wheel);
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            VerticalOffset = 8,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.Fade,
            Child = new Border
            {
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xF5, 0x1D, 0x1A, 0x22)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Child = content,
            },
        };

        var removed = false;
        if (remove != null)
        {
            var removeButton = new Wpf.Ui.Controls.Button
            {
                Margin = new Thickness(0, 10, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = "Farbe entfernen",
                Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Delete24 },
            };
            removeButton.Click += (_, _) =>
            {
                removed = true;
                remove();
                popup.IsOpen = false;
            };
            content.Children.Add(removeButton);
        }

        wheel.ColorChanged += (_, c) =>
        {
            if (!removed)
            {
                changed(Editor.OverlayVisuals.ToHex(c));
            }
        };
        popup.Closed += (_, _) => closed();
        popup.IsOpen = true;
    }

    /// <summary>Akzentfarbe beim Ziehen im Farbkreis nur alle 150 ms neu setzen (das färbt das ganze Programm um).</summary>
    private void QueueAccent()
    {
        if (_accentTimer == null)
        {
            _accentTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _accentTimer.Tick += (_, _) =>
            {
                _accentTimer.Stop();
                App.ApplyAccent();
            };
        }

        if (!_accentTimer.IsEnabled)
        {
            _accentTimer.Start();
        }
    }

    private System.Windows.Threading.DispatcherTimer? _accentTimer;

    /// <summary>Vorlage: kleines Feld mit dem Verlauf und dem Namen darunter.</summary>
    private static ControlTemplate PresetTemplate(System.Windows.Media.Brush brush, string name)
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        var swatch = new FrameworkElementFactory(typeof(Border));
        swatch.SetValue(Border.BackgroundProperty, brush);
        swatch.SetValue(Border.WidthProperty, 96.0);
        swatch.SetValue(Border.HeightProperty, 40.0);
        swatch.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        swatch.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        swatch.SetValue(Border.BorderBrushProperty, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)));
        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetValue(TextBlock.TextProperty, name);
        label.SetValue(TextBlock.FontSizeProperty, 11.0);
        label.SetValue(TextBlock.MarginProperty, new Thickness(0, 3, 0, 0));
        label.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        panel.AppendChild(swatch);
        panel.AppendChild(label);
        return new ControlTemplate(typeof(Button)) { VisualTree = panel };
    }

    private static ControlTemplate SwatchTemplate(System.Windows.Media.Brush brush, bool selected)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, brush);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(selected ? 2 : 1));
        border.SetValue(
            Border.BorderBrushProperty,
            selected ? System.Windows.Media.Brushes.White : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)));
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private static System.Windows.Media.SolidColorBrush ToBrush(string hex)
    {
        var brush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    /// <summary>Eine Zeile in der Liste der Spur-Namen.</summary>
    public sealed class TrackNameRow
    {
        public TrackNameRow(int index, string name, string? color)
        {
            Index = index;
            Name = name;
            Color = color;
        }

        /// <summary>Spur ist beim Öffnen eines Clips an.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>An/aus wurde von Hand (oder vom OBS-Assistenten) festgelegt, sonst gilt die Regel „Mix aus, Rest an“.</summary>
        public bool EnabledChosen { get; set; }

        /// <summary>Eigene Farbe oder null (= Standardfarbe).</summary>
        public string? Color { get; set; }

        public string CurrentColor => Color ?? AppSettings.DefaultTrackColor(Index);

        public System.Windows.Media.Brush ColorBrush => ToBrush(CurrentColor);

        public int Index { get; }

        public string Name { get; set; }

        public bool IsLast { get; set; }

        public string Label => $"Spur {Index + 1}";

        public string Placeholder => Index == 0 ? "z.B. Alles" : $"Spur {Index + 1}";

        public Visibility RemoveVisibility => IsLast ? Visibility.Visible : Visibility.Hidden;
    }

    // ---------- OBS ----------

    private System.Windows.Threading.DispatcherTimer? _obsTimer;
    private bool? _obsWasRunning;
    private bool _obsConfigured;
    private bool _obsFilling;

    /// <summary>Stand von OBS anzeigen: gefunden? eingerichtet? Was wurde gewählt? Start-Optionen, Clip-Ton.</summary>
    private void ShowObs()
    {
        var obs = ObsInstall.Find();
        var root = ObsConfigWriter.DefaultConfigRoot;
        var saved = App.Settings.ObsSetup;
        // Was in OBS wirklich steht (Clippy-Profil oder eingelesenes eigenes), Namen und Start-Optionen aus Clippys Einstellungen
        var setup = ObsConfigReader.Read(root, saved);
        var configured = setup is not null;
        _obsConfigured = configured;
        if (setup is not null)
        {
            if (setup.MonitorId is not null && setup.MonitorName is null)
            {
                setup = setup with { MonitorName = ObsInstall.Monitors().FirstOrDefault(m => m.Id == setup.MonitorId)?.Name };
            }

            if (setup.MicrophoneId is not null && setup.MicrophoneName is null)
            {
                setup = setup with { MicrophoneName = ObsInstall.Microphones().FirstOrDefault(m => m.Id == setup.MicrophoneId)?.Name };
            }

            if (saved is null && obs is not null)
            {
                // Ältere Einrichtung ohne gemerkte Start-Optionen: so, wie es gerade ist
                var task = ObsInstall.TaskExists();
                setup = setup with
                {
                    AutostartWithWindows = ObsInstall.IsAutostartEnabled || task,
                    StartInTray = ObsConfigWriter.IsTrayEnabled(root, obs.MajorVersion),
                    RunAsAdmin = task,
                };
            }
        }

        ObsStatusText.Text = obs is null
            ? "OBS ist auf diesem PC nicht installiert."
            : !configured
                ? $"OBS Studio {obs.VersionText} gefunden, noch nicht von Clippy eingerichtet."
                : setup!.IsImported
                    ? $"OBS Studio {obs.VersionText}, dein eigenes Profil ist eingelesen. So ist OBS gerade eingestellt:"
                    : $"OBS Studio {obs.VersionText}, Profil „Clippy“. So ist OBS gerade eingestellt:";
        ObsSetupButton.Content = !configured ? "OBS einrichten …" : setup!.IsImported ? "Neu mit Clippy einrichten …" : "Einrichtung ändern …";

        ObsSummaryGrid.Children.Clear();
        ObsSummaryGrid.RowDefinitions.Clear();
        if (setup is not null)
        {
            var row = 0;
            foreach (var (label, value) in ObsSetupPlan.Summary(setup))
            {
                ObsSummaryGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var l = new TextBlock { Text = label, Opacity = 0.65, Margin = new Thickness(0, 3, 16, 3) };
                var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
                Grid.SetRow(l, row);
                Grid.SetRow(v, row);
                Grid.SetColumn(v, 1);
                ObsSummaryGrid.Children.Add(l);
                ObsSummaryGrid.Children.Add(v);
                row++;
            }
        }

        _obsFilling = true;
        var start = setup ?? saved;
        ObsAutostartSwitch.IsChecked = start?.AutostartWithWindows ?? ObsInstall.IsAutostartEnabled;
        ObsTraySwitch.IsChecked = start?.StartInTray ?? (obs is not null && ObsConfigWriter.IsTrayEnabled(root, obs.MajorVersion));
        ObsAdminSwitch.IsChecked = start?.RunAsAdmin ?? false;
        ObsReplaySwitch.IsChecked = start?.StartReplayBuffer ?? true;
        ObsScripts.Sync(Path.Combine(App.AppDirectory, "obs"), ObsScripts.DefaultTarget);
        var sound = setup?.ClipSound ?? ObsScripts.ClipSound(ObsScripts.DefaultTarget);
        var sounds = ClipSounds.List(sound);
        ObsSoundCombo.ItemsSource = sounds;
        ObsSoundCombo.SelectedItem = sounds.FirstOrDefault(c => ClipSounds.SamePath(c.Path, sound)) ?? sounds[0];
        _obsFilling = false;

        _obsWasRunning = null;
        UpdateObsRunning(obs);
        if (_obsTimer is null)
        {
            _obsTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _obsTimer.Tick += (_, _) =>
            {
                if (!IsVisible)
                {
                    _obsTimer.Stop();
                    ClipSounds.Stop();
                    return;
                }

                if (SecObs.Visibility == Visibility.Visible)
                {
                    UpdateObsRunning(ObsInstall.Find());
                }
            };
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    _obsTimer.Start();
                }
            };
        }

        _obsTimer.Start();
    }

    /// <summary>Ändern geht nur, wenn OBS zu ist (OBS schreibt seine Einstellungen beim Beenden zurück).</summary>
    private void UpdateObsRunning(ObsInstall? obs)
    {
        var running = obs is not null && ObsInstall.IsRunning();
        if (_obsWasRunning == running)
        {
            return;
        }

        _obsWasRunning = running;
        var canChange = obs is not null && !running;
        ObsRunningBox.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ObsSetupButton.IsEnabled = obs is not null;
        ObsAutostartSwitch.IsEnabled = canChange;
        ObsTraySwitch.IsEnabled = canChange;
        ObsAdminSwitch.IsEnabled = canChange;
        ObsReplaySwitch.IsEnabled = canChange;
        ObsSoundCombo.IsEnabled = canChange && _obsConfigured;
        ObsImportButton.IsEnabled = canChange;
    }

    private void ObsSetup_Click(object sender, RoutedEventArgs e)
    {
        ClipSounds.Stop();
        var window = new ObsSetupWindow { Owner = Window.GetWindow(this) };
        window.ShowDialog();
        if (window.Applied)
        {
            Refresh();
        }
        else
        {
            ShowObs();
        }
    }

    /// <summary>Eigenes Profil + eigene Szenensammlung aus OBS übernehmen, statt Clippys Profil anzulegen.</summary>
    private async void ObsImport_Click(object sender, RoutedEventArgs e)
    {
        var root = ObsConfigWriter.DefaultConfigRoot;
        var profiles = ObsConfigReader.ListProfiles(root);
        var collections = ObsConfigReader.ListSceneCollections(root);
        if (profiles.Count == 0 || collections.Count == 0)
        {
            await new Wpf.Ui.Controls.MessageBox
            {
                Title = "Aus OBS einlesen",
                Content = "In OBS wurde kein Profil oder keine Szenensammlung gefunden. Starte OBS einmal, oder lass Clippy OBS einrichten.",
                CloseButtonText = "OK",
            }.ShowDialogAsync();
            return;
        }

        // Vorauswahl: was gerade gemerkt ist, sonst was OBS gerade benutzt
        var saved = App.Settings.ObsSetup;
        var (curProfile, curScenes) = ObsConfigReader.CurrentSelection(root);
        var profileId = saved?.IsImported == true ? saved.ProfileDir : curProfile;
        var scenesId = saved?.IsImported == true ? saved.SceneCollectionFile : curScenes;

        var panel = new StackPanel { Width = 380 };
        panel.Children.Add(new TextBlock
        {
            Text = "Clippy liest deine Einstellungen aus OBS und zeigt sie hier an. Die Spur-Namen kommen in Clippys Tonspuren, der Aufnahme-Ordner in die Clip-Ordner. In OBS selbst ändert sich nichts.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Thickness(0, 0, 0, 14),
        });
        panel.Children.Add(new TextBlock { Text = "Profil", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var profileCombo = new ComboBox { ItemsSource = profiles, Margin = new Thickness(0, 0, 0, 12) };
        profileCombo.SelectedItem = profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.Name, profileId, StringComparison.OrdinalIgnoreCase)) ?? profiles[0];
        panel.Children.Add(profileCombo);
        panel.Children.Add(new TextBlock { Text = "Szenensammlung", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var scenesCombo = new ComboBox { ItemsSource = collections };
        scenesCombo.SelectedItem = collections.FirstOrDefault(c => string.Equals(c.Id, scenesId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.Name, scenesId, StringComparison.OrdinalIgnoreCase)) ?? collections[0];
        panel.Children.Add(scenesCombo);

        var result = await new Wpf.Ui.Controls.MessageBox
        {
            Title = "Aus OBS einlesen",
            Content = panel,
            PrimaryButtonText = "Einlesen",
            CloseButtonText = "Abbrechen",
        }.ShowDialogAsync();
        if (result != Wpf.Ui.Controls.MessageBoxResult.Primary
            || profileCombo.SelectedItem is not ObsConfigReader.Entry profile
            || scenesCombo.SelectedItem is not ObsConfigReader.Entry scenes)
        {
            return;
        }

        try
        {
            var obs = ObsInstall.Find();
            var start = saved ?? new ObsSetupOptions
            {
                ObsMajorVersion = obs?.MajorVersion ?? 31,
                AutostartWithWindows = ObsInstall.IsAutostartEnabled || ObsInstall.TaskExists(),
                StartInTray = obs is not null && ObsConfigWriter.IsTrayEnabled(root, obs.MajorVersion),
                RunAsAdmin = ObsInstall.TaskExists(),
            };
            var imported = ObsConfigReader.Import(root, profile.Id, scenes.Id, start);
            if (imported is null)
            {
                return;
            }

            if (imported.ImportedTracks is { Count: > 0 } tracks)
            {
                ObsSetupPlan.ApplyToClippy(App.Settings, tracks, imported.ClipFolder);
            }
            else if (!string.IsNullOrWhiteSpace(imported.ClipFolder))
            {
                App.Settings.AddClipFolder(imported.ClipFolder);
            }

            App.Settings.ObsSetup = imported;
            App.SaveSettings();
            Log.Info($"OBS eingelesen: Profil {profile.Id}, Szenen {scenes.Id}");
            Refresh();
        }
        catch (Exception ex)
        {
            Log.Error("OBS einlesen", ex);
        }
    }

    private void ObsScripts_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ObsScripts.Sync(Path.Combine(App.AppDirectory, "obs"), ObsScripts.DefaultTarget);
            Directory.CreateDirectory(ObsScripts.DefaultTarget);
            Process.Start(new ProcessStartInfo(ObsScripts.DefaultTarget) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Skript-Ordner öffnen", ex);
        }
    }

    /// <summary>Einer der Start-Schalter wurde umgelegt: alle vier zusammen anwenden.</summary>
    private void ObsStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _obsFilling)
        {
            return;
        }

        var obs = ObsInstall.Find();
        if (obs is null)
        {
            return;
        }

        var before = App.Settings.ObsSetup
            ?? ObsConfigReader.Read(ObsConfigWriter.DefaultConfigRoot, new ObsSetupOptions { ObsMajorVersion = obs.MajorVersion })
            ?? new ObsSetupOptions { ObsMajorVersion = obs.MajorVersion };
        if (ObsInstall.IsRunning())
        {
            ShowObs();
            return;
        }

        var options = before with
        {
            AutostartWithWindows = ObsAutostartSwitch.IsChecked == true,
            StartInTray = ObsTraySwitch.IsChecked == true,
            RunAsAdmin = ObsAdminSwitch.IsChecked == true,
            StartReplayBuffer = ObsReplaySwitch.IsChecked == true,
        };

        try
        {
            var problem = obs.ApplyStartOptions(options);
            if (problem is not null && options.RunAsAdmin)
            {
                // Admin-Aufgabe ging nicht: Schalter zurück, ohne Admin weiter
                options = options with { RunAsAdmin = false };
                obs.ApplyStartOptions(options);
                _obsFilling = true;
                ObsAdminSwitch.IsChecked = false;
                _obsFilling = false;
            }
            else if (problem is not null)
            {
                // Admin-Aufgabe ist noch da: Schalter zeigt wieder, was wirklich gilt
                options = options with { RunAsAdmin = true };
                _obsFilling = true;
                ObsAdminSwitch.IsChecked = true;
                _obsFilling = false;
            }

            App.Settings.ObsSetup = options;
            App.SaveSettings();
            ObsStartHint.Text = problem ?? "";
            ObsStartHint.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            Log.Error("OBS-Start ändern", ex);
            ObsStartHint.Text = "Das ließ sich nicht ändern: " + ex.Message;
            ObsStartHint.Visibility = Visibility.Visible;
        }
    }

    private void ObsSound_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _obsFilling || ObsSoundCombo.SelectedItem is not ClipSoundChoice choice)
        {
            return;
        }

        var path = choice.Path;
        if (path is null)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "WAV-Dateien (*.wav)|*.wav", Title = "Eigenen Clip-Ton wählen" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            {
                ShowObs();
                return;
            }

            path = dialog.FileName;
        }

        if (ObsInstall.IsRunning())
        {
            ShowObs();
            return;
        }

        try
        {
            ObsConfigWriter.SetScriptSetting(ObsConfigWriter.DefaultConfigRoot, "clip-ton.lua", "sound", path.Replace('\\', '/'),
                App.Settings.ObsSetup?.SceneCollectionFile, ObsScripts.DefaultTarget);
            if (App.Settings.ObsSetup is { } setup)
            {
                App.Settings.ObsSetup = setup with { ClipSound = path };
                App.SaveSettings();
            }

            ShowObs();

            ClipSounds.Play(path);
        }
        catch (Exception ex)
        {
            Log.Error("Clip-Ton ändern", ex);
        }
    }

    private void ObsSoundPlay_Click(object sender, RoutedEventArgs e)
        => ClipSounds.Play((ObsSoundCombo.SelectedItem as ClipSoundChoice)?.Path);
}
