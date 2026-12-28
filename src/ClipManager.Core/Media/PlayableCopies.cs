using System.Security.Cryptography;
using System.Text;
using ClipManager.Core.Export;
using ClipManager.Core.Library;
using ClipManager.Core.Storage;

namespace ClipManager.Core.Media;

/// <summary>
/// Der Windows-Player kann manche Formate nicht (vor allem WebM). Für die Vorschau gibt es dann eine Kopie als
/// H.264-MP4 im Zwischenspeicher, im selben Ordner und mit derselben Größen-Grenze wie die Tonspuren.
/// Schnitte, Standbild und Export arbeiten weiter mit dem Original.
/// </summary>
public sealed class PlayableCopies
{
    public const string Extension = ".vorschau.mp4";

    /// <summary>Größer braucht die Vorschau nicht zu sein.</summary>
    public const int MaxHeight = 1440;

    private readonly string _cacheDirectory;

    public PlayableCopies(string cacheDirectory) => _cacheDirectory = cacheDirectory;

    /// <summary>Formate, bei denen es der Windows-Player gar nicht erst versuchen soll.</summary>
    public static bool IsNeededFor(string path) =>
        string.Equals(Path.GetExtension(path), ".webm", StringComparison.OrdinalIgnoreCase);

    public string PathFor(ClipFile clip)
    {
        var key = string.Join('|', "vorschau1", clip.Path.ToUpperInvariant(), clip.SizeBytes, clip.ModifiedUtc.Ticks);
        return Path.Combine(_cacheDirectory, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))) + Extension);
    }

    /// <summary>Gibt es schon eine Kopie, kam der Player mit dem Original nicht klar: dann gleich die Kopie nehmen.</summary>
    public bool Exists(ClipFile clip) => File.Exists(PathFor(clip));

    /// <summary>
    /// FFmpeg-Argumente. Viele Schlüsselbilder und keine B-Bilder, damit das Springen in der Zeitleiste flott ist.
    /// Bild und Ton fangen beide bei 0 an, damit die Zeiten zu Schnitten und Tonspuren passen.
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(string input, double fps, string output) => new[]
    {
        "-hide_banner", "-nostdin", "-loglevel", "error", "-progress", "pipe:1",
        "-i", input, "-map", "0:v:0", "-map", "0:a:0?", "-sn", "-dn",
        "-vf", $"{ExportCommand.EvenFps(fps > 1 ? fps : 60)}:start_time=0," +
            $"scale=w='trunc(iw*min(1,{MaxHeight}/ih)/2)*2':h='trunc(min({MaxHeight},ih)/2)*2',format=yuv420p",
        "-c:v", "libx264", "-preset", "superfast", "-crf", "20", "-bf", "0", "-g", "30",
        "-af", AudioTrackCache.FillStart, "-c:a", "aac", "-b:a", "160k", "-ac", "2",
        "-map_metadata", "-1", "-movflags", "+faststart", "-y", output,
    };

    /// <summary>Pfad der Kopie, oder null, wenn es nicht geklappt hat. Abbrechen löst <see cref="OperationCanceledException"/> aus.</summary>
    public async Task<string?> GetOrCreateAsync(string ffmpegPath, ClipFile clip, MediaInfo? info, Action<double>? progress = null, CancellationToken ct = default)
    {
        var target = PathFor(clip);
        if (File.Exists(target))
        {
            Touch(target);
            return target;
        }

        // Eigener Name pro Lauf: ein abgebrochener und ein neuer Lauf können kurz gleichzeitig an derselben Kopie sitzen.
        var partial = target[..^Extension.Length] + $".{Guid.NewGuid():N}.part.mp4";
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            var (exit, error) = await Exporter.RunFfmpegAsync(
                ffmpegPath, BuildArguments(clip.Path, info?.Fps ?? 0, partial), info?.Duration ?? TimeSpan.Zero, progress, ct).ConfigureAwait(false);
            if (exit != 0 || !File.Exists(partial))
            {
                Log.Error($"Vorschau-Kopie für \"{clip.Path}\" fehlgeschlagen (Exit {exit}): {error.Trim()}");
                return null;
            }

            try
            {
                File.Move(partial, target, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(target))
            {
                // Jemand anderes war schneller und spielt sie schon ab: dann eben die nehmen.
            }

            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error($"Vorschau-Kopie für \"{clip.Path}\" fehlgeschlagen", ex);
            return null;
        }
        finally
        {
            await TempFiles.DeleteFileAsync(partial).ConfigureAwait(false);
        }
    }

    /// <summary>Zugriff merken, damit beim Aufräumen zuerst lange nicht benutzte Dateien gehen.</summary>
    private static void Touch(string file)
    {
        try
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
