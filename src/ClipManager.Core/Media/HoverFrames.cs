using System.Runtime.CompilerServices;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;

namespace ClipManager.Core.Media;

/// <summary>
/// Ein Bild der Hover-Vorschau. Due = wann es dran ist (Sekunden seit Start der Vorschau, läuft über Schnitte und
/// Wiederholungen weiter), Position = Stelle im Original.
/// </summary>
public sealed record HoverFrame(double Due, TimeSpan Position, byte[] Pixels);

/// <summary>
/// Bilder für die Hover-Vorschau in der Bibliothek, direkt aus FFmpeg. Der Ton wird gar nicht erst gelesen: der
/// Windows-Player war zwar stumm gestellt, bei geschnittenen MKVs war er trotzdem leise zu hören (Kev, 28.12.2026).
/// Spielt nur, was nach dem Schneiden übrig bleibt, und fängt am Ende wieder von vorne an.
/// </summary>
public static class HoverFrames
{
    /// <summary>Doppelte Kachelgröße (296 × 192), damit es auch bei 200 % Skalierung scharf ist.</summary>
    public const int Width = 592;

    public const int Height = 384;

    /// <summary>Vier Bytes pro Punkt (BGR und ein leeres), so nimmt es WPF ohne Umrechnen.</summary>
    public const int Stride = Width * 4;

    public const int FrameBytes = Stride * Height;

    /// <summary>Ungeschnitten: bis zum Ende, egal wie lang der Clip ist.</summary>
    private static readonly TimeSpan ToTheEnd = TimeSpan.FromDays(1);

    /// <summary>So flüssig wie der Clip, höchstens 60. Unbekannt = 30.</summary>
    public static double FpsFor(double? source) => source is > 1 and var fps ? Math.Min(fps, 60) : 30;

    /// <summary>Füllt die Kachel ganz aus, was übersteht, wird abgeschnitten (wie beim Vorschaubild).</summary>
    public static string Filter(double fps, string? colorSpace)
    {
        var color = VideoColor.Filter(colorSpace) is { } c ? c + "," : "";
        return $"{color}{ExportCommand.EvenFps(fps)}," +
            $"scale={Width}:{Height}:force_original_aspect_ratio=increase:flags=bilinear,crop={Width}:{Height},setsar=1,format=bgr0";
    }

    /// <summary>
    /// Läuft, bis abgebrochen wird, oder endet, wenn der Clip gar kein Bild liefert.
    /// <paramref name="kept"/> leer = ungeschnitten. <paramref name="rent"/> liefert den Platz für das nächste Bild.
    /// </summary>
    public static async IAsyncEnumerable<HoverFrame> ReadAsync(
        string ffmpeg,
        string file,
        IReadOnlyList<TimeRange> kept,
        double fps,
        string? colorSpace,
        Func<byte[]>? rent = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var parts = kept.Count > 0 ? kept : new[] { new TimeRange(TimeSpan.Zero, ToTheEnd) };
        var filter = Filter(fps, colorSpace);
        long shown = 0;
        while (!ct.IsCancellationRequested)
        {
            var before = shown;
            foreach (var part in parts)
            {
                await foreach (var (time, pixels) in RawFrames.ReadAsync(
                    ffmpeg, file, part.Start.TotalSeconds, part.Duration.TotalSeconds, filter, FrameBytes, fps, ct, rent).ConfigureAwait(false))
                {
                    yield return new HoverFrame(shown / fps, TimeSpan.FromSeconds(time), pixels);
                    shown++;
                }
            }

            if (shown == before)
            {
                yield break;
            }
        }
    }
}
