using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClipManager.Audio;
using ClipManager.Core;
using ClipManager.Core.Editing;
using ClipManager.Core.Media;
using ClipManager.Core.Storage;
using ClipManager.Views;

namespace ClipManager.Editor;

/// <summary>
/// Eigene Stimme aufnehmen und als Objekt einfügen (Kev, 30.12.2026). Beim Sprechen läuft der Clip so mit, wie er am Ende aussieht
/// (ohne Rausgeschnittenes, mit Zeitlupe), deshalb liegt danach jedes Wort an der richtigen Stelle (<see cref="VoiceLayout"/>).
/// Im Clip ist die Aufnahme ein Sound-Objekt mit <see cref="OverlayItem.VoiceId"/>; Schnitte und Lautstärke stecken schon in der Datei.
/// </summary>
public partial class EditorView
{
    private const double CountSeconds = 0.8;

    private bool _voiceOpen;

    // Die Aufnahme auf der Karte
    private string? _voicePath;
    private float[] _voiceSamples = [];
    private VoiceEdit? _voiceEdit;
    private TimeSpan _voiceAt;

    /// <summary>Die Aufnahme ist schon im Clip und wird geändert, null = noch nicht eingefügt.</summary>
    private string? _voiceId;

    /// <summary>Eine eingefügte Aufnahme wurde neu aufgenommen und noch nicht übernommen.</summary>
    private bool _voiceRetaken;

    /// <summary>
    /// Fertig aufgenommen, aber die Karte vor dem Einfügen geschlossen. Der Mikro-Knopf fängt trotzdem immer vorne an (Kev, 30.12.2026),
    /// dort holt „Letzte Aufnahme“ sie zurück. Bleibt bis zum Verlassen des Clips.
    /// </summary>
    private readonly Stack<(string Path, VoiceEdit Edit, TimeSpan At, string? Id, bool Duck)> _voiceWaiting = new();

    /// <summary>Karte am Titel verschoben: links und unten (sie wächst nach oben). Gilt, bis Clippy zugeht, null = mittig über dem Filmstreifen.</summary>
    private static Point? _voiceMoved;

    /// <summary>Wird gerade fertig gerechnet. Solange bleibt alles andere gesperrt, sonst landet sie bei einer anderen Aufnahme.</summary>
    private bool _voiceFinishing;

    // Aufnehmen. Jeder Versuch hat eine Nummer: was zu einem alten gehört, wird ignoriert
    private bool _voiceRecording;
    private int _voiceTake;
    private VoiceRecorder? _voiceRecorder;
    private long _voiceCountFrom;
    private long _voicePlayFrom;
    private long? _voiceFirstFrame;
    private bool _voiceCutsWereOff;

    // Verspätung der Vorschau beim Überspringen von Schnitten (siehe VoiceFile.CatchUp)
    private IReadOnlyList<SpeedPiece> _voicePieces = [];
    private readonly List<(double At, double Seconds)> _voiceLate = [];
    private TimeSpan _voiceLastPosition;
    private (double At, TimeSpan Position)? _voiceJump;

    private bool _voiceMuted;
    private VoicePlayer? _voicePlayer;
    private long _voiceFrameAt;
    private readonly float[] _voiceLatest = new float[VoiceSpectrum.Window];

    private void InitVoice()
    {
        VoicePanel.CloseRequested += (_, _) => LeaveVoice();
        VoicePanel.RecordRequested += (_, _) => _ = RecordVoiceAsync();
        VoicePanel.FinishRequested += (_, _) => _ = FinishVoiceAsync();
        VoicePanel.PlayRequested += (_, _) => ListenVoice();
        VoicePanel.StopRequested += (_, _) =>
        {
            if (_voicePlayer != null)
            {
                SetPlaying(false);
                StopVoiceListening();
            }
        };
        VoicePanel.InsertRequested += (_, _) => _ = InsertVoiceAsync();
        VoicePanel.ResumeRequested += (_, _) => ResumeVoice();
        VoicePanel.Dragged += (_, by) => MoveVoice(by);
        VoicePanel.OptionsChanged += (_, _) => SaveVoiceSettings();
        VoicePanel.SizeChanged += (_, _) => PositionVoice();
        ZoomCardLayer.SizeChanged += (_, _) => PositionVoice();
        TimelineView.Rendered += (_, _) =>
        {
            if (_voiceOpen)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PositionVoice);
            }
        };
    }

    private static void SaveVoiceSettings()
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

    /// <summary>Lautstärke-Regler, oder still, solange man aufnimmt oder die Aufnahme anhört.</summary>
    private void ApplyPreviewVolume()
    {
        var volume = _voiceMuted ? 0 : VolumeSlider.Value;
        if (Player != null)
        {
            Player.Volume = volume;
        }

        if (_audio != null)
        {
            _audio.Volume = (float)volume;
        }
    }

    private void MuteClip(bool mute)
    {
        _voiceMuted = mute;
        ApplyPreviewVolume();
    }

    // ---------- Karte auf und zu ----------

    private void AddVoice_Click(object sender, RoutedEventArgs e) => OpenVoice();

    /// <summary>Klick auf einen Sound: Sprachaufnahme oder normale Sound-Karte. Fehlt die Aufnahme, geht nur die.</summary>
    private void OpenSound(OverlayItem item)
    {
        if (item.IsVoice && File.Exists(item.VoicePath))
        {
            OpenVoice(item);
        }
        else
        {
            OpenSoundCard(item.Id);
        }
    }

    /// <param name="item">Balken einer Aufnahme, die schon im Clip ist. Null = neue Aufnahme.</param>
    private void OpenVoice(OverlayItem? item = null)
    {
        CloseTools();
        if (_timeline == null || _closed || IsFullscreen || _voiceRecording || _voiceFinishing)
        {
            return;
        }

        if (item != null && _voiceOpen && _voiceId == item.VoiceId)
        {
            return; // schon offen (z.B. beim Verschieben des Balkens)
        }

        // Vor dem Auswählen des Balkens, sonst hält die offene Karte ihn für einen fremden
        if (item != null && !LoadVoice(item))
        {
            OpenSoundCard(item.Id);
            return;
        }

        // Selbst angehalten: nicht mehr von selbst starten, wenn der Ton fertig geladen ist
        _autoStartPending = false;
        _reopenPlay = false;
        EndPenMode();
        SetPlaying(false);
        StopVoiceListening();
        HideStillCard();
        CloseSoundCard();
        CloseDiscordSound();
        YieldGif();
        SelectZoom(null);
        SetShowObjects(true, persist: true);
        SelectOverlay(item?.Id);

        if (item == null)
        {
            PutVoiceAside();
            VoicePanel.DuckClip = App.Settings.Voice.DuckClip;
        }

        var wasOpen = _voiceOpen;
        _voiceOpen = true;
        ShowVoice();
        UpdateVoiceVisibility();
        if (!wasOpen)
        {
            Motion.FadeIn(VoicePanel, fromY: 8, durationMs: 160);
        }
    }

    private bool LoadVoice(OverlayItem item)
    {
        float[] samples;
        try
        {
            samples = VoiceFile.Read(item.VoicePath!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Error("Sprachaufnahme konnte nicht gelesen werden", ex);
            return false;
        }

        PutVoiceAside();
        _voiceSamples = samples;
        _voicePath = item.VoicePath;
        _voiceEdit = new VoiceEdit(_voiceSamples.Length / (double)AudioTrackCache.SampleRate, item.VoiceParts);
        _voiceId = item.VoiceId;
        _voiceRetaken = false;
        _voiceAt = VoiceStart();
        VoicePanel.DuckClip = item.DuckClip;
        return true;
    }

    /// <summary>Karte leeren.</summary>
    private void ForgetVoice()
    {
        (_voicePath, _voiceSamples, _voiceEdit, _voiceAt, _voiceId) = (null, [], null, default, null);
        _voiceRetaken = false;
    }

    /// <summary>Karte leeren, was noch nicht im Clip ist, aber für „Letzte Aufnahme“ merken.</summary>
    private void PutVoiceAside()
    {
        if (_voiceEdit != null && _voicePath != null && (_voiceId == null || _voiceRetaken))
        {
            _voiceWaiting.Push((_voicePath, _voiceEdit, _voiceAt, _voiceId, VoicePanel.DuckClip));
        }

        ForgetVoice();
    }

    /// <summary>„Letzte Aufnahme“: da weitermachen, wo man die Karte geschlossen hat.</summary>
    private void ResumeVoice()
    {
        if (!_voiceOpen || _voiceRecording || _voiceFinishing || !_voiceWaiting.TryPop(out var waiting))
        {
            return;
        }

        try
        {
            _voiceSamples = VoiceFile.Read(waiting.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Error("Sprachaufnahme konnte nicht gelesen werden", ex);
            ShowVoice();
            VoicePanel.ShowNote(Tr("Die Aufnahme ist nicht mehr da.", "The recording is gone."));
            return;
        }

        (_voicePath, _voiceEdit, _voiceAt, _voiceId) = (waiting.Path, waiting.Edit, waiting.At, waiting.Id);
        _voiceRetaken = _voiceId != null;
        VoicePanel.DuckClip = waiting.Duck;
        ShowVoice();
    }

    /// <summary>Passender Schritt: aufnehmen oder das bearbeiten, was da ist.</summary>
    private void ShowVoice()
    {
        if (_voiceEdit is { } edit)
        {
            VoicePanel.ShowEdit(_voiceSamples, edit, Tr($"ab {TimeText.Format(VoiceStart())}", $"from {TimeText.Format(VoiceStart())}"), VoiceBarsInClip().Count > 0);
        }
        else
        {
            VoicePanel.ShowStart(App.Settings.Voice, Tr("beginnt am Abspielkopf", "starts at the playhead"),
                _voiceWaiting.TryPeek(out var waiting) ? waiting.Edit.OutputLength : null);
        }
    }

    /// <summary>Balken der Aufnahme im Clip, leer solange sie nicht eingefügt ist.</summary>
    private List<OverlayItem> VoiceBarsInClip() =>
        _voiceId == null || _timeline == null ? [] : _timeline.Overlays.Where(o => o.VoiceId == _voiceId).OrderBy(o => o.Start).ToList();

    /// <summary>Wo im Clip die Aufnahme losgeht (der Balken kann inzwischen verschoben sein).</summary>
    private TimeSpan VoiceStart() => VoiceBarsInClip() is [var first, ..] ? TimeSpan.FromSeconds(first.Start) : _voiceAt;

    /// <summary>Balken der offenen Aufnahme gelöscht (oder per Rückgängig wieder da): dann heißt es „Einfügen“ statt „Übernehmen“.</summary>
    private void OnVoiceTimelineChanged()
    {
        if (_voiceOpen && _voiceId != null && VoicePanel.Step == VoiceStep.Edit)
        {
            VoicePanel.SetInserted(VoiceBarsInClip().Count > 0);
        }
    }

    /// <summary>Ein anderes Objekt ausgewählt: die Karte stört dann nur (und nähme ihm die Tasten weg).</summary>
    private void SyncVoice()
    {
        if (_voiceOpen && _selectedOverlay is { } id && (_voiceId == null || _timeline?.FindOverlay(id)?.VoiceId != _voiceId))
        {
            CloseVoice();
        }
    }

    /// <summary>✕ oder Esc. Beim Sprechen geht dabei nichts verloren: erst fertig machen, dann steht die Aufnahme auf der Karte.</summary>
    private void LeaveVoice()
    {
        if (_voiceRecording)
        {
            _ = FinishVoiceAsync();
        }
        else
        {
            CloseVoice();
        }
    }

    private void CloseVoice()
    {
        if (!_voiceOpen || _voiceRecording || _voiceFinishing)
        {
            return;
        }

        if (_voicePlayer != null)
        {
            SetPlaying(false);
            StopVoiceListening();
        }

        _voiceOpen = false;
        PutVoiceAside();

        var focused = VoicePanel.IsKeyboardFocusWithin;
        Motion.FadeOut(VoicePanel, done: UpdateVoiceVisibility);
        if (focused)
        {
            Focus(); // sonst gehen die Tasten des Editors nicht mehr
        }
    }

    /// <summary>Im Vollbild gibt es keine Zeitleiste: Karte solange nur verstecken.</summary>
    private void UpdateVoiceVisibility()
    {
        VoicePanel.Visibility = _voiceOpen && !IsFullscreen ? Visibility.Visible : Visibility.Collapsed;
        PositionVoice();
    }

    /// <summary>Am Titel gezogen: Karte mitnehmen, sie bleibt immer ganz im Fenster.</summary>
    private void MoveVoice(Vector by)
    {
        var left = Math.Clamp(Canvas.GetLeft(VoicePanel) + by.X, 0, Math.Max(0, ZoomCardLayer.ActualWidth - VoicePanel.ActualWidth));
        var top = Math.Clamp(Canvas.GetTop(VoicePanel) + by.Y, 0, Math.Max(0, ZoomCardLayer.ActualHeight - VoicePanel.ActualHeight));
        _voiceMoved = new Point(left, top + VoicePanel.ActualHeight);
        PositionVoice();
    }

    /// <summary>Mittig über dem Filmstreifen, oder da, wo man sie hingeschoben hat.</summary>
    private void PositionVoice()
    {
        if (VoicePanel.Visibility != Visibility.Visible || !TimelineView.IsVisible)
        {
            return;
        }

        if (VoicePanel.ActualHeight <= 0)
        {
            VoicePanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }

        var height = VoicePanel.ActualHeight > 0 ? VoicePanel.ActualHeight : VoicePanel.DesiredSize.Height;
        if (_voiceMoved is { } moved)
        {
            Canvas.SetLeft(VoicePanel, Math.Round(Math.Clamp(moved.X, 0, Math.Max(0, ZoomCardLayer.ActualWidth - VoicePanel.Width))));
            Canvas.SetTop(VoicePanel, Math.Round(Math.Clamp(moved.Y - height, 0, Math.Max(0, ZoomCardLayer.ActualHeight - height))));
            return;
        }

        double top;
        try
        {
            top = TimelineView.TransformToVisual(ZoomCardLayer).TransformBounds(TimelineView.StripRect).Top;
        }
        catch (InvalidOperationException)
        {
            return; // gerade umgehängt (Vollbild)
        }

        Canvas.SetLeft(VoicePanel, Math.Round(Math.Max(8, (ZoomCardLayer.ActualWidth - VoicePanel.Width) / 2)));
        Canvas.SetTop(VoicePanel, Math.Round(Math.Max(0, top - 14 - height)));
    }

    /// <summary>Tasten, solange die Karte offen ist. True = hier erledigt (oder die Karte braucht die Taste selbst).</summary>
    private bool HandleVoiceKey(KeyEventArgs e)
    {
        if (_voiceRecording)
        {
            // Beim Sprechen nichts verstellen, nur aufhören
            if (e.Key is Key.Space or Key.Enter or Key.Escape && !e.IsRepeat)
            {
                VoicePanel.PressMain();
            }

            e.Handled = true;
            return true;
        }

        if (_voiceFinishing)
        {
            e.Handled = true;
            return true;
        }

        if (!_voiceOpen || IsFullscreen || e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase)
        {
            return false;
        }

        if (VoicePanel.IsChoosing)
        {
            return true;
        }

        var editing = VoicePanel.Step == VoiceStep.Edit;
        switch (e.Key)
        {
            case Key.Escape:
                CloseVoice();
                break;
            case Key.Space when editing:
                if (!e.IsRepeat)
                {
                    VoicePanel.PressMain();
                }

                break;
            case Key.Delete or Key.Back when editing:
                VoicePanel.CutSelection();
                break;
            case Key.Z when editing && Keyboard.Modifiers == ModifierKeys.Control:
                VoicePanel.Undo();
                break;
            default:
                return false;
        }

        e.Handled = true;
        return true;
    }

    // ---------- Aufnehmen ----------

    private static double SecondsSince(long stamp) => System.Diagnostics.Stopwatch.GetElapsedTime(stamp).TotalSeconds;

    private async Task RecordVoiceAsync()
    {
        if (_timeline is not { } timeline || _voiceRecording || _voiceFinishing || !_voiceOpen || _closed)
        {
            return;
        }

        if (App.LocateFfmpeg() == null)
        {
            VoicePanel.ShowNote(Tr("FFmpeg wurde nicht gefunden (siehe Einstellungen).", "FFmpeg was not found (see Settings)."));
            return;
        }

        SetPlaying(false);
        StopVoiceListening();

        // Nochmal aufnehmen fängt an derselben Stelle an
        var from = _voiceEdit != null ? VoiceStart() : Position;
        if (timeline.NextPlayable(from) is not { } start || timeline.Out - start < TimeSpan.FromSeconds(0.5))
        {
            VoicePanel.ShowNote(Tr("Ab hier ist im Clip nichts mehr übrig. Setz den Abspielkopf weiter nach vorne.",
                "There is nothing left in the clip from here. Move the playhead further to the front."));
            return;
        }

        var take = ++_voiceTake;
        _voiceRecording = true;
        _voiceFirstFrame = null;
        _voicePlayFrom = 0;
        _voiceCountFrom = 0;
        _voiceTakeStart = start;
        _voiceLate.Clear();
        _voiceJump = null;
        _voiceLastPosition = start;
        _voicePieces = SpeedMap.Pieces(
            timeline.KeptRanges.Where(k => k.End > start).Select(k => new TimeRange(k.Start > start ? k.Start : start, k.End)).ToList(), timeline.Speeds);

        // Der Clip läuft so, wie er am Ende aussieht. Solange ist alles andere gesperrt
        _voiceCutsWereOff = PreviewCutsCheck.IsChecked != true;
        PreviewCutsCheck.IsChecked = true;
        ZoomCardLayer.Background = Brushes.Transparent;
        Seek(start);
        VoicePanel.ShowRecording();

        VoiceRecorder recorder;
        try
        {
            var mic = App.Settings.Voice.Mic;
            var file = Path.Combine(App.ExportTempFolder, $"Stimme {Guid.NewGuid():N}.raw");
            recorder = await Task.Run(() => new VoiceRecorder(mic, file));
        }
        catch (Exception ex)
        {
            Log.Error("Mikro konnte nicht geöffnet werden", ex);
            if (take == _voiceTake && _voiceRecording)
            {
                StopVoiceRecording();
                ShowVoice();
                VoicePanel.ShowNote(MicError(ex));
            }

            return;
        }

        if (take != _voiceTake || !_voiceRecording || _closed)
        {
            _ = Task.Run(() => DropRecording(recorder));
            return;
        }

        _voiceRecorder = recorder;
        _voiceCountFrom = _voiceFrameAt = System.Diagnostics.Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += Voice_Rendering;
    }

    /// <summary>Hier fängt der Versuch an, der gerade läuft.</summary>
    private TimeSpan _voiceTakeStart;

    private static string MicError(Exception ex) => (uint)ex.HResult switch
    {
        0x80070005 => Tr("Windows lässt Clippy nicht an das Mikro. Schalte es in Windows ein: Einstellungen → Datenschutz und Sicherheit → Mikrofon.",
            "Windows doesn't let Clippy use the microphone. Turn it on in Windows: Settings → Privacy & security → Microphone."),
        0x80070490 => Tr("Windows findet kein Mikro. Ist es eingesteckt?", "Windows can't find a microphone. Is it plugged in?"),
        0x8889000A => Tr("Ein anderes Programm benutzt das Mikro gerade für sich allein.", "Another program is using the microphone exclusively."),
        _ => Tr($"Das Mikro geht nicht: {Shorten(ex.Message)}", $"The microphone doesn't work: {Shorten(ex.Message)}"),
    };

    /// <summary>Bei jedem Bild: runterzählen, Clip starten, Balken zeigen, Ende bemerken.</summary>
    private void Voice_Rendering(object? sender, EventArgs e)
    {
        if (_voiceRecorder is not { } recorder)
        {
            return;
        }

        var frame = SecondsSince(_voiceFrameAt);
        if (frame < 0.012)
        {
            return; // schnelle Monitore: mehr als 60 Bilder braucht es nicht
        }

        _voiceFrameAt = System.Diagnostics.Stopwatch.GetTimestamp();
        var frames = recorder.Frames;
        if (_voicePlayFrom == 0)
        {
            var left = App.Settings.Voice.Countdown ? 3 - (int)(SecondsSince(_voiceCountFrom) / CountSeconds) : 0;
            if (left > 0)
            {
                if (_voiceCountShown != left)
                {
                    _voiceCountShown = left;
                    VoicePanel.ShowCount(left);
                }

                VoicePanel.ShowSound(null, 0, 0, frame);
                return;
            }

            _voiceCountShown = 0;
            VoicePanel.ShowCount(null);
            MuteClip(!App.Settings.Voice.HearClip);
            SetPlaying(true);
            _voicePlayFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        // Die Aufnahme zählt ab dem Moment, in dem der Clip wirklich läuft
        if (_voiceFirstFrame == null)
        {
            var ran = (Position - _voiceTakeStart).TotalSeconds;
            if (ran > 0.001)
            {
                var speed = _timeline?.SpeedAt(_voiceTakeStart) ?? 1;
                _voiceFirstFrame = Math.Max(0, frames - (long)(Math.Min(0.3, ran / speed) * recorder.Rate));
            }
            else if (SecondsSince(_voicePlayFrom) > 1.5)
            {
                _voiceFirstFrame = frames;
            }
        }

        recorder.CopyLatest(_voiceLatest);
        var bands = VoiceSpectrum.Bands(_voiceLatest, recorder.Rate, VoiceBars.Count);
        var sum = 0.0;
        foreach (var sample in _voiceLatest)
        {
            sum += sample * sample;
        }

        var level = Math.Clamp((20 * Math.Log10(Math.Sqrt(sum / _voiceLatest.Length) + 1e-6) + 55) / 45, 0, 1);
        var seconds = _voiceFirstFrame is { } first ? Math.Max(0, frames - first) / (double)recorder.Rate : 0;
        VoicePanel.ShowSound(bands, level, seconds, frame);
        if (_voiceFirstFrame != null)
        {
            WatchVoiceJumps(seconds);
        }

        // Clip zu Ende (oder angehalten), Mikro weg oder zu lang
        if (!_playing || recorder.Failed || seconds >= VoiceFile.MaxSeconds)
        {
            _ = FinishVoiceAsync();
        }
    }

    private int _voiceCountShown;

    /// <summary>Hat der Clip einen Schnitt übersprungen, kurz danach messen, wie viel länger das gedauert hat als im fertigen Clip.</summary>
    private void WatchVoiceJumps(double seconds)
    {
        var position = Position;
        if (_voicePieces.Any(p => p.Range.Start > _voiceLastPosition && p.Range.Start <= position && !_voicePieces.Any(q => q.Range.End == p.Range.Start)))
        {
            _voiceJump = (seconds, position);
        }

        _voiceLastPosition = position;
        if (_voiceJump is { } jump && position - jump.Position > TimeSpan.FromMilliseconds(60))
        {
            _voiceJump = null;
            var late = seconds - SpeedMap.ToOutput(_voicePieces, position).TotalSeconds - _voiceLate.Sum(l => l.Seconds);
            if (late is > 0.02 and < 2)
            {
                _voiceLate.Add((jump.At, late));
            }
        }
    }

    /// <summary>Clip anhalten, Sperre weg, alles wieder wie vorher. Gibt das Mikro zurück, das noch geschlossen werden muss.</summary>
    private VoiceRecorder? StopVoiceRecording()
    {
        CompositionTarget.Rendering -= Voice_Rendering;
        var recorder = _voiceRecorder;
        _voiceRecorder = null;
        _voiceTake++;
        _voiceRecording = false;
        _voiceCountShown = 0;
        VoicePanel.ShowCount(null);
        SetPlaying(false);
        MuteClip(false);
        if (_voiceCutsWereOff)
        {
            PreviewCutsCheck.IsChecked = false;
        }

        ZoomCardLayer.Background = null;
        return recorder;
    }

    private static void DropRecording(VoiceRecorder recorder)
    {
        recorder.Dispose();
        _ = TempFiles.DeleteFileAsync(recorder.Path);
    }

    /// <summary>Nochmal aufs Mikro geklickt: Aufnahme fertig rechnen und zum Bearbeiten zeigen.</summary>
    private async Task FinishVoiceAsync()
    {
        if (!_voiceRecording)
        {
            return;
        }

        var failed = _voiceRecorder?.Failed == true;
        var first = _voiceFirstFrame;
        var start = _voiceTakeStart;
        var recorder = StopVoiceRecording();
        Seek(start);
        if (recorder == null || first == null || recorder.Frames - first.Value < recorder.Rate * 0.2)
        {
            // Noch beim Runterzählen oder gleich wieder aufgehört: nichts Neues, was schon da war, bleibt
            if (recorder != null)
            {
                _ = Task.Run(() => DropRecording(recorder));
            }

            ShowVoice();
            if (failed)
            {
                VoicePanel.ShowNote(Tr("Das Mikro ist weg. Ist es noch eingesteckt?", "The microphone is gone. Is it still plugged in?"));
            }

            return;
        }

        _voiceFinishing = true;
        ZoomCardLayer.Background = Brushes.Transparent;
        VoicePanel.SetBusy(true);
        var take = _voiceTake;
        var late = _voiceLate.ToList();
        var wav = recorder.Path + ".wav";
        try
        {
            var ffmpeg = App.LocateFfmpeg()?.Ffmpeg ?? throw new FileNotFoundException("FFmpeg");
            var (peak, path, samples) = await Task.Run(async () =>
            {
                recorder.Dispose();
                var loudest = VoiceFile.FromCapture(recorder.Path, recorder.Channels, recorder.Rate, first.Value, wav);
                if (late.Count > 0)
                {
                    VoiceFile.Write(wav, recorder.Rate, VoiceFile.CatchUp(VoiceFile.Read(wav), recorder.Rate, late));
                }

                var (imported, _) = await OverlaySounds.ImportAsync(App.ProcessRunner, ffmpeg, wav, OverlaySoundFolder);
                return (loudest, imported, VoiceFile.Read(imported));
            });
            if (_closed || take != _voiceTake)
            {
                return;
            }

            // Ersetzt eine eingefügte Aufnahme erst mit „Übernehmen“
            _voiceAt = start;
            _voicePath = path;
            _voiceSamples = samples;
            _voiceEdit = new VoiceEdit(samples.Length / (double)AudioTrackCache.SampleRate);
            _voiceRetaken = _voiceId != null;
            ShowVoice();
            if (peak < VoiceFile.SilentPeak)
            {
                VoicePanel.ShowNote(Tr("Vom Mikro kam nichts an. Ist es stumm geschaltet oder das falsche ausgewählt?",
                    "Nothing came in from the microphone. Is it muted, or is the wrong one selected?"));
            }
            else if (failed)
            {
                VoicePanel.ShowNote(Tr("Das Mikro war plötzlich weg. Bis dahin ist alles da.", "The microphone was suddenly gone. Everything up to then is here."));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Sprachaufnahme konnte nicht fertig gemacht werden", ex);
            if (!_closed)
            {
                ShowVoice();
                VoicePanel.ShowNote(Tr($"Das hat nicht geklappt: {Shorten(ex.Message)}", $"That didn't work: {Shorten(ex.Message)}"));
            }
        }
        finally
        {
            _voiceFinishing = false;
            ZoomCardLayer.Background = null;
            VoicePanel.SetBusy(false);
            _ = TempFiles.DeleteFileAsync(recorder.Path);
            _ = TempFiles.DeleteFileAsync(wav);
        }
    }

    // ---------- Anhören ----------

    /// <summary>Die Aufnahme mit allen Änderungen, das Bild läuft ohne seinen Ton mit.</summary>
    private void ListenVoice()
    {
        if (_timeline == null || _voiceEdit is not { } edit || _voiceRecording)
        {
            return;
        }

        SetPlaying(false);
        StopVoiceListening();
        var samples = VoiceFile.Render(_voiceSamples, AudioTrackCache.SampleRate, edit);
        if (samples.Length == 0)
        {
            return;
        }

        Seek(_timeline.NextPlayable(VoiceStart()) ?? VoiceStart());
        MuteClip(true);
        SetPlaying(true);
        _voicePlayer = VoicePlayer.TryPlay(samples, (float)VolumeSlider.Value);
        if (_voicePlayer == null)
        {
            SetPlaying(false);
            MuteClip(false);
            VoicePanel.ShowNote(Tr("Anhören ging nicht. Einfügen kannst du sie trotzdem.", "Couldn't play it. You can still insert it."));
            return;
        }

        VoicePanel.SetPlaying(true);
        CompositionTarget.Rendering += VoiceListening_Rendering;
    }

    private void VoiceListening_Rendering(object? sender, EventArgs e)
    {
        if (_voicePlayer is not { } player)
        {
            return;
        }

        VoicePanel.ShowPlayPosition(player.Position);

        // Fertig, oder der Clip wurde angehalten (Klick ins Video, Zeitleiste)
        if (player.IsDone || !_playing)
        {
            SetPlaying(false);
            StopVoiceListening();
        }
    }

    private void StopVoiceListening()
    {
        if (_voicePlayer is not { } player)
        {
            return;
        }

        _voicePlayer = null;
        CompositionTarget.Rendering -= VoiceListening_Rendering;
        player.Dispose();
        MuteClip(false);
        VoicePanel.SetPlaying(false);
    }

    // ---------- Einfügen ----------

    private async Task InsertVoiceAsync()
    {
        if (_timeline is not { } timeline || _voiceEdit is not { } edit || _voicePath is not { } path || _voiceRecording)
        {
            return;
        }

        SetPlaying(false);
        StopVoiceListening();
        VoicePanel.SetBusy(true);
        var card = edit;
        edit = new VoiceEdit(card.Length, card.Parts.ToList()); // ändert man derweil noch etwas, zählt es hier nicht mehr
        string baked;
        try
        {
            baked = await Task.Run(() => VoiceFile.Bake(path, edit));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Error("Sprachaufnahme konnte nicht eingefügt werden", ex);
            VoicePanel.ShowNote(Tr($"Das hat nicht geklappt: {Shorten(ex.Message)}", $"That didn't work: {Shorten(ex.Message)}"));
            return;
        }
        finally
        {
            VoicePanel.SetBusy(false);
        }

        if (_closed || !ReferenceEquals(card, _voiceEdit))
        {
            return;
        }

        var bars = VoiceBarsInClip();
        var item = bars is [var old, ..] ? old.Clone() : new OverlayItem
        {
            Kind = OverlayKind.Sound,
            SoundName = VoiceName(timeline),
            Color = "#26B07A",
            W = 0.2,
            H = 0.2,
        };
        item.SoundPath = baked;
        item.SoundLength = edit.OutputLength;
        item.VoiceId ??= Guid.NewGuid().ToString("N");
        item.VoicePath = path;
        item.VoiceParts = edit.Parts.Count == 0 ? null : edit.Parts.ToList();
        item.DuckClip = VoicePanel.DuckClip;

        var duration = timeline.Duration.TotalSeconds;
        List<OverlayItem> placed;
        if (bars.Count > 0)
        {
            item.FadeOut = bars[^1].FadeOut;

            // Neu aufgenommen: die alten Kürzungen passen nicht mehr
            placed = bars[0].VoicePath == path
                ? VoiceLayout.Replace(bars, item, new VoiceEdit(edit.Length, bars[0].VoiceParts), edit, timeline.KeptRanges, timeline.Speeds, duration)
                : VoiceLayout.Place(item, bars[0].Start, timeline.KeptRanges, timeline.Speeds, duration);
        }
        else
        {
            placed = VoiceLayout.Place(item, _voiceAt.TotalSeconds, timeline.KeptRanges, timeline.Speeds, duration);
        }

        if (placed.Count == 0)
        {
            VoicePanel.ShowNote(Tr("An der Stelle ist im Clip nichts mehr übrig, da passt die Aufnahme nicht hin.",
                "There is nothing left in the clip at that point, the recording doesn't fit there."));
            return;
        }

        var added = timeline.SetVoice(item.VoiceId, placed);
        foreach (var bar in added)
        {
            LoadSoundPeaks(bar);
        }

        ForgetVoice(); // steht jetzt im Clip
        CloseVoice();
        SetShowObjects(true, persist: true);
        SelectOverlay(added[0].Id);
        Seek(TimeSpan.FromSeconds(added[0].Start));
    }

    /// <summary>„Aufnahme 1“, „Aufnahme 2“ …</summary>
    private static string VoiceName(EditTimeline timeline)
    {
        for (var n = 1; ; n++)
        {
            var name = Tr($"Aufnahme {n}", $"Recording {n}");
            if (timeline.Overlays.All(o => o.SoundName != name))
            {
                return name;
            }
        }
    }

    /// <summary>Clip wird geschlossen oder gelöscht: Mikro und Ton sofort freigeben.</summary>
    private void EndVoice()
    {
        StopVoiceListening();
        if (_voiceRecording && StopVoiceRecording() is { } recorder)
        {
            _ = Task.Run(() => DropRecording(recorder));
        }

        _voiceOpen = false;
        UpdateVoiceVisibility();
    }
}
