namespace ClipManager.Core.Media;

/// <summary>
/// Alle Bilder einer Zeitlupe oder eines Zeitraffers fertig im Speicher. Ohne das muss FFmpeg bei jedem Sprung in die Stelle neu anlaufen,
/// so lange steht das Bild (auf einem Laptop 0,5 bis 1 s gemessen, 29.12.2026). Passt eine lange Stelle nicht ganz hinein, liegt ihr Anfang bereit.
/// </summary>
public sealed class TempoStore : IDisposable
{
    /// <summary>So weit über das Ende hinaus, denn der Windows-Player übernimmt erst etwas später.</summary>
    public const double Beyond = 1;

    private readonly CancellationTokenSource _cts = new();
    private readonly List<byte[]> _frames = [];
    private readonly int _wanted;

    public TempoStore(string file, double start, double end, double fps, int width, int height, long memory)
    {
        (File, Start, SectionEnd, Fps, Width, Height) = (file, start, end, fps, width, height);
        _wanted = (int)Math.Min(Math.Ceiling((end - start + Beyond) * fps), memory / Nv12.Size(width, height));
    }

    public string File { get; }

    public double Start { get; }

    public double SectionEnd { get; }

    public double Fps { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Alles da, vorher wird nichts benutzt.</summary>
    public bool Ready { get; private set; }

    /// <summary>Danach kommt im Video nichts mehr.</summary>
    public bool ReachesEnd { get; private set; }

    public int Count => _frames.Count;

    /// <summary>Bis hier liegen Bilder bereit (Sekunden im Original).</summary>
    public double CoveredUntil => Start + _frames.Count / Fps;

    /// <summary>So viel Speicher ist in Ordnung: ein Zweiunddreißigstel vom PC, mindestens 150 und höchstens 500 MB.</summary>
    public static long MemoryFor(long total) => Math.Clamp(total / 32, 150L << 20, 500L << 20);

    public bool Matches(string file, double start, double end, double fps, int width, int height) =>
        File == file && Math.Abs(Start - start) < 0.001 && Math.Abs(SectionEnd - end) < 0.001 && Math.Abs(Fps - fps) < 0.001 && (Width, Height) == (width, height);

    /// <summary>Das Bild für diese Stelle, null = liegt nicht bereit. Nicht verändern, es wird wieder gebraucht.</summary>
    public byte[]? At(double seconds) =>
        Ready && seconds >= Start - 0.001 && seconds < CoveredUntil
            ? _frames[Math.Clamp((int)((seconds - Start + 0.001) * Fps), 0, _frames.Count - 1)]
            : null;

    /// <summary>Holt die Bilder, nur einmal aufrufen.</summary>
    public async Task FillAsync(string ffmpeg, Func<CancellationToken, Task<string?>> colorSpace)
    {
        var ct = _cts.Token;
        try
        {
            var color = await colorSpace(ct).ConfigureAwait(false);
            await foreach (var (_, pixels) in TempoFrames.ReadAsync(ffmpeg, File, Start, Fps, Width, Height, color, ct: ct).ConfigureAwait(false))
            {
                _frames.Add(pixels);
                if (_frames.Count >= _wanted)
                {
                    break;
                }
            }

            ct.ThrowIfCancellationRequested();
            ReachesEnd = _frames.Count < _wanted;
            Ready = _frames.Count > 0;
        }
        catch (OperationCanceledException)
        {
            _frames.Clear();
        }
    }

    /// <summary>Beendet FFmpeg, damit die Datei frei ist. Schon geholte Bilder darf die laufende Vorschau noch zeigen.</summary>
    public void Dispose() => _cts.Cancel();
}
