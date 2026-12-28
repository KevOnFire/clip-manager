namespace ClipManager.Core.Export;

/// <summary>GIF (spielt überall) oder animiertes WebP (viel kleiner, Discord spielt es auch ab).</summary>
public enum AnimationFormat
{
    Gif,
    WebP,
}

/// <summary>Was man fürs GIF einstellt. Width = Breite in Pixeln, 0 = Originalgröße.</summary>
public sealed record GifOptions(int Width = 480, double Fps = 15, AnimationFormat Format = AnimationFormat.Gif, bool Boomerang = false);

/// <summary>
/// Womit ein Durchgang rechnet: Größe, Bilder pro Sekunde, Farben (GIF, 256 = beste), Ordered = gleichmäßiges
/// Raster statt Fehlerverteilung (kleiner, etwas gröber), Quality = WebP-Qualität 0–100.
/// </summary>
public sealed record GifAttempt(int Width, int Height, double Fps, int Colors = 256, bool Ordered = false, int Quality = GifPlanner.WebpQuality)
{
    /// <summary>Kurz für die Oberfläche und das Log, z.B. "480×270 · 15 fps".</summary>
    public string Describe() =>
        $"{Width}×{Height} · {Fps.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} fps" + (Colors < 256 ? Tr($" · {Colors} Farben",
            $" · {Colors} colors") : "");
}

/// <summary>
/// Plant GIFs: Größe, Schätzung der Dateigröße und was beim nächsten Versuch kleiner wird, wenn die Datei
/// nicht unters Limit passt (erst weniger Bilder pro Sekunde bis 10, dann kleiner, dann weniger Farben).
/// </summary>
public static class GifPlanner
{
    /// <summary>Breiten zur Auswahl (0 = Original).</summary>
    public static readonly int[] Widths = { 320, 480, 640, 0 };

    /// <summary>Bilder pro Sekunde zur Auswahl.</summary>
    public static readonly double[] FpsChoices = { 10, 15, 20, 30 };

    /// <summary>Mehr spielen viele Programme nicht richtig ab (GIF zählt in Hundertstelsekunden, unter 2 wird es langsam).</summary>
    public const double MaxFps = 50;

    /// <summary>Weniger Bilder pro Sekunde nimmt das automatische Verkleinern nicht.</summary>
    public const double MinFps = 10;

    /// <summary>
    /// Diese Bilder pro Sekunde nimmt das automatische Verkleinern vor dem Rechnen. Sie gehen in 60 glatt auf, 11 oder 23
    /// würden immer etwas ruckeln.
    /// </summary>
    private static readonly double[] EvenFps = { 30, 20, 15, 12, MinFps };

    /// <summary>Schmaler macht das automatische Verkleinern das GIF nicht.</summary>
    public const int MinWidth = 160;

    /// <summary>Discord zeigt Bilder über 20 MB nur noch als Download an, auch mit Nitro.</summary>
    public const double DiscordImageMb = 20;

    public const int WebpQuality = 75;

    public const int MinWebpQuality = 50;

    public const int MaxAttempts = 5;

    /// <summary>
    /// Bytes pro Pixel und Bild bei Spielaufnahmen, nachgemessen an vier Clips (Valorant, Minecraft, Deadlock): 0,55 bis 0,83.
    /// </summary>
    public const double GifBytesPerPixel = 0.7;

    /// <summary>Grober Wert für WebP mit Qualität 75.</summary>
    public const double WebpBytesPerPixel = 0.15;

    /// <summary>Zielgröße in Bytes, damit es in Discord als Bild erscheint: Limit der Stufe, höchstens 20 MB, mit 5 % Reserve.</summary>
    public static long TargetBytes(double limitMb) =>
        (long)(Math.Min(limitMb, DiscordImageMb) * 1024 * 1024 * ExportPlanner.ContainerReserve);

    /// <summary>Größe in Pixeln (gerade Zahlen, Seitenverhältnis wie das Video), nie größer als das Original.</summary>
    public static (int Width, int Height) FrameSize(int sourceWidth, int sourceHeight, int width)
    {
        sourceHeight = sourceHeight > 0 ? sourceHeight : 1080;
        sourceWidth = sourceWidth > 0 ? sourceWidth : (int)Math.Round(sourceHeight * 16 / 9.0);
        var w = width <= 0 || width >= sourceWidth ? sourceWidth : width;
        var h = (int)Math.Round(w * (double)sourceHeight / sourceWidth);
        return (Even(w), Even(h));
    }

    /// <summary>Bilder im fertigen GIF. Hin und zurück: rückwärts ohne das erste und letzte Bild (sonst stockt es an den Wenden).</summary>
    public static int FrameCount(double seconds, double fps, bool boomerang)
    {
        var frames = Math.Max(1, (int)Math.Round(seconds * fps));
        return boomerang && frames >= 3 ? 2 * frames - 2 : frames;
    }

    /// <summary>Länge des fertigen GIFs in Sekunden.</summary>
    public static double OutputSeconds(double seconds, double fps, bool boomerang) =>
        FrameCount(seconds, fps, boomerang) / fps;

    /// <summary>Grobe Schätzung der Dateigröße (Spielaufnahmen mit viel Bewegung, ruhige Bilder werden kleiner).</summary>
    public static long EstimateBytes(GifAttempt attempt, double seconds, AnimationFormat format, bool boomerang)
    {
        var pixels = (double)attempt.Width * attempt.Height * FrameCount(seconds, attempt.Fps, boomerang);
        var perPixel = format == AnimationFormat.WebP
            ? WebpBytesPerPixel * QualityFactor(attempt.Quality)
            : GifBytesPerPixel * (attempt.Colors < 256 ? 0.8 : 1) * (attempt.Ordered ? 0.8 : 1);
        return (long)(pixels * perPixel);
    }

    /// <summary>Die Einstellungen so, wie man sie gewählt hat (Bilder pro Sekunde nicht mehr als das Video hat).</summary>
    public static GifAttempt Initial(GifOptions options, int sourceWidth, int sourceHeight, double sourceFps)
    {
        var (w, h) = FrameSize(sourceWidth, sourceHeight, options.Width);
        var maxFps = Math.Min(MaxFps, sourceFps > 1 ? sourceFps : 60);
        var fps = Math.Clamp(options.Fps > 0 ? options.Fps : 15, 1, maxFps);
        return new GifAttempt(w, h, fps);
    }

    /// <summary>
    /// Größe des Zwischenvideos (alle Versuche rechnen daraus, kleiner geht immer, größer nicht): wie gewählt,
    /// außer die Schätzung liegt weit über dem Ziel, dann gleich kleiner (spart Zeit und Platz).
    /// </summary>
    public static GifAttempt ForIntermediate(GifAttempt initial, double seconds, AnimationFormat format, bool boomerang, long? targetBytes)
    {
        if (targetBytes is not { } target)
        {
            return initial;
        }

        var estimate = EstimateBytes(initial, seconds, format, boomerang);
        return estimate > 4 * target ? Shrink(initial, 2.0 * target / estimate, format, quality: false) : initial;
    }

    /// <summary>Erster Versuch: wie das Zwischenvideo, außer die Schätzung liegt deutlich über dem Ziel.</summary>
    public static GifAttempt First(GifAttempt intermediate, double seconds, AnimationFormat format, bool boomerang, long? targetBytes)
    {
        if (targetBytes is not { } target)
        {
            return intermediate;
        }

        var estimate = EstimateBytes(intermediate, seconds, format, boomerang);
        return estimate > 1.5 * target ? Shrink(intermediate, 0.9 * target / estimate, format) : intermediate;
    }

    /// <summary>
    /// Nächster Versuch, wenn die Datei <paramref name="bytes"/> groß war und höchstens <paramref name="targetBytes"/>
    /// sein darf. Null = kleiner geht nicht mehr (dann ist der Bereich zu lang).
    /// </summary>
    public static GifAttempt? Next(GifAttempt current, long bytes, long targetBytes, AnimationFormat format)
    {
        if (bytes <= targetBytes)
        {
            return null;
        }

        var next = Shrink(current, 0.92 * targetBytes / bytes, format, rendered: true);
        return next == current ? null : next;
    }

    /// <summary>
    /// Macht einen Versuch um etwa <paramref name="factor"/> kleiner (0..1, Anteil der Dateigröße):
    /// WebP erst mit weniger Qualität, dann weniger Bilder pro Sekunde (bis 10), dann schmaler, beim GIF zuletzt
    /// 128 Farben mit gleichmäßigem Raster. Größe ≈ Pixel × Bilder, daher wird die Breite mit der Wurzel verkleinert.
    /// <paramref name="rendered"/>: Das Zwischenvideo gibt es schon. Dann geht nur noch jedes zweite oder dritte Bild davon
    /// (30 → 15 → 10), alles andere würde ruckeln. Bei 15 wird es also gleich schmaler.
    /// </summary>
    public static GifAttempt Shrink(GifAttempt attempt, double factor, AnimationFormat format, bool quality = true, bool rendered = false)
    {
        var need = Math.Clamp(factor, 0.01, 1);
        if (need >= 0.999)
        {
            return attempt;
        }

        var result = attempt;
        if (format == AnimationFormat.WebP && quality && result.Quality > MinWebpQuality)
        {
            var q = Math.Max(MinWebpQuality, result.Quality - 15);
            need /= QualityFactor(q) / QualityFactor(result.Quality);
            result = result with { Quality = q };
        }

        if (need < 0.999 && result.Fps > MinFps)
        {
            var steps = (rendered ? new[] { result.Fps, result.Fps / 2, result.Fps / 3 } : EvenFps).Where(f => f >= MinFps && f <= result.Fps).ToList();
            var fps = steps.FirstOrDefault(f => f <= result.Fps * need, steps[^1]);
            need /= fps / result.Fps;
            result = result with { Fps = fps };
        }

        if (need < 0.999 && result.Width > MinWidth)
        {
            var aspect = (double)result.Height / result.Width;
            var w = Math.Max(MinWidth, Even((int)Math.Floor(result.Width * Math.Sqrt(need))));
            var h = Math.Max(2, Even((int)Math.Round(w * aspect)));
            need /= (double)w * h / ((double)result.Width * result.Height);
            result = result with { Width = w, Height = h };
        }

        if (need < 0.999 && format == AnimationFormat.Gif && result.Colors > 128)
        {
            result = result with { Colors = 128, Ordered = true };
        }

        return result;
    }

    /// <summary>Wie viel kleiner WebP mit geringerer Qualität wird (grob, 75 = 1).</summary>
    private static double QualityFactor(int quality) => Math.Clamp(0.25 + quality / 100.0, 0.3, 1.25);

    private static int Even(int value) => Math.Max(2, value - value % 2);
}
