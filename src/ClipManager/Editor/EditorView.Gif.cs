using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClipManager.Core;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Media;
using ClipManager.Core.Settings;
using ClipManager.Views;
using Wpf.Ui.Controls;

namespace ClipManager.Editor;

/// <summary>
/// GIF aus einer kurzen Stelle (Kev, 21.12.2026, Variante A): GIF-Knopf, Rechtsklick ins Video oder Rechtsklick-Ziehen auf
/// dem Filmstreifen öffnet die Karte (<see cref="GifCard"/>) über der Zeitleiste, die Stelle ist im Filmstreifen blau und
/// lässt sich dort ziehen. Gerechnet wird mit FFmpeg im Hintergrund (<see cref="GifExporter"/>), das fertige GIF liegt
/// wie die Exporte im Zwischenspeicher und lässt sich reinziehen, kopieren oder speichern.
/// </summary>
public partial class EditorView
{
    /// <summary>So weit springen − und + auf der Karte.</summary>
    private static readonly TimeSpan GifNudge = TimeSpan.FromSeconds(0.5);

    private bool _gifOpen;

    /// <summary>Stelle fürs GIF (Zeiten im Original), auch der blaue Bereich im Filmstreifen.</summary>
    private TimeRange _gifRange;

    /// <summary>
    /// Über dieser Stelle steht die Karte. Mit − und + wandert sie nicht mit, sonst rutscht der Knopf unter der Maus weg.
    /// </summary>
    private TimeSpan _gifAnchor;

    /// <summary>
    /// Wo die Karte zuletzt stand (Oberkante, bei welchem Schritt und Filmstreifen). Kommt oder verschwindet beim Einstellen
    /// ein Hinweis, bleibt sie dort, solange die Maus über ihr ist: sonst rutschen die Knöpfe weg und man trifft daneben.
    /// </summary>
    private (double Top, GifStep Step, double Strip)? _gifPlace;

    private bool _gifPositionQueued;
    private CancellationTokenSource? _gifCts;
    private Task _gifTask = Task.CompletedTask;
    private string? _gifFile;

    /// <summary>Wie viel größer oder kleiner als geschätzt GIFs aus diesem Clip werden (lernt aus jedem fertigen).</summary>
    private double _gifCorrection = 1;

    private bool GifBusy => _gifCts != null;

    /// <summary>Bis zu dieser Größe zeigt Discord das GIF an: Limit der eingestellten Stufe, höchstens 20 MB.</summary>
    private static double GifLimitMb => GifEstimate.LimitMb(App.Settings.LimitFor(App.Settings.Tier));

    private void InitGif()
    {
        var saved = App.Settings.Snapshots;
        GifPanel.SetOptions(saved.GifWidth, saved.GifFps, saved.GifFitDiscord);
        GifPanel.OptionsChanged += (_, _) => SaveGifOptions();
        GifPanel.RangeStepRequested += (_, step) => NudgeGif(step.Edge, step.Direction);
        GifPanel.StartRequested += (_, _) => _ = MakeGifAsync();
        GifPanel.CancelRequested += (_, _) => _gifCts?.Cancel();
        GifPanel.CloseRequested += (_, _) => CloseGif();
        GifPanel.AgainRequested += (_, _) => AdjustGif();
        GifPanel.CopyRequested += (_, _) => _ = CopyGifAsync();
        GifPanel.SaveAsRequested += (_, _) => _ = SaveGifAsAsync();
        GifPanel.ExplorerRequested += (_, _) => ShowGifInExplorer();
        GifPanel.DragRequested += (_, _) =>
        {
            if (FinishedGif() is { } file)
            {
                DragOut(GifPanel, file);
            }
        };
        GifPanel.PreviewMouseDown += (_, _) => Panel.SetZIndex(GifPanel, 0); // wieder nach vorne (siehe YieldGif)
        GifPanel.SizeChanged += (_, _) => PositionGif();
        GifPanel.MouseLeave += (_, _) => QueuePositionGif();
        ZoomCardLayer.SizeChanged += (_, _) => QueuePositionGif();
        TimelineView.Rendered += (_, _) => QueuePositionGif();
        TimelineView.GifRangeChanged += (_, range) =>
        {
            _gifAnchor = Middle(range);
            SetGifRange(range);
        };
    }

    // ---------- Karte auf und zu ----------

    private void Gif_Click(object sender, RoutedEventArgs e) => OpenGif();

    /// <summary>
    /// Eintrag im Menü nach dem Aufziehen eines Bereichs im Filmstreifen. Fehlt, solange schon ein GIF gemacht wird, und
    /// wenn der Bereich ganz vor dem Anfang oder hinter dem Ende des Clips liegt.
    /// </summary>
    private (string, SymbolRegular, Action) GifMenuItem(TimeSpan start, TimeSpan end) =>
        GifBusy || _timeline is not { } timeline || end <= timeline.In || start >= timeline.Out
            ? default
            : (Tr($"Als GIF … ({TimeText.Format(end - start)})", $"As GIF … ({TimeText.Format(end - start)})"), SymbolRegular.Gif24, () => OpenGif(new TimeRange(start, end)));

    /// <summary>Karte öffnen: für den aufgezogenen Bereich oder kurz vor bis kurz nach dem Abspielkopf.</summary>
    private void OpenGif(TimeRange? selection = null)
    {
        if (_timeline is not { } timeline || _closed || IsFullscreen)
        {
            return;
        }

        if (GifBusy)
        {
            Panel.SetZIndex(GifPanel, 0); // läuft schon: nur nach vorne holen (siehe YieldGif)
            return;
        }

        // Die anderen Karten sitzen an derselben Stelle.
        SetPlaying(false);
        CloseDiscordSound();
        CloseVoice();
        HideStillCard();
        SelectZoom(null);
        SelectOverlay(null);

        var range = selection ?? ClipSelection.DefaultRange(Position, timeline.KeptRanges, timeline.Speeds);
        range = ClipSelection.Fit(range, timeline.In, timeline.Out, timeline.KeptRanges, timeline.Speeds);
        _gifAnchor = Middle(range);
        GifPanel.ShowSetup();
        Panel.SetZIndex(GifPanel, 0);
        var wasOpen = _gifOpen;
        _gifOpen = true;
        SetGifRange(range);
        UpdateGifVisibility();
        if (!wasOpen)
        {
            PositionGif();
            Motion.FadeIn(GifPanel, fromY: 8, durationMs: 160);
        }
    }

    private void CloseGif()
    {
        _gifCts?.Cancel();
        if (!_gifOpen)
        {
            return;
        }

        _gifOpen = false;
        TimelineView.GifRange = null;
        Motion.FadeOut(GifPanel, done: UpdateGifVisibility);
    }

    /// <summary>
    /// Die Karte von einem Sound oder Zoom geht an derselben Stelle auf: Beim Einstellen geht die GIF-Karte zu. Rechnet sie
    /// gerade oder zeigt sie das fertige GIF, bleibt sie offen und liegt so lange dahinter.
    /// </summary>
    private void YieldGif()
    {
        if (!_gifOpen)
        {
            return;
        }

        if (GifPanel.Step == GifStep.Setup)
        {
            CloseGif();
        }
        else
        {
            Panel.SetZIndex(GifPanel, -1);
        }
    }

    /// <summary>Im Vollbild gibt es keine Zeitleiste: Karte solange nur verstecken.</summary>
    private void UpdateGifVisibility()
    {
        GifPanel.Visibility = _gifOpen && !IsFullscreen && !_areaMode ? Visibility.Visible : Visibility.Collapsed;
        TimelineView.GifRange = _gifOpen ? _gifRange : null;
        PositionGif();
    }

    /// <summary>Mittig über dem blauen Bereich, aber nicht neben die Zeitleiste hinaus.</summary>
    private void PositionGif()
    {
        _gifPositionQueued = false;
        if (GifPanel.Visibility != Visibility.Visible || !TimelineView.IsVisible)
        {
            return;
        }

        var width = GifPanel.ActualWidth;
        var height = GifPanel.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            GifPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            width = GifPanel.DesiredSize.Width;
            height = GifPanel.DesiredSize.Height;
        }

        GeneralTransform toLayer;
        try
        {
            toLayer = TimelineView.TransformToVisual(ZoomCardLayer);
        }
        catch (InvalidOperationException)
        {
            return; // gerade umgehängt (Vollbild)
        }

        double ToLayer(TimeSpan time) => toLayer.Transform(new Point(TimelineView.XOf(time), 0)).X;
        var strip = toLayer.TransformBounds(TimelineView.StripRect);
        var widest = Math.Max(8, ZoomCardLayer.ActualWidth - width - 8);
        var left = Math.Clamp(ToLayer(_gifAnchor) - width / 2, strip.Left - 4, Math.Max(strip.Left - 4, strip.Right + 4 - width));
        var top = strip.Top - 14 - height;
        if (GifPanel.Step == GifStep.Setup && GifPanel.IsMouseOver
            && _gifPlace is { Step: GifStep.Setup } place && Math.Abs(place.Strip - strip.Top) < 1 && place.Top + height <= ZoomCardLayer.ActualHeight)
        {
            top = place.Top;
        }

        _gifPlace = (top, GifPanel.Step, strip.Top);
        if (top < 0)
        {
            // Sehr niedriges Fenster: Die Karte ragt in den Filmstreifen. Dann neben den blauen Bereich, nicht davor.
            var before = ToLayer(_gifRange.Start) - 12 - width;
            var after = ToLayer(_gifRange.End) + 12;
            if (before >= 8 || after <= widest)
            {
                left = before >= 8 && (after > widest || before - 8 >= widest - after) ? before : after;
            }
        }

        Canvas.SetLeft(GifPanel, Math.Round(Math.Clamp(left, 8, widest)));
        Canvas.SetTop(GifPanel, Math.Round(Math.Max(0, top)));
        PositionStillCard();
    }

    /// <summary>Erst nach dem Zeichnen der Zeitleiste, dann stimmen Zoom und Ausschnitt.</summary>
    private void QueuePositionGif()
    {
        if (_gifPositionQueued || GifPanel.Visibility != Visibility.Visible)
        {
            return;
        }

        _gifPositionQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PositionGif);
    }

    // ---------- Einstellen ----------

    private static TimeSpan Middle(TimeRange range) => range.Start + range.Duration / 2;

    private void SetGifRange(TimeRange range)
    {
        _gifRange = range;
        TimelineView.GifRange = range;
        if (GifPanel.Step == GifStep.Done)
        {
            GifPanel.ShowSetup(); // blauen Bereich nach dem fertigen GIF verschoben: neues GIF
        }

        RefreshGif();
    }

    private void NudgeGif(int edge, int direction)
    {
        if (_timeline is not { } timeline)
        {
            return;
        }

        SetPlaying(false);
        var by = GifNudge * direction;
        var range = edge < 0
            ? ClipSelection.MoveStart(_gifRange, _gifRange.Start + by, timeline.In, timeline.KeptRanges, timeline.Speeds)
            : ClipSelection.MoveEnd(_gifRange, _gifRange.End + by, timeline.Out, timeline.KeptRanges, timeline.Speeds);
        SetGifRange(range);
        Seek(edge < 0 ? range.Start : range.End);
    }

    private void SaveGifOptions()
    {
        var saved = App.Settings.Snapshots;
        saved.GifWidth = GifPanel.SelectedWidth;
        saved.GifFps = GifPanel.SelectedFps;
        saved.GifFitDiscord = GifPanel.FitDiscord;
        SaveSnapshotSettings();
        RefreshGif();
    }

    /// <summary>Zeitleiste geändert (Anfang, Ende, Schnitte, Tempo, Rückgängig): Bereich und Schätzung nachziehen.</summary>
    private void OnGifTimelineChanged()
    {
        if (_timeline is not { } timeline || !_gifOpen || GifPanel.Step != GifStep.Setup)
        {
            return;
        }

        _gifRange = ClipSelection.Fit(_gifRange, timeline.In, timeline.Out, timeline.KeptRanges, timeline.Speeds);
        TimelineView.GifRange = _gifRange;
        RefreshGif();
    }

    /// <summary>Teile der Stelle, die im GIF landen (ohne Rausgeschnittenes), und wie lang das GIF wird.</summary>
    private (List<TimeRange> Kept, double Seconds) GifContent()
    {
        var kept = ClipSelection.KeptWithin(_timeline!.KeptRanges, _gifRange.Start, _gifRange.End);
        return (kept, ClipSelection.OutputLength(kept, _timeline.Speeds).TotalSeconds);
    }

    private (int Width, int Height) GifSourceSize()
    {
        var (width, height) = VideoPixelSize();
        return width > 0 ? ((int)width, (int)height) : (1920, 1080);
    }

    private void RefreshGif()
    {
        if (_timeline == null || !_gifOpen || GifPanel.Step != GifStep.Setup)
        {
            return;
        }

        var (kept, seconds) = GifContent();
        TimelineView.GifLabel = $"GIF · {SnapshotTexts.Length(seconds)}";
        GifPanel.SetRange(_gifRange, seconds);
        var limit = GifLimitMb;
        GifPanel.SetLimit(limit);
        if (kept.Count == 0 || seconds <= 0)
        {
            GifPanel.SetBlocked(Tr("Nichts zu sehen", "Nothing to see"), Tr("Diese Stelle ist rausgeschnitten. Zieh den blauen Bereich woanders hin.",
                "This part is cut out. Drag the blue section somewhere else."));
            return;
        }

        if (seconds > ClipSelection.MaxSeconds + 0.05)
        {
            GifPanel.SetBlocked(Tr("Zu lang", "Too long"), Tr($"Hier wären es {SnapshotTexts.Length(seconds)}, höchstens {ClipSelection.MaxSeconds:0} s gehen. Nimm eine kürzere Stelle.",
                $"This would be {SnapshotTexts.Length(seconds)}, the maximum is {ClipSelection.MaxSeconds:0} s. Pick a shorter section."));
            return;
        }

        var (width, height) = GifSourceSize();
        var saved = App.Settings.Snapshots;
        GifPanel.SetEstimate(
            GifEstimate.For(saved.ToOptions(), width, height, _fps, seconds, limit, saved.GifFitDiscord, _gifCorrection),
            limit,
            withoutNitro: App.Settings.Tier == DiscordTier.Free);
    }

    /// <summary>„Nochmal anpassen“ (oder Abbrechen): zurück zum Einstellen, mit derselben Stelle.</summary>
    private void AdjustGif()
    {
        GifPanel.ShowSetup();
        OnGifTimelineChanged();
    }

    // ---------- GIF machen ----------

    private async Task MakeGifAsync()
    {
        if (_timeline is not { } timeline || !_gifOpen || GifBusy || _closed)
        {
            return;
        }

        if (App.LocateFfmpeg() is not { } ffmpeg)
        {
            await Dialogs.ErrorAsync(Tr("FFmpeg wurde nicht gefunden. Ohne FFmpeg geht kein GIF (siehe Einstellungen).",
                "FFmpeg was not found. GIFs don't work without FFmpeg (see Settings)."));
            return;
        }

        var (kept, seconds) = GifContent();
        if (kept.Count == 0)
        {
            return;
        }

        var options = App.Settings.Snapshots.ToOptions();
        var fit = App.Settings.Snapshots.GifFitDiscord;
        var limit = GifLimitMb;
        var (width, height) = GifSourceSize();

        var cts = new CancellationTokenSource();
        _gifCts = cts;
        TimelineView.GifRangeLocked = true;
        GifPanel.ShowBusy();
        ShowGifProgress(new GifProgress(0, GifPlanner.Initial(options, width, height, _fps), 1), seconds);

        string? layerFolder = null;
        try
        {
            // Objekte, die in der Stelle zu sehen sind, in Originalgröße zeichnen (wie beim Export).
            List<OverlayLayer>? layers = null;
            var visible = timeline.Overlays.Where(o => o.IsVisual && o.Start < _gifRange.End.TotalSeconds && o.End > _gifRange.Start.TotalSeconds).ToList();
            if (Features.Overlays && visible.Count > 0)
            {
                layerFolder = Path.Combine(App.ExportTempFolder, "objekte-" + Guid.NewGuid().ToString("N")[..8]);
                layers = OverlayVisuals.RenderLayers(visible, width, height, layerFolder);
            }

            var request = new GifRequest(
                ffmpeg.Ffmpeg,
                _clip.Path,
                ExportCommand.FreePath(App.ExportTempFolder, Path.GetFileNameWithoutExtension(_clip.Path), App.Settings.Snapshots.GifExtension),
                kept,
                width,
                height,
                _fps,
                options,
                fit ? limit : null,
                layers,
                timeline.Zooms.Select(z => z.Clone()).ToList(),
                timeline.Speeds.ToList(),
                await ColorSpaceAsync(ffmpeg),
                _gifCorrection);
            var progress = new Progress<GifProgress>(p =>
            {
                if (ReferenceEquals(_gifCts, cts) && !cts.IsCancellationRequested)
                {
                    ShowGifProgress(p, seconds);
                }
            });
            var run = Task.Run(() => new GifExporter().RunAsync(request, progress, cts.Token));
            _gifTask = run;
            var result = await run;
            cts.Token.ThrowIfCancellationRequested();
            if (result.OutputPath is not { } file || result.Attempt is not { } size)
            {
                AdjustGifAfter(cts);
                await Dialogs.ErrorAsync(Tr($"Das GIF hat nicht geklappt.\n\n{Shorten(result.Error)}",
                    $"The GIF didn't work.\n\n{Shorten(result.Error)}"));
                return;
            }

            _gifFile = file;
            _gifCorrection = GifEstimate.Correct(size, result.Bytes, seconds, options);
            var preview = Task.Run(() => GifPreview.LoadAsync(App.ProcessRunner, ffmpeg.Ffmpeg, file, size.Fps, 480, cts.Token));
            _gifTask = preview;
            var frames = await preview;
            cts.Token.ThrowIfCancellationRequested();

            var fits = result.Bytes <= limit * 1024 * 1024;
            GifPanel.ShowDone(
                file,
                Tr($"{SnapshotTexts.Dimensions(size)} · {SnapshotTexts.Length(seconds)} · {SnapshotTexts.Size(result.Bytes)} · {(fits ? "passt für Discord" : "zu groß für Discord")}",
                    $"{SnapshotTexts.Dimensions(size)} · {SnapshotTexts.Length(seconds)} · {SnapshotTexts.Size(result.Bytes)} · " +
                    $"{(fits ? "fits Discord" : "too big for Discord")}"),
                frames);
        }
        catch (OperationCanceledException)
        {
            AdjustGifAfter(cts); // abgebrochen (oder Karte bzw. Editor zu)
        }
        catch (Exception ex)
        {
            Log.Error($"GIF aus \"{_clip.Path}\" ist fehlgeschlagen", ex);
            AdjustGifAfter(cts);
            if (!_closed)
            {
                await Dialogs.ErrorAsync(Tr($"Das GIF hat nicht geklappt.\n\n{Shorten(ex.Message)}", $"The GIF didn't work.\n\n{Shorten(ex.Message)}"));
            }
        }
        finally
        {
            FinishGifRun(cts);
            cts.Dispose();
            DeleteWorkFolder(layerFolder);
        }
    }

    private void FinishGifRun(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_gifCts, cts))
        {
            _gifCts = null;
            TimelineView.GifRangeLocked = false;
        }
    }

    private void AdjustGifAfter(CancellationTokenSource cts)
    {
        FinishGifRun(cts);
        if (!_closed)
        {
            AdjustGif();
        }
    }

    private void ShowGifProgress(GifProgress progress, double seconds)
    {
        var frames = GifPlanner.FrameCount(seconds, progress.Size.Fps, App.Settings.Snapshots.GifBoomerang);
        GifPanel.SetProgress(
            progress.Fraction,
            progress.Attempt > 1 ? Tr("War noch zu groß, mache es kleiner …", "It was still too big, making it smaller …") : Tr("Mache GIF …", "Making GIF …"),
            Tr($"Bild {Math.Round(progress.Fraction * frames):0} von {frames} · {SnapshotTexts.Dimensions(progress.Size)}",
                $"Frame {Math.Round(progress.Fraction * frames):0} of {frames} · {SnapshotTexts.Dimensions(progress.Size)}"));
    }

    // ---------- Fertiges GIF ----------

    /// <summary>Das fertige GIF, falls es noch da ist (liegt nur 2 Tage im Zwischenspeicher).</summary>
    private string? FinishedGif()
    {
        if (GifPanel.Step != GifStep.Done || _gifFile is not { } file)
        {
            return null;
        }

        if (File.Exists(file))
        {
            return file;
        }

        GifPanel.ShowNote(Tr("Das GIF liegt nicht mehr im Zwischenspeicher. Mach es über „Nochmal anpassen“ einfach neu.",
            "The GIF is no longer in the cache. Just make it again with “Adjust again”."), problem: true);
        return null;
    }

    private async Task CopyGifAsync()
    {
        if (FinishedGif() is not { } file)
        {
            return;
        }

        if (await ClipboardFiles.SetFileAsync(file))
        {
            GifPanel.ShowNote(Tr("Kopiert. In Discord einfach Strg+V drücken.", "Copied. Just press Ctrl+V in Discord."));
        }
        else
        {
            GifPanel.ShowNote(Tr("Kopieren ging nicht, ein anderes Programm blockiert die Zwischenablage. Nochmal drücken oder das GIF reinziehen.",
                "Copying didn't work, another program is blocking the clipboard. Press again or drag the GIF in."), problem: true);
        }
    }

    private async Task SaveGifAsAsync()
    {
        if (FinishedGif() is not { } file)
        {
            return;
        }

        SetPlaying(false);
        var extension = Path.GetExtension(file);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Tr("GIF speichern", "Save GIF"),
            FileName = Path.GetFileNameWithoutExtension(_clip.Path) + extension,
            InitialDirectory = Directory.Exists(App.ExportFolder) ? App.ExportFolder : Path.GetDirectoryName(_clip.Path),
            Filter = $"{extension.TrimStart('.').ToUpperInvariant()}|*{extension}",
            DefaultExt = extension,
            AddExtension = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        try
        {
            await Task.Run(() => File.Copy(file, dialog.FileName, overwrite: true));
            GifPanel.ShowNote(Tr($"Gespeichert in {SnapshotTexts.Folder(Path.GetDirectoryName(dialog.FileName) ?? "")}.",
                $"Saved to {SnapshotTexts.Folder(Path.GetDirectoryName(dialog.FileName) ?? "")}."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"GIF konnte nicht nach \"{dialog.FileName}\" gespeichert werden", ex);
            GifPanel.ShowNote(Tr($"Speichern ging nicht: {Shorten(ex.Message)}", $"Saving didn't work: {Shorten(ex.Message)}"), problem: true);
        }
    }

    private void ShowGifInExplorer()
    {
        if (FinishedGif() is not { } file)
        {
            return;
        }

        try
        {
            ShellFiles.ShowInExplorer(file);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log.Error($"Explorer für \"{file}\" ging nicht auf", ex);
        }
    }
}
