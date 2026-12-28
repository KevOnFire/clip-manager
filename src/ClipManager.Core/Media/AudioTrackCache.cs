using System.Security.Cryptography;
using System.Text;
using ClipManager.Core.Library;

namespace ClipManager.Core.Media;

/// <summary>
/// Holt jede Tonspur eines Clips als eigene WAV-Datei heraus (48 kHz, Stereo, 16 Bit),
/// damit der Editor die Spuren einzeln mischen und abspielen kann. Liegt in einem Cache-Ordner,
/// alte Dateien werden nach ein paar Tagen weggeräumt.
/// </summary>
public sealed class AudioTrackCache
{
    public const int SampleRate = 48_000;
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(3);

    /// <summary>
    /// Füllt Lücken mit Stille, vor allem am Anfang: Beginnt eine Tonspur später als das Bild (Handy- und fremde Clips),
    /// rutschte der Ton sonst nach vorne. Gilt für Vorschau (WAV) und Export.
    /// </summary>
    public const string FillStart = "aresample=async=1:first_pts=0";

    private readonly string _cacheDirectory;
    private readonly IProcessRunner _runner;

    /// <summary>Höchstens so viel Platz belegen (0 = keine Grenze). Darüber fliegen die am längsten nicht benutzten Spuren raus.</summary>
    public long MaxBytes { get; set; }

    public string Directory => _cacheDirectory;

    public AudioTrackCache(string cacheDirectory, IProcessRunner runner)
    {
        _cacheDirectory = cacheDirectory;
        _runner = runner;
    }

    public string PathFor(ClipFile clip, int track)
    {
        var key = string.Join('|', "wav2", clip.Path.ToUpperInvariant(), clip.SizeBytes, clip.ModifiedUtc.Ticks);
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)));
        return System.IO.Path.Combine(_cacheDirectory, $"{hash}_{track}.wav");
    }

    /// <summary>Erwartete Größe einer fertigen Spur-WAV (16 Bit, Stereo, <see cref="SampleRate"/>) für diese Länge.</summary>
    public static double ExpectedWavBytes(TimeSpan duration) => 44 + Math.Max(0, duration.TotalSeconds) * SampleRate * 2 * 2;

    /// <summary>
    /// Wie weit das Herausholen der Spuren ist (0..1), geschätzt aus der Größe der halbfertigen WAVs
    /// (FFmpeg schreibt alle Spuren gleichzeitig). Fertige Spuren zählen voll. Für den „Lade Audio“-Balken im Editor.
    /// </summary>
    public double ProgressOf(ClipFile clip, int trackCount, TimeSpan duration)
    {
        if (trackCount <= 0)
        {
            return 1;
        }

        var expected = ExpectedWavBytes(duration);
        double done = 0;
        for (var i = 0; i < trackCount; i++)
        {
            var target = PathFor(clip, i);
            if (File.Exists(target))
            {
                done += 1;
                continue;
            }

            try
            {
                var partial = new FileInfo(target[..^4] + ".part.wav");
                if (partial.Exists && expected > 44)
                {
                    done += Math.Min(1, partial.Length / expected);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return Math.Clamp(done / trackCount, 0, 1);
    }

    public static IReadOnlyList<string> BuildArguments(string input, IReadOnlyList<string> outputs)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-i", input };
        for (var i = 0; i < outputs.Count; i++)
        {
            args.AddRange(new[] { "-map", $"0:a:{i}", "-vn", "-af", FillStart, "-ac", "2", "-ar", SampleRate.ToString(), "-c:a", "pcm_s16le", "-y", outputs[i] });
        }

        return args;
    }

    private readonly Dictionary<string, Task<IReadOnlyList<string>?>> _running = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gibt pro Spur den WAV-Pfad zurück, oder null, wenn es nicht geklappt hat.
    /// Läuft für denselben Clip schon ein Auslesen (z.B. Clip schnell gewechselt und zurück),
    /// wird darauf gewartet statt ein zweites FFmpeg auf dieselben Dateien loszulassen.
    /// </summary>
    public Task<IReadOnlyList<string>?> GetOrCreateAsync(string ffmpegPath, ClipFile clip, int trackCount, CancellationToken ct = default)
    {
        if (trackCount <= 0)
        {
            return Task.FromResult<IReadOnlyList<string>?>(Array.Empty<string>());
        }

        var targets = Enumerable.Range(0, trackCount).Select(i => PathFor(clip, i)).ToList();
        if (targets.All(File.Exists))
        {
            // Zugriff merken, damit beim Aufräumen zuerst lange nicht benutzte Spuren gehen.
            foreach (var target in targets)
            {
                try
                {
                    File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            return Task.FromResult<IReadOnlyList<string>?>(targets);
        }

        var key = targets[^1];
        lock (_running)
        {
            if (_running.TryGetValue(key, out var running))
            {
                return running;
            }

            var task = CreateAsync(ffmpegPath, clip, targets, ct);
            _running[key] = task;
            _ = task.ContinueWith(
                _ =>
                {
                    lock (_running)
                    {
                        _running.Remove(key);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return task;
        }
    }

    private async Task<IReadOnlyList<string>?> CreateAsync(string ffmpegPath, ClipFile clip, List<string> targets, CancellationToken ct)
    {
        await Task.Yield();
        var partials = targets.Select(t => t[..^4] + ".part.wav").ToList();
        try
        {
            System.IO.Directory.CreateDirectory(_cacheDirectory);
            CleanupOld();
            var result = await _runner.RunAsync(ffmpegPath, BuildArguments(clip.Path, partials), TimeoutFor(clip.SizeBytes), ct).ConfigureAwait(false);
            if (result.ExitCode != 0 || !partials.All(File.Exists))
            {
                Log.Error($"Tonspuren für \"{clip.Path}\" konnten nicht gelesen werden (Exit {result.ExitCode}): {result.StdErr.Trim()}");
                foreach (var p in partials.Where(File.Exists))
                {
                    File.Delete(p);
                }

                return null;
            }

            for (var i = 0; i < targets.Count; i++)
            {
                File.Move(partials[i], targets[i], overwrite: true);
            }

            // Grenze einhalten. Die eben erzeugten Dateien bleiben, auch wenn sie allein schon größer sind (lange Aufnahmen).
            Cleanup(targets);

            return targets;
        }
        catch (OperationCanceledException)
        {
            Log.Error($"Tonspuren für \"{clip.Path}\" nicht fertig gelesen (abgebrochen oder zu langsam)");
            foreach (var p in partials)
            {
                await Storage.TempFiles.DeleteFileAsync(p).ConfigureAwait(false);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error($"Tonspuren für \"{clip.Path}\" konnten nicht gelesen werden", ex);
            return null;
        }
    }

    /// <summary>Alte Spuren (älter als <see cref="KeepFor"/>) löschen und die Größen-Grenze einhalten.</summary>
    public void Cleanup() => Cleanup(Array.Empty<string>());

    /// <summary>5 Minuten, bei sehr großen Aufnahmen mehr (gerechnet mit einer langsamen Platte, 20 MB/s).</summary>
    public static TimeSpan TimeoutFor(long clipBytes) => TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(Math.Max(0, clipBytes) / 20_000_000.0);

    private void Cleanup(IReadOnlyCollection<string> keep)
    {
        if (!System.IO.Directory.Exists(_cacheDirectory))
        {
            return;
        }

        CleanupOld();
        Storage.CacheFolder.TrimToSize(_cacheDirectory, MaxBytes, keep);
    }

    private void CleanupOld()
    {
        // Im selben Ordner liegen auch die Vorschau-Kopien (PlayableCopies).
        foreach (var file in System.IO.Directory.EnumerateFiles(_cacheDirectory).Where(f => f.EndsWith(".wav") || f.EndsWith(".mp4")))
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > KeepFor)
                {
                    File.Delete(file);
                }
            }
            catch (IOException)
            {
                // Wird gerade benutzt, dann eben beim nächsten Mal.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

/// <summary>Liest Lautstärke-Spitzen aus einer 16-Bit-PCM-WAV-Datei, für die Wellenform im Editor.</summary>
public static class Waveform
{
    /// <summary>Unterster Pegel, der in der Wellenform noch sichtbar ist (in dB).</summary>
    public const double FloorDb = -50;

    /// <summary>
    /// Rechnet einen Spitzenwert (0..1) in eine Höhe (0..1) für die Anzeige um. Logarithmisch (dB) wie in
    /// Schnittprogrammen üblich, damit auch leise Spuren (z.B. Musik im Hintergrund) sichtbar sind.
    /// </summary>
    public static double DisplayHeight(float peak)
    {
        if (peak <= 0)
        {
            return 0;
        }

        var db = 20 * Math.Log10(Math.Min(1.0, peak));
        return Math.Clamp((db - FloorDb) / -FloorDb, 0, 1);
    }

    /// <summary>Teilt die Datei in "buckets" gleich lange Stücke und gibt pro Stück den lautesten Wert (0..1) zurück.</summary>
    public static float[] ReadPeaks(string wavPath, int buckets)
    {
        using var stream = File.OpenRead(wavPath);
        using var reader = new BinaryReader(stream);
        if (new string(reader.ReadChars(4)) != "RIFF")
        {
            throw new InvalidDataException(Tr("Keine WAV-Datei", "Not a WAV file"));
        }

        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE")
        {
            throw new InvalidDataException(Tr("Keine WAV-Datei", "Not a WAV file"));
        }

        short channels = 2, bits = 16;
        long dataLength = 0;
        while (stream.Position < stream.Length - 8)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadUInt32();
            if (id == "fmt ")
            {
                reader.ReadInt16();
                channels = reader.ReadInt16();
                reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadInt16();
                bits = reader.ReadInt16();
                stream.Seek(size - 16, SeekOrigin.Current);
            }
            else if (id == "data")
            {
                // FFmpeg schreibt bei Pipes manchmal eine falsche Länge; dann bis Dateiende lesen.
                dataLength = size == 0 || size == uint.MaxValue || stream.Position + size > stream.Length
                    ? stream.Length - stream.Position
                    : size;
                break;
            }
            else
            {
                stream.Seek(size + (size & 1), SeekOrigin.Current);
            }
        }

        if (bits != 16 || dataLength <= 0 || buckets <= 0)
        {
            return new float[Math.Max(0, buckets)];
        }

        var frameBytes = 2 * channels;
        var frames = dataLength / frameBytes;
        var peaks = new float[buckets];
        var buffer = new byte[frameBytes * 4096];
        long frame = 0;
        int read;
        while (frame < frames && (read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, (frames - frame) * frameBytes))) > 0)
        {
            for (var offset = 0; offset + frameBytes <= read; offset += frameBytes, frame++)
            {
                var bucket = (int)(frame * buckets / frames);
                for (var c = 0; c < channels; c++)
                {
                    var sample = Math.Abs(BitConverter.ToInt16(buffer, offset + c * 2) / 32768f);
                    if (sample > peaks[bucket])
                    {
                        peaks[bucket] = sample;
                    }
                }
            }
        }

        return peaks;
    }
}
