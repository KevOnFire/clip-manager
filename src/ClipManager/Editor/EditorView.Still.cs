using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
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
/// Standbild (Kev, 21.12.2026, Variante A): Kamera-Knopf, Strg+C oder Rechtsklick ins Video kopieren genau das Bild, das
/// gerade zu sehen ist, in Originalgröße (mit Objekten und Zoom). Unten rechts im Video erscheint eine Meldung mit
/// Vorschaubild zum Ziehen und Knöpfen zum Speichern. Geholt wird das Bild von FFmpeg (<see cref="StillExporter"/>).
/// </summary>
public partial class EditorView
{
    /// <summary>So lange bleibt die Meldung stehen (mit der Maus darüber länger).</summary>
    private readonly DispatcherTimer _stillTimer = new() { Interval = TimeSpan.FromSeconds(15) };

    private CancellationTokenSource? _stillCts;
    private Task _stillTask = Task.CompletedTask;
    private Task<string?>? _colorSpace;
    private bool _stillBusy;
    private bool _stillShown;

    /// <summary>Das Bild aus der Meldung, liegt als PNG im Zwischenspeicher.</summary>
    private StillShot? _still;

    /// <summary>Gerade wird etwas aus Clippy rausgezogen (Bild oder GIF): nicht aus Versehen wieder in den Clip einfügen.</summary>
    private bool _ownDrag;

    private bool _videoMenuArmed;

    private sealed class StillShot(string png, long frame, int width, int height, bool isArea)
    {
        public string Png { get; } = png;

        /// <summary>Bildnummer wie links in der Abspielleiste.</summary>
        public long Frame { get; } = frame;

        public string Size { get; } = $"{width}×{height}";

        /// <summary>Nur ein Bereich vom Bild (heißt beim Speichern „Ausschnitt“ statt „Bild“).</summary>
        public bool IsArea { get; } = isArea;

        /// <summary>Das Bild als JPG, sobald JPG gewählt wurde (null = hat nicht geklappt).</summary>
        public Task<string?>? Jpg { get; set; }

        /// <summary>Hierhin wurde es per „Speichern“ gelegt (nochmal drücken soll keine zweite Datei machen).</summary>
        public string? SavedTo { get; set; }
    }

    private static bool StillAsJpg => App.Settings.Snapshots.StillExtension == ".jpg";

    private void InitStills()
    {
        StillCard.SetFormat(StillAsJpg);
        StillCard.CloseRequested += (_, _) => HideStillCard();
        StillCard.SaveRequested += (_, _) => _ = SaveStillAsync(null);
        StillCard.SaveAsRequested += (_, _) => _ = SaveStillAsAsync();
        StillCard.DragRequested += (_, _) => DragStill();
        StillCard.FormatChanged += (_, jpg) => SetStillFormat(jpg);
        StillCard.MouseEnter += (_, _) => _stillTimer.Stop();
        StillCard.MouseLeave += (_, _) => RestartStillTimer();
        _stillTimer.Tick += (_, _) => HideStillCard();
    }

    /// <summary>Größe des Standbilds in Pixeln.</summary>
    private (int Width, int Height) StillSize()
    {
        var (width, height) = VideoPixelSize();
        return width > 0 ? ((int)width, (int)height) : (1920, 1080);
    }

    /// <summary>
    /// Bild an der aktuellen Stelle holen und kopieren (oder gleich im Export-Ordner speichern).
    /// Mit <paramref name="area"/> nur dieser Bereich, der wird kopiert und gespeichert (Kev, 29.12.2026).
    /// </summary>
    private async Task TakeStillAsync(bool save, PixelRect? area = null)
    {
        EndArea();
        if (_timeline == null || _closed || _stillBusy)
        {
            return;
        }

        if (App.LocateFfmpeg() is not { } ffmpeg)
        {
            await Dialogs.ErrorAsync(Tr("FFmpeg wurde nicht gefunden. Ohne FFmpeg geht kein Bild (siehe Einstellungen).",
                "FFmpeg was not found. Images don't work without FFmpeg (see Settings)."));
            return;
        }

        var position = Position;
        var frame = FrameStep.Index(position, _fps) + 1;
        var (width, height) = StillSize();
        var (shotWidth, shotHeight) = area is { } a ? (a.Width, a.Height) : (width, height);

        _stillBusy = true;
        var cts = new CancellationTokenSource();
        _stillCts = cts;
        if (!save)
        {
            FlashVideo();
        }

        StillCard.ShowBusy(Tr($"{shotWidth}×{shotHeight} · Bild {frame}", $"{shotWidth}×{shotHeight} · Frame {frame}"));
        ShowStillCard();

        string? layerFolder = null;
        try
        {
            // Nur was gerade zu sehen ist: Objekte an dieser Stelle, Zoom nur, wenn ihn die Vorschau auch zeigt.
            List<OverlayLayer>? layers = null;
            if (Features.Overlays && _timeline.Overlays.Any(o => o.IsVisual && o.IsVisibleAt(position)))
            {
                layerFolder = Path.Combine(App.ExportTempFolder, "objekte-" + Guid.NewGuid().ToString("N")[..8]);
                layers = OverlayVisuals.RenderLayers(_timeline.Overlays.Where(o => o.IsVisual), width, height, layerFolder, position);
            }

            var request = new StillRequest(
                ffmpeg.Ffmpeg,
                _clip.Path,
                ExportCommand.OutputPath(App.ExportTempFolder, _clip.Path, StillName(frame, area != null), ".png"),
                position,
                _fps,
                width,
                height,
                layers,
                _zoomTransformed ? _timeline.Zooms.Select(z => z.Clone()).ToList() : null,
                await ColorSpaceAsync(ffmpeg),
                area);
            var run = Task.Run(() => new StillExporter(App.ProcessRunner).RunAsync(request, cts.Token));
            _stillTask = run;
            var result = await run;
            if (_closed)
            {
                return;
            }

            if (!result.Success || result.OutputPath is not { } png)
            {
                StillCard.ShowProblem(Tr("Das Bild ließ sich nicht holen", "Couldn't get the image"), Shorten(result.Error), usable: false);
                return;
            }

            StillCard.CanSave = true;
            var shot = new StillShot(png, frame, shotWidth, shotHeight, area != null);
            _still = shot;
            var image = await Task.Run(() => LoadThumbnail(png));
            if (StillAsJpg)
            {
                MakeStillJpg(shot);
            }

            if (_closed)
            {
                return;
            }

            if (save)
            {
                StillCard.ShowDone(Tr("Bild ist fertig", "Image is ready"), "", StillInfo(shot), image);
                await SaveStillAsync(null);
            }
            else if (area != null)
            {
                await CopyAndSaveAreaAsync(shot, image);
            }
            else if (await ClipboardFiles.SetImageAsync(png))
            {
                StillCard.ShowDone(Tr("Bild kopiert", "Image copied"), Tr("In Discord einfach Strg+V – oder das Bild links reinziehen.",
                    "Just press Ctrl+V in Discord – or drag the image on the left in."), StillInfo(shot), image);
            }
            else
            {
                StillCard.ShowDone(Tr("Bild ist fertig", "Image is ready"), "", StillInfo(shot), image);
                StillCard.ShowProblem(
                    Tr("Kopieren ging nicht", "Copying didn't work"), Tr("Ein anderes Programm blockiert die Zwischenablage. Nochmal Strg+C drücken oder das Bild links reinziehen.",
                        "Another program is blocking the clipboard. Press Ctrl+C again or drag the image on the left in."), usable: true);
            }
        }
        catch (OperationCanceledException)
        {
            // Editor wurde geschlossen oder der Clip freigegeben.
        }
        catch (Exception ex)
        {
            Log.Error($"Standbild bei {position} ist fehlgeschlagen", ex);
            StillCard.ShowProblem(Tr("Das Bild ließ sich nicht holen", "Couldn't get the image"), Shorten(ex.Message), usable: false);
        }
        finally
        {
            _stillBusy = false;
            if (ReferenceEquals(_stillCts, cts))
            {
                _stillCts = null;
            }

            cts.Dispose();
            DeleteWorkFolder(layerFolder);
            RestartStillTimer();
        }
    }

    /// <summary>Farbraum des Clips, einmal pro Clip gelesen (Bild und GIF brauchen ihn für echte Farben).</summary>
    private Task<string?> ColorSpaceAsync(FfmpegPaths ffmpeg) =>
        _colorSpace ??= Task.Run(() => VideoColor.ReadAsync(App.ProcessRunner, ffmpeg.Ffprobe, _clip.Path, CancellationToken.None));

    /// <summary>Zusatz im Dateinamen: „Bild 5635“ oder „Ausschnitt 5635“.</summary>
    private static string StillName(long frame, bool area) =>
        area ? Tr($"Ausschnitt {frame}", $"Area {frame}") : Tr($"Bild {frame}", $"Frame {frame}");

    /// <summary>Ein Bereich landet sofort in der Zwischenablage und im Export-Ordner, eine Meldung für beides.</summary>
    private async Task CopyAndSaveAreaAsync(StillShot shot, ImageSource? image)
    {
        var copied = await ClipboardFiles.SetImageAsync(shot.Png);
        StillCard.ShowDone(copied ? Tr("Bereich kopiert", "Area copied") : Tr("Bild ist fertig", "Image is ready"), "", StillInfo(shot), image);
        await SaveStillAsync(null); // zeigt „Bild gespeichert“ oder den Fehler
        if (_closed || !ReferenceEquals(_still, shot))
        {
            return;
        }

        if (!copied)
        {
            StillCard.ShowProblem(
                Tr("Kopieren ging nicht", "Copying didn't work"),
                shot.SavedTo != null
                    ? Tr("Ein anderes Programm blockiert die Zwischenablage. Gespeichert ist der Bereich, du kannst ihn auch links rausziehen.",
                        "Another program is blocking the clipboard. The area is saved, and you can drag it out on the left.")
                    : Tr("Ein anderes Programm blockiert die Zwischenablage. Zieh das Bild links raus.",
                        "Another program is blocking the clipboard. Drag the image on the left out."),
                usable: true);
        }
        else if (shot.SavedTo is { } file)
        {
            var folder = SnapshotTexts.Folder(Path.GetDirectoryName(file) ?? "");
            StillCard.ShowDone(Tr("Kopiert und gespeichert", "Copied and saved"),
                Tr($"In Discord einfach Strg+V. Liegt auch in {folder}", $"Just press Ctrl+V in Discord. Also in {folder}"), StillInfo(shot), null);
        }
        else
        {
            StillCard.ShowProblem(Tr("Kopiert, aber nicht gespeichert", "Copied, but not saved"),
                Tr("Speichern ging nicht. Versuch es mit „Speichern unter …“.", "Saving didn't work. Try “Save as …”."), usable: true);
        }

        UpdateStillSave();
    }

    /// <summary>„Speichern“ weg, solange der Bereich schon in diesem Format gespeichert ist (wie in der Vorschau).</summary>
    private void UpdateStillSave() => StillCard.CanSave = !(_still is { IsArea: true, SavedTo: { } file }
        && string.Equals(Path.GetExtension(file), App.Settings.Snapshots.StillExtension, StringComparison.OrdinalIgnoreCase));

    private static BitmapSource? LoadThumbnail(string png)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache | BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelHeight = 216; // 72 im Bild, scharf bis 300 % Windows-Skalierung
            image.UriSource = new Uri(png);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException)
        {
            Log.Error($"Vorschaubild von \"{png}\" ging nicht", ex);
            return null;
        }
    }

    // ---------- Speichern, Ziehen, PNG/JPG ----------

    /// <summary>„1920×1080 · PNG · 2,9 MB · Bild 5635“, je nachdem was gespeichert und gezogen wird.</summary>
    private static string StillInfo(StillShot shot)
    {
        var jpg = StillAsJpg;
        var file = jpg ? (shot.Jpg is { IsCompletedSuccessfully: true, Result: { } done } ? done : null) : shot.Png;
        var size = "";
        try
        {
            size = file != null ? $" · {SnapshotTexts.Size(new FileInfo(file).Length)}" : "";
        }
        catch (IOException)
        {
            // Größe ist nur Zugabe
        }

        return Tr($"{shot.Size} · {(jpg ? "JPG" : "PNG")}{size} · Bild {shot.Frame}",
            $"{shot.Size} · {(jpg ? "JPG" : "PNG")}{size} · Frame {shot.Frame}");
    }

    private void SetStillFormat(bool jpg)
    {
        App.Settings.Snapshots.StillFormat = jpg ? SnapshotSettings.Jpg : SnapshotSettings.Png;
        SaveSnapshotSettings();
        if (_still is { } shot)
        {
            if (jpg)
            {
                MakeStillJpg(shot);
            }

            StillCard.SetInfo(StillInfo(shot));
            UpdateStillSave();
        }
    }

    private static void SaveSnapshotSettings()
    {
        try
        {
            App.SaveSettings();
        }
        catch (Exception ex)
        {
            Log.Error("Einstellungen konnten nicht gespeichert werden", ex);
        }
    }

    /// <summary>JPG gleich im Hintergrund machen, damit es beim Ziehen schon da ist.</summary>
    private async void MakeStillJpg(StillShot shot)
    {
        if (shot.Jpg != null || App.LocateFfmpeg() is not { } ffmpeg)
        {
            return;
        }

        var target = Path.ChangeExtension(shot.Png, ".jpg");
        shot.Jpg = Task.Run(async () =>
            await new StillExporter(App.ProcessRunner).SaveAsync(ffmpeg.Ffmpeg, shot.Png, target, CancellationToken.None) == null ? target : null);
        await shot.Jpg;
        if (ReferenceEquals(_still, shot) && !_closed)
        {
            StillCard.SetInfo(StillInfo(shot));
        }
    }

    /// <summary>Bild speichern: ohne Ziel in den Export-Ordner, als PNG oder JPG (je nach Umschalter bzw. Endung).</summary>
    private async Task SaveStillAsync(string? target)
    {
        if (_still is not { } shot || App.LocateFfmpeg() is not { } ffmpeg)
        {
            return;
        }

        var extension = App.Settings.Snapshots.StillExtension;
        string? error = null;
        if (target == null && shot.SavedTo is { } before && File.Exists(before)
            && string.Equals(Path.GetExtension(before), extension, StringComparison.OrdinalIgnoreCase))
        {
            target = before; // liegt schon da
        }
        else
        {
            var automatic = target == null;
            target ??= ExportCommand.OutputPath(App.ExportFolder, _clip.Path, StillName(shot.Frame, shot.IsArea), extension);
            error = await Task.Run(() => new StillExporter(App.ProcessRunner).SaveAsync(ffmpeg.Ffmpeg, shot.Png, target, CancellationToken.None));
            if (error == null && automatic)
            {
                shot.SavedTo = target;
            }
        }

        if (_closed || !ReferenceEquals(_still, shot))
        {
            return;
        }

        if (error == null)
        {
            StillCard.ShowDone(Tr("Bild gespeichert", "Image saved"), Tr($"Liegt jetzt in {SnapshotTexts.Folder(Path.GetDirectoryName(target) ?? "")}",
                $"Now in {SnapshotTexts.Folder(Path.GetDirectoryName(target) ?? "")}"), StillInfo(shot), null);
            UpdateStillSave();
        }
        else
        {
            StillCard.ShowProblem(Tr("Speichern ging nicht", "Saving didn't work"), Shorten(error), usable: true);
        }

        RestartStillTimer();
    }

    private async Task SaveStillAsAsync()
    {
        if (_still is not { } shot)
        {
            return;
        }

        SetPlaying(false);
        _stillTimer.Stop();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Tr("Bild speichern", "Save image"),
            FileName = Path.GetFileNameWithoutExtension(shot.Png),
            InitialDirectory = Directory.Exists(App.ExportFolder) ? App.ExportFolder : Path.GetDirectoryName(_clip.Path),
            Filter = Tr("PNG-Bild|*.png|JPG-Bild|*.jpg", "PNG image|*.png|JPG image|*.jpg"),
            FilterIndex = StillAsJpg ? 2 : 1,
            DefaultExt = App.Settings.Snapshots.StillExtension,
            AddExtension = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            await SaveStillAsync(dialog.FileName);
        }

        RestartStillTimer();
    }

    private void DragStill()
    {
        if (_still is not { } shot)
        {
            return;
        }

        var file = StillAsJpg && shot.Jpg is { IsCompletedSuccessfully: true, Result: { } jpg } ? jpg : shot.Png;
        _stillTimer.Stop();
        DragOut(StillCard, file);
        RestartStillTimer();
    }

    /// <summary>Fertige Datei aus Clippy rausziehen (Discord, Ordner). Kehrt erst nach dem Loslassen zurück.</summary>
    private void DragOut(DependencyObject source, string file)
    {
        if (!File.Exists(file))
        {
            return;
        }

        _ownDrag = true;
        try
        {
            DragDrop.DoDragDrop(source, new DataObject(DataFormats.FileDrop, new[] { file }), DragDropEffects.Copy);
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            Log.Error($"\"{file}\" konnte nicht gezogen werden", ex);
        }
        finally
        {
            _ownDrag = false;
        }
    }

    // ---------- Meldung ----------

    private void ShowStillCard()
    {
        _stillTimer.Stop();
        PositionStillCard();
        if (_stillShown)
        {
            return;
        }

        _stillShown = true;
        StillCard.Visibility = Visibility.Visible;
        Motion.FadeIn(StillCard, fromY: 8, durationMs: 180);
    }

    private void HideStillCard()
    {
        _stillTimer.Stop();
        if (!_stillShown)
        {
            return;
        }

        _stillShown = false;
        Motion.FadeOut(StillCard, done: () =>
        {
            if (_stillShown)
            {
                StillCard.Visibility = Visibility.Visible; // inzwischen schon das nächste Bild
            }
        });
    }

    private void RestartStillTimer()
    {
        _stillTimer.Stop();
        if (_stillShown && !_stillBusy && !_closed && !StillCard.IsMouseOver)
        {
            _stillTimer.Start();
        }
    }

    /// <summary>
    /// Unten rechts im Video. Sitzt dort schon die GIF-Karte oder die Anzeige vom KI-Verfolgen, dann links
    /// (neben dem Stift-Knopf).
    /// </summary>
    private void PositionStillCard()
    {
        var (side, bottom) = IsFullscreen ? (12, 12) : (28, 20);
        var gifOnTheRight = GifPanel.Visibility == Visibility.Visible
            && System.Windows.Controls.Canvas.GetLeft(GifPanel) + GifPanel.ActualWidth > ActualWidth - side - StillCard.Width;
        var left = !IsFullscreen && (gifOnTheRight || ZoomTrackHud.Visibility == Visibility.Visible);
        StillCard.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        StillCard.Margin = new Thickness(left ? side + 60 : side, 0, side, bottom);
    }

    /// <summary>Kurzer weißer Blitz über dem Bild, wie bei einer Kamera.</summary>
    private void FlashVideo()
    {
        if (!Motion.Enabled)
        {
            return;
        }

        StillFlash.Visibility = Visibility.Visible;
        var fade = new DoubleAnimation(0.9, 0, TimeSpan.FromMilliseconds(450)) { EasingFunction = new QuadraticEase(), FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) => StillFlash.Visibility = Visibility.Collapsed;
        StillFlash.BeginAnimation(OpacityProperty, fade);
    }

    // ---------- Rechtsklick ins Video ----------

    // Das Menü kommt nur, wenn auch das Drücken im Video war und dort niemand anderes den Rechtsklick braucht
    // (Objekt-Menü, Zoom-Punkt löschen).
    private void Video_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e) => _videoMenuArmed = false;

    private void Video_MouseRightButtonDown(object sender, MouseButtonEventArgs e) => _videoMenuArmed = true;

    private void Video_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var onVideo = VideoFrame.IsMouseOver || ReferenceEquals(e.OriginalSource, VideoArea) || ReferenceEquals(e.OriginalSource, VideoBorder);
        if (!_videoMenuArmed || !onVideo || _penMode || _timeline == null)
        {
            return;
        }

        _videoMenuArmed = false;
        e.Handled = true;
        var menu = BuildMenu(
            VideoArea,
            (Tr("Bild kopieren", "Copy image"), SymbolRegular.Camera24, () => _ = TakeStillAsync(save: false)),
            (Tr("Bild speichern", "Save image"), SymbolRegular.Save24, () => _ = TakeStillAsync(save: true)),
            (Tr("Bereich ausschneiden", "Select an area"), SymbolRegular.Cut24, StartArea),
            IsFullscreen || GifBusy ? default : (Tr("GIF von dieser Stelle …", "GIF from this point …"), SymbolRegular.Gif24, () => OpenGif()));
        DressStillItems(menu, 0, 2);
        menu.IsOpen = true;
    }

    // ---------- Aufräumen ----------

    /// <summary>
    /// Laufendes Bild und GIF abbrechen und kurz warten, bis FFmpeg den Clip losgelassen hat
    /// (vor dem Löschen oder Ersetzen der Datei, sonst sperrt Windows sie).
    /// </summary>
    private void StopSnapshots()
    {
        _clipReleased = true;
        _zoomTrackCts?.Cancel();
        _loadCts.Cancel();
        _stillTimer.Stop();
        _stillCts?.Cancel();
        _gifCts?.Cancel();
        ForgetDiscordSound();
        EndVoice();
        try
        {
            Task.WaitAll(new[] { _stillTask, _gifTask, _discordSoundTask, _zoomTrackTask, _colorSpace ?? Task.CompletedTask }, TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
            // abgebrochen
        }
    }

    private static void DeleteWorkFolder(string? folder)
    {
        if (folder == null || !Directory.Exists(folder))
        {
            return;
        }

        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"\"{folder}\" konnte nicht gelöscht werden", ex);
        }
    }

    private static string Shorten(string? text)
    {
        text = string.IsNullOrWhiteSpace(text) ? Tr("Unbekannter Fehler", "Unknown error") : text.Trim();
        return text.Length > 160 ? text[..160] + " …" : text;
    }
}
