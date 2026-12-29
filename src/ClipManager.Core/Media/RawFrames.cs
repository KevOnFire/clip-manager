using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.CompilerServices;

namespace ClipManager.Core.Media;

/// <summary>Liest Einzelbilder eines Clips roh per FFmpeg (Pipe), z. B. für das Verfolgen.</summary>
internal static class RawFrames
{
    /// <summary>
    /// Bilder ab start für höchstens duration Sekunden. filter = FFmpeg-Videofilter (Bildrate, Größe, Pixelformat),
    /// frameBytes = Bytes pro Bild, fps = Bildrate des Filters (für die Zeit jedes Bildes).
    /// gentle = FFmpeg lässt anderen Programmen und unserem Ton den Vortritt.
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
        Func<byte[]>? rent = null,
        bool gentle = false)
    {
        // Die Standardausgabe hat unter Windows nur 4 KB Platz: große Bilder kamen dadurch 2- bis 3-mal langsamer an
        var name = $"clippy-bilder-{Guid.NewGuid():N}";
        await using var wide = OperatingSystem.IsWindows() && frameBytes >= 1 << 20
            ? new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 16 << 20, 0)
            : null;
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[]
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-ss", start.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", file,
            "-t", duration.ToString("0.###", CultureInfo.InvariantCulture),
            "-an", "-vf", filter,
            "-f", "rawvideo", wide == null ? "pipe:1" : $@"\\.\pipe\{name}",
        })
        {
            info.ArgumentList.Add(a);
        }

        using var process = new Process { StartInfo = info };
        process.Start();
        if (gentle)
        {
            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Schon wieder zu, das merkt man gleich beim Lesen
            }
        }

        // Beim Abbrechen sofort beenden, nicht erst beim nächsten Bild: so ist die Datei gleich wieder frei.
        using var stop = cancellationToken.Register(() => Kill(process, tree: false));
        _ = process.StandardError.ReadToEndAsync(CancellationToken.None);
        Stream stream = process.StandardOutput.BaseStream;
        var index = 0;
        try
        {
            if (wide != null)
            {
                // Kommt FFmpeg gar nicht so weit (Datei kaputt), beendet es sich, ohne sich zu melden
                using var over = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var connected = wide.WaitForConnectionAsync(over.Token);
                if (await Task.WhenAny(connected, process.WaitForExitAsync(over.Token)).ConfigureAwait(false) != connected && !wide.IsConnected)
                {
                    await over.CancelAsync().ConfigureAwait(false);
                    yield break;
                }

                await connected.ConfigureAwait(false);
                await over.CancelAsync().ConfigureAwait(false);
                stream = wide;
            }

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
