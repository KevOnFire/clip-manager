using System.Text;
using ClipManager.Core.Editing;
using ClipManager.Core.Media;
using ClipManager.Core.Storage;

namespace ClipManager.Core.Export;

/// <summary>
/// Wie das Bild aus dem Clip geholt wird. Der erste Weg trifft genau das Bild, das der Editor anzeigt,
/// die anderen sind Auswege, falls FFmpeg dabei nichts liefert.
/// </summary>
public enum StillMethod
{
    /// <summary>Letztes Bild, das bei der Stelle schon angefangen hat (genau das angezeigte, kurzes Stück davor lesen).</summary>
    LastFrame,

    /// <summary>Wie <see cref="LastFrame"/>, aber eine halbe Sekunde davor lesen (falls die Zeitstempel krumm sind).</summary>
    WideWindow,

    /// <summary>
    /// Mehrere Sekunden davor lesen und das letzte Bild stehen lassen: am Clip-Ende, wenn der Ton länger geht als das
    /// Bild, oder wenn das Video dort lange kein neues Bild hat.
    /// </summary>
    Tail,

    /// <summary>
    /// Davor gibt es gar kein Bild: das erste danach. So zeigt es auch der Editor, wenn das Video am Clip-Anfang etwas
    /// später beginnt als der Ton.
    /// </summary>
    Next,
}

/// <summary>
/// Ein Standbild aus dem Clip: das Bild bei <paramref name="Position"/> (Original-Zeit) in Originalgröße,
/// mit Objekten und Zoom wie in der Vorschau. Output ist immer ein PNG (<see cref="StillExporter.SaveAsync"/> macht
/// bei Bedarf ein JPG daraus). ColorSpace = Farbraum aus <see cref="VideoColor.ReadAsync"/>. Crop = nur dieser Bereich,
/// in Pixeln des fertigen Bildes (nach Objekten und Zoom, also genau wie in der Vorschau zu sehen).
/// </summary>
public sealed record StillRequest(
    string FfmpegPath,
    string Input,
    string Output,
    TimeSpan Position,
    double SourceFps,
    int SourceWidth,
    int SourceHeight,
    IReadOnlyList<OverlayLayer>? Overlays = null,
    IReadOnlyList<ZoomKey>? Zooms = null,
    string? ColorSpace = null,
    PixelRect? Crop = null);

public sealed record StillResult(bool Success, string? OutputPath, string? Error, StillMethod Method);

/// <summary>Baut die FFmpeg-Befehlszeile für ein Standbild.</summary>
public static class StillCommand
{
    /// <summary>
    /// Ein Bild zählt noch als "schon angefangen", wenn es höchstens so viel nach der Stelle beginnt
    /// (Rundung der Zeitstempel im Video).
    /// </summary>
    public const double Tolerance = 0.0002;

    /// <summary>So lange hält <see cref="StillMethod.Tail"/> das letzte Bild an.</summary>
    private const double TailSeconds = 5;

    /// <summary>
    /// So viel vor der Stelle wird gelesen. Ein paar Bilder reichen; "-ss" genau auf die Stelle nähme das nächste Bild,
    /// weil der Editor beim Bild-für-Bild-Springen etwas hinter dem Bildanfang landet (<see cref="FrameStep"/>).
    /// </summary>
    public static double WindowSeconds(double fps, StillMethod method) => method switch
    {
        StillMethod.WideWindow => 0.5,
        StillMethod.Tail => TailSeconds,
        _ => Math.Max(3 / (fps > 1 ? fps : 30), 0.05),
    };

    /// <summary>
    /// Objekte, die bei der Stelle zu sehen sind (Start und Ende zählen mit, wie in der Vorschau).
    /// Unbewegte gelten fürs ganze Stück: FFmpeg bekommt die Zeiten auf Tausendstel gerundet, genau am Start des Objekts
    /// (dahin springt "Zum Anfang") würde es sonst fehlen.
    /// </summary>
    public static List<OverlayLayer> VisibleAt(IReadOnlyList<OverlayLayer>? overlays, double seconds) =>
        (overlays ?? Array.Empty<OverlayLayer>())
            .Where(o => OverlayItem.IsWithin(seconds, o.Start, o.End) && o.Area.Width >= 2 && o.Area.Height >= 2)
            .Select(o => o.IsAnimated ? o : o with { Start = 0, End = seconds + 60 })
            .ToList();

    public static IReadOnlyList<string> Build(StillRequest request, StillMethod method, string output)
    {
        var fps = request.SourceFps > 1 ? request.SourceFps : 60;
        var position = Math.Max(0, request.Position.TotalSeconds);

        // Auf ganze Tausendstel: So genau merkt sich MKV die Bildzeiten. Dazwischen würde FFmpeg sie nochmal runden, und bei
        // vielen Bildern pro Sekunde käme manchmal das Bild davor.
        var start = Math.Max(0, Math.Floor((position - WindowSeconds(fps, method)) * 1000) / 1000);
        var rel = position - start;
        var offset = TimeSpan.FromSeconds(start);
        var read = rel + Math.Max(0.25, 2 / fps);
        var layers = VisibleAt(request.Overlays, position);

        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-nostats",
            "-ss", ExportCommand.F6(start), "-t", ExportCommand.F6(read), "-i", request.Input,
        };
        args.AddRange(ExportCommand.OverlayInputArgs(layers, offset, read, fps));

        // Bild wählen und auf seine Stelle setzen (Zeit ab dem Sprungpunkt), damit Objekte und Zoom wie in der
        // Vorschau ausgewertet werden: vom Stück vor der Stelle nur das letzte Bild behalten. Beim letzten Ausweg
        // steht das letzte Bild einfach weiter ("reverse" müsste dort mehrere Sekunden Video im Speicher halten).
        var started = $"settb=AVTB,trim=end={ExportCommand.F6(rel + Tolerance)}";
        var sb = new StringBuilder("[0:v]");
        sb.Append(method switch
        {
            StillMethod.Tail => $"{started},tpad=stop_mode=clone:stop_duration={ExportCommand.F6(TailSeconds + 1)},trim=start={ExportCommand.F6(rel)},trim=end_frame=1",
            StillMethod.Next => "trim=end_frame=1",
            _ => $"{started},reverse,trim=end_frame=1",
        });
        sb.Append($",setpts={ExportCommand.F6(rel)}/TB");
        var color = VideoColor.Filter(request.ColorSpace);
        if (color != null)
        {
            sb.Append($",{color}");
        }

        // Volle Farbauflösung (4:4:4), damit bunte Schrift und Rahmen im Bild scharf sind wie in der Vorschau.
        sb.Append(",format=yuv444p[f];");
        var label = layers.Count > 0 ? ExportCommand.AppendOverlays(sb, layers, offset, "[f]", fullColor: true, colorSpace: request.ColorSpace) : "[f]";

        var width = request.SourceWidth > 0 ? request.SourceWidth : (int)Math.Round(request.SourceHeight * 16 / 9.0);
        if (ZoomPath.Filter(request.Zooms, start, width, request.SourceHeight, fps) is { } zoom)
        {
            // Manche FFmpeg-Versionen vergessen beim Zoomen den Farbraum: danach nochmal sagen.
            sb.Append($"{label}{zoom}{(color != null ? "," + color : "")}[z];");
            label = "[z]";
        }

        // RGB: die Umrechnung aus dem Video (Farbraum laut Datei) passiert hier, nicht erst im Bildprogramm.
        // Als sRGB kennzeichnen, sonst schreibt FFmpeg die Video-Kurve ins PNG und Discord/Browser zeigen es blasser.
        // Schwächer gepackt (Stufe 3): halb so lange Wartezeit bei 1440p, die Datei wird nur ein paar Prozent größer.
        var crop = request.Crop is { } area ? $",crop={area.Width}:{area.Height}:{area.X}:{area.Y}:exact=1" : "";
        sb.Append($"{label}format=rgb24{crop},setparams=color_primaries=bt709:color_trc=iec61966-2-1[still]");
        args.AddRange(new[]
        {
            "-filter_complex", sb.ToString(), "-map", "[still]", "-frames:v", "1", "-update", "1",
            "-c:v", "png", "-compression_level", "3", "-pred", "mixed", "-map_metadata", "-1", "-f", "image2", "-y", output,
        });
        return args;
    }

    /// <summary>
    /// PNG → JPG in bester Qualität (JPG rechnet immer mit BT.601, das muss FFmpeg ausdrücklich wissen).
    /// "pattern_type none": Ein "%d" im Clip-Namen ist hier kein Platzhalter für Bildnummern.
    /// </summary>
    public static IReadOnlyList<string> ToJpg(string png, string output) => new[]
    {
        "-hide_banner", "-nostdin", "-loglevel", "error", "-nostats", "-f", "image2", "-pattern_type", "none", "-i", png,
        "-vf", "scale=out_color_matrix=bt601:out_range=pc,format=yuvj444p", "-frames:v", "1", "-update", "1",
        "-c:v", "mjpeg", "-q:v", "2", "-map_metadata", "-1", "-f", "image2", "-y", output,
    };

    public static bool IsJpg(string path) =>
        path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Holt ein Standbild per FFmpeg: erst genau, sonst über die Auswege (siehe <see cref="StillMethod"/>).</summary>
public sealed class StillExporter
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IProcessRunner _runner;

    public StillExporter(IProcessRunner runner)
    {
        _runner = runner;
    }

    /// <summary>Holt das Bild als PNG nach <see cref="StillRequest.Output"/>.</summary>
    public async Task<StillResult> RunAsync(StillRequest request, CancellationToken ct)
    {
        string? lastError = null;
        foreach (var method in Enum.GetValues<StillMethod>())
        {
            var (ok, error) = await WriteAsync(request.FfmpegPath, request.Output, target => StillCommand.Build(request, method, target), ct).ConfigureAwait(false);
            if (ok)
            {
                if (method != StillMethod.LastFrame)
                {
                    Log.Info($"Standbild über Ausweg {method} geholt ({request.Position.TotalSeconds:0.###} s)");
                }

                return new StillResult(true, request.Output, null, method);
            }

            lastError = error;
            Log.Error($"Standbild ({method}) fehlgeschlagen bei {request.Position.TotalSeconds:0.###} s: {lastError}");
        }

        return new StillResult(false, null, lastError, StillMethod.Tail);
    }

    /// <summary>
    /// Speichert ein fertiges Standbild (PNG) unter <paramref name="target"/>: .jpg wird umgerechnet, sonst kopiert.
    /// Gibt null zurück, wenn es geklappt hat, sonst die Fehlermeldung.
    /// </summary>
    public async Task<string?> SaveAsync(string ffmpeg, string png, string target, CancellationToken ct)
    {
        if (StillCommand.IsJpg(target))
        {
            var (ok, error) = await WriteAsync(ffmpeg, target, part => StillCommand.ToJpg(png, part), ct).ConfigureAwait(false);
            return ok ? null : error;
        }

        try
        {
            CreateFolder(target);
            await Task.Run(() => File.Copy(png, target, overwrite: true), ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Standbild konnte nicht nach \"{target}\" kopiert werden", ex);
            return ex.Message;
        }
    }

    /// <summary>Erst in eine Zwischendatei, dann umbenennen: ein halbes Bild soll nie irgendwo landen.</summary>
    private async Task<(bool Ok, string? Error)> WriteAsync(string ffmpeg, string output, Func<string, IReadOnlyList<string>> args, CancellationToken ct)
    {
        var partial = Path.Combine(
            Path.GetDirectoryName(output) ?? "",
            Path.GetFileNameWithoutExtension(output) + ".part" + Path.GetExtension(output));
        try
        {
            CreateFolder(output);
            await TempFiles.DeleteFileAsync(partial).ConfigureAwait(false);
            var result = await LongFilter.RunAsync(
                args(partial), a => _runner.RunAsync(ffmpeg, a, Timeout, ct), r => (r.ExitCode, r.StdErr)).ConfigureAwait(false);
            if (result.ExitCode == 0 && File.Exists(partial) && new FileInfo(partial).Length > 0)
            {
                File.Move(partial, output, overwrite: true);
                return (true, null);
            }

            return (false, !string.IsNullOrWhiteSpace(result.StdErr) ? result.StdErr.Trim()
                : result.ExitCode != 0 ? Tr($"FFmpeg-Fehler {result.ExitCode}", $"FFmpeg error {result.ExitCode}")
                : Tr("An dieser Stelle ist kein Bild im Video.", "The video has no picture at this point."));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, Tr("FFmpeg hat zu lange gebraucht.", "FFmpeg took too long."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return (false, ex.Message);
        }
        finally
        {
            await TempFiles.DeleteFileAsync(partial).ConfigureAwait(false);
        }
    }

    private static void CreateFolder(string file)
    {
        if (Path.GetDirectoryName(file) is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
        }
    }
}
