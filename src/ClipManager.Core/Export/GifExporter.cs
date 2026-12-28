using System.Globalization;
using ClipManager.Core.Editing;
using ClipManager.Core.Media;
using ClipManager.Core.Storage;

namespace ClipManager.Core.Export;

/// <summary>
/// Ein GIF (oder animiertes WebP) aus einer kurzen Stelle. Ranges = behaltene Teile der Stelle im Original
/// (<see cref="ClipSelection.KeptWithin"/>), Schnitte, Zeitlupe/Zeitraffer, Objekte und Zoom sind drin, Ton nicht.
/// LimitMb = Upload-Limit der Discord-Stufe ("Passt für Discord"), null = Größe egal.
/// ColorSpace = Farbraum aus <see cref="VideoColor.ReadAsync"/>. Correction = wie viel größer oder kleiner als
/// geschätzt das letzte GIF aus diesem Clip wurde (<see cref="GifEstimate.Correct"/>), damit gleich der erste Versuch passt.
/// </summary>
public sealed record GifRequest(
    string FfmpegPath,
    string Input,
    string Output,
    IReadOnlyList<TimeRange> Ranges,
    int SourceWidth,
    int SourceHeight,
    double SourceFps,
    GifOptions Options,
    double? LimitMb,
    IReadOnlyList<OverlayLayer>? Overlays = null,
    IReadOnlyList<ZoomKey>? Zooms = null,
    IReadOnlyList<SpeedRange>? Speeds = null,
    string? ColorSpace = null,
    double Correction = 1)
{
    /// <summary>Länge der Stelle im fertigen GIF (mit Zeitlupe/Zeitraffer, ohne Hin und zurück).</summary>
    public TimeSpan Duration => ClipSelection.OutputLength(Ranges, Speeds);
}

/// <summary>
/// Ergebnis. Success = fertig und (falls gewünscht) unter dem Limit. TooBig = trotz aller Versuche zu groß,
/// die Datei liegt trotzdem da (OutputPath), damit man sie speichern kann.
/// </summary>
public sealed record GifResult(bool Success, string? OutputPath, long Bytes, GifAttempt? Attempt, string? Error, int Attempts, bool TooBig = false);

/// <summary>
/// Zwischenstand: Fraction 0..1 über alle Schritte, Size = womit gerade gerechnet wird, Attempt = der wievielte
/// Versuch (ab 2 war es vorher zu groß und wird gerade kleiner gemacht).
/// </summary>
public sealed record GifProgress(double Fraction, GifAttempt Size, int Attempt);

/// <summary>Baut die FFmpeg-Befehlszeilen für die drei Schritte (Zwischenvideo, Farbpalette, GIF/WebP).</summary>
public static class GifCommand
{
    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// Schritt 1: alles (Schnitte, Tempo, Objekte, Zoom) einmal verlustfrei in ein kleines Zwischenvideo rechnen,
    /// schon in GIF-Größe und mit den GIF-Bildern pro Sekunde. Jeder Versuch danach liest nur noch das.
    /// </summary>
    public static IReadOnlyList<string> Intermediate(GifRequest request, GifAttempt size, string output)
    {
        var ranges = request.Ranges;
        var offset = ranges[0].Start;
        var end = ranges[^1].End;
        var fps = request.SourceFps > 1 ? request.SourceFps : 60;
        var layers = ExportCommand.VisibleLayers(request.Overlays, offset, end);
        var length = (end - offset).TotalSeconds;

        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
            "-ss", F(offset.TotalSeconds), "-t", F(length), "-i", request.Input,
        };
        args.AddRange(ExportCommand.OverlayInputArgs(layers, offset, length, fps));

        // Plan ohne Ton, ohne Skalieren am Ende (das passiert gleich nach dem Zoom) und mit den Bildern pro Sekunde des
        // Videos: die GIF-Bilder pro Sekunde kommen danach, und zwar genau das Bild, das zu der Zeit zu sehen ist
        // (sonst nähme FFmpeg das nächstgelegene, oft also das danach).
        var plan = new ExportPlan(0, 0, request.SourceHeight > 0 ? request.SourceHeight : 1080, fps, 0, false);

        // Beim Verkleinern die Farben in voller Auflösung behalten (4:4:4): bunte Kanten bleiben scharf. In
        // Originalgröße bringt das nichts, dort gibt das Video nicht mehr her (und das Zwischenvideo würde riesig).
        var (fullWidth, _) = GifPlanner.FrameSize(request.SourceWidth, request.SourceHeight, 0);
        var pixels = size.Width < fullWidth ? ",format=yuv444p" : "";
        var filter = ExportCommand.BuildFilter(
            ranges,
            offset,
            Array.Empty<TrackEdit>(),
            plan,
            plan.Height,
            fps,
            layers,
            request.Zooms,
            request.SourceWidth,
            request.Speeds,
            afterEffects: $"scale={size.Width}:{size.Height}:flags=lanczos{pixels}",
            colorSpace: request.ColorSpace);
        filter += $";[v]{ExportCommand.EvenFps(size.Fps, visible: true)}";
        if (request.Options.Boomerang && GifPlanner.FrameCount(request.Duration.TotalSeconds, size.Fps, false) >= 3)
        {
            // Hin und zurück: rückwärts ohne erstes und letztes Bild, sonst steht das Bild an den Wenden doppelt.
            filter += "[vb];[vb]split[bf][bb];[bb]trim=start_frame=1,reverse,trim=start_frame=1,setpts=PTS-STARTPTS[br];[bf][br]concat=n=2:v=1:a=0";
        }

        // Manche FFmpeg-Versionen vergessen den Farbraum unterwegs (Zoom): fürs Zwischenvideo nochmal dazuschreiben.
        filter += VideoColor.Filter(request.ColorSpace) is { } color ? $",{color}[g]" : "[g]";

        args.AddRange(new[] { "-filter_complex", filter, "-map", "[g]", "-an", "-c:v", "ffv1", "-level", "3", "-map_metadata", "-1", "-f", "matroska", "-y", output });
        return args;
    }

    /// <summary>Schritt 2 (nur GIF): die 256 (oder 128) Farben, die im ganzen GIF am besten passen.</summary>
    public static IReadOnlyList<string> Palette(string intermediate, GifAttempt attempt, GifAttempt source, string palette)
    {
        var prep = Prep(attempt, source);
        var filter = (prep != null ? prep + "," : "") + $"palettegen=max_colors={attempt.Colors}:stats_mode=full";
        return new[]
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-nostats",
            "-i", intermediate, "-vf", filter, "-frames:v", "1", "-update", "1", "-f", "image2", "-y", palette,
        };
    }

    /// <summary>Schritt 3: das GIF mit der Palette (bzw. das WebP direkt), endlos in Schleife.</summary>
    public static IReadOnlyList<string> Encode(string intermediate, string? palette, GifAttempt attempt, GifAttempt source, AnimationFormat format, string output)
    {
        var prep = Prep(attempt, source);
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-nostats", "-progress", "pipe:1", "-i", intermediate,
        };

        if (format == AnimationFormat.WebP)
        {
            if (prep != null)
            {
                args.AddRange(new[] { "-vf", prep });
            }

            // WebP spielt sonst nur einmal (Standard der Datei ist 1 Durchlauf).
            args.AddRange(new[]
            {
                "-c:v", "libwebp_anim", "-lossless", "0", "-q:v", attempt.Quality.ToString(CultureInfo.InvariantCulture),
                "-compression_level", "4", "-loop", "0", "-map_metadata", "-1", "-f", "webp", "-y", output,
            });
            return args;
        }

        var dither = attempt.Ordered ? "dither=bayer:bayer_scale=3" : "dither=sierra2_4a";
        args.AddRange(new[]
        {
            "-i", palette ?? throw new ArgumentNullException(nameof(palette)),
            "-filter_complex", $"[0:v]{prep ?? "null"}[x];[x][1:v]paletteuse={dither}:diff_mode=rectangle[g]",
            "-map", "[g]", "-loop", "0", "-map_metadata", "-1", "-f", "gif", "-y", output,
        });
        return args;
    }

    /// <summary>Weniger Bilder pro Sekunde und/oder kleiner als das Zwischenvideo (null = nichts zu tun).</summary>
    public static string? Prep(GifAttempt attempt, GifAttempt source)
    {
        var parts = new List<string>();
        if (attempt.Fps < source.Fps - 0.01)
        {
            parts.Add(ExportCommand.EvenFps(attempt.Fps, visible: true));
        }

        if (attempt.Width < source.Width || attempt.Height < source.Height)
        {
            parts.Add($"scale={attempt.Width}:{attempt.Height}:flags=lanczos");
        }

        return parts.Count > 0 ? string.Join(',', parts) : null;
    }
}

/// <summary>
/// Rechnet das GIF: einmal das Zwischenvideo, dann so oft wie nötig (höchstens <see cref="GifPlanner.MaxAttempts"/>)
/// GIF/WebP daraus, jedes Mal etwas kleiner, bis es unters Limit passt.
/// </summary>
public sealed class GifExporter
{
    public async Task<GifResult> RunAsync(GifRequest request, IProgress<GifProgress>? progress, CancellationToken ct)
    {
        if (request.Ranges.Count == 0 || request.Duration <= TimeSpan.Zero)
        {
            return new GifResult(false, null, 0, null, Tr("In der Stelle ist nichts übrig (alles rausgeschnitten).",
                "Nothing is left in this section (everything is cut out)."), 0);
        }

        var seconds = request.Duration.TotalSeconds;
        if (seconds > ClipSelection.MaxSeconds + 0.05)
        {
            return new GifResult(false, null, 0, null, Tr($"Ein GIF darf höchstens {ClipSelection.MaxSeconds:0} Sekunden lang sein.",
                $"A GIF can be at most {ClipSelection.MaxSeconds:0} seconds long."), 0);
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(request.Output))!;
        Directory.CreateDirectory(folder);
        var work = Path.Combine(folder, "gif-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        try
        {
            return await RunStepsAsync(request, seconds, work, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            await TempFiles.DeleteFolderAsync(work).ConfigureAwait(false);
        }
    }

    private static async Task<GifResult> RunStepsAsync(GifRequest request, double seconds, string work, IProgress<GifProgress>? progress, CancellationToken ct)
    {
        var options = request.Options;
        var format = options.Format;
        long? target = request.LimitMb is { } limit ? GifPlanner.TargetBytes(limit) : null;
        var initial = GifPlanner.Initial(options, request.SourceWidth, request.SourceHeight, request.SourceFps);

        // Werden GIFs aus diesem Clip z.B. nur halb so groß wie geschätzt, darf der erste Versuch doppelt so groß planen.
        long? plan = target is { } bytesMax ? (long)(bytesMax / Math.Clamp(request.Correction, 0.2, 4)) : null;
        var source = GifPlanner.ForIntermediate(initial, seconds, format, options.Boomerang, plan);
        var attempt = GifPlanner.First(source, seconds, format, options.Boomerang, plan);
        source = source with { Fps = attempt.Fps }; // mehr Bilder braucht kein Versuch, und nachträglich weglassen kann ruckeln

        // Schritt 1 (dauert am längsten): bis 75 %.
        var intermediate = Path.Combine(work, "zwischen.mkv");
        var outSeconds = GifPlanner.OutputSeconds(seconds, source.Fps, options.Boomerang);
        progress?.Report(new GifProgress(0, attempt, 1));
        Log.Info($"GIF: {seconds:0.##} s, {format}, Zwischenvideo {source.Describe()}, Ziel {(target is { } t ? $"{t / 1024 / 1024.0:0.#} MB" : "egal")}");
        var (exit, error) = await Exporter.RunFfmpegAsync(
            request.FfmpegPath, GifCommand.Intermediate(request, source, intermediate), TimeSpan.FromSeconds(outSeconds),
            f => progress?.Report(new GifProgress(f * 0.75, attempt, 1)), ct).ConfigureAwait(false);
        if (exit != 0 || !File.Exists(intermediate))
        {
            return Failed(error, exit, 0);
        }

        var partial = Path.Combine(work, "ergebnis" + (format == AnimationFormat.WebP ? ".webp" : ".gif"));
        var from = 0.75;
        for (var n = 1; n <= GifPlanner.MaxAttempts; n++)
        {
            // Jeder Versuch nimmt gut die Hälfte vom Rest: der Balken läuft nie zurück, auch wenn es noch zu groß war.
            var to = from + (0.99 - from) * 0.6;
            var (size, number, begin) = (attempt, n, from);
            progress?.Report(new GifProgress(from, size, n));

            string? palette = null;
            if (format == AnimationFormat.Gif)
            {
                palette = Path.Combine(work, $"palette{n}.png");
                (exit, error) = await Exporter.RunFfmpegAsync(request.FfmpegPath, GifCommand.Palette(intermediate, attempt, source, palette), TimeSpan.Zero, null, ct)
                    .ConfigureAwait(false);
                if (exit != 0 || !File.Exists(palette))
                {
                    return Failed(WithoutPicture(intermediate, error) ?? error, exit, n);
                }
            }

            await TempFiles.DeleteFileAsync(partial).ConfigureAwait(false);
            (exit, error) = await Exporter.RunFfmpegAsync(
                request.FfmpegPath,
                GifCommand.Encode(intermediate, palette, attempt, source, format, partial),
                TimeSpan.FromSeconds(outSeconds),
                f => progress?.Report(new GifProgress(begin + f * (to - begin), size, number)),
                ct).ConfigureAwait(false);
            if (exit != 0 || !File.Exists(partial))
            {
                return Failed(WithoutPicture(intermediate, error) ?? error, exit, n);
            }

            var bytes = new FileInfo(partial).Length;
            Log.Info($"GIF Versuch {n}: {attempt.Describe()} → {bytes / 1024.0 / 1024:0.##} MB");
            var next = target is { } max && bytes > max ? GifPlanner.Next(attempt, bytes, max, format) : null;
            if (next == null || n == GifPlanner.MaxAttempts)
            {
                File.Move(partial, request.Output, overwrite: true);
                var fits = target == null || bytes <= target;
                progress?.Report(new GifProgress(1, attempt, n));
                return new GifResult(
                    fits,
                    request.Output,
                    bytes,
                    attempt,
                    fits ? null : Tr("Das GIF ist trotz mehrerer Versuche zu groß für Discord. Eine kürzere Stelle hilft.",
                        "Even after several attempts the GIF is too big for Discord. A shorter section helps."),
                    n,
                    !fits);
            }

            attempt = next;
            from = to;
        }

        return Failed(null, 0, GifPlanner.MaxAttempts);
    }

    /// <summary>
    /// Stelle hinter dem letzten Bild (Ton länger als Video): FFmpeg schreibt dann ein Zwischenvideo ohne Bilder und
    /// beschwert sich erst beim Lesen. Dafür eine verständliche Meldung, sonst null.
    /// </summary>
    private static string? WithoutPicture(string intermediate, string? error) =>
        error?.Contains("Error opening input", StringComparison.OrdinalIgnoreCase) == true && new FileInfo(intermediate) is { Exists: true, Length: < 2048 }
            ? Tr("An dieser Stelle ist kein Bild im Video.", "The video has no picture at this point.")
            : null;

    private static GifResult Failed(string? stderr, int exit, int attempts)
    {
        var message = string.IsNullOrWhiteSpace(stderr) ? Tr($"FFmpeg-Fehler {exit}", $"FFmpeg error {exit}") : stderr.Trim();
        Log.Error($"GIF fehlgeschlagen (Exit {exit}): {message}");
        return new GifResult(false, null, 0, null, message, attempts);
    }
}
