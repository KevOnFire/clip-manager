using System.Globalization;
using Microsoft.ML.OnnxRuntime;

namespace ClipManager.Core.Media.Ai;

/// <summary>Womit verfolgt wird.</summary>
public enum TrackerKind
{
    /// <summary>Alter Vergleich der Graustufen (ohne KI), nur noch als Ausweg.</summary>
    Classic,

    /// <summary>Leichte KI VitTrack (Standard, kommt mit Clippy).</summary>
    Vit,

    /// <summary>SAM 2 (genau, ~190 MB, erst nach dem Einschalten geladen).</summary>
    Sam2,
}

/// <summary>Ergebnis eines Verfolgen-Laufs: Treffer und womit (für die Anzeige).</summary>
public sealed record TrackRun(List<TrackSample> Samples, TrackerKind Kind, string Device);

/// <summary>Ganzer Ablauf fürs Verfolgen mit KI: Bilder lesen, Tracker füttern, bei Fehlern auf den alten Weg ausweichen.</summary>
public static class AiTracking
{
    /// <summary>Bilder pro Sekunde für SAM 2 (jedes Bild ist teuer; das Modell sucht im ganzen Bild, also reicht das).</summary>
    public const double Sam2Fps = 10;

    /// <summary>Ab so lange am Stück nicht zu sehen gilt das Objekt bei SAM 2 als weg (Sekunden).</summary>
    public const double Sam2GoneSeconds = 3;

    private static readonly object Gate = new();
    private static InferenceSession? _vit;
    private static string? _vitPath;
    private static Sam2Sessions? _sam;
    private static string? _samFolder;

    /// <summary>
    /// Verfolgt das Objekt im Rahmen box (Anteile) ab start. kind = gewünscht; fehlt das Modell oder geht die KI nicht,
    /// wird automatisch die nächst einfachere Art genommen. progress = verfolgte Sekunden,
    /// live = jeder Treffer sofort (für die Live-Anzeige im Video).
    /// </summary>
    public static async Task<TrackRun> TrackAsync(
        string ffmpeg,
        string file,
        double start,
        double maxSeconds,
        int sourceWidth,
        int sourceHeight,
        (double X, double Y, double W, double H) box,
        TrackerKind kind,
        string? vitModel,
        string? sam2Folder,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        Action<string>? log = null,
        IProgress<TrackSample>? live = null)
    {
        if (kind == TrackerKind.Sam2)
        {
            if (sam2Folder != null && Sam2Models.IsInstalled(sam2Folder))
            {
                try
                {
                    var sessions = SamSessions(sam2Folder);
                    var samples = await TrackSam2Async(sessions, ffmpeg, file, start, maxSeconds, box, progress, cancellationToken, live).ConfigureAwait(false);
                    return new TrackRun(samples, TrackerKind.Sam2, sessions.Device);
                }
                catch (Exception ex) when (ex is OnnxRuntimeException or InvalidOperationException or IOException or ArgumentException)
                {
                    log?.Invoke("SAM 2 ging nicht, nehme die leichte KI: " + ex.Message);
                }
            }

            kind = TrackerKind.Vit;
        }

        if (kind == TrackerKind.Vit && vitModel != null && File.Exists(vitModel))
        {
            try
            {
                var session = VitSession(vitModel, out var device);
                var samples = await TrackVitAsync(session, ffmpeg, file, start, maxSeconds, sourceWidth, sourceHeight, box, progress, cancellationToken, live).ConfigureAwait(false);
                return new TrackRun(samples, TrackerKind.Vit, device);
            }
            catch (Exception ex) when (ex is OnnxRuntimeException or InvalidOperationException or IOException or DllNotFoundException or TypeInitializationException)
            {
                log?.Invoke("KI-Verfolgen ging nicht, nehme den alten Weg: " + ex.Message);
            }
        }

        var classic = await GrayFrameReader.TrackAsync(ffmpeg, file, start, maxSeconds, sourceWidth, sourceHeight, box, progress, cancellationToken).ConfigureAwait(false);
        return new TrackRun(classic, TrackerKind.Classic, Tr("Prozessor", "Processor"));
    }

    private static InferenceSession VitSession(string path, out string device)
    {
        lock (Gate)
        {
            if (_vit == null || _vitPath != path)
            {
                _vit?.Dispose();
                _vit = OnnxSessions.Open(path);
                _vitPath = path;
                VitDevice = OnnxSessions.LastDevice;
            }

            device = VitDevice;
            return _vit;
        }
    }

    private static string VitDevice { get; set; } = Tr("Prozessor", "Processor");

    private static Sam2Sessions SamSessions(string folder)
    {
        lock (Gate)
        {
            if (_sam == null || _samFolder != folder)
            {
                _sam?.Dispose();
                _sam = new Sam2Sessions(folder);
                _samFolder = folder;
            }

            return _sam;
        }
    }

    /// <summary>SAM 2 freigeben (z. B. vor dem Löschen der Dateien).</summary>
    public static void ReleaseSam2()
    {
        lock (Gate)
        {
            _sam?.Dispose();
            _sam = null;
            _samFolder = null;
        }
    }

    public static async Task<List<TrackSample>> TrackVitAsync(
        InferenceSession session,
        string ffmpeg,
        string file,
        double start,
        double maxSeconds,
        int sourceWidth,
        int sourceHeight,
        (double X, double Y, double W, double H) box,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        IProgress<TrackSample>? live = null)
    {
        var samples = new List<TrackSample>();
        var width = GrayFrameReader.WidthFor(sourceWidth, sourceHeight, box.W, box.H);
        var height = sourceWidth > 0 && sourceHeight > 0
            ? Math.Max(2, (int)Math.Round(width * (double)sourceHeight / sourceWidth / 2) * 2)
            : Math.Max(2, (int)Math.Round(width * 9.0 / 16 / 2) * 2);
        var fps = GrayFrameReader.Fps;
        var filter = $"fps={fps.ToString(CultureInfo.InvariantCulture)},scale={width}:{height}:flags=area,format=rgb24";
        VitTracker? tracker = null;
        try
        {
            await foreach (var (time, pixels) in RawFrames.ReadAsync(ffmpeg, file, start, maxSeconds, filter, width * height * 3, fps, cancellationToken).ConfigureAwait(false))
            {
                var frame = new RgbFrame(time, width, height, pixels);
                if (tracker == null)
                {
                    tracker = new VitTracker(session, frame, (
                        (int)Math.Round(box.X * width),
                        (int)Math.Round(box.Y * height),
                        (int)Math.Round(box.W * width),
                        (int)Math.Round(box.H * height)));
                    samples.Add(new TrackSample(time, box.X + box.W / 2, box.Y + box.H / 2, 1));
                    live?.Report(samples[^1]);
                    continue;
                }

                var current = tracker;
                var sample = await Task.Run(() => current.Next(frame), CancellationToken.None).ConfigureAwait(false);
                if (tracker.Lost)
                {
                    break;
                }

                samples.Add(sample);
                live?.Report(sample);
                progress?.Report(time - start);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Abgebrochen: was bis hier verfolgt wurde, bleibt.
        }

        TrimUnsureEnd(samples);
        return samples;
    }

    public static async Task<List<TrackSample>> TrackSam2Async(
        Sam2Sessions sessions,
        string ffmpeg,
        string file,
        double start,
        double maxSeconds,
        (double X, double Y, double W, double H) box,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        IProgress<TrackSample>? live = null)
    {
        var samples = new List<TrackSample>();
        var size = Sam2Tracker.ImageSize;
        // Mit 30 Bildern/s lesen und nur jedes 3. nehmen: fps=10 direkt verschiebt die Zeit um ein Bild
        var readFps = GrayFrameReader.Fps;
        var every = Math.Max(1, (int)Math.Round(readFps / Sam2Fps));
        var filter = $"fps={readFps.ToString(CultureInfo.InvariantCulture)},scale={size}:{size}:flags=bilinear,format=rgb24";
        var index = -1;
        var tracker = new Sam2Tracker(sessions, (int)Math.Ceiling(maxSeconds * Sam2Fps) + 1);
        var lastSeen = start;
        var first = true;
        try
        {
            await foreach (var (time, pixels) in RawFrames.ReadAsync(ffmpeg, file, start, maxSeconds, filter, size * size * 3, readFps, cancellationToken).ConfigureAwait(false))
            {
                index++;
                if (index % every != 0)
                {
                    continue;
                }

                var isFirst = first;
                first = false;
                var result = await Task.Run(() => tracker.Next(pixels, isFirst ? box : null), CancellationToken.None).ConfigureAwait(false);
                if (isFirst)
                {
                    // Erster Punkt genau in der Rahmenmitte (so wie gezogen)
                    samples.Add(new TrackSample(time, box.X + box.W / 2, box.Y + box.H / 2, 1));
                    live?.Report(samples[^1]);
                }
                else if (result.Visible)
                {
                    samples.Add(new TrackSample(time, result.X, result.Y, result.Score));
                    live?.Report(samples[^1]);
                    lastSeen = time;
                }
                else if (time - lastSeen > Sam2GoneSeconds)
                {
                    break;
                }

                progress?.Report(time - start);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Abgebrochen: was bis hier verfolgt wurde, bleibt.
        }

        TrimUnsureEnd(samples);
        return samples;
    }

    private static void TrimUnsureEnd(List<TrackSample> samples)
    {
        while (samples.Count > 1 && samples[^1].Score < ObjectTracker.LostScore)
        {
            samples.RemoveAt(samples.Count - 1);
        }
    }
}
