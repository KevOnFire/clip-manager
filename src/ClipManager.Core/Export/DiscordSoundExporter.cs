using System.Globalization;
using System.Text.Json;
using ClipManager.Core.Editing;
using ClipManager.Core.Storage;

namespace ClipManager.Core.Export;

/// <summary>Grenzen von Discords Soundboard und der Dateiname eines Sounds.</summary>
public static class DiscordSound
{
    /// <summary>Discord nimmt höchstens 5,2 Sekunden. Etwas Luft, weil MP3 am Rand ein paar Millisekunden dazugibt.</summary>
    public const double MaxSeconds = 5;

    /// <summary>Discord nimmt höchstens 512 KB.</summary>
    public const long MaxBytes = 512 * 1024;

    /// <summary>So lang darf ein Name im Soundboard sein.</summary>
    public const int MaxNameLength = 32;

    /// <summary>Feiner als beim GIF: bei einem Sound hört man schon ein paar Hundertstel.</summary>
    public static readonly ClipSelectionLimits Limits = new(0.3, MaxSeconds, 0.01);

    /// <summary>Dateiname ohne Endung: nur, was Windows erlaubt; leer = "Clippy".</summary>
    public static string FileName(string? name)
    {
        // Feste Liste statt Path.GetInvalidFileNameChars: die ist unter Linux viel kürzer.
        var clean = new string((name ?? "").Select(c => c < ' ' || "<>:\"/\\|?*".Contains(c) ? ' ' : c).ToArray());
        clean = string.Join(' ', clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
        if (clean.Length > MaxNameLength)
        {
            // Kein halbes Emoji am Ende stehen lassen.
            clean = clean[..(char.IsHighSurrogate(clean[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)].Trim(' ', '.');
        }

        return clean.Length == 0 ? "Clippy" : IsReserved(clean) ? "_" + clean : clean;
    }

    /// <summary>Namen wie "CON" oder "COM1" gehören Windows.</summary>
    private static bool IsReserved(string name)
    {
        var stem = name.Split('.')[0].Trim().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsAsciiDigit(stem[3]) && stem[3] != '0');
    }
}

/// <summary>
/// Ein Discord-Sound aus einer Stelle einer Tonspur. Input = der Clip, oder (Premixed) der schon mit Plugins gerechnete Ton
/// ab Ranges[0].Start. Ranges = behaltene Teile der Stelle im Original.
/// </summary>
public sealed record DiscordSoundRequest(
    string FfmpegPath,
    string Input,
    string Output,
    IReadOnlyList<TimeRange> Ranges,
    TrackEdit Track,
    IReadOnlyList<SpeedRange>? Speeds = null,
    bool Premixed = false);

/// <summary>Ergebnis. Silent = in der Stelle ist nichts zu hören.</summary>
public sealed record DiscordSoundResult(bool Success, long Bytes, string? Error, bool Silent = false);

/// <summary>
/// Rechnet einen Discord-Sound: Stelle ausschneiden, messen wie laut sie wirkt, auf eine einheitliche Lautstärke bringen, MP3.
/// </summary>
public sealed class DiscordSoundExporter
{
    /// <summary>So laut soll jeder Sound wirken (LUFS).</summary>
    public const double TargetLoudness = -16;

    /// <summary>Leiser als das gilt als Stille: Hochdrehen gäbe nur Rauschen.</summary>
    public const double SilentBelow = -60;

    /// <summary>Lauter als so viel wird nichts gemacht (dB), sonst hört man vor allem das Rauschen vom Mikro.</summary>
    public const double MaxGain = 24;

    public async Task<DiscordSoundResult> RunAsync(DiscordSoundRequest request, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(request.Output)!);
        var work = Path.ChangeExtension(request.Output, ".part.wav");
        var partial = Path.ChangeExtension(request.Output, ".part.mp3");
        try
        {
            var length = ClipSelection.OutputLength(request.Ranges, request.Speeds);
            var (exitCode, stderr) = await Exporter.RunFfmpegAsync(request.FfmpegPath, CutArgs(request, work), length, null, ct).ConfigureAwait(false);
            if (exitCode != 0 || !File.Exists(work))
            {
                return Failed(exitCode, stderr);
            }

            (exitCode, stderr) = await Exporter.RunFfmpegAsync(request.FfmpegPath, MeasureArgs(work), length, null, ct).ConfigureAwait(false);
            if (exitCode != 0)
            {
                return Failed(exitCode, stderr);
            }

            if (ParseLoudness(stderr) is not { } loudness || loudness < SilentBelow)
            {
                return new DiscordSoundResult(false, 0, null, Silent: true);
            }

            (exitCode, stderr) = await Exporter.RunFfmpegAsync(
                request.FfmpegPath, EncodeArgs(work, length.TotalSeconds, Gain(loudness), partial), length, null, ct).ConfigureAwait(false);
            if (exitCode != 0 || !File.Exists(partial))
            {
                return Failed(exitCode, stderr);
            }

            File.Move(partial, request.Output, overwrite: true);
            return new DiscordSoundResult(true, new FileInfo(request.Output).Length, null);
        }
        finally
        {
            await TempFiles.DeleteFileAsync(work).ConfigureAwait(false);
            await TempFiles.DeleteFileAsync(partial).ConfigureAwait(false);
        }
    }

    /// <summary>Um wie viel dB lauter (oder leiser), damit der Sound so laut wirkt wie die anderen.</summary>
    public static double Gain(double loudness) => Math.Min(MaxGain, TargetLoudness - loudness);

    /// <summary>Schritt 1: die Stelle aus der Spur (Schnitte, Tempo, stumme Stellen) als WAV.</summary>
    public static IReadOnlyList<string> CutArgs(DiscordSoundRequest request, string output)
    {
        var offset = request.Ranges[0].Start;
        var args = Start("error");
        if (!request.Premixed)
        {
            args.AddRange(new[] { "-ss", F(offset.TotalSeconds), "-t", F((request.Ranges[^1].End - offset).TotalSeconds) });
        }

        args.AddRange(new[]
        {
            "-i", request.Input,
            "-filter_complex", ExportCommand.TrackFilter(request.Ranges, offset, request.Track, request.Speeds, request.Premixed),
            "-map", "[a]", "-ac", "2", "-ar", "48000", "-c:a", "pcm_f32le", "-y", output,
        });
        return args;
    }

    /// <summary>
    /// Schritt 2: nur messen, wie laut die Stelle wirkt. Gemessen wird in Blöcken von 0,4 s, deshalb kurze Sounds mit Stille
    /// verlängern (Stille zählt beim Messen nicht mit).
    /// </summary>
    public static IReadOnlyList<string> MeasureArgs(string input)
    {
        var args = Start("info");
        args.AddRange(new[] { "-i", input, "-af", "apad=pad_dur=0.5,loudnorm=print_format=json", "-f", "null", "-" });
        return args;
    }

    /// <summary>
    /// Schritt 3: Lautstärke anpassen, Spitzen abfangen, ganz kurz ein- und ausblenden (sonst knackt es an den Rändern), MP3.
    /// </summary>
    public static IReadOnlyList<string> EncodeArgs(string input, double seconds, double gain, string output)
    {
        var args = Start("error");
        args.AddRange(new[]
        {
            "-i", input,
            "-af", $"volume={F(gain)}dB,alimiter=limit=0.84:attack=2:release=60:level=disabled,"
                + $"afade=t=in:d=0.005,afade=t=out:st={F(Math.Max(0, seconds - 0.015))}:d=0.015",
            "-map_metadata", "-1", "-c:a", "libmp3lame", "-b:a", "192k", "-f", "mp3", "-y", output,
        });
        return args;
    }

    /// <summary>"input_i" aus der Ausgabe von loudnorm, null wenn nichts zu hören ist ("-inf") oder nichts gemessen wurde.</summary>
    public static double? ParseLoudness(string stderr)
    {
        var from = stderr.LastIndexOf('{');
        var to = stderr.LastIndexOf('}');
        if (from < 0 || to < from)
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(stderr[from..(to + 1)]);
            return json.RootElement.TryGetProperty("input_i", out var value)
                && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var loudness)
                && double.IsFinite(loudness)
                    ? loudness
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<string> Start(string logLevel) =>
        new() { "-hide_banner", "-nostdin", "-loglevel", logLevel, "-nostats", "-progress", "pipe:1" };

    private static DiscordSoundResult Failed(int exitCode, string stderr)
    {
        var error = stderr.Trim();
        Log.Error($"Discord-Sound fehlgeschlagen (Exit {exitCode}): {error}");
        return new DiscordSoundResult(false, 0, error.Length == 0 ? Tr($"FFmpeg-Fehler {exitCode}", $"FFmpeg error {exitCode}") : error);
    }

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
