using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipManager.Core;
using ClipManager.Core.Media;

namespace ClipManager.Editor;

/// <summary>
/// Zeigt über dem Windows-Player die Bilder einer Zeitlupe oder eines Zeitraffers (<see cref="TempoFrames"/>), immer
/// passend zu der Stelle, die gerade zu hören ist. Wird für jede Stelle neu angelegt.
/// Solange angehalten ist (<c>position</c> = null), liegen die ersten Bilder nur bereit.
/// Kommt der PC nicht nach, geht es mit kleineren Bildern weiter, statt immer weiter hinterherzuhängen.
/// </summary>
internal sealed class TempoVideo
{
    /// <summary>Bilder auf Vorrat (eins in Full HD hat 3 MB). Gleicht aus, wenn FFmpeg oder die Festplatte kurz stockt.</summary>
    private const int Ahead = 40;

    /// <summary>So weit darf das Bild höchstens hinter dem Ton liegen (Sekunden im Original).</summary>
    private const double MaxLag = 0.25;

    /// <summary>Stufe aus <see cref="TempoFrames.SizeFor"/>, die dieser PC schafft. Gilt, bis Clippy zugeht.</summary>
    private static int _level;

    public static int Level => _level;

    private static (string File, string? Color)? _lastColor;

    private readonly Image _target;
    private readonly FfmpegPaths _ffmpeg;
    private readonly string _file;
    private readonly Func<int, ((int Width, int Height) Size, double Fps)> _format;
    private readonly Func<TimeSpan?> _position;
    private Run _run;
    private readonly TempoStore? _store;
    private byte[]? _fromStore;
    private int _storeCount;
    private bool _stopped;

    // Läuft schon mit kleineren Bildern an und übernimmt, sobald eins davon dran ist
    private Run? _next;

    // Zeit des gezeigten Bildes und seit wann es hinterherhängt (Stopwatch), null = passt
    private double _shownTime;
    private long? _lagSince;

    // Fürs Protokoll: wie es gelaufen ist
    private int _shownCount;
    private double _worstLag;
    private long? _playedSince;
    private double _playedUntil;
    private bool _toldMissing;

    public TempoVideo(
        Image target,
        FfmpegPaths ffmpeg,
        string file,
        double from,
        (double Start, double End, double MaxSpeed) section,
        Func<int, ((int Width, int Height) Size, double Fps)> format,
        Func<TimeSpan?> position,
        TempoStore? store)
    {
        (_target, _ffmpeg, _file, _format, _position) = (target, ffmpeg, file, format, position);
        From = from;
        (Start, End, MaxSpeed) = section;
        _shownTime = from;
        // Was schon bereitliegt, kommt von dort, FFmpeg holt gleich das danach
        _store = store?.At(from) != null ? store : null;
        _run = StartRun(_store?.CoveredUntil ?? from, _level);
        CompositionTarget.Rendering += OnRendering;
    }

    /// <summary>Stelle des ersten Bildes, das FFmpeg liefert (Sekunden im Original).</summary>
    public double From { get; }

    public double MaxSpeed { get; }

    /// <summary>Ab hier wird gezeigt (Sekunden im Original).</summary>
    public double Start { get; }

    /// <summary>Ab hier darf der Windows-Player wieder übernehmen.</summary>
    public double End { get; set; }

    /// <summary>Hier liegen Bilder schon fertig im Speicher.</summary>
    public bool UsesStore => _store != null;

    /// <summary>Es ist schon ein Bild zu sehen.</summary>
    public bool Shown { get; private set; }

    /// <summary>FFmpeg liefert für diesen Clip keine Bilder.</summary>
    public bool Failed => _run.Failed;

    /// <summary>Hierhin ist der Windows-Player vorgesprungen und wartet (Sekunden), null = noch nicht.</summary>
    public double? PlayerWaitsAt { get; set; }

    /// <summary>Seit wann der Windows-Player dahinter wieder läuft, null = er wartet noch.</summary>
    public DateTime? PlayerStartedAt { get; set; }

    /// <summary>Wie oft der Windows-Player schon starten musste, um in Tritt zu kommen.</summary>
    public int Tries { get; set; }

    /// <summary>Hält an und beendet FFmpeg sofort, damit die Datei frei ist. Das letzte Bild bleibt stehen.</summary>
    public void Stop()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        if (_playedSince is not null)
        {
            Log.Info($"Zeitlupen-Vorschau {Start:0.0}–{End:0.0} s, gespielt bis {_playedUntil:0.0} s: {_run.Width}×{_run.Height}, {_run.Fps:0}/s, erstes Bild {_run.FirstMs} ms, {_shownCount} gezeigt ({_storeCount} aus dem Vorrat), höchstens {_worstLag:0.00} s hinterher, Player {Tries}×");
        }

        CompositionTarget.Rendering -= OnRendering;
        _run.Cts.Cancel();
        _next?.Cts.Cancel();
    }

    /// <summary>Ein FFmpeg-Lauf mit fester Bildgröße.</summary>
    private sealed class Run(double from, int level, (int Width, int Height) size, double fps)
    {
        public readonly CancellationTokenSource Cts = new();
        public readonly ConcurrentBag<byte[]> Free = new();
        public readonly Channel<(double Time, byte[] Pixels)> Frames = Channel.CreateBounded<(double, byte[])>(Ahead);
        public readonly double From = from;
        public readonly int Level = level;
        public readonly int Width = size.Width;
        public readonly int Height = size.Height;
        public readonly double Fps = fps;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public WriteableBitmap? Bitmap;
        public volatile bool Failed;

        /// <summary>FFmpeg ist am Ende der Datei, es kommt nichts mehr.</summary>
        public volatile bool Ended;

        /// <summary>FFmpeg schafft gerade nicht genug Bilder pro Sekunde.</summary>
        public volatile bool TooSlow;

        /// <summary>So lange hat das erste Bild gebraucht (ms), 0 = noch keins da.</summary>
        public volatile int FirstMs;
    }

    private Run StartRun(double from, int level)
    {
        level = Math.Min(level, TempoFrames.SlowestLevel);
        var (size, fps) = _format(level);
        var run = new Run(from, level, size, fps);
        if (level > _level)
        {
            _level = level;
            Log.Info($"Zeitlupen-Vorschau kommt nicht nach, jetzt mit {size.Width}×{size.Height} und {fps:0} Bildern/s");
        }

        if (_store is { ReachesEnd: true })
        {
            run.Ended = true;
            return run;
        }

        _ = Task.Run(() => ReadAsync(run), CancellationToken.None);
        return run;
    }

    /// <summary>Farbraum des Clips, fragt ffprobe nur einmal.</summary>
    public static async Task<string?> ColorAsync(FfmpegPaths ffmpeg, string file, CancellationToken ct)
    {
        if (_lastColor is { } known && known.File == file)
        {
            return known.Color;
        }

        var color = await VideoColor.ReadAsync(App.ProcessRunner, ffmpeg.Ffprobe, file, ct).ConfigureAwait(false);
        _lastColor = (file, color);
        return color;
    }

    private async Task ReadAsync(Run run)
    {
        var ct = run.Cts.Token;
        try
        {
            var color = await ColorAsync(_ffmpeg, _file, ct).ConfigureAwait(false);
            var count = 0;
            var first = 0.0;
            await foreach (var frame in TempoFrames.ReadAsync(
                _ffmpeg.Ffmpeg, _file, run.From, run.Fps, run.Width, run.Height, color,
                () => run.Free.TryTake(out var b) ? b : new byte[Nv12.Size(run.Width, run.Height)], ct).ConfigureAwait(false))
            {
                count++;
                if (count == 1)
                {
                    first = run.Clock.Elapsed.TotalSeconds;
                    run.FirstMs = Math.Max(1, (int)(first * 1000));
                }
                else if (count == Ahead - 5)
                {
                    // Bis hier war immer Platz im Vorrat, FFmpeg lief also so schnell, wie es kann
                    run.TooSlow = (count - 1) / (run.Clock.Elapsed.TotalSeconds - first) < TempoFrames.NeededRate(run.Fps, MaxSpeed);
                }

                await run.Frames.Writer.WriteAsync(frame, ct).ConfigureAwait(false);
            }

            if (count == 0 && !ct.IsCancellationRequested)
            {
                Log.Error($"Zeitlupen-Vorschau für \"{_file}\": FFmpeg liefert kein Bild ab {run.From:0.0} s");
                run.Failed = true;
            }

            run.Ended = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error($"Zeitlupen-Vorschau für \"{_file}\" fehlgeschlagen", ex);
            run.Failed = true;
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var position = _position()?.TotalSeconds;
        if (!Shown && _next is null && _run.TooSlow && _run.Level < TempoFrames.SlowestLevel && (position is null || position < Start))
        {
            // Noch nichts zu sehen, also gleich kleiner anfangen. Der volle Vorrat bleibt, falls es vorher losgeht
            _next = StartRun(_run.From, _run.Level + 1);
        }

        if (position is not { } at || at < Start)
        {
            if (!Shown && _next is { FirstMs: > 0 } ready)
            {
                SwitchTo(ready);
            }

            return;
        }

        _playedSince ??= Stopwatch.GetTimestamp();
        _playedUntil = at;
        if (!_toldMissing && !Shown && Stopwatch.GetElapsedTime(_playedSince.Value).TotalSeconds > 2)
        {
            _toldMissing = true;
            Log.Info($"Zeitlupen-Vorschau: nach 2 s noch kein Bild zu sehen (erstes Bild {_run.FirstMs} ms, 0 = keins)");
        }

        if (_store?.At(at) is { } stored)
        {
            if (!ReferenceEquals(stored, _fromStore))
            {
                _fromStore = stored;
                Show(ref _storeBitmap, stored, _store.Width, _store.Height);
                _shownCount++;
                _storeCount++;
            }

            _shownTime = at;
            return;
        }

        if (_next is { } smaller && (smaller.Failed || smaller.Frames.Reader.TryPeek(out var first) && first.Time <= at + 0.001))
        {
            if (smaller.Failed)
            {
                (_next, _lagSince) = (null, null);
            }
            else
            {
                SwitchTo(smaller);
            }
        }

        var run = _run;
        byte[]? due = null;
        var time = 0.0;
        while (run.Frames.Reader.TryPeek(out var next) && next.Time <= at + 0.001 && run.Frames.Reader.TryRead(out next))
        {
            if (due != null)
            {
                run.Free.Add(due);
            }

            (time, due) = next;
        }

        if (due != null)
        {
            Show(ref run.Bitmap, due, run.Width, run.Height);
            _shownCount++;
            run.Free.Add(due);
        }

        CheckLag(run, at, due == null ? null : time);
    }

    private WriteableBitmap? _storeBitmap;

    private void Show(ref WriteableBitmap? target, byte[] pixels, int width, int height)
    {
        var bitmap = target ??= new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        bitmap.Lock();
        try
        {
            Nv12.ToBgr32(pixels, width, height, bitmap.BackBuffer, bitmap.BackBufferStride);
            bitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
        }
        finally
        {
            bitmap.Unlock();
        }

        if (!ReferenceEquals(_target.Source, bitmap))
        {
            _target.Source = bitmap;
        }

        if (!Shown)
        {
            Shown = true;
            _target.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Hängt das Bild hinter dem Ton her und holt nicht auf, wird daneben mit kleineren Bildern weiter vorne angefangen.
    /// Bis die da sind, läuft es wie bisher weiter.
    /// </summary>
    private void CheckLag(Run run, double at, double? shownTime)
    {
        if (_next is not null || run.FirstMs == 0 || run.Ended)
        {
            return;
        }

        if (shownTime is { } time)
        {
            _shownTime = time;
        }

        _worstLag = Math.Max(_worstLag, Shown && !(run.Frames.Reader.TryPeek(out var coming) && coming.Time > at) ? at - _shownTime : 0);

        // Liegt ein späteres Bild bereit, ist das gezeigte noch das richtige
        if (at - _shownTime < MaxLag || run.Frames.Reader.TryPeek(out var ahead) && ahead.Time > at)
        {
            _lagSince = null;
            return;
        }

        // Kleiner als die letzte Stufe geht nicht, dann nur ab und zu aufholen
        _lagSince ??= Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_lagSince.Value).TotalSeconds < (run.Level < TempoFrames.SlowestLevel ? 0.5 : 1.5))
        {
            return;
        }

        _next = StartRun(at + Math.Clamp(run.FirstMs * 1.3 / 1000, 0.3, 2) * Math.Clamp(MaxSpeed, 0.5, 4), run.Level + 1);
    }

    private void SwitchTo(Run run)
    {
        _run.Cts.Cancel();
        (_run, _next, _lagSince) = (run, null, null);
        _shownTime = run.From;
    }
}
