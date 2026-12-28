using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace ClipManager.Core.Media;

/// <summary>Liest Einzelbilder eines Clips roh per FFmpeg (Pipe), z. B. für das Verfolgen.</summary>
internal static class RawFrames
{
    /// <summary>
    /// Bilder ab start für höchstens duration Sekunden. filter = FFmpeg-Videofilter (Bildrate, Größe, Pixelformat),
    /// frameBytes = Bytes pro Bild, fps = Bildrate des Filters (für die Zeit jedes Bildes).
    /// rent = Platz für das nächste Bild (zum Wiederverwenden), sonst wird jedes Mal neuer angelegt.
    /// </summary>
    public static async IAsyncEnumerable<(double Time, byte[] Pixels)> ReadAsync(
        string ffmpeg,
        string file,
        double start,
        double duration,
        string filter,
        int frameBytes,
        double fps,
        [EnumeratorCancellation] CancellationToken cancellationToken = default,
        Func<byte[]>? rent = null)
    {
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[]
        {
            "-hide_banner", "-loglevel", "error",
            "-ss", start.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", file,
            "-t", duration.ToString("0.###", CultureInfo.InvariantCulture),
            "-an", "-vf", filter,
            "-f", "rawvideo", "pipe:1",
        })
        {
            info.ArgumentList.Add(a);
        }

        using var process = new Process { StartInfo = info };
        process.Start();
        // Beim Abbrechen sofort beenden, nicht erst beim nächsten Bild: so ist die Datei gleich wieder frei.
        using var stop = cancellationToken.Register(() => Kill(process, tree: false));
        _ = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var stream = process.StandardOutput.BaseStream;
        var index = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var buffer = rent?.Invoke() ?? new byte[frameBytes];
                var read = 0;
                while (read < frameBytes)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(read, frameBytes - read), cancellationToken).ConfigureAwait(false);
                    if (n == 0)
                    {
                        yield break;
                    }

                    read += n;
                }

                yield return (start + index / fps, buffer);
                index++;
            }
        }
        finally
        {
            Kill(process, tree: true);
        }
    }

    private static void Kill(Process process, bool tree)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(tree);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Schon beendet oder gerade dabei.
        }
    }
}
