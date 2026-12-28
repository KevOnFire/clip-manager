using System.Globalization;
using System.Security.Cryptography;
using ClipManager.Core.Editing;

namespace ClipManager.Core.Media;

/// <summary>
/// Eigene Sounds für Objekte: Jede Datei (mp3, wav, ogg, Ton aus einem Video …) wird einmal per FFmpeg in eine
/// WAV-Kopie umgewandelt (48 kHz, Stereo, 16 Bit, Name = Prüfsumme der Originaldatei). Vorschau und Export nehmen
/// nur noch diese Kopie, so ist es egal, ob das Original später verschoben wird.
/// </summary>
public static class OverlaySounds
{
    /// <summary>Längere Sounds werden abgeschnitten (Clips sind kurz, WAVs sonst riesig).</summary>
    public const double MaxSeconds = 15 * 60;

    public static readonly string[] AudioExtensions = { ".mp3", ".wav", ".ogg", ".oga", ".opus", ".flac", ".m4a", ".aac", ".wma", ".aif", ".aiff" };

    public static readonly string[] VideoExtensions = { ".mp4", ".mkv", ".mov", ".webm", ".avi", ".flv", ".m4v", ".wmv", ".ts" };

    public static bool IsSupported(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return AudioExtensions.Contains(ext) || VideoExtensions.Contains(ext);
    }

    /// <summary>Filter für den Datei-Dialog.</summary>
    public static string DialogFilter =>
        Tr("Sounds und Videos|", "Sounds and videos|") + string.Join(';', AudioExtensions.Concat(VideoExtensions).Select(x => "*" + x)) + Tr("|Alle Dateien|*.*",
            "|All files|*.*");

    public static IReadOnlyList<string> BuildArguments(string input, string output) => new[]
    {
        "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-i", input,
        "-map", "0:a:0", "-vn", "-sn", "-dn", "-t", MaxSeconds.ToString(CultureInfo.InvariantCulture),
        "-ac", "2", "-ar", AudioTrackCache.SampleRate.ToString(CultureInfo.InvariantCulture), "-c:a", "pcm_s16le",
        "-f", "wav", output,
    };

    /// <summary>
    /// Wandelt die Datei um (falls noch nicht geschehen) und gibt Pfad und Länge der WAV-Kopie zurück.
    /// Wirft <see cref="InvalidDataException"/>, wenn die Datei keinen Ton hat oder nicht lesbar ist.
    /// </summary>
    public static async Task<(string Path, double Seconds)> ImportAsync(IProcessRunner runner, string ffmpeg, string source, string folder, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        string hash;
        await using (var stream = File.OpenRead(source))
        {
            hash = Convert.ToHexString(await SHA1.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
        }

        var target = Path.Combine(folder, hash + ".wav");
        if (File.Exists(target) && WavSeconds(target) is > 0 and var existing)
        {
            return (target, existing);
        }

        var temp = target + ".part";
        var result = await runner.RunAsync(ffmpeg, BuildArguments(source, temp), TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
        if (result.ExitCode != 0 || !File.Exists(temp))
        {
            TryDelete(temp);
            var reason = result.StdErr.Contains("matches no streams", StringComparison.OrdinalIgnoreCase)
                ? Tr("Die Datei hat keinen Ton.", "The file has no audio.")
                : Tr("FFmpeg konnte die Datei nicht lesen.", "FFmpeg couldn't read the file.");
            Log.Error($"Sound \"{source}\" konnte nicht umgewandelt werden (Exit {result.ExitCode}): {result.StdErr.Trim()}");
            throw new InvalidDataException(reason);
        }

        var seconds = WavSeconds(temp) ?? 0;
        if (seconds <= 0.01)
        {
            TryDelete(temp);
            throw new InvalidDataException(Tr("Die Datei hat keinen Ton.", "The file has no audio."));
        }

        File.Move(temp, target, overwrite: true);
        return (target, seconds);
    }

    /// <summary>Länge einer PCM-WAV-Datei in Sekunden (aus dem Kopf), null wenn keine WAV.</summary>
    public static double? WavSeconds(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (stream.Length < 12 || new string(reader.ReadChars(4)) != "RIFF")
            {
                return null;
            }

            reader.ReadInt32();
            if (new string(reader.ReadChars(4)) != "WAVE")
            {
                return null;
            }

            int byteRate = 0;
            while (stream.Position <= stream.Length - 8)
            {
                var id = new string(reader.ReadChars(4));
                var size = reader.ReadUInt32();
                if (id == "fmt ")
                {
                    var start = stream.Position;
                    reader.ReadInt16(); // Format
                    reader.ReadInt16(); // Kanäle
                    reader.ReadInt32(); // Samplerate
                    byteRate = reader.ReadInt32();
                    stream.Position = start + size + (size & 1);
                }
                else if (id == "data")
                {
                    // FFmpeg schreibt beim Pipen manchmal 0xFFFFFFFF: dann bis zum Dateiende.
                    var length = size == uint.MaxValue || stream.Position + size > stream.Length ? stream.Length - stream.Position : size;
                    return byteRate > 0 ? length / (double)byteRate : null;
                }
                else
                {
                    stream.Position += size + (size & 1);
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>
    /// Clip-Tonspuren mit den Stellen, an denen ein Sound mit „Clip-Ton leiser“ läuft (−12 dB, weicher Übergang).
    /// Gibt die Spuren unverändert zurück, wenn es keine solchen Sounds gibt.
    /// </summary>
    public static IReadOnlyList<TrackEdit> WithClipDucking(IReadOnlyList<TrackEdit> tracks, IEnumerable<OverlayItem> overlays)
    {
        var ducks = ClipDucks(overlays);
        if (ducks.Count == 0)
        {
            return tracks;
        }

        return tracks.Select(t => t with { Ducked = t.Ducked.Concat(ducks).ToList() }).ToList();
    }

    /// <summary>Stellen, an denen der Clip-Ton wegen eines Sounds leiser wird.</summary>
    public static List<DuckRange> ClipDucks(IEnumerable<OverlayItem> overlays) =>
        overlays
            .Where(o => o.IsSound && o.DuckClip && o.End > o.Start)
            .Select(o => DuckRange.Create(o.Range, OverlayItem.ClipDuckDb))
            .ToList();

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
