using System.Globalization;
using System.Security.Cryptography;
using ClipManager.Core.Toast;

namespace ClipManager.Core.Media;

/// <summary>
/// Fügt ein eigenes GIF für die Clip-Einblendung hinzu: per FFmpeg in Einzelbilder zerlegen und so ablegen, dass das
/// Mini-Programm sie ohne Clippy abspielen kann (<see cref="ToastGifs"/>). Viele „GIFs“ aus Discord oder Tenor sind in
/// Wirklichkeit kurze Videos oder WebP, deshalb gehen die auch.
/// </summary>
public static class ToastGifImport
{
    /// <summary>So lange kann eine Einblendung höchstens dauern (8 s), mehr Bilder braucht es nie.</summary>
    public const int MaxFrames = 8 * (int)GifFrames.MaxFps;

    /// <summary>Reicht für 200 % auf einem 1080p-Monitor.</summary>
    public const int MaxSize = 640;

    public const long MaxBytes = 200L * 1024 * 1024;

    public static string DialogFilter => Tr("GIFs, Bilder und kurze Videos|*.gif;*.webp;*.png;*.apng;*.jpg;*.jpeg;*.mp4;*.webm|Alle Dateien|*.*",
        "GIFs, images and short videos|*.gif;*.webp;*.png;*.apng;*.jpg;*.jpeg;*.mp4;*.webm|All files|*.*");

    /// <summary>Gibt das fertige GIF zurück. Fehlermeldungen (<see cref="InvalidDataException"/>) sind für den Nutzer geschrieben.</summary>
    public static async Task<ToastGif> AddAsync(
        IProcessRunner runner, FfmpegPaths paths, string source, string? root = null, CancellationToken cancellationToken = default)
    {
        root ??= ToastGifs.DefaultFolder;
        var file = new FileInfo(source);
        if (!file.Exists)
        {
            throw new InvalidDataException(Tr($"„{file.Name}“ gibt es nicht.", $"“{file.Name}” doesn't exist."));
        }

        if (file.Length > MaxBytes)
        {
            throw new InvalidDataException(Tr($"„{file.Name}“ ist zu groß. Nimm ein GIF oder ein kurzes Video von ein paar Sekunden.",
                $"“{file.Name}” is too big. Use a GIF or a short video of a few seconds."));
        }

        // Dasselbe GIF nochmal = dieselbe Kachel
        string hash;
        await using (var stream = file.OpenRead())
        {
            hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false))[..16];
        }

        var id = ToastGifs.Prefix + hash;
        if (ToastGifs.Load(id, root) is { } known)
        {
            return known;
        }

        Directory.CreateDirectory(root);
        var temp = Path.Combine(root, ".neu-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var frames = await GifFrames.ExtractToAsync(runner, paths, source, temp, MaxSize, MaxFrames, minFrames: 1, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException(Tr($"„{file.Name}“ kann Clippy leider nicht lesen.", $"Sorry, Clippy can't read “{file.Name}”."));
            var (width, height) = PngSize(frames.FramePath(0));
            var name = Path.GetFileNameWithoutExtension(source).Trim();
            var gif = new ToastGif(id, name.Length > 0 ? name : Tr("Mein GIF", "My GIF"), ToastGifs.FolderFor(id, root), frames.Fps, frames.Count, width, height,
                await IsTransparentAsync(runner, paths.Ffmpeg, temp, cancellationToken).ConfigureAwait(false), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await File.WriteAllTextAsync(Path.Combine(temp, ToastGifs.InfoFile), ToastGifs.Info(gif), cancellationToken).ConfigureAwait(false);
            if (Directory.Exists(gif.Folder))
            {
                // Halb gelöscht oder kaputt
                Directory.Delete(gif.Folder, recursive: true);
            }

            Directory.Move(temp, gif.Folder);
            return gif;
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, recursive: true);
            }
        }
    }

    /// <summary>Hat irgendein Bild durchsichtige Stellen?</summary>
    private static async Task<bool> IsTransparentAsync(IProcessRunner runner, string ffmpeg, string folder, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(
            ffmpeg,
            new[]
            {
                "-hide_banner", "-nostdin", "-loglevel", "error", "-start_number", "1", "-i", Path.Combine(folder, "%04d.png"),
                "-vf", "format=rgba,alphaextract,signalstats,metadata=print:key=lavfi.signalstats.YMIN:file=-", "-f", "null", "-",
            },
            TimeSpan.FromMinutes(1),
            cancellationToken).ConfigureAwait(false);
        const string mark = "lavfi.signalstats.YMIN=";
        return result.StdOut.Split('\n')
            .Where(l => l.StartsWith(mark, StringComparison.Ordinal))
            .Any(l => double.TryParse(l.AsSpan(mark.Length).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var min) && min < 200);
    }

    /// <summary>Breite und Höhe stehen in einer PNG-Datei immer an derselben Stelle.</summary>
    private static (int Width, int Height) PngSize(string path)
    {
        using var stream = File.OpenRead(path);
        var head = new byte[24];
        stream.ReadExactly(head);
        return (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(16)),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(20)));
    }
}
