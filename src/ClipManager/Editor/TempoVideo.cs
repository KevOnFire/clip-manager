using System.Collections.Concurrent;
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
/// </summary>
internal sealed class TempoVideo
{
    /// <summary>Bilder auf Vorrat. Wenige, weil eins in Full HD schon 8 MB hat.</summary>
    private const int Ahead = 8;

    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentBag<byte[]> _free = new();
    private readonly Channel<(double Time, byte[] Pixels)> _frames = Channel.CreateBounded<(double, byte[])>(Ahead);
    private readonly Image _target;
    private readonly WriteableBitmap _bitmap;
    private readonly Func<TimeSpan?> _position;
    private readonly int _width;
    private readonly int _height;
    private bool _stopped;

    public TempoVideo(Image target, FfmpegPaths ffmpeg, string file, double from, (double Start, double End, double MaxSpeed) section, double fps, (int Width, int Height) size, Func<TimeSpan?> position)
    {
        _target = target;
        _position = position;
        (_width, _height) = size;
        From = from;
        (Start, End, MaxSpeed) = section;
        _bitmap = new WriteableBitmap(_width, _height, 96, 96, PixelFormats.Bgr32, null);
        CompositionTarget.Rendering += OnRendering;
        var ct = _cts.Token;
        _ = Task.Run(() => ReadAsync(ffmpeg, file, from, fps, ct), CancellationToken.None);
    }

    /// <summary>Stelle des ersten Bildes, das FFmpeg liefert (Sekunden im Original).</summary>
    public double From { get; }

    public double MaxSpeed { get; }

    /// <summary>Ab hier wird gezeigt (Sekunden im Original).</summary>
    public double Start { get; }

    /// <summary>Ab hier darf der Windows-Player wieder übernehmen.</summary>
    public double End { get; set; }

    /// <summary>Es ist schon ein Bild zu sehen.</summary>
    public bool Shown { get; private set; }

    /// <summary>FFmpeg liefert für diesen Clip keine Bilder.</summary>
    public volatile bool Failed;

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
        CompositionTarget.Rendering -= OnRendering;
        _cts.Cancel();
    }

    private async Task ReadAsync(FfmpegPaths ffmpeg, string file, double from, double fps, CancellationToken ct)
    {
        try
        {
            var color = await VideoColor.ReadAsync(App.ProcessRunner, ffmpeg.Ffprobe, file, ct).ConfigureAwait(false);
            var any = false;
            await foreach (var frame in TempoFrames.ReadAsync(
                ffmpeg.Ffmpeg, file, from, fps, _width, _height, color, () => _free.TryTake(out var b) ? b : new byte[_width * _height * 4], ct).ConfigureAwait(false))
            {
                any = true;
                await _frames.Writer.WriteAsync(frame, ct).ConfigureAwait(false);
            }

            if (!any && !ct.IsCancellationRequested)
            {
                Log.Error($"Zeitlupen-Vorschau für \"{file}\": FFmpeg liefert kein Bild ab {from:0.0} s");
                Failed = true;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error($"Zeitlupen-Vorschau für \"{file}\" fehlgeschlagen", ex);
            Failed = true;
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_position()?.TotalSeconds is not { } at || at < Start)
        {
            return;
        }

        byte[]? due = null;
        while (_frames.Reader.TryPeek(out var next) && next.Time <= at + 0.001 && _frames.Reader.TryRead(out next))
        {
            if (due != null)
            {
                _free.Add(due);
            }

            due = next.Pixels;
        }

        if (due == null)
        {
            return;
        }

        _bitmap.WritePixels(new Int32Rect(0, 0, _width, _height), due, _width * 4, 0);
        _free.Add(due);
        if (!Shown)
        {
            Shown = true;
            _target.Source = _bitmap;
            _target.Visibility = Visibility.Visible;
        }
    }
}
