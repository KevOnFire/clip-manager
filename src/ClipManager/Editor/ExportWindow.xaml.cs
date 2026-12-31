using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core;
using ClipManager.Core.Discord;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Library;
using ClipManager.Core.Media;
using ClipManager.Core.Settings;
using ClipManager.Core.Share;
using ClipManager.Views;
using Wpf.Ui.Controls;

namespace ClipManager.Editor;

/// <summary>Wohin der Clip soll: Umschalter unter dem Video im Export-Fenster.</summary>
public enum ExportWay
{
    /// <summary>Auf eine Größe komprimieren, dann rausziehen, kopieren oder speichern (Standard, Kev 28.12.2026).</summary>
    Local,

    /// <summary>Direkt in einen Discord-Channel.</summary>
    Discord,

    /// <summary>Hochladen und Link kopieren.</summary>
    Link,
}

/// <summary>
/// Export-Fenster: oben das Video, darunter Lokal / Discord / Link, darunter die Optionen und Knöpfe dafür. „Exportieren“ im
/// Editor fragt vorher nur nach der Größe (<see cref="_askSize"/>) und zeigt dann den fertigen Clip. Alle anderen Wege
/// überspringen das, dort rechnet jeder Knopf den Clip bei Bedarf selbst. Fertige Fassungen merkt sich
/// <see cref="FinishedExports"/>, sie liegen nur im Zwischenspeicher, gespeichert wird erst auf Wunsch.
/// </summary>
public partial class ExportWindow : FluentWindow
{
    private readonly ClipFile _clip;
    private readonly EditTimeline _timeline;
    private readonly EditorView? _editor;
    private readonly IReadOnlyList<TimeRange> _ranges;
    private readonly IReadOnlyList<TrackEdit> _audio;
    private readonly TimeSpan _outputDuration;

    /// <summary>So bleiben die Tonspuren in voller Qualität einzeln (null = es gibt nichts zu trennen).</summary>
    private SeparateAudio? _separate;

    // Zeitlupe/Zeitraffer
    private readonly IReadOnlyList<SpeedRange> _speeds;
    private readonly bool _saveMode;
    private readonly bool _quickReplace;
    private readonly FinishedExports _finished = new();
    /// <summary>Platz für das Video: Fensterbreite ohne Abstand und Rahmen, Hochformat darf das Fenster nicht zu hoch machen.</summary>
    private const double PreviewMaxWidth = 516;
    private const double PreviewMaxHeight = 380;

    private MediaInfo? _info;
    private VideoEncoder _encoder = VideoEncoder.Cpu;
    private CancellationTokenSource? _cts;
    private ExportWay _way;
    private bool _prepared;
    private bool _closing;

    /// <summary>Mit der Frage nach der Größe geöffnet („Exportieren“ im Editor, Kev 28.12.2026).</summary>
    private readonly bool _startsWithSize;

    /// <summary>Gerade wird nur nach der Größe gefragt (oder dafür gerechnet), das Video und die Reiter kommen danach.</summary>
    private bool _askSize;

    /// <summary>Fertige Fassung, die gerade oben läuft und sich rausziehen lässt (null = Standbild vom Clip).</summary>
    private FinishedExport? _shown;
    private Point _dragStart;

    /// <param name="way">Was beim Öffnen gewählt ist.</param>
    /// <param name="editor">Editor, in dem der Clip offen ist (null = direkt aus der Bibliothek).</param>
    /// <param name="saveMode">Über „Speichern unter …“ geöffnet: volle Qualität ist vorausgewählt.</param>
    /// <param name="quickReplace">Schnellspeichern: sofort in voller Qualität exportieren und das Original ohne Nachfrage ersetzen.</param>
    /// <param name="sendTo">Channel, an den ohne weitere Nachfrage gleich gesendet wird.</param>
    /// <param name="linkHours">Gleich hochladen, der Link gilt so viele Stunden (0 = für immer).</param>
    public ExportWindow(
        ClipFile clip,
        MediaInfo? info,
        EditTimeline timeline,
        ExportWay way,
        EditorView? editor,
        bool saveMode = false,
        bool quickReplace = false,
        DiscordChannel? sendTo = null,
        int? linkHours = null)
    {
        InitializeComponent();
        _clip = clip;
        _info = info;
        FitPreview(info?.Width ?? 0, info?.Height ?? 0);
        _timeline = timeline;
        _editor = editor;
        _ranges = timeline.KeptRanges;
        _saveMode = saveMode;
        _quickReplace = quickReplace;
        _audio = timeline.AudibleTracks.ToList();
        _separate = PlanTracks();
        _speeds = timeline.Speeds;
        _outputDuration = timeline.OutputDuration;
        _way = way;
        _startsWithSize = _askSize = way == ExportWay.Local && !saveMode && !quickReplace;

        FileNameText.Text = Path.GetFileNameWithoutExtension(clip.Path);
        SetupSizes(saveMode);
        ReplaceButton.Visibility = editor != null ? Visibility.Visible : Visibility.Collapsed;
        if (quickReplace)
        {
            Title = Bar.Title = Tr("Schnellspeichern", "Quick save");
        }
        else if (saveMode)
        {
            Title = Bar.Title = Tr("Speichern", "Save");
        }

        if (sendTo != null)
        {
            SendPanel.Select(sendTo);
        }

        if (linkHours is { } hours)
        {
            LinkPanel.SelectHours(hours);
        }

        SendPanel.SelectionChanged += (_, _) => UpdateView();
        LinkPanel.HoursChanged += (_, _) => UpdateView();
        LinkPanel.StartRequested += async (_, _) => await CreateLinkAsync();
        (way switch
        {
            ExportWay.Local => LocalTab,
            ExportWay.Link => LinkTab,
            _ => DiscordTab,
        }).IsChecked = true;
        UpdateView();

        // Das Fenster wächst und schrumpft mit jedem Schritt: Mitte beibehalten, sonst ragt es unten aus dem Bildschirm.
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
            if (_closing || !_prepared)
            {
                return;
            }

            if (_quickReplace)
            {
                if (await ExportAsync(null, keep: true) is { Fits: true } export && !_closing)
                {
                    await ReplaceOriginalAsync(export);
                }
            }
            else if (sendTo != null)
            {
                await SendAsync();
            }
            else if (linkHours != null)
            {
                LinkPanel.Start();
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
            _cts?.Cancel();
        };
    }

    /// <summary>Das Original wird gerade ausgetauscht, das Fenster bleibt so lange offen.</summary>
    private bool _replacing;

    /// <summary>
    /// True, wenn das Original ersetzt wurde (oder es versucht wurde: der Editor hat den Clip dann losgelassen und ist
    /// nicht mehr nutzbar). Der Editor schließt sich dann.
    /// </summary>
    public bool OriginalReplaced { get; private set; }

    /// <summary>Pfad des neuen Clips, wenn das Ersetzen geklappt hat (aus .mkv wird .mp4).</summary>
    public string? ReplacedBy { get; private set; }

    /// <summary>Limit, mit dem für die gerade gewählte Art gerechnet würde (null = volle Qualität).</summary>
    private double? LimitMb => _way switch
    {
        ExportWay.Discord => SendPanel.Selected?.ExportLimitMb ?? DiscordChannel.NormalLimitMb,
        ExportWay.Link => LinkLimitMb,
        _ => LocalLimitMb,
    };

    /// <summary>Schon fertige Fassung, die für die gerade gewählte Art passt.</summary>
    private FinishedExport? Ready => _way switch
    {
        ExportWay.Discord => SendPanel.Selected is { } channel ? _finished.Best(FinishedExports.Bytes(channel.ExportLimitMb)) : null,
        ExportWay.Link => _finished.Best(ClipUploader.MaxBytes(LinkPanel.Hours)),
        _ => _finished.ForSize(LocalLimitMb),
    };

    private async Task PrepareAsync()
    {
        var ffmpeg = App.LocateFfmpeg();
        if (ffmpeg == null)
        {
            ShowStatus(Tr("FFmpeg wurde nicht gefunden. Ohne FFmpeg kann nicht exportiert werden (siehe Einstellungen).",
                "FFmpeg was not found. You can't export without FFmpeg (see Settings)."), warning: true);
            return;
        }

        PlanDetailText.Text = Tr("Prüfe Clip und Grafikkarte …", "Checking clip and graphics card …");
        _ = ShowStillAsync(ffmpeg.Ffmpeg);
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

        _separate = PlanTracks(); // jetzt sind die Namen der Spuren bekannt
        _prepared = true;
        UpdateView();
    }

    private SeparateAudio? PlanTracks() => SeparateAudio.Plan(
        _timeline.Tracks,
        App.Settings.EnabledTracksFor(_timeline.Tracks.Count),
        SoundLayers().Any(s => s.End > _ranges[0].Start.TotalSeconds && s.Start < _ranges[^1].End.TotalSeconds),
        i => _info?.AudioTracks.ElementAtOrDefault(i)?.Title);

    private void Way_Checked(object sender, RoutedEventArgs e)
    {
        var way = sender == LocalTab ? ExportWay.Local : sender == LinkTab ? ExportWay.Link : ExportWay.Discord;
        if (way == _way)
        {
            return;
        }

        _way = way;
        HideStatus();
        SentPanel.Visibility = Visibility.Collapsed;
        UpdateView();
    }

    /// <summary>Optionen, Knöpfe, Größe und Vorschau passend zu dem zeigen, was gewählt ist.</summary>
    private void UpdateView()
    {
        var busy = _cts != null;
        var sent = SentPanel.Visibility == Visibility.Visible;
        var ready = Ready;
        SizeStep.Visibility = Show(_askSize && !busy);
        DragCard.Visibility = WayBar.Visibility = Show(!_askSize);
        WayTabs.IsEnabled = !busy;
        ProgressPanel.Visibility = Show(busy);
        DiscordOptions.Visibility = Show(!busy && !sent && !_askSize && _way == ExportWay.Discord);
        LocalOptions.Visibility = Show(!busy && !_askSize && _way == ExportWay.Local);
        LinkPanel.Visibility = Show(!busy && !_askSize && _way == ExportWay.Link);
        PlanPanel.Visibility = Show(!busy && !sent && !_askSize);

        SendButton.IsEnabled = _prepared && SendPanel.Selected != null;
        SendButton.Content = SendPanel.Selected is { } channel
            ? Tr($"An {channel.Label} senden", $"Send to {channel.Label}")
            : Tr("Erst einen Channel hinzufügen", "Add a channel first");
        LinkPanel.CanStart = _prepared;
        UpdateLocal(ready);
        ShowPreview(_askSize ? null : ready);
        if (!_prepared)
        {
            return;
        }

        var height = _info?.Height ?? 1080;
        var fps = _info?.Fps ?? 60;
        var plan = LimitMb is { } limit
            ? ExportPlanner.Plan(limit, _outputDuration, height, fps)
            : Exporter.FullQualityPlan(height, fps);
        var length = TimeText.Format(_outputDuration);
        if (ready != null)
        {
            InfoText.Text = $"{length} · {SizeText(ready.Bytes)}";
            PlanDetailText.Text = Tr($"{ready.Details} · Schon fertig, es wird nicht nochmal exportiert.",
                $"{ready.Details} · Already done, it won't be exported again.");
            WarningText.Visibility = Visibility.Collapsed;
            return;
        }

        InfoText.Text = Tr($"{length} · {plan.Height}p{Math.Round(plan.Fps)} · ca. {EstimateMb(plan).ToString("0.0", Translation.Culture)} MB",
            $"{length} · {plan.Height}p{Math.Round(plan.Fps)} · approx. {EstimateMb(plan).ToString("0.0", Translation.Culture)} MB");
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
        WarningText.Visibility = Show(plan.TooLongWarning);
        WarningText.Text = Tr("Der Clip ist für dieses Limit ziemlich lang, die Qualität wird schlecht. Kürzer schneiden hilft.",
            "The clip is quite long for this limit, the quality will be poor. Cutting it shorter helps.");
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private double EstimateMb(ExportPlan plan) =>
        (plan.VideoKbps + (plan.AudioKbps * (LimitMb == null && _separate is { } separate ? separate.Count : 1))) * _outputDuration.TotalSeconds / 8192;

    private static string SizeText(long bytes) => (bytes / (1024d * 1024)).ToString("0.0", Translation.Culture) + " MB";

    private void ShowStatus(string text, bool warning = false)
    {
        StatusText.Text = text;
        StatusText.Foreground = warning
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0xB4, 0x54))
            : new SolidColorBrush(Color.FromRgb(0x4C, 0xD0, 0x7D));
        StatusText.Visibility = Visibility.Visible;
    }

    private void HideStatus() => StatusText.Visibility = Visibility.Collapsed;

    /// <summary>Balken statt Optionen zeigen. Endet mit <see cref="EndBusy"/>.</summary>
    private CancellationToken BeginBusy(string text)
    {
        HideStatus();
        _cts = new CancellationTokenSource();
        ProgressBarControl.Value = 0;
        ProgressText.Text = text;
        SentPanel.Visibility = Visibility.Collapsed;
        UpdateView();
        return _cts.Token;
    }

    private void EndBusy()
    {
        _cts?.Dispose();
        _cts = null;
        if (!_closing)
        {
            UpdateView();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private bool UsesEffects => App.Settings.VstPlugins && _timeline.HasActiveEffects;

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

    /// <summary>Rechnet eine Fassung des Clips und merkt sie sich. Null = abgebrochen oder fehlgeschlagen (steht dann im Fenster).</summary>
    /// <param name="limitMb">Größe, unter die er passen soll (null = volle Qualität).</param>
    /// <param name="keep">Zum Speichern: einzelne Tonspuren auch dann, wenn Spur 1 dadurch nicht das ganze Ergebnis ist.</param>
    private async Task<FinishedExport?> ExportAsync(double? limitMb, bool keep = false)
    {
        if (_cts != null || App.LocateFfmpeg() is not { } ffmpeg)
        {
            return null;
        }

        string output;
        try
        {
            Directory.CreateDirectory(App.ExportTempFolder);
            output = ExportCommand.OutputPath(App.ExportTempFolder, _clip.Path, limitMb == null ? Tr("Schnitt", "Cut") : "Discord");
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(Tr($"Zielordner nicht nutzbar: {ex.Message}", $"Target folder can't be used: {ex.Message}"));
            return null;
        }

        var ct = BeginBusy(Tr("Exportiere …", "Exporting …"));
        _ = ShowClipInProgressAsync(ffmpeg.Ffmpeg);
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
                EndBusy();
                return null;
            }
        }

        // Volle Qualität: Tonspuren einzeln lassen. Wird nur rausgezogen oder kopiert, muss Spur 1 alles enthalten.
        var separate = limitMb == null && _separate is { } tracks && (keep || tracks.MixFirst) ? _separate : null;

        // VST-Plugins: Ton erst selbst mit den Plugins mischen (wie in der Vorschau), FFmpeg nimmt dann diese WAV.
        string? premix = null;
        var stemFiles = new List<string>();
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
                premix = await EditorView.RenderEffectsMixAsync(_clip, _timeline, _ranges[0].Start, _ranges[^1].End, mixProgress, ct);
                if (premix == null)
                {
                    throw new InvalidOperationException(Tr("Die Tonspuren konnten nicht geholt werden.", "The audio tracks couldn't be extracted."));
                }

                if (separate != null)
                {
                    separate = await RenderStemsAsync(separate, stemFiles, mixProgress, ct);
                }
            }
            catch (Exception ex)
            {
                DeleteLayerFolder(layerFolder);
                DeleteFile(premix);
                stemFiles.ForEach(DeleteFile);
                EndBusy();
                if (ex is not OperationCanceledException)
                {
                    Log.Error("Ton mit Plugins konnte nicht gerechnet werden", ex);
                    await Dialogs.ErrorAsync(Tr($"Der Ton mit den VST-Plugins konnte nicht gerechnet werden.\n\n{Shorten(ex.Message)}",
                        $"The audio with the VST plugins couldn't be processed.\n\n{Shorten(ex.Message)}"));
                }

                return null;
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
            limitMb,
            layers,
            _timeline.Zooms.Select(z => z.Clone()).ToList(),
            _info?.Width ?? 0,
            _speeds,
            SoundLayers(), // mit Plugins (premix) nimmt ExportCommand nur die, die noch nicht im fertigen Mix stecken
            premix,
            separate == null || !Features.Overlays ? separate : separate with
            {
                Stems = separate.Stems.Select(s => s with { Edit = OverlaySounds.WithClipDucking([s.Edit], _timeline.Overlays)[0] }).ToList(),
            });

        ExportResult result;
        try
        {
            result = await Task.Run(() => new Exporter().RunAsync(request, progress, ct));
            if (!result.Success && result.OutputPath == null && _encoder != VideoEncoder.Cpu)
            {
                // Grafikkarte hat gestreikt: einmal mit dem Prozessor probieren.
                Log.Info("GPU-Export fehlgeschlagen, versuche CPU");
                _encoder = VideoEncoder.Cpu;
                ProgressText.Text = Tr("Grafikkarte klappt nicht, versuche es mit dem Prozessor …",
                    "The graphics card didn't work, trying the processor …");
                result = await Task.Run(() => new Exporter().RunAsync(request with { Encoder = VideoEncoder.Cpu }, progress, ct));
            }
        }
        catch (OperationCanceledException)
        {
            DeleteLayerFolder(layerFolder);
            DeleteFile(premix);
            stemFiles.ForEach(DeleteFile);
            EndBusy();
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("Export fehlgeschlagen", ex);
            result = new ExportResult(false, null, 0, null, ex.Message, 0);
        }

        DeleteLayerFolder(layerFolder);
        DeleteFile(premix);
        stemFiles.ForEach(DeleteFile);
        if (result.OutputPath == null)
        {
            EndBusy();
            await Dialogs.ErrorAsync(Tr($"Export fehlgeschlagen.\n\n{Shorten(result.Error)}", $"Export failed.\n\n{Shorten(result.Error)}"));
            return null;
        }

        var export = new FinishedExport(result.OutputPath, limitMb, result.Bytes, result.Success, result.Plan?.Describe() ?? string.Empty, separate);
        _finished.Add(export);
        EndBusy();
        if (!result.Success && !_closing)
        {
            ShowStatus(Tr($"Fertig, aber etwas zu groß: {SizeText(result.Bytes)}. {result.Error}",
                $"Done, but slightly too big: {SizeText(result.Bytes)}. {result.Error}"), warning: true);
        }

        return export;
    }

    /// <summary>Jede Spur einzeln durch ihre Plugins rechnen. Danach stecken Lautstärke und Stellen schon in der WAV.</summary>
    private async Task<SeparateAudio> RenderStemsAsync(SeparateAudio separate, List<string> files, IProgress<double> progress, CancellationToken ct)
    {
        var stems = new List<AudioStem>();
        foreach (var stem in separate.Stems)
        {
            var solo = stem.Silent ? null : _timeline.Solo(stem.Edit.Index);
            if (solo is not { HasActiveEffects: true })
            {
                stems.Add(stem);
                continue;
            }

            var file = await EditorView.RenderEffectsMixAsync(_clip, solo, _ranges[0].Start, _ranges[^1].End, progress, ct)
                ?? throw new InvalidOperationException(Tr("Die Tonspuren konnten nicht geholt werden.", "The audio tracks couldn't be extracted."));
            files.Add(file);
            stems.Add(stem with { Premixed = file, Edit = new TrackEdit(stem.Edit.Index, stem.Edit.Enabled, 1, []) });
        }

        return separate with { Stems = stems };
    }

    private static string Shorten(string? text)
    {
        text ??= Tr("Unbekannter Fehler", "Unknown error");
        return text.Length > 600 ? text[..600] + " …" : text;
    }

    // ---------- Video oben: erst ein Standbild vom Clip, fertige Fassungen laufen stumm in Schleife ----------

    private async Task ShowStillAsync(string ffmpeg)
    {
        try
        {
            var at = ClipPreview.ThumbnailAt(_ranges);
            var file = await App.Thumbnails.GetOrCreateAsync(ffmpeg, _clip, _timeline.Duration, _progressClipCts.Token, at);
            if (file != null)
            {
                var still = await ThumbnailImages.LoadAsync(_clip, file, at);
                PreviewStill.Source = still;
                if (still != null && _shown == null)
                {
                    FitPreview(still.Width, still.Height);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Fenster zu
        }
        catch (Exception ex)
        {
            Log.Error("Standbild im Export-Fenster", ex);
        }
    }

    private void ShowPreview(FinishedExport? export)
    {
        if (_closing || export == _shown)
        {
            return;
        }

        StopPreview();
        _shown = export;
        DragPill.Visibility = PreviewSoundButton.Visibility = PreviewPlayer.Visibility = Show(export != null);
        DragCard.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, export != null ? "AccentFrameBrush" : "CardStrokeColorDefaultBrush");
        DragCard.Cursor = export != null ? Cursors.SizeAll : null;
        DragCard.ToolTip = export != null ? Tr("Anfassen und z.B. in Discord ziehen", "Grab it and drag it into Discord, for example") : null;
        if (export == null)
        {
            return;
        }

        try
        {
            PreviewPlayer.Source = new Uri(export.Path);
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
        _shown = null;
    }

    /// <summary>Rahmen genau so groß wie das Bild, sonst blieben schwarze Ränder (Kev, 28.12.2026).</summary>
    private void FitPreview(double width, double height) =>
        (PreviewGrid.Width, PreviewGrid.Height) = FrameFit.Inside(width, height, PreviewMaxWidth, PreviewMaxHeight);

    private void PreviewPlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (PreviewPlayer is { NaturalVideoWidth: > 0, NaturalVideoHeight: > 0 })
        {
            FitPreview(PreviewPlayer.NaturalVideoWidth, PreviewPlayer.NaturalVideoHeight);
        }
    }

    // Inhalt an den runden Ecken abschneiden (ClipToBounds schneidet nur eckig, das Video ragte über den Rand).
    private void PreviewGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement grid)
        {
            grid.Clip = new RectangleGeometry(new Rect(e.NewSize), 8, 8);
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
        PreviewSoundIcon.Symbol = PreviewPlayer.IsMuted ? SymbolRegular.SpeakerMute24 : SymbolRegular.Speaker224;
        e.Handled = true;
    }

    private void DragCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    private void DragCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _shown is not { } export || !File.Exists(export.Path))
        {
            return;
        }

        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var data = new DataObject(DataFormats.FileDrop, new[] { export.Path });
        DragDrop.DoDragDrop(DragCard, data, DragDropEffects.Copy);
    }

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
