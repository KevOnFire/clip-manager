using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using ClipManager.Core;
using ClipManager.Core.Discord;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Library;
using ClipManager.Core.Media;
using ClipManager.Core.Settings;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace ClipManager.Editor;

/// <summary>
/// Export-Dialog: Ziel wählen, exportieren, Ergebnis rausziehen/kopieren. Der Export liegt erst nur
/// zwischengespeichert; gespeichert wird erst auf Wunsch (Original ersetzen, Kopie, Speichern unter).
/// </summary>
public partial class ExportWindow : FluentWindow
{
    private readonly ClipFile _clip;
    private readonly EditTimeline _timeline;
    private readonly EditorView? _editor;
    private readonly IReadOnlyList<TimeRange> _ranges;
    private readonly IReadOnlyList<TrackEdit> _audio;
    private readonly TimeSpan _outputDuration;

    // Zeitlupe/Zeitraffer
    private readonly IReadOnlyList<SpeedRange> _speeds;
    private string? _savedPath;
    private MediaInfo? _info;
    private VideoEncoder _encoder = VideoEncoder.Cpu;
    private CancellationTokenSource? _cts;
    private string? _outputPath;
    private Point _dragStart;

    private readonly bool _quickReplace;

    /// <param name="quickReplace">Schnellspeichern: sofort in voller Qualität exportieren und das Original ohne Nachfrage ersetzen.</param>
    private readonly bool _saveMode;

    /// <param name="editor">Editor, in dem der Clip offen ist (null = direkt aus der Bibliothek).</param>
    /// <param name="discord">Fenster „In Discord senden“: Channel wählen, exportieren und hochladen in einem Schritt.</param>
    /// <param name="sendTo">Channel, an den ohne weitere Nachfrage gleich gesendet wird.</param>
    /// <param name="linkHours">Fenster „Link erstellen“: in voller Qualität fertig machen, hochladen, so viele Stunden gültig (0 = für immer).</param>
    public ExportWindow(
        ClipFile clip,
        MediaInfo? info,
        EditTimeline timeline,
        bool saveMode,
        EditorView? editor,
        bool quickReplace = false,
        bool discord = false,
        DiscordChannel? sendTo = null,
        int? linkHours = null)
    {
        InitializeComponent();
        _clip = clip;
        _info = info;
        _timeline = timeline;
        _editor = editor;
        _ranges = timeline.KeptRanges;
        _saveMode = saveMode;
        _audio = timeline.AudibleTracks.ToList();
        _speeds = timeline.Speeds;
        _outputDuration = timeline.OutputDuration;

        var s = App.Settings;
        TargetCombo.ItemsSource = new[]
        {
            new TargetItem(DiscordTier.Free, Tr($"Discord ohne Nitro (max. {s.LimitFor(DiscordTier.Free)} MB)",
                $"Discord without Nitro (max. {s.LimitFor(DiscordTier.Free)} MB)")),
            new TargetItem(DiscordTier.NitroBasic, $"Discord Nitro Basic (max. {s.LimitFor(DiscordTier.NitroBasic)} MB)"),
            new TargetItem(DiscordTier.Nitro, $"Discord Nitro (max. {s.LimitFor(DiscordTier.Nitro)} MB)"),
            new TargetItem(null, Tr("Volle Qualität als Kopie (ohne Größenlimit)", "Full quality as a copy (no size limit)")),
        };
        TargetCombo.DisplayMemberPath = nameof(TargetItem.Label);
        TargetCombo.SelectedIndex = saveMode ? 3 : s.ExportTargetIndex();
        if (saveMode)
        {
            Title = Tr("Speichern", "Save");
            StartButton.Content = Tr("Fertig machen", "Get it ready");
        }

        _discord = discord;
        if (discord)
        {
            Title = Bar.Title = Tr("In Discord senden", "Send to Discord");
            TargetLabel.Visibility = Visibility.Collapsed;
            TargetCombo.Visibility = Visibility.Collapsed;
            SetupSend.Visibility = Visibility.Visible;
            StartButton.Icon = new SymbolIcon(SymbolRegular.Send24);
            if (sendTo != null)
            {
                SetupSend.Select(sendTo);
            }
        }

        SentCloseButton.Visibility = SentMoreButton.Visibility = discord ? Visibility.Visible : Visibility.Collapsed;
        ReplaceButton.Visibility = editor != null ? Visibility.Visible : Visibility.Collapsed;
        SetupSend.SelectionChanged += (_, _) => UpdatePlan();
        DoneSend.SelectionChanged += (_, _) => UpdateSendButton();
        UpdateSendButton();

        _linkOnly = linkHours != null;
        SetupLink(linkHours);

        _quickReplace = quickReplace;
        if (quickReplace)
        {
            Title = Tr("Schnellspeichern", "Quick save");
        }

        // Das Fenster wächst und schrumpft mit jedem Schritt: Mitte beibehalten, sonst ragt „Fertig!“ unten aus dem Bildschirm.
        SizeChanged += (_, e) =>
        {
            if (IsLoaded && e.HeightChanged && e.PreviousSize.Height > 0)
            {
                // Auf einem Monitor über dem Hauptmonitor ist Top negativ, dort nicht auf 0 springen.
                Top = Math.Max(Math.Min(0, Top), Top - ((e.NewSize.Height - e.PreviousSize.Height) / 2));
            }
        };
        Loaded += async (_, _) =>
        {
            await PrepareAsync();
            if (_closing)
            {
                return;
            }

            if (_quickReplace && StartButton.IsEnabled)
            {
                await RunExportAsync();
            }
            else if (sendTo != null && _prepared)
            {
                await ExportAndSendAsync(SetupSend);
            }
            else if (_linkOnly)
            {
                if (_prepared)
                {
                    LinkPanel.Start();
                }
                else
                {
                    LinkPanel.ShowChoose(PlanText.Text);
                }
            }
        };
        // Sonst hält FFmpeg den Clip noch fest und man kann ihn nicht gleich löschen
        Closed += (_, _) => _progressClipCts.Cancel();
        Closing += (_, e) =>
        {
            if (_replacing)
            {
                // Das Original wird gerade ausgetauscht: erst fertig werden, sonst bleibt eine halbe Datei zurück.
                e.Cancel = true;
                return;
            }

            _closing = true;
            StopPreview();
            if (_cts != null)
            {
                _cts.Cancel();
            }
        };
    }

    /// <summary>Das Original wird gerade ausgetauscht, das Fenster bleibt so lange offen.</summary>
    private bool _replacing;

    /// <summary>
    /// True, wenn das Original ersetzt wurde (oder es versucht wurde: der Editor hat den Clip dann losgelassen und ist
    /// nicht mehr nutzbar). Der Editor schließt sich dann.
    /// </summary>
    public bool OriginalReplaced { get; private set; }

    private double? LimitMb => _discord ? SetupSend.Selected?.ExportLimitMb ?? DiscordChannel.NormalLimitMb
        : TargetCombo.SelectedItem is TargetItem { Tier: { } tier } ? App.Settings.LimitFor(tier) : null;

    private async Task PrepareAsync()
    {
        var ffmpeg = App.LocateFfmpeg();
        if (ffmpeg == null)
        {
            PlanText.Text = Tr("FFmpeg wurde nicht gefunden. Ohne FFmpeg kann nicht exportiert werden (siehe Einstellungen).",
                "FFmpeg was not found. You can't export without FFmpeg (see Settings).");
            return;
        }

        PlanDetailText.Text = Tr("Prüfe Clip und Grafikkarte …", "Checking clip and graphics card …");
        try
        {
            if (_info == null && ffmpeg.Ffprobe != null)
            {
                _info = await new MediaInfoReader(App.ProcessRunner).ReadAsync(ffmpeg.Ffprobe, _clip.Path);
            }

            var status = await App.GetFfmpegStatusAsync();
            _encoder = status.Nvidia == GpuEncoderState.Available ? VideoEncoder.Nvidia
                : status.Amd == GpuEncoderState.Available ? VideoEncoder.Amd
                : VideoEncoder.Cpu;
        }
        catch (Exception ex)
        {
            Log.Error("Export-Vorbereitung fehlgeschlagen", ex);
        }

        _prepared = true;
        StartButton.IsEnabled = true;
        UpdatePlan();
    }

    private void TargetCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdatePlan();

    private void UpdatePlan()
    {
        if (_discord)
        {
            StartButton.IsEnabled = _prepared && SetupSend.Selected != null;
            StartButton.Content = SendLabel(SetupSend.Selected);
        }

        if (!IsLoaded || !_prepared)
        {
            return;
        }

        var height = _info?.Height ?? 1080;
        var fps = _info?.Fps ?? 60;
        var plan = LimitMb is { } limit
            ? ExportPlanner.Plan(limit, _outputDuration, height, fps)
            : Exporter.FullQualityPlan(height, fps);
        var estimateMb = (plan.VideoKbps + plan.AudioKbps) * _outputDuration.TotalSeconds / 8192;

        PlanText.Text = Tr($"Länge {TimeText.Format(_outputDuration)} · {plan.Height}p{Math.Round(plan.Fps)} · ca. {estimateMb.ToString("0.0", Translation.Culture)} MB",
            $"Length {TimeText.Format(_outputDuration)} · {plan.Height}p{Math.Round(plan.Fps)} · approx. {estimateMb.ToString("0.0", Translation.Culture)} MB");
        var encoder = _encoder switch
        {
            VideoEncoder.Nvidia => Tr("NVIDIA-Grafikkarte", "NVIDIA graphics card"),
            VideoEncoder.Amd => Tr("AMD-Grafikkarte", "AMD graphics card"),
            _ => Tr("Prozessor (langsamer)", "Processor (slower)"),
        };
        var trackText = _audio.Count == 0
            ? Tr("ohne Ton", "no audio")
            : Tr("Ton: ", "Audio: ") + string.Join(", ", _audio.Select(t => App.Settings.TrackName(t.Index, _info?.AudioTracks.ElementAtOrDefault(t.Index)?.Title, _timeline.Tracks.Count)));
        var soundCount = SoundLayers().Count;
        if (soundCount > 0)
        {
            trackText += soundCount == 1 ? " + 1 Sound" : $" + {soundCount} Sounds";
        }

        if (UsesEffects && _audio.Count > 0)
        {
            trackText += Tr(" · mit VST-Plugins", " · with VST plugins");
        }

        PlanDetailText.Text = Tr($"{plan.Describe()} · {trackText} · Kodiert mit {encoder}",
            $"{plan.Describe()} · {trackText} · Encoded with {encoder}");

        WarningText.Visibility = plan.TooLongWarning ? Visibility.Visible : Visibility.Collapsed;
        WarningText.Text = Tr("Der Clip ist für dieses Limit ziemlich lang, die Qualität wird schlecht. Kürzer schneiden hilft.",
            "The clip is quite long for this limit, the quality will be poor. Cutting it shorter helps.");
    }

    private bool UsesEffects => App.Settings.VstPlugins && _timeline.HasActiveEffects;

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_discord)
        {
            await ExportAndSendAsync(SetupSend);
        }
        else
        {
            await RunExportAsync();
        }
    }

    private bool _progressClipShown;
    private readonly CancellationTokenSource _progressClipCts = new();

    /// <summary>Filmstreifen und Ton-Balken des Clips in den Ladebalken (nur Zierde, darf fehlen).</summary>
    private async Task ShowClipInProgressAsync(string ffmpeg)
    {
        if (_progressClipShown)
        {
            return;
        }

        _progressClipShown = true;
        try
        {
            // Tonspuren nur, wenn der Editor sie schon ausgelesen hat: der Export soll nicht warten.
            var wav = _audio.Select(a => App.AudioTracks.PathFor(_clip, a.Index)).FirstOrDefault(File.Exists);
            if (wav != null)
            {
                ProgressBarControl.SetClip(null, await Task.Run(() => Waveform.ReadPeaks(wav, 240)));
            }

            var strip = await App.Filmstrips.GetOrCreateAsync(ffmpeg, _clip, _timeline.Duration, _progressClipCts.Token);
            ProgressBarControl.SetClip(await Task.Run(() => ClipProgressBar.LoadStrip(strip)), null);
        }
        catch (OperationCanceledException)
        {
            // Fenster zu
        }
        catch (Exception ex)
        {
            Log.Error("Vorschau im Ladebalken", ex);
        }
    }

    /// <param name="sendLimitMb">Export fürs direkte Senden mit diesem Limit: klappt er, wird nicht erst „Fertig!“ gezeigt.</param>
    /// <param name="extra">Zusätzliche Fassung nur für einen Link: <paramref name="sendLimitMb"/> gilt genau so, null = volle Qualität.</param>
    /// <returns>True, wenn der Clip fertig ist und ins Limit passt.</returns>
    private async Task<bool> RunExportAsync(double? sendLimitMb = null, bool extra = false)
    {
        var ffmpeg = App.LocateFfmpeg();
        if (ffmpeg == null)
        {
            return false;
        }

        var limit = extra ? sendLimitMb : sendLimitMb ?? LimitMb;
        var sending = extra || sendLimitMb != null;

        // Ziel für den nächsten Export merken (nur beim Exportieren; Speichern/Schnellspeichern ist immer volle Qualität).
        if (!_discord && !sending && !_saveMode && !_quickReplace && TargetCombo.SelectedItem is TargetItem chosen)
        {
            App.Settings.RememberExportTarget(chosen.Tier);
            App.SaveSettings();
        }

        string output;
        try
        {
            Directory.CreateDirectory(App.ExportTempFolder);
            output = ExportCommand.OutputPath(App.ExportTempFolder, _clip.Path, limit == null ? Tr("Schnitt", "Cut") : "Discord");
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(Tr($"Zielordner nicht nutzbar: {ex.Message}", $"Target folder can't be used: {ex.Message}"));
            return false;
        }

        // Schon ein fertiger Clip da (fürs Senden kleiner machen): bei Fehlern zurück zu dem, sonst zu den Einstellungen.
        FrameworkElement back = _outputPath != null ? DonePanel : SetupPanel;
        StopPreview();
        SetupPanel.Visibility = DonePanel.Visibility = SentPanel.Visibility = LinkHost.Visibility = Visibility.Collapsed;
        ProgressBarControl.Value = 0;
        ProgressPanel.Visibility = Visibility.Visible;
        _ = ShowClipInProgressAsync(ffmpeg.Ffmpeg);
        _cts = new CancellationTokenSource();
        var progress = new Progress<ExportProgress>(p =>
        {
            ProgressBarControl.Value = p.Fraction;
            ProgressText.Text = p.Text;
        });

        // Objekte (Boxen, Text, Unschärfe …) in Originalgröße als Bilder zeichnen, FFmpeg legt sie drüber.
        IReadOnlyList<OverlayLayer>? layers = null;
        string? layerFolder = null;
        // Zeichen-Werkzeuge vorerst aus: gespeicherte Objekte nicht mit exportieren.
        if (Features.Overlays && _timeline.Overlays.Any(o => o.IsVisual))
        {
            try
            {
                var width = _info is { Width: > 0 } ? _info.Width : 1920;
                var height = _info is { Height: > 0 } ? _info.Height : 1080;
                layerFolder = Path.Combine(App.ExportTempFolder, "objekte-" + Guid.NewGuid().ToString("N")[..8]);
                layers = OverlayVisuals.RenderLayers(_timeline.Overlays.Where(o => o.IsVisual), width, height, layerFolder);
            }
            catch (Exception ex)
            {
                Log.Error("Objekte konnten nicht für den Export gezeichnet werden", ex);
                await Dialogs.ErrorAsync(Tr($"Die Objekte im Video konnten nicht vorbereitet werden: {ex.Message}",
                    $"The objects in the video couldn't be prepared: {ex.Message}"));
                ShowAgain();
                return false;
            }
        }

        // VST-Plugins: Ton erst selbst mit den Plugins mischen (wie in der Vorschau), FFmpeg nimmt dann diese WAV.
        string? premix = null;
        if (UsesEffects && _audio.Count > 0)
        {
            try
            {
                ProgressText.Text = Tr("Plugins rechnen den Ton …", "Plugins are processing the audio …");
                var mixProgress = new Progress<double>(f =>
                {
                    ProgressBarControl.Value = f;
                    ProgressText.Text = Tr($"Plugins rechnen den Ton … {Math.Round(f * 100)} %",
                        $"Plugins are processing the audio … {Math.Round(f * 100)}%");
                });
                _editor?.CaptureEffectStates();
                premix = await EditorView.RenderEffectsMixAsync(_clip, _timeline, _ranges[0].Start, _ranges[^1].End, mixProgress, _cts.Token);
                if (premix == null)
                {
                    throw new InvalidOperationException(Tr("Die Tonspuren konnten nicht geholt werden.", "The audio tracks couldn't be extracted."));
                }
            }
            catch (Exception ex)
            {
                DeleteLayerFolder(layerFolder);
                _cts = null;
                ShowAgain();
                if (ex is not OperationCanceledException)
                {
                    Log.Error("Ton mit Plugins konnte nicht gerechnet werden", ex);
                    await Dialogs.ErrorAsync(Tr($"Der Ton mit den VST-Plugins konnte nicht gerechnet werden.\n\n{Shorten(ex.Message)}",
                        $"The audio with the VST plugins couldn't be processed.\n\n{Shorten(ex.Message)}"));
                }

                return false;
            }
        }

        var request = new ExportRequest(
            ffmpeg.Ffmpeg,
            _clip.Path,
            output,
            _ranges,
            Features.Overlays ? OverlaySounds.WithClipDucking(_audio, _timeline.Overlays) : _audio,
            _info?.Height ?? 1080,
            _info?.Fps ?? 60,
            _encoder,
            limit,
            layers,
            _timeline.Zooms.Select(z => z.Clone()).ToList(),
            _info?.Width ?? 0,
            _speeds,
            SoundLayers(), // mit Plugins (premix) nimmt ExportCommand nur die, die noch nicht im fertigen Mix stecken
            premix);

        ExportResult result;
        try
        {
            result = await Task.Run(() => new Exporter().RunAsync(request, progress, _cts.Token));
            if (!result.Success && result.OutputPath == null && _encoder != VideoEncoder.Cpu)
            {
                // Grafikkarte hat gestreikt: einmal mit dem Prozessor probieren.
                Log.Info("GPU-Export fehlgeschlagen, versuche CPU");
                _encoder = VideoEncoder.Cpu;
                ProgressText.Text = Tr("Grafikkarte klappt nicht, versuche es mit dem Prozessor …",
                    "The graphics card didn't work, trying the processor …");
                result = await Task.Run(() => new Exporter().RunAsync(request with { Encoder = VideoEncoder.Cpu }, progress, _cts.Token));
            }
        }
        catch (OperationCanceledException)
        {
            DeleteLayerFolder(layerFolder);
            DeleteFile(premix);
            _cts = null;
            ShowAgain();
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("Export fehlgeschlagen", ex);
            result = new ExportResult(false, null, 0, null, ex.Message, 0);
        }

        _cts = null;
        DeleteLayerFolder(layerFolder);
        DeleteFile(premix);
        if (result.OutputPath == null)
        {
            ShowAgain();
            await Dialogs.ErrorAsync(Tr($"Export fehlgeschlagen.\n\n{Shorten(result.Error)}", $"Export failed.\n\n{Shorten(result.Error)}"));
            return false;
        }

        ProgressPanel.Visibility = Visibility.Collapsed;

        _outputPath = result.OutputPath;
        var sizeText = (result.Bytes / (1024d * 1024)).ToString("0.0", Translation.Culture) + " MB";
        DoneTitle.Text = result.Success ? Tr("Fertig!", "Done!") : Tr("Fertig, aber etwas zu groß", "Done, but slightly too big");
        DoneText.Text = result.Success
            ? $"{sizeText}{(limit is { } l ? $" (Limit {l:0} MB)" : string.Empty)} · {result.Plan?.Describe()}"
            : $"{sizeText}. {result.Error}";
        if (limit != null)
        {
            DoneText.Text += Tr(" · Zum Speichern unten wählen, wohin.", " · To save it, choose where below.");
        }
        FileNameText.Text = Path.GetFileName(_outputPath);
        if (!sending)
        {
            _exportIsFull = limit == null;
        }

        if (!sending || (!extra && !result.Success))
        {
            ShowDone();
        }

        // Im letzten Moment noch geschlossen = abgebrochen, dann bleibt das Original
        if (_quickReplace && result.Success && !_closing)
        {
            await ReplaceOriginalAsync(confirm: false);
        }

        return result.Success;

        void ShowAgain()
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            if (_linkOnly)
            {
                LinkHost.Visibility = Visibility.Visible;
                LinkPanel.ShowChoose();
            }
            else if (back == DonePanel)
            {
                ShowDone();
            }
            else
            {
                SetupPanel.Visibility = Visibility.Visible;
            }
        }
    }

    private void ShowDone()
    {
        DonePanel.Visibility = Visibility.Visible;
        UpdateLinkSizes();
        StartPreview();
    }

    private static string Shorten(string? text)
    {
        text ??= Tr("Unbekannter Fehler", "Unknown error");
        return text.Length > 600 ? text[..600] + " …" : text;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // ---------- Vorschau des fertigen Clips (läuft stumm in Schleife) ----------

    private void StartPreview()
    {
        if (_closing || _outputPath == null || !File.Exists(_outputPath))
        {
            return;
        }

        try
        {
            PreviewPlayer.Source = new Uri(_outputPath);
            PreviewPlayer.Play();
        }
        catch (Exception ex)
        {
            Log.Error("Export-Vorschau konnte nicht starten", ex);
        }
    }

    /// <summary>Datei freigeben (vor dem Schließen).</summary>
    private void StopPreview()
    {
        PreviewPlayer.Stop();
        PreviewPlayer.Close();
        PreviewPlayer.Source = null;
    }

    // Inhalt an den runden Ecken abschneiden (ClipToBounds schneidet nur eckig, das Video ragte über den Rand).
    private void PreviewGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement grid)
        {
            grid.Clip = new System.Windows.Media.RectangleGeometry(new Rect(e.NewSize), 8, 8);
        }
    }

    private void PreviewPlayer_MediaEnded(object sender, RoutedEventArgs e)
    {
        PreviewPlayer.Position = TimeSpan.Zero;
        PreviewPlayer.Play();
    }

    private void PreviewSound_Click(object sender, RoutedEventArgs e)
    {
        PreviewPlayer.IsMuted = !PreviewPlayer.IsMuted;
        PreviewSoundIcon.Symbol = PreviewPlayer.IsMuted ? Wpf.Ui.Controls.SymbolRegular.SpeakerMute24 : Wpf.Ui.Controls.SymbolRegular.Speaker224;
        e.Handled = true;
    }

    private void DragCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    private void DragCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _outputPath == null || !File.Exists(_outputPath))
        {
            return;
        }

        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var data = new DataObject(DataFormats.FileDrop, new[] { _outputPath });
        DragDrop.DoDragDrop(DragCard, data, DragDropEffects.Copy);
    }

    private async void CopyFile_Click(object sender, RoutedEventArgs e)
    {
        if (_outputPath == null)
        {
            return;
        }

        DoneText.Text = await ClipboardFiles.SetFileAsync(_outputPath)
            ? Tr("Kopiert. In Discord einfach Strg+V drücken.", "Copied. Just press Ctrl+V in Discord.")
            : Tr("Kopieren hat nicht geklappt, ein anderes Programm benutzt gerade die Zwischenablage. Versuch es nochmal oder zieh den Clip raus.",
                "Copying didn't work, another program is using the clipboard right now. Try again or drag the clip out.");
    }

    private async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (_outputPath == null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            FileName = Path.GetFileNameWithoutExtension(_clip.Path) + ".mp4",
            InitialDirectory = Directory.Exists(App.ExportFolder) ? App.ExportFolder : Path.GetDirectoryName(_clip.Path),
            Filter = Tr("MP4-Video|*.mp4", "MP4 video|*.mp4"),
            DefaultExt = ".mp4",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        if (string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(_clip.Path), StringComparison.OrdinalIgnoreCase))
        {
            await Dialogs.ErrorAsync(Tr("Um das Original zu überschreiben, nimm bitte \"Original ersetzen\". Dann landet das alte im Papierkorb.",
                "To overwrite the original, please use \"Replace original\". Then the old one goes to the Recycle Bin."));
            return;
        }

        await SaveToAsync(dialog.FileName);
    }

    private async void SaveCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_outputPath != null)
        {
            await SaveToAsync(ExportCommand.OutputPath(Path.GetDirectoryName(_clip.Path)!, _clip.Path, Tr("Kopie", "Copy")));
        }
    }

    private async Task SaveToAsync(string target)
    {
        try
        {
            await Task.Run(() => File.Copy(_outputPath!, target, overwrite: true));
            _savedPath = target;
            MarkSeen(target);
            ShowInExplorerButton.Visibility = Visibility.Visible;
            DoneText.Text = Tr($"Gespeichert: {target}", $"Saved: {target}");
        }
        catch (Exception ex)
        {
            Log.Error($"Speichern nach \"{target}\" fehlgeschlagen", ex);
            await Dialogs.ErrorAsync(Tr($"Speichern fehlgeschlagen: {ex.Message}", $"Saving failed: {ex.Message}"));
        }
    }

    private async void Replace_Click(object sender, RoutedEventArgs e) => await ReplaceOriginalAsync(confirm: true);

    private async Task ReplaceOriginalAsync(bool confirm)
    {
        if (_outputPath == null || _replacing)
        {
            return;
        }

        var original = _clip.Path;
        var target = Path.ChangeExtension(original, ".mp4");
        if (!string.Equals(target, original, StringComparison.OrdinalIgnoreCase) && File.Exists(target))
        {
            await Dialogs.ErrorAsync(Tr($"Es gibt schon eine Datei \"{Path.GetFileName(target)}\". Nimm lieber \"Als Kopie speichern\".",
                $"There is already a file \"{Path.GetFileName(target)}\". Better use \"Save as copy\"."));
            return;
        }

        var warning = LimitMb != null
            ? Tr("\n\nAchtung: Das ist die verkleinerte Discord-Version. Für volle Qualität im Editor auf \"Speichern unter …\" gehen.",
                "\n\nCareful: This is the smaller Discord version. For full quality, use \"Save as …\" in the editor.")
            : string.Empty;
        var ok = !confirm || await Dialogs.ConfirmAsync(
            Tr("Original ersetzen?", "Replace original?"),
            Tr($"Das Original kommt in den Papierkorb (dort kannst du es zurückholen) und der geschnittene Clip nimmt seinen Platz ein.{warning}",
                $"The original goes to the Recycle Bin (you can get it back from there) and the cut clip takes its place.{warning}"),
            Tr("Ersetzen", "Replace"));
        if (!ok)
        {
            return;
        }

        // Erst den neuen Clip komplett daneben legen (Endung, die die Bibliothek nicht anzeigt), dann das Original in den
        // Papierkorb und umbenennen. So gibt es nie einen halben Clip unter dem richtigen Namen.
        var part = target + ".neu";
        _replacing = true;
        ReplaceButton.IsEnabled = false;
        DoneText.Text = Tr("Original wird ersetzt …", "Replacing original …");
        try
        {
            await Task.Run(() => File.Copy(_outputPath, part, overwrite: true));

            // Der Editor muss die Datei loslassen, sonst kann Windows sie nicht verschieben.
            _editor?.ReleaseClip();
            OriginalReplaced = true;
            await ShellFiles.MoveToRecycleBinWithRetryAsync(original);
            await Task.Run(() => File.Move(part, target, overwrite: false));
            MarkSeen(target);
        }
        catch (Exception ex)
        {
            Log.Error($"Ersetzen von \"{original}\" fehlgeschlagen", ex);
            DeleteFile(part);
            _replacing = false;
            await Dialogs.ErrorAsync(File.Exists(original)
                ? Tr($"Ersetzen hat nicht geklappt: {ex.Message}\n\nDein Original ist unverändert. Der neue Clip liegt noch hier: {_outputPath}",
                    $"Replacing didn't work: {ex.Message}\n\nYour original is unchanged. The new clip is still here: {_outputPath}")
                : Tr($"Ersetzen hat nicht geklappt: {ex.Message}\n\nDas Original liegt im Papierkorb, dort kannst du es wiederherstellen. Der neue Clip liegt noch hier: {_outputPath}",
                    $"Replacing didn't work: {ex.Message}\n\nThe original is in the Recycle Bin, you can restore it there. The new clip is still here: " +
                    $"{_outputPath}"));
            if (OriginalReplaced)
            {
                Close();
            }
            else
            {
                ReplaceButton.IsEnabled = true;
                DoneText.Text = Tr("Das Original ist unverändert.", "The original is unchanged.");
            }

            return;
        }

        try
        {
            // Die Schnitte sind jetzt im Clip drin, also nichts mehr gespeichert lassen.
            App.Db.SaveEdit(original, null);
            if (!string.Equals(target, original, StringComparison.OrdinalIgnoreCase))
            {
                App.Db.MovePath(original, target);
            }

            EditorView.NotifyEditsChanged(original);
        }
        catch (Exception ex)
        {
            Log.Error("Datenbank nach dem Ersetzen nicht aktualisiert", ex);
        }

        _replacing = false;
        Close();
    }

    /// <summary>Selbst gespeicherte Dateien nicht als "NEU" in der Bibliothek markieren.</summary>
    private static void MarkSeen(string path)
    {
        try
        {
            App.Db.MarkSeen(new[] { path });
        }
        catch (Exception ex)
        {
            Log.Error($"\"{path}\" konnte nicht als angeschaut gemerkt werden", ex);
        }
    }

    private void ShowInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if ((_savedPath ?? _outputPath) is { } path)
        {
            ShellFiles.ShowInExplorer(path);
        }
    }

    private sealed record TargetItem(DiscordTier? Tier, string Label);

    private static void DeleteFile(string? path)
    {
        if (path == null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Error($"Zwischendatei \"{path}\" konnte nicht gelöscht werden", ex);
        }
    }

    private static void DeleteLayerFolder(string? folder)
    {
        if (folder == null)
        {
            return;
        }

        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Bleibt liegen, der Export-Ordner wird ohnehin regelmäßig aufgeräumt.
        }
    }

    /// <summary>Eigene Sounds (Objekte) zum Dazumischen, nur solche, deren WAV-Kopie noch da ist.</summary>
    private List<SoundLayer> SoundLayers() =>
        Features.Overlays
            ? _timeline.Overlays
                .Where(o => o.IsSound && o.SoundPath != null && File.Exists(o.SoundPath) && o.Volume > 0)
                .Select(SoundLayer.From)
                .ToList()
            : new List<SoundLayer>();
}
