namespace ClipManager.Core.Media;

/// <summary>Zerlegt das, was gerade ins Mikro gesprochen wird, in Balken von tief nach hoch (für den Visualizer).</summary>
public static class VoiceSpectrum
{
    /// <summary>So viele Samples werden für ein Bild gebraucht.</summary>
    public const int Window = 1024;

    private const double Lowest = 90;
    private const double Octaves = 6;

    /// <summary>
    /// Höhe jedes Balkens (0..1), der erste ist der tiefste. <paramref name="samples"/> sind die letzten <see cref="Window"/> Samples.
    /// </summary>
    public static double[] Bands(ReadOnlySpan<float> samples, int rate, int count)
    {
        var re = new double[Window];
        var im = new double[Window];
        for (var i = 0; i < Math.Min(Window, samples.Length); i++)
        {
            re[i] = samples[i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Window - 1)));
        }

        Transform(re, im);
        var width = rate / (double)Window;
        var bands = new double[count];
        for (var b = 0; b < count; b++)
        {
            var from = Math.Max(1, (int)(Lowest * Math.Pow(2, Octaves * b / count) / width));
            var to = Math.Min(Window / 2, Math.Max(from + 1, (int)(Lowest * Math.Pow(2, Octaves * (b + 1) / count) / width)));
            var peak = 0.0;
            for (var k = from; k < to; k++)
            {
                peak = Math.Max(peak, Math.Sqrt(re[k] * re[k] + im[k] * im[k]) * 4 / Window);
            }

            // Stimme wird nach oben hin leiser: hohe Balken etwas anheben. −66 dB = unten, −16 dB = ganz oben
            var db = 20 * Math.Log10(Math.Max(peak, 1e-9)) + 10.0 * b / count;
            bands[b] = Math.Clamp((db + 66) / 50, 0, 1);
        }

        return bands;
    }

    private static void Transform(double[] re, double[] im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (var size = 2; size <= n; size <<= 1)
        {
            var angle = -2 * Math.PI / size;
            for (var start = 0; start < n; start += size)
            {
                for (var k = 0; k < size / 2; k++)
                {
                    var (sin, cos) = Math.SinCos(angle * k);
                    int a = start + k, b = a + size / 2;
                    var x = re[b] * cos - im[b] * sin;
                    var y = re[b] * sin + im[b] * cos;
                    (re[b], im[b]) = (re[a] - x, im[a] - y);
                    (re[a], im[a]) = (re[a] + x, im[a] + y);
                }
            }
        }
    }
}
