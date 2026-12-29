using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClipManager.Core;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Library;
using ClipManager.Core.Storage;
using ClipManager.Views;
using Wpf.Ui.Controls;

namespace ClipManager.Editor;

/// <summary>
/// Kurzer Sound fürs Discord-Soundboard (Kev, 28.12.2026): in einer Tonspur eine Stelle aufziehen, im Menü „Als Discord-Sound …“.
/// Die Karte (<see cref="DiscordSoundCard"/>) sitzt wie die GIF-Karte über der Zeitleiste, die Stelle ist in der Spur grün.
/// Es zählt immer die Spur, in der gezogen wurde. Hochladen macht man in Discord selbst.
/// </summary>
public partial class EditorView
{
    private bool _discordSoundOpen;
    private int _discordSoundTrack;
    private TimeRange _discordSoundRange;
    private CancellationTokenSource? _discordSoundCts;
    private Task _discordSoundTask = Task.CompletedTask;

    /// <summary>Gerechneter Sound für genau die jetzige Stelle, null = muss (neu) gerechnet werden.</summary>
    private string? _discordSoundReady;

    /// <summary>Fertige Datei mit dem gewählten Namen.</summary>
    private string? _discordSoundFile;

    private MediaPlayer? _discordSoundPlayer;
    private readonly DispatcherTimer _discordSoundTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
    private bool _discordSoundNamed;

    private void InitDiscordSound()
    {
        DiscordSoundPanel.CloseRequested += (_, _) => CloseDiscordSound();
        DiscordSoundPanel.ListenRequested += (_, _) => _ = ListenDiscordSoundAsync();
        DiscordSoundPanel.MakeRequested += (_, _) => _ = MakeDiscordSoundAsync();
        DiscordSoundPanel.AgainRequested += (_, _) =>
        {
            StopDiscordSound();
            DiscordSoundPanel.ShowSetup();
            OnDiscordSoundTimelineChanged();
        };
        DiscordSoundPanel.SaveAsRequested += (_, _) => _ = SaveDiscordSoundAsync();
        DiscordSoundPanel.DragRequested += (_, _) =>
        {
            if (FinishedDiscordSound() is { } file)
            {
                DragOut(DiscordSoundPanel, file);
            }
        };
        DiscordSoundPanel.SizeChanged += (_, _) => PositionDiscordSound();
        ZoomCardLayer.SizeChanged += (_, _) => PositionDiscordSound();
        TimelineView.Rendered += (_, _) =>
        {
            if (_discordSoundOpen)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PositionDiscordSound);
            }
        };
        TimelineView.DiscordSoundRangeChanged += (_, range) => SetDiscordSoundRange(range);
        _discordSoundTimer.Tick += (_, _) => ShowDiscordSoundPosition();
    }

    // ---------- Karte auf und zu ----------

    /// <summary>Eintrag im Menü nach dem Aufziehen in einer Spur. Fehlt, wenn der Bereich ganz außerhalb des Clips liegt.</summary>
    private (string, SymbolRegular, Action) DiscordSoundMenuItem(int track, TimeSpan start, TimeSpan end) =>
        _timeline is not { } timeline || end <= timeline.In || start >= timeline.Out
            ? default
            : (Tr("Als Discord-Sound …", "As Discord sound …"), SymbolRegular.SoundWaveCircle24, () => OpenDiscordSound(track, new TimeRange(start, end)));

    private void OpenDiscordSound(int track, TimeRange selection)
    {
        if (_timeline is not { } timeline || _closed || IsFullscreen || track >= timeline.Tracks.Count)
        {
            return;
        }

        // Die anderen Karten sitzen an derselben Stelle.
        SetPlaying(false);
        HideStillCard();
        SelectZoom(null);
        SelectOverlay(null);
        YieldGif();
        CloseVoice();

        if (!_discordSoundNamed)
        {
            _discordSoundNamed = true;
            DiscordSoundPanel.SoundName = ClipGames.FromName(_clip.Name) is { } game ? DiscordSound.FileName(ClipGames.Pretty(game)) : "";
        }

        var wasOpen = _discordSoundOpen;
        _discordSoundOpen = true;
        _discordSoundTrack = track;
        DiscordSoundPanel.ShowSetup();
        SetDiscordSoundRange(ClipSelection.Fit(selection, timeline.In, timeline.Out, timeline.KeptRanges, timeline.Speeds, DiscordSound.Limits));
        UpdateDiscordSoundVisibility();
        if (!wasOpen)
        {
            Motion.FadeIn(DiscordSoundPanel, fromY: 8, durationMs: 160);
        }
    }

    private void CloseDiscordSound()
    {
        if (!_discordSoundOpen)
        {
            return;
        }

        _discordSoundOpen = false;
        ForgetDiscordSound();
        TimelineView.DiscordSound = null;
        Motion.FadeOut(DiscordSoundPanel, done: UpdateDiscordSoundVisibility);
        if (DiscordSoundPanel.IsKeyboardFocusWithin)
        {
            Focus(); // sonst gehen die Tasten des Editors nicht mehr
        }
    }

    /// <summary>Im Vollbild gibt es keine Zeitleiste: Karte solange nur verstecken.</summary>
    private void UpdateDiscordSoundVisibility()
    {
        DiscordSoundPanel.Visibility = _discordSoundOpen && !IsFullscreen ? Visibility.Visible : Visibility.Collapsed;
        if (IsFullscreen)
        {
            StopDiscordSound();
        }

        PositionDiscordSound();
    }

    /// <summary>Mittig über dem grünen Bereich und über dem Filmstreifen, aber nicht neben die Zeitleiste hinaus.</summary>
    private void PositionDiscordSound()
    {
        if (DiscordSoundPanel.Visibility != Visibility.Visible || !TimelineView.IsVisible)
        {
            return;
        }

        var (width, height) = (DiscordSoundPanel.ActualWidth, DiscordSoundPanel.ActualHeight);
        if (width <= 0 || height <= 0)
        {
            DiscordSoundPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            (width, height) = (DiscordSoundPanel.DesiredSize.Width, DiscordSoundPanel.DesiredSize.Height);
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

        var strip = toLayer.TransformBounds(TimelineView.StripRect);
        var middle = toLayer.Transform(new Point(TimelineView.XOf(Middle(_discordSoundRange)), 0)).X;
        var left = Math.Clamp(middle - width / 2, strip.Left - 4, Math.Max(strip.Left - 4, strip.Right + 4 - width));
        Canvas.SetLeft(DiscordSoundPanel, Math.Round(Math.Clamp(left, 8, Math.Max(8, ZoomCardLayer.ActualWidth - width - 8))));
        Canvas.SetTop(DiscordSoundPanel, Math.Round(Math.Max(0, strip.Top - 14 - height)));
    }

    // ---------- Einstellen ----------

    private void SetDiscordSoundRange(TimeRange range)
    {
        ForgetDiscordSound();
        _discordSoundRange = range;
        if (DiscordSoundPanel.IsDone)
        {
            DiscordSoundPanel.ShowSetup(); // nach dem fertigen Sound verschoben: neuer Sound
        }

        RefreshDiscordSound();
    }

    /// <summary>Zeitleiste geändert (Schnitte, Tempo, stumme Stellen, Plugins): Bereich nachziehen und neu rechnen lassen.</summary>
    private void OnDiscordSoundTimelineChanged()
    {
        if (_timeline is not { } timeline || !_discordSoundOpen || DiscordSoundPanel.IsDone)
        {
            return;
        }

        SetDiscordSoundRange(ClipSelection.Fit(_discordSoundRange, timeline.In, timeline.Out, timeline.KeptRanges, timeline.Speeds, DiscordSound.Limits));
    }

    private void RefreshDiscordSound()
    {
        var seconds = DiscordSoundSeconds();
        DiscordSoundPanel.ShowNote(null);
        DiscordSoundPanel.SetRange(DiscordSoundTrackName, _discordSoundRange, seconds);
        TimelineView.DiscordSound = (_discordSoundTrack, _discordSoundRange);
        TimelineView.DiscordSoundLabel = $"Sound {SnapshotTexts.Length(seconds)}";
    }

    private string DiscordSoundTrackName => _discordSoundTrack < _trackRows.Count
        ? _trackRows[_discordSoundTrack].Name
        : Tr($"Spur {_discordSoundTrack + 1}", $"Track {_discordSoundTrack + 1}");

    private List<TimeRange> DiscordSoundKept() =>
        ClipSelection.KeptWithin(_timeline!.KeptRanges, _discordSoundRange.Start, _discordSoundRange.End);

    private double DiscordSoundSeconds() => ClipSelection.OutputLength(DiscordSoundKept(), _timeline!.Speeds).TotalSeconds;

    // ---------- Rechnen ----------

    /// <summary>Laufendes abbrechen, Ton aus, gerechnete Probe wegwerfen.</summary>
    private void ForgetDiscordSound()
    {
        _discordSoundCts?.Cancel();
        StopDiscordSound();
        if (_discordSoundReady is { } old)
        {
            _discordSoundReady = null;
            _ = TempFiles.DeleteFileAsync(old);
        }
    }

    /// <summary>Den Sound für die jetzige Stelle (einmal gerechnet, dann gemerkt). Null = ging nicht, Meldung steht auf der Karte.</summary>
    private async Task<string?> RenderDiscordSoundAsync()
    {
        if (_discordSoundReady is { } ready && File.Exists(ready))
        {
            return ready;
        }

        if (_timeline is not { } timeline || !_discordSoundOpen || _discordSoundCts != null || _closed)
        {
            return null;
        }

        if (App.LocateFfmpeg() is not { } ffmpeg)
        {
            DiscordSoundPanel.ShowNote(Tr("FFmpeg wurde nicht gefunden (siehe Einstellungen).", "FFmpeg was not found (see Settings)."), problem: true);
            return null;
        }

        CaptureEffectStates();
        var kept = DiscordSoundKept();
        if (kept.Count == 0)
        {
            return null;
        }

        var cts = new CancellationTokenSource();
        _discordSoundCts = cts;
        DiscordSoundPanel.ShowNote(null);
        DiscordSoundPanel.SetBusy(true);
        string? mix = null;
        try
        {
            var name = DiscordSoundTrackName;
            var solo = timeline.Solo(_discordSoundTrack);
            if (App.Settings.VstPlugins && solo.HasActiveEffects)
            {
                mix = await RenderEffectsMixAsync(_clip, solo, kept[0].Start, kept[^1].End, null, cts.Token)
                    ?? throw new InvalidOperationException(Tr("Der Ton ließ sich nicht holen.", "The audio couldn't be read."));
            }

            cts.Token.ThrowIfCancellationRequested();
            var output = Path.Combine(App.ExportTempFolder, "discord-sound-" + Guid.NewGuid().ToString("N")[..8] + ".mp3");
            var request = new DiscordSoundRequest(
                ffmpeg.Ffmpeg, mix ?? _clip.Path, output, kept, solo.Tracks[_discordSoundTrack], timeline.Speeds.ToList(), Premixed: mix != null);
            var run = Task.Run(() => new DiscordSoundExporter().RunAsync(request, cts.Token));
            _discordSoundTask = run;
            var result = await run;
            if (cts.IsCancellationRequested)
            {
                _ = TempFiles.DeleteFileAsync(output);
                return null;
            }

            if (result.Success)
            {
                return _discordSoundReady = output;
            }

            DiscordSoundPanel.ShowNote(result.Silent
                ? Tr($"Hier ist auf „{name}“ nichts zu hören.", $"There is nothing to hear on “{name}” here.")
                : Tr($"Das hat nicht geklappt: {Shorten(result.Error)}", $"That didn't work: {Shorten(result.Error)}"), problem: true);
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Error($"Discord-Sound aus \"{_clip.Path}\" ist fehlgeschlagen", ex);
            if (!cts.IsCancellationRequested)
            {
                DiscordSoundPanel.ShowNote(Tr($"Das hat nicht geklappt: {Shorten(ex.Message)}", $"That didn't work: {Shorten(ex.Message)}"), problem: true);
            }

            return null;
        }
        finally
        {
            _discordSoundCts = null;
            cts.Dispose();
            DiscordSoundPanel.SetBusy(false);
            if (mix != null)
            {
                _ = TempFiles.DeleteFileAsync(mix);
            }
        }
    }

    private async Task MakeDiscordSoundAsync()
    {
        StopDiscordSound();
        if (await RenderDiscordSoundAsync() is not { } sound || !_discordSoundOpen)
        {
            return;
        }

        try
        {
            var file = ExportCommand.FreePath(App.ExportTempFolder, DiscordSound.FileName(DiscordSoundPanel.SoundName), ".mp3");
            File.Copy(sound, file);
            _discordSoundFile = file;
            DiscordSoundPanel.ShowDone(file, $"{SnapshotTexts.Length(DiscordSoundSeconds())} · {SnapshotTexts.Size(new FileInfo(file).Length)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Discord-Sound konnte nicht abgelegt werden", ex);
            DiscordSoundPanel.ShowNote(Tr($"Das hat nicht geklappt: {Shorten(ex.Message)}", $"That didn't work: {Shorten(ex.Message)}"), problem: true);
        }
    }

    // ---------- Anhören ----------

    /// <summary>Spielt genau die Datei, die auch in Discord landet (Lautstärke wie die Vorschau). Nochmal drücken = Stopp.</summary>
    private async Task ListenDiscordSoundAsync()
    {
        if (_discordSoundPlayer != null)
        {
            StopDiscordSound();
            return;
        }

        SetPlaying(false);
        var file = DiscordSoundPanel.IsDone ? FinishedDiscordSound() : await RenderDiscordSoundAsync();
        if (file == null || !_discordSoundOpen || IsFullscreen || _discordSoundPlayer != null)
        {
            return;
        }

        var player = new MediaPlayer { Volume = App.Settings.PreviewVolume };
        player.MediaEnded += (_, _) => StopDiscordSound(player);
        player.MediaFailed += (_, e) =>
        {
            Log.Error("Discord-Sound ließ sich nicht abspielen", e.ErrorException);
            StopDiscordSound(player);
            DiscordSoundPanel.ShowNote(Tr("Anhören ging nicht. Speichern kannst du ihn trotzdem.", "Couldn't play it. You can still save it."), problem: true);
        };
        _discordSoundPlayer = player;
        DiscordSoundPanel.SetListening(true);
        player.Open(new Uri(file));
        player.Play();
        _discordSoundTimer.Start();
    }

    /// <param name="only">Nur, wenn noch dieser Sound läuft (späte Meldung eines schon beendeten).</param>
    private void StopDiscordSound(MediaPlayer? only = null)
    {
        if (_discordSoundPlayer is not { } player || (only != null && !ReferenceEquals(only, player)))
        {
            return;
        }

        _discordSoundPlayer = null;
        _discordSoundTimer.Stop();
        player.Stop();
        player.Close();
        TimelineView.DiscordSoundPosition = null;
        DiscordSoundPanel.SetListening(false);
    }

    private void ShowDiscordSoundPosition()
    {
        if (_discordSoundPlayer is { } player && _timeline is { } timeline)
        {
            TimelineView.DiscordSoundPosition = ClipSelection.OriginalAt(DiscordSoundKept(), timeline.Speeds, player.Position.TotalSeconds);
        }
    }

    // ---------- Fertiger Sound ----------

    private string? FinishedDiscordSound()
    {
        if (DiscordSoundPanel.IsDone && _discordSoundFile is { } file && File.Exists(file))
        {
            return file;
        }

        DiscordSoundPanel.ShowNote(Tr("Der Sound liegt nicht mehr im Zwischenspeicher. Mach ihn über „Nochmal anpassen“ einfach neu.",
            "The sound is no longer in the cache. Just make it again with “Adjust again”."), problem: true);
        return null;
    }

    private async Task SaveDiscordSoundAsync()
    {
        if (FinishedDiscordSound() is not { } file)
        {
            return;
        }

        StopDiscordSound();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Tr("Sound speichern", "Save sound"),
            FileName = Path.GetFileName(file),
            InitialDirectory = Directory.Exists(App.ExportFolder) ? App.ExportFolder : Path.GetDirectoryName(_clip.Path),
            Filter = "MP3|*.mp3",
            DefaultExt = ".mp3",
            AddExtension = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        try
        {
            await Task.Run(() => File.Copy(file, dialog.FileName, overwrite: true));
            var folder = SnapshotTexts.Folder(Path.GetDirectoryName(dialog.FileName) ?? "");
            DiscordSoundPanel.ShowNote(Tr($"Gespeichert in {folder}.", $"Saved to {folder}."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Discord-Sound konnte nicht nach \"{dialog.FileName}\" gespeichert werden", ex);
            DiscordSoundPanel.ShowNote(Tr($"Speichern ging nicht: {Shorten(ex.Message)}", $"Saving didn't work: {Shorten(ex.Message)}"), problem: true);
        }
    }
}
