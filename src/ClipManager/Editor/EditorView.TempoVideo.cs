using System.Windows;
using ClipManager.Core.Media;

namespace ClipManager.Editor;

/// <summary>
/// Zeitlupe/Zeitraffer in der Vorschau: Das Bild kommt dort aus FFmpeg (<see cref="TempoVideo"/>). Der Windows-Player springt
/// dahinter schon hinter die Stelle, wartet und übernimmt erst wieder, wenn er wirklich passend zum Ton läuft.
/// </summary>
public partial class EditorView
{
    /// <summary>So weit hinter der Tempo-Stelle wartet der Windows-Player.</summary>
    private const double HandoverAfter = 0.5;

    private TempoVideo? _tempoVideo;
    private bool _tempoVideoFailed;
    private bool _toldOldTempo;

    // So lange braucht der Windows-Player nach Play, bis das Bild läuft (Sekunden), wird aus den letzten Starts gelernt.
    private double _playerStartDelay = 0.1;

    /// <summary>Ohne Tonspuren oder FFmpeg bleibt nur der Windows-Player mit SpeedRatio.</summary>
    private bool UsesTempoVideo => _audio != null && !_tempoVideoFailed && TempoInPreview && App.LocateFfmpeg() != null;

    /// <summary>Beim Abspielen aus dem Timer. true = gerade kümmert sich das hier ums Bild, nicht am Player drehen.</summary>
    private bool UpdateTempoVideo(TimeSpan pos)
    {
        if (_timeline == null || _reopening || !UsesTempoVideo)
        {
            StopTempoVideo(hide: true);
            if (!_toldOldTempo && !_reopening && TempoInPreview && _timeline is { Speeds.Count: > 0 })
            {
                _toldOldTempo = true;
                Log.Info($"Zeitlupen-Vorschau nur über den Windows-Player (Spuren {_timeline.Tracks.Count}, Ton bereit: {_audio != null}, FFmpeg-Bilder fehlgeschlagen: {_tempoVideoFailed})");
            }

            return false;
        }

        var at = pos.TotalSeconds;
        var section = TempoFrames.Section(_timeline.Speeds, at);
        if (_tempoVideo == null)
        {
            if (section is not { } next)
            {
                TempoPicture.Visibility = Visibility.Collapsed;
                return false;
            }

            _tempoVideo = StartTempoVideo(next, at);
            if (_tempoVideo == null)
            {
                return false;
            }
        }

        var video = _tempoVideo;
        if (video.Failed)
        {
            _tempoVideoFailed = true;
            LeaveTempoVideo(pos);
            return false;
        }

        if (at < video.Start)
        {
            // Noch nicht so weit. Wurde die Stelle inzwischen geändert, von vorne.
            if (section is not { } s || Math.Abs(s.Start - video.Start) > 0.001)
            {
                StopTempoVideo(hide: true);
            }

            return false;
        }

        // Die Stelle kann beim Abspielen länger, kürzer oder gelöscht werden, oder gleich danach kommt die nächste.
        var end = section is { } now && now.Start <= at ? now.End : Math.Min(video.End, at);
        if (Math.Abs(end - video.End) > 0.001)
        {
            video.End = end;
            video.PlayerWaitsAt = null;
            video.PlayerStartedAt = null;
        }

        if (!video.Shown)
        {
            if (at > video.End + HandoverAfter)
            {
                // Die Stelle ist vorbei, bevor FFmpeg das erste Bild hatte.
                LeaveTempoVideo(pos);
                return false;
            }

            return true;
        }

        HandOver(video, at);
        return _tempoVideo != null;
    }

    // Seit wann sich nichts mehr geändert hat, erst dann wird im Stand etwas vorbereitet.
    private DateTime _tempoVideoQuietSince;

    /// <summary>
    /// Angehalten kurz vor oder in einer Tempo-Stelle: die ersten Bilder schon holen, damit es beim Abspielen sofort
    /// losgeht. Ohne das fehlten sie genau dann, wenn man die neue Zeitlupe gleich ansehen will.
    /// </summary>
    private void PrepareTempoVideo()
    {
        var section = _timeline != null && !_reopening && UsesTempoVideo ? TempoFrames.Section(_timeline.Speeds, _pausedAt.TotalSeconds) : null;
        if (_tempoVideo is { } video && !FitsTempoVideo(video, section, _pausedAt.TotalSeconds))
        {
            StopTempoVideo(hide: false);
            _tempoVideoQuietSince = DateTime.UtcNow;
        }

        // Inzwischen liegt die Stelle fertig bereit: die vorbereitete Fassung ohne Vorrat ersetzen
        if (_tempoVideo is { Shown: false, UsesStore: false, Start: var start } && _tempoStore is { Ready: true } filled && Math.Abs(filled.Start - start) < 0.001
            && filled.At(Math.Max(_pausedAt.TotalSeconds, start)) != null)
        {
            StopTempoVideo(hide: false);
        }

        if (section is { } next && _tempoVideo == null && DateTime.UtcNow - _tempoVideoQuietSince > TimeSpan.FromMilliseconds(300))
        {
            _tempoVideo = StartTempoVideo(next, _pausedAt.TotalSeconds);
        }
    }

    /// <summary>Was schon bereitliegt, passt zu dieser Stelle.</summary>
    private static bool FitsTempoVideo(TempoVideo video, (double Start, double End, double MaxSpeed)? section, double at) =>
        section is { } s && !video.Shown && Math.Abs(Math.Max(at, s.Start) - video.From) < 0.001
        && Math.Abs(s.Start - video.Start) < 0.001 && Math.Abs(s.End - video.End) < 0.001 && Math.Abs(s.MaxSpeed - video.MaxSpeed) < 0.001;

    /// <summary>Nach einem Sprung. Was dafür schon bereitliegt, bleibt.</summary>
    private void SeekTempoVideo(TimeSpan t)
    {
        if (_tempoVideo is { PlayerWaitsAt: null } video && _timeline != null
            && FitsTempoVideo(video, TempoFrames.Section(_timeline.Speeds, t.TotalSeconds), t.TotalSeconds))
        {
            TempoPicture.Visibility = Visibility.Collapsed;
            return;
        }

        StopTempoVideo(hide: true);
        _tempoVideoQuietSince = DateTime.UtcNow;
    }

    private TempoVideo? StartTempoVideo((double Start, double End, double MaxSpeed) section, double at)
    {
        var (vw, vh) = VideoPixelSize();
        if (App.LocateFfmpeg() is not { } ffmpeg || vw <= 0 || vh <= 0)
        {
            return null;
        }

        var format = TempoFormat(section.MaxSpeed, vw, vh);
        var (size, storeFps) = format(TempoVideo.Level);
        var store = _tempoStore is { } s && s.Matches(_playPath, section.Start, section.End, storeFps, size.Width, size.Height) ? s : null;
        return new TempoVideo(TempoPicture, ffmpeg, _playPath, Math.Max(at, section.Start), section, format, () => _playing ? Position : null, store);
    }

    /// <summary>Bildgröße und Bilder/s je Stufe.</summary>
    private Func<int, ((int Width, int Height) Size, double Fps)> TempoFormat(double maxSpeed, double vw, double vh)
    {
        // Mit Zoom-Effekt wird das Bild vergrößert gezeigt, dann lieber mehr Punkte.
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(VideoFrame);
        var zoom = _timeline!.Zooms.Count > 0 ? 2 : 1;
        var (shownW, shownH, fps) = (VideoFrame.ActualWidth * dpi.DpiScaleX * zoom, VideoFrame.ActualHeight * dpi.DpiScaleY * zoom, _fps);
        return level => (TempoFrames.SizeFor(vw, vh, shownW, shownH, maxSpeed, level), TempoFrames.FpsFor(fps, maxSpeed, level));
    }

    // Die Stelle, in der man gerade ist oder die als nächste kommt, liegt fertig im Speicher
    private TempoStore? _tempoStore;
    private (string File, double Start, double End, double Fps, int Width, int Height) _tempoStoreWanted;
    private DateTime _tempoStoreWantedSince;

    /// <summary>Hält den Vorrat passend zu Stelle, Tempo und Fenstergröße. Kurz warten, weil sich beim Ziehen alles dauernd ändert.</summary>
    private void KeepTempoStore(double at)
    {
        if (_timeline == null || _reopening || !UsesTempoVideo || App.LocateFfmpeg() is not { } ffmpeg)
        {
            return;
        }

        var section = TempoFrames.Section(_timeline.Speeds, at, double.MaxValue) ?? TempoFrames.Section(_timeline.Speeds, 0, double.MaxValue);
        var (vw, vh) = VideoPixelSize();
        if (section is not { } s || vw <= 0 || vh <= 0 || VideoFrame.ActualWidth <= 0)
        {
            return;
        }

        var (size, fps) = TempoFormat(s.MaxSpeed, vw, vh)(TempoVideo.Level);
        if (_tempoStore is { } there && there.Matches(_playPath, s.Start, s.End, fps, size.Width, size.Height))
        {
            return;
        }

        var wanted = (_playPath, s.Start, s.End, fps, size.Width, size.Height);
        if (wanted != _tempoStoreWanted)
        {
            (_tempoStoreWanted, _tempoStoreWantedSince) = (wanted, DateTime.UtcNow);
            return;
        }

        if (DateTime.UtcNow - _tempoStoreWantedSince < TimeSpan.FromMilliseconds(300))
        {
            return;
        }

        DropTempoStore();
        var store = new TempoStore(_playPath, s.Start, s.End, fps, size.Width, size.Height, TempoStore.MemoryFor(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes));
        _tempoStore = store;
        _ = Task.Run(async () =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                await store.FillAsync(ffmpeg.Ffmpeg, ct => TempoVideo.ColorAsync(ffmpeg, store.File, ct)).ConfigureAwait(false);
                if (store.Ready)
                {
                    Log.Info($"Zeitlupen-Vorschau {store.Start:0.0}–{store.SectionEnd:0.0} s liegt bereit: {store.Count} Bilder {store.Width}×{store.Height} nach {clock.ElapsedMilliseconds} ms");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Zeitlupen-Vorschau bereitlegen", ex);
            }
        });
    }

    private void DropTempoStore()
    {
        _tempoStore?.Dispose();
        _tempoStore = null;
    }

    /// <summary>Windows-Player hinter der Tempo-Stelle bereitstellen, rechtzeitig starten und übernehmen lassen, wenn er passt.</summary>
    private void HandOver(TempoVideo video, double at)
    {
        if (video.PlayerWaitsAt is null && video.Tries >= 4)
        {
            // Der Windows-Player kommt hier nicht in Tritt. FFmpeg läuft ja, dann bleibt es dabei bis zum nächsten Halt oder Sprung
            return;
        }

        if (video.PlayerWaitsAt is not { } waitsAt)
        {
            waitsAt = Math.Max(video.End, at) + HandoverAfter + _playerStartDelay;
            video.PlayerWaitsAt = waitsAt;
            Player.Pause();
            SetVideoSpeed(1);
            if (waitsAt < LastPicture)
            {
                SetPlayerPosition(TimeSpan.FromSeconds(waitsAt));
            }
        }

        // Kurz vor dem Ende lohnt sich der Wechsel nicht mehr, dann läuft FFmpeg einfach bis zum Schluss.
        if (waitsAt >= LastPicture)
        {
            return;
        }

        if (video.PlayerStartedAt is not { } startedAt)
        {
            if (at >= waitsAt - _playerStartDelay)
            {
                _videoEnded = false;
                Player.Play();
                video.PlayerStartedAt = DateTime.UtcNow;
                video.Tries++;
            }

            return;
        }

        var shown = Player.Position.TotalSeconds;
        var behind = at - shown;
        var runs = shown > waitsAt + 0.05;
        if (runs && Math.Abs(behind) < 0.08)
        {
            StopTempoVideo(hide: true);
            return;
        }

        var waited = (DateTime.UtcNow - startedAt).TotalSeconds;
        if (runs && waited > 0.4 || waited > 3)
        {
            _playerStartDelay = Math.Clamp(_playerStartDelay + behind, 0, 2);
            if (video.Tries >= 4)
            {
                Player.Pause();
            }

            video.PlayerWaitsAt = null;
            video.PlayerStartedAt = null;
        }
    }

    private double LastPicture => Math.Min(_timeline!.Out.TotalSeconds, (_videoEnd ?? _timeline.Duration).TotalSeconds) - 0.1;

    /// <summary>Ohne FFmpeg-Bilder weiter: der Windows-Player muss selbst wieder an die richtige Stelle.</summary>
    private void LeaveTempoVideo(TimeSpan pos)
    {
        StopTempoVideo(hide: true);
        SetPlayerPosition(pos);
        _lastSeekAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Beendet FFmpeg. Beim Anhalten (<paramref name="hide"/> = false) bleibt das Bild stehen, bis man springt oder
    /// weiterspielt: der Windows-Player braucht dahinter noch, bis er dieselbe Stelle zeigt.
    /// </summary>
    private void StopTempoVideo(bool hide)
    {
        var video = _tempoVideo;
        _tempoVideo = null;
        video?.Stop();
        if (hide)
        {
            TempoPicture.Visibility = Visibility.Collapsed;
            TempoPicture.Source = null;
        }

        // Wartet der Player noch hinter der Stelle, muss er jetzt weiterlaufen.
        if (video is { PlayerWaitsAt: not null, PlayerStartedAt: null } or { PlayerWaitsAt: null, Tries: >= 4 } && _playing)
        {
            Player.Play();
        }
    }
}
