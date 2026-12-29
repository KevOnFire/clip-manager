using ClipManager.Core.Editing;
using ClipManager.Core.Export;

namespace ClipManager.Core.Media;

/// <summary>
/// Bilder für Zeitlupe und Zeitraffer in der Vorschau, direkt aus FFmpeg. Der Windows-Player fängt bei jedem Wechsel von
/// SpeedRatio wieder beim letzten Schlüsselbild an: das Bild blieb bis zu 4 s stehen (unter Windows gemessen, 28.12.2026).
/// </summary>
public static class TempoFrames
{
    /// <summary>So lange vor einer Tempo-Stelle fängt FFmpeg an, damit das erste Bild rechtzeitig da ist.</summary>
    public const double Lead = 2;

    /// <summary>Stellen mit weniger Abstand laufen in einem durch, der Player käme dazwischen kaum in Tritt.</summary>
    public const double MaxGap = 2.5;

    /// <summary>
    /// Die Tempo-Stelle bei <paramref name="seconds"/> oder die nächste, die höchstens <paramref name="lead"/> Sekunden
    /// später beginnt, samt direkt folgenden. MaxSpeed = schnellstes Tempo darin. Null = hier läuft alles normal.
    /// </summary>
    public static (double Start, double End, double MaxSpeed)? Section(IReadOnlyList<SpeedRange> speeds, double seconds, double lead = Lead)
    {
        (double Start, double End, double MaxSpeed)? section = null;
        foreach (var s in speeds.OrderBy(s => s.Range.Start))
        {
            var (start, end) = (s.Range.Start.TotalSeconds, s.Range.End.TotalSeconds);
            if (section is { } open)
            {
                if (start - open.End > MaxGap)
                {
                    break;
                }

                section = (open.Start, end, Math.Max(open.MaxSpeed, s.Speed));
            }
            else if (end > seconds && start <= seconds + lead)
            {
                section = (start, end, s.Speed);
            }
        }

        return section;
    }

    /// <summary>Höchstens 60 Bilder/s, im Zeitraffer weniger pro Sekunde Original, weil dort mehrere Sekunden in einer laufen.</summary>
    public static double FpsFor(double? source, double maxSpeed, int level = 0) =>
        HoverFrames.FpsFor(source) / Math.Clamp(maxSpeed, 1, 2) / (level >= SlowestLevel ? 2 : 1);

    /// <summary>So viele Bilder/s muss FFmpeg mindestens schaffen, mit etwas Luft, weil beim Abspielen noch anderes rechnet.</summary>
    public static double NeededRate(double fps, double maxSpeed) => fps * Math.Max(1, maxSpeed) * 1.3;

    /// <summary>Letzte Stufe von <see cref="SizeFor"/>, dort auch nur noch halb so viele Bilder (<see cref="FpsFor"/>).</summary>
    public const int SlowestLevel = 3;

    /// <summary>
    /// So groß wie die Anzeige, nie größer als das Video oder Full HD (im Zeitraffer 720p). Gerade Zahlen.
    /// Mit jeder Stufe kleiner, für PCs, die sonst nicht nachkommen: lieber etwas unscharf als ruckelig.
    /// </summary>
    public static (int Width, int Height) SizeFor(double videoWidth, double videoHeight, double shownWidth, double shownHeight, double maxSpeed, int level = 0)
    {
        var (longest, shortest) = Math.Max(level, maxSpeed > 1 ? 1 : 0) switch
        {
            0 => (1920.0, 1080.0),
            1 => (1280.0, 720.0),
            _ => (854.0, 480.0),
        };
        var scale = new[]
        {
            1,
            Math.Max(shownWidth / videoWidth, shownHeight / videoHeight),
            longest / Math.Max(videoWidth, videoHeight),
            shortest / Math.Min(videoWidth, videoHeight),
        }.Min();
        return (Even(videoWidth * scale), Even(videoHeight * scale));

        static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
    }

    public static string Filter(double fps, int width, int height, string? colorSpace)
    {
        var color = VideoColor.Filter(colorSpace) is { } c ? c + "," : "";
        return $"{color}{ExportCommand.EvenFps(fps)},scale={width}:{height}:flags=bilinear:out_color_matrix=bt709:out_range=tv,setsar=1,format=nv12";
    }

    /// <summary>Bilder (<see cref="Nv12"/>) ab <paramref name="start"/> (Sekunden im Original) bis zum Ende der Datei oder bis abgebrochen wird.</summary>
    public static IAsyncEnumerable<(double Time, byte[] Pixels)> ReadAsync(
        string ffmpeg, string file, double start, double fps, int width, int height, string? colorSpace, Func<byte[]>? rent = null, CancellationToken ct = default) =>
        RawFrames.ReadAsync(
            ffmpeg, file, start, TimeSpan.FromDays(1).TotalSeconds, Filter(fps, width, height, colorSpace), Nv12.Size(width, height), fps, ct, rent, gentle: true);
}
