using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipManager.Core;
using ClipManager.Core.Editing;
using ClipManager.Core.Media;

namespace ClipManager.Views;

/// <summary>
/// Hover-Vorschau einer Kachel: zeigt nur Bilder (<see cref="HoverFrames"/>). Es gibt hier keinen Player und damit
/// auch keinen Ton, der zu hören sein könnte.
/// </summary>
public sealed class SilentPreview : Image
{
    /// <summary>Bilder auf Vorrat, überbrückt den Sprung über eine rausgeschnittene Stelle.</summary>
    private const int Ahead = 12;

    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentBag<byte[]> _free = new();
    private readonly Channel<HoverFrame> _frames = Channel.CreateBounded<HoverFrame>(Ahead);
    private readonly WriteableBitmap _bitmap = new(HoverFrames.Width, HoverFrames.Height, 96, 96, PixelFormats.Bgr32, null);
    private long _startedAt;
    private bool _started;
    private bool _stopped;

    public SilentPreview()
    {
        Source = _bitmap;
        Stretch = Stretch.UniformToFill;
        IsHitTestVisible = false;
        Opacity = 0;
        Unloaded += (_, _) => Stop();
    }

    /// <summary>Ein neues Bild ist zu sehen (Stelle im Original).</summary>
    public event Action<TimeSpan>? Shown;

    /// <summary>Der Clip liefert keine Bilder.</summary>
    public event Action? Failed;

    public void Start(FfmpegPaths ffmpeg, string file, IReadOnlyList<TimeRange> kept, double fps)
    {
        CompositionTarget.Rendering += OnRendering;
        var ct = _cts.Token;
        _ = Task.Run(() => ReadAsync(ffmpeg, file, kept, fps, ct), CancellationToken.None);
    }

    /// <summary>Hält an und beendet FFmpeg sofort, damit die Datei frei ist.</summary>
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

    private async Task ReadAsync(FfmpegPaths ffmpeg, string file, IReadOnlyList<TimeRange> kept, double fps, CancellationToken ct)
    {
        try
        {
            var color = await VideoColor.ReadAsync(App.ProcessRunner, ffmpeg.Ffprobe, file, ct).ConfigureAwait(false);
            var any = false;
            await foreach (var frame in HoverFrames.ReadAsync(
                ffmpeg.Ffmpeg, file, kept, fps, color, () => _free.TryTake(out var b) ? b : new byte[HoverFrames.FrameBytes], ct).ConfigureAwait(false))
            {
                any = true;
                await _frames.Writer.WriteAsync(frame, ct).ConfigureAwait(false);
            }

            if (!any && !ct.IsCancellationRequested)
            {
                Log.Error($"Vorschau für \"{file}\": FFmpeg liefert kein Bild");
                _ = Dispatcher.BeginInvoke(() => Failed?.Invoke());
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error($"Vorschau für \"{file}\" fehlgeschlagen", ex);
            _ = Dispatcher.BeginInvoke(() => Failed?.Invoke());
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        HoverFrame? due = null;
        while (_frames.Reader.TryPeek(out var next))
        {
            if (!_started)
            {
                _started = true;
                _startedAt = Stopwatch.GetTimestamp();
            }

            if (next.Due > Stopwatch.GetElapsedTime(_startedAt).TotalSeconds || !_frames.Reader.TryRead(out next))
            {
                break;
            }

            if (due != null)
            {
                _free.Add(due.Pixels);
            }

            due = next;
        }

        if (due == null)
        {
            return;
        }

        // Kam FFmpeg nicht hinterher (langes Springen), von hier normal weiter statt Bilder im Schnelldurchlauf.
        var late = Stopwatch.GetElapsedTime(_startedAt).TotalSeconds - due.Due;
        if (late > 0.1)
        {
            _startedAt += (long)(late * Stopwatch.Frequency);
        }

        _bitmap.WritePixels(new Int32Rect(0, 0, HoverFrames.Width, HoverFrames.Height), due.Pixels, HoverFrames.Stride, 0);
        _free.Add(due.Pixels);
        Opacity = 1;
        Shown?.Invoke(due.Position);
    }
}
