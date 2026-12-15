namespace ClipManager.Core.Media.Speech;

/// <summary>
/// Holt Ton für die Spracherkennung: ein Stück einer WAV-Datei (16 Bit, wie im Spur-Cache), als Mono mit 16 kHz
/// und Werten von −1 bis 1 (so will es Whisper, die Stimmen-Erkennung ebenso).
/// </summary>
public static class SpeechAudio
{
    public const int Rate = 16_000;

    /// <summary>Liest [from, to) Sekunden aus einer 16-Bit-WAV, mischt auf Mono und rechnet auf 16 kHz um.</summary>
    public static float[] Read(string wavPath, double from, double to)
    {
        using var stream = File.OpenRead(wavPath);
        using var reader = new BinaryReader(stream);
        if (new string(reader.ReadChars(4)) != "RIFF")
        {
            throw new InvalidDataException("Keine WAV-Datei");
        }

        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE")
        {
            throw new InvalidDataException("Keine WAV-Datei");
        }

        int channels = 2, rate = 48_000, bits = 16;
        long dataStart = 0, dataLength = 0;
        while (stream.Position < stream.Length - 8)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadUInt32();
            if (id == "fmt ")
            {
                reader.ReadInt16();
                channels = reader.ReadInt16();
                rate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadInt16();
                bits = reader.ReadInt16();
                stream.Seek(size - 16, SeekOrigin.Current);
            }
            else if (id == "data")
            {
                dataStart = stream.Position;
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

        if (bits != 16 || channels <= 0 || rate <= 0 || dataLength <= 0)
        {
            throw new InvalidDataException("WAV-Format wird nicht unterstützt");
        }

        var frameBytes = 2 * channels;
        var frames = dataLength / frameBytes;
        var first = Math.Clamp((long)Math.Floor(Math.Max(0, from) * rate), 0, frames);
        var last = Math.Clamp((long)Math.Ceiling(Math.Max(from, to) * rate), first, frames);
        var mono = new float[last - first];
        stream.Position = dataStart + first * frameBytes;
        var buffer = new byte[frameBytes * 8192];
        long i = 0;
        while (i < mono.Length)
        {
            var want = (int)Math.Min(buffer.Length / frameBytes, mono.Length - i) * frameBytes;
            var read = stream.Read(buffer, 0, want);
            if (read <= 0)
            {
                break;
            }

            for (var o = 0; o + frameBytes <= read; o += frameBytes, i++)
            {
                var sum = 0;
                for (var c = 0; c < channels; c++)
                {
                    sum += BitConverter.ToInt16(buffer, o + 2 * c);
                }

                mono[i] = sum / (32768f * channels);
            }
        }

        return Resample(mono, rate, Rate);
    }

    /// <summary>
    /// Abtastrate ändern. Beim Verkleinern erst Tiefpass (gefensterter Sinc), damit keine Störgeräusche entstehen,
    /// dann pro Ausgabe-Sample linear zwischen den Nachbarn.
    /// </summary>
    public static float[] Resample(float[] input, int fromRate, int toRate)
    {
        if (fromRate == toRate || input.Length == 0)
        {
            return input;
        }

        var source = input;
        if (toRate < fromRate)
        {
            source = LowPass(input, 0.45 * toRate / fromRate);
        }

        var ratio = (double)fromRate / toRate;
        var n = (int)Math.Floor(input.Length / ratio);
        var output = new float[n];
        for (var k = 0; k < n; k++)
        {
            var pos = k * ratio;
            var j = (int)pos;
            var frac = (float)(pos - j);
            var a = source[j];
            var b = j + 1 < source.Length ? source[j + 1] : a;
            output[k] = a + (b - a) * frac;
        }

        return output;
    }

    /// <summary>Tiefpass mit Grenzfrequenz <paramref name="cutoff"/> (Anteil der Abtastrate, 0..0,5).</summary>
    private static float[] LowPass(float[] input, double cutoff)
    {
        const int half = 32;
        var taps = new float[2 * half + 1];
        double sum = 0;
        for (var k = -half; k <= half; k++)
        {
            var x = 2 * cutoff * k;
            var sinc = k == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
            var window = 0.42 + 0.5 * Math.Cos(Math.PI * k / half) + 0.08 * Math.Cos(2 * Math.PI * k / half); // Blackman
            var v = 2 * cutoff * sinc * window;
            taps[k + half] = (float)v;
            sum += v;
        }

        for (var k = 0; k < taps.Length; k++)
        {
            taps[k] = (float)(taps[k] / sum);
        }

        var output = new float[input.Length];
        System.Threading.Tasks.Parallel.For(0, (input.Length + 65535) / 65536, block =>
        {
            var end = Math.Min(input.Length, (block + 1) * 65536);
            for (var i = block * 65536; i < end; i++)
            {
                float acc = 0;
                var lo = Math.Max(0, i - half);
                var hi = Math.Min(input.Length - 1, i + half);
                for (var j = lo; j <= hi; j++)
                {
                    acc += input[j] * taps[j - i + half];
                }

                output[i] = acc;
            }
        });
        return output;
    }

    /// <summary>Lautstärke (RMS, 0..1) eines Stücks [from, to) Sekunden in 16-kHz-Samples.</summary>
    public static double Rms(float[] samples, double from, double to)
    {
        var a = Math.Clamp((int)(from * Rate), 0, samples.Length);
        var b = Math.Clamp((int)(to * Rate), a, samples.Length);
        if (b <= a)
        {
            return 0;
        }

        double sum = 0;
        for (var i = a; i < b; i++)
        {
            sum += samples[i] * samples[i];
        }

        return Math.Sqrt(sum / (b - a));
    }

    /// <summary>Stück [from, to) Sekunden aus 16-kHz-Samples.</summary>
    public static float[] Slice(float[] samples, double from, double to)
    {
        var a = Math.Clamp((int)(from * Rate), 0, samples.Length);
        var b = Math.Clamp((int)(to * Rate), a, samples.Length);
        return samples[a..b];
    }
}
