using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using ClipManager.Core.Editing;

namespace ClipManager.Core.Media;

/// <summary>
/// Dateien zu einer Sprachaufnahme. Beide liegen bei den eingefügten Sounds und haben deren Format (48 kHz, Stereo, 16 Bit):
/// die ganze Aufnahme und, wenn etwas bearbeitet wurde, die fertig gerechnete Fassung.
/// </summary>
public static class VoiceFile
{
    /// <summary>Länger wird nicht aufgenommen (Sekunden).</summary>
    public const double MaxSeconds = OverlaySounds.MaxSeconds;

    /// <summary>Darunter war vom Mikro nichts zu hören (0..1, etwa −60 dB).</summary>
    public const float SilentPeak = 0.001f;

    /// <summary>
    /// Macht aus dem, was vom Mikro kam (float, Kanäle abwechselnd), eine WAV. Manche Mikros füllen nur einen von zwei Kanälen:
    /// Gemischt wird nur, was halbwegs so laut ist wie der lauteste Kanal, und das kommt dann auf beide Seiten.
    /// </summary>
    /// <returns>Lautester Wert (0..1).</returns>
    public static float FromCapture(string raw, int channels, int rate, long skipFrames, string wav)
    {
        channels = Math.Max(1, channels);
        var peaks = new float[channels];
        ReadFrames(raw, channels, skipFrames, frame =>
        {
            for (var c = 0; c < channels; c++)
            {
                peaks[c] = Math.Max(peaks[c], Math.Abs(frame[c]));
            }
        });

        var loudest = peaks.Max();
        var use = Enumerable.Range(0, channels).Where(c => peaks[c] >= loudest * 0.2f).ToArray();
        using var writer = new Writer(wav, rate);
        ReadFrames(raw, channels, skipFrames, frame =>
        {
            var sum = 0f;
            foreach (var c in use)
            {
                sum += frame[c];
            }

            writer.Add(sum / use.Length);
        });
        return loudest;
    }

    private delegate void FrameAction(ReadOnlySpan<float> frame);

    private static void ReadFrames(string raw, int channels, long skipFrames, FrameAction action)
    {
        using var stream = File.OpenRead(raw);
        stream.Position = Math.Min(stream.Length, Math.Max(0, skipFrames) * channels * 4);
        var buffer = new byte[channels * 4 * 4096];
        int read;
        while ((read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)) >= channels * 4)
        {
            var samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, read - read % (channels * 4)));
            for (var i = 0; i < samples.Length; i += channels)
            {
                action(samples.Slice(i, channels));
            }
        }
    }

    /// <summary>Liest eine Aufnahme (beide Kanäle sind gleich, deshalb nur der linke).</summary>
    public static float[] Read(string wav)
    {
        var bytes = File.ReadAllBytes(wav);
        var at = 12;
        while (at + 8 <= bytes.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4));
            if (bytes.AsSpan(at, 4).SequenceEqual("data"u8))
            {
                var data = MemoryMarshal.Cast<byte, short>(bytes.AsSpan(at + 8, (int)Math.Min(size, bytes.Length - at - 8) & ~3));
                var result = new float[data.Length / 2];
                for (var i = 0; i < result.Length; i++)
                {
                    result[i] = data[i * 2] / 32768f;
                }

                return result;
            }

            at = (int)Math.Min(int.MaxValue, at + 8L + size + (size & 1));
        }

        throw new InvalidDataException(Tr("Die Aufnahme ist nicht lesbar.", "The recording can't be read."));
    }

    /// <summary>
    /// Beim Überspringen eines rausgeschnittenen Teils braucht die Vorschau jedes Mal einen Moment (~0,1 s), im fertigen Clip nicht.
    /// Damit sich das nicht aufsummiert, kommt genau so viel wieder raus: an der leisesten Stelle kurz danach, also zwischen zwei Wörtern.
    /// </summary>
    /// <param name="late">Zeitpunkte in der Aufnahme und wie viel dort zu viel ist (Sekunden), aufsteigend.</param>
    public static float[] CatchUp(float[] samples, int rate, IReadOnlyList<(double At, double Seconds)> late)
    {
        var result = samples.ToList();
        var ramp = Math.Max(1, rate / 200);
        var limit = samples.Length;
        for (var i = late.Count - 1; i >= 0; i--) // von hinten, dann stimmen die Stellen davor noch
        {
            var from = (int)Math.Max(0, late[i].At * rate);
            var gap = (int)(late[i].Seconds * rate);
            var to = Math.Min(limit, from + rate * 3 / 2) - gap;
            limit = Math.Max(0, from);
            if (gap <= ramp || to <= from)
            {
                continue;
            }

            var energy = 0.0;
            for (var s = from; s < from + gap; s++)
            {
                energy += result[s] * result[s];
            }

            var (best, quietest) = (from, energy);
            for (var s = from; s < to; s++)
            {
                energy += result[s + gap] * result[s + gap] - result[s] * result[s];
                if (energy < quietest)
                {
                    (best, quietest) = (s + 1, energy);
                }
            }

            // Ende der Lücke in ihren Anfang überblenden, damit es nicht knackt
            for (var s = 0; s < ramp; s++)
            {
                var w = (s + 1.0f) / (ramp + 1);
                result[best + s] = result[best + s] * (1 - w) + (best + gap + s < result.Count ? result[best + gap + s] : 0) * w;
            }

            result.RemoveRange(best + ramp, Math.Min(gap, result.Count - best - ramp));
        }

        return result.ToArray();
    }

    /// <summary>
    /// Rechnet Schnitte und Lautstärke in die Aufnahme. An den Kanten wird ein paar Millisekunden übergeblendet, damit nichts knackt.
    /// </summary>
    public static float[] Render(float[] samples, int rate, VoiceEdit edit)
    {
        var ramp = Math.Max(1, rate / 200); // 5 ms
        var kept = edit.Kept().Select(k => (From: Index(k.Start), To: Index(k.End))).Where(k => k.To > k.From).ToList();
        var result = new float[kept.Sum(k => k.To - k.From)];
        var o = 0;
        double gain = kept.Count > 0 ? edit.GainAt(kept[0].From / (double)rate) : 1;
        var parts = edit.Parts;
        foreach (var (from, to) in kept)
        {
            var p = 0;
            for (var i = from; i < to; i++)
            {
                var t = i / (double)rate;
                while (p < parts.Count && parts[p].End <= t)
                {
                    p++;
                }

                var target = p < parts.Count && t >= parts[p].Start && parts[p].Kind != VoicePartKind.Cut ? parts[p].Gain : 1;
                gain += Math.Clamp(target - gain, -4.0 / ramp, 4.0 / ramp);

                // Nur an echten Schnitten, nicht am Anfang und Ende der Aufnahme
                var edge = 1.0;
                if (from > 0)
                {
                    edge = Math.Min(edge, (i - from + 1.0) / ramp);
                }

                if (to < samples.Length)
                {
                    edge = Math.Min(edge, (double)(to - i) / ramp);
                }

                result[o++] = Limit((float)(samples[i] * gain * edge));
            }
        }

        return result;

        int Index(double seconds) => (int)Math.Clamp(Math.Round(seconds * rate), 0, samples.Length);
    }

    /// <summary>Lauter gemachte Stellen nicht hart abschneiden, sondern oben sanft zusammendrücken.</summary>
    private static float Limit(float x)
    {
        const float knee = 0.9f;
        var a = Math.Abs(x);
        return a <= knee ? x : MathF.CopySign(knee + (1 - knee) * MathF.Tanh((a - knee) / (1 - knee)), x);
    }

    /// <summary>
    /// Datei mit allen Änderungen. Ohne Änderungen ist das die Aufnahme selbst. Gleiche Änderungen ergeben denselben Namen,
    /// deshalb bleiben ältere Fassungen für Rückgängig gültig.
    /// </summary>
    public static string Bake(string recording, VoiceEdit edit)
    {
        if (edit.Parts.Count == 0)
        {
            return recording;
        }

        var key = Path.GetFileName(recording) + JsonSerializer.Serialize(edit.Parts);
        var name = Convert.ToHexString(SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        var target = Path.Combine(Path.GetDirectoryName(recording)!, name + ".wav");
        if (OverlaySounds.WavSeconds(target) is > 0)
        {
            return target;
        }

        var temp = target + ".part";
        Write(temp, AudioTrackCache.SampleRate, Render(Read(recording), AudioTrackCache.SampleRate, edit));
        File.Move(temp, target, overwrite: true);
        return target;
    }

    public static void Write(string wav, int rate, float[] samples)
    {
        using var writer = new Writer(wav, rate);
        foreach (var sample in samples)
        {
            writer.Add(sample);
        }
    }

    /// <summary>Schreibt eine Stereo-WAV (16 Bit) mit demselben Ton links und rechts.</summary>
    public sealed class Writer : IDisposable
    {
        private readonly BinaryWriter _out;
        private long _frames;

        public Writer(string path, int rate)
        {
            _out = new BinaryWriter(new BufferedStream(File.Create(path), 1 << 16));
            _out.Write("RIFF"u8);
            _out.Write(0);
            _out.Write("WAVEfmt "u8);
            _out.Write(16);
            _out.Write((short)1);
            _out.Write((short)2);
            _out.Write(rate);
            _out.Write(rate * 4);
            _out.Write((short)4);
            _out.Write((short)16);
            _out.Write("data"u8);
            _out.Write(0);
        }

        public void Add(float sample)
        {
            var value = (short)Math.Round(Math.Clamp(sample, -1f, 1f) * 32767);
            _out.Write(value);
            _out.Write(value);
            _frames++;
        }

        public void Dispose()
        {
            _out.Seek(4, SeekOrigin.Begin);
            _out.Write((uint)(36 + _frames * 4));
            _out.Seek(40, SeekOrigin.Begin);
            _out.Write((uint)(_frames * 4));
            _out.Dispose();
        }
    }
}
