namespace ClipManager.Core.Media.Speech;

/// <summary>Stelle mit Sprache, Sekunden ab Anfang der Samples.</summary>
public readonly record struct SpeechRegion(double Start, double End)
{
    public double Length => End - Start;
}

/// <summary>
/// Wo im Ton jemand redet: Wert 0..1 alle 10 ms. Kommt aus der Sprecherwechsel-Erkennung (pyannote, findet
/// Stimmen auch leise und unter Lärm, im harten Test jeden Satz) oder, ohne dieses Modell, aus der Lautstärke.
/// Whisper bekommt danach Stücke, die an Pausen zwischen Sprache beginnen und enden, und jede Stelle mit Sprache
/// wird geprüft, ob dort auch Text herauskam (Whisper überspringt bei undeutlichen Stimmen sonst ganze Sätze).
/// </summary>
public sealed class SpeechActivity
{
    /// <summary>Werte pro Sekunde.</summary>
    public const int Rate = 100;

    private const int Hop = SpeechAudio.Rate / Rate;

    private readonly float[] _p;

    public SpeechActivity(float[] probabilities) => _p = probabilities;

    public int Count => _p.Length;

    public double Seconds => _p.Length / (double)Rate;

    public float this[int index] => _p[index];

    /// <summary>Durchschnitt im Zeitraum (Sekunden); außerhalb des Tons zählt 0.</summary>
    public double Mean(double from, double to)
    {
        var a = (int)Math.Floor(from * Rate);
        var b = (int)Math.Ceiling(to * Rate);
        if (b <= a)
        {
            b = a + 1;
        }

        double sum = 0;
        for (var i = a; i < b; i++)
        {
            sum += i >= 0 && i < _p.Length ? _p[i] : 0;
        }

        return sum / (b - a);
    }

    /// <summary>Höchster Wert im Zeitraum (Sekunden).</summary>
    public double Max(double from, double to)
    {
        var a = Math.Max(0, (int)Math.Floor(from * Rate));
        var b = Math.Min(_p.Length, (int)Math.Ceiling(to * Rate));
        double max = 0;
        for (var i = a; i < b; i++)
        {
            max = Math.Max(max, _p[i]);
        }

        return max;
    }

    /// <summary>
    /// Aus der Segmentierung (überlappende 10-s-Fenster): je 10 ms der Durchschnitt aller Fenster, die diese Stelle sehen.
    /// Bilder des Modells sind ~17 ms lang, Lücken dazwischen werden aufgefüllt.
    /// </summary>
    public static SpeechActivity FromSegments(IReadOnlyList<SegmentChunk> chunks, int sampleCount)
    {
        var n = Math.Max(1, (sampleCount + Hop - 1) / Hop);
        var sum = new double[n];
        var count = new int[n];
        foreach (var chunk in chunks)
        {
            if (chunk.Speech == null)
            {
                continue;
            }

            for (var f = 0; f < chunk.Speech.Length; f++)
            {
                var center = chunk.StartSample + SpeakerSegmenter.FrameCenter(f);
                if (center >= sampleCount)
                {
                    break; // aufgefüllte Stille hinter dem Ende (kurzer Ton)
                }

                var i = (int)(center / Hop);
                sum[i] += chunk.Speech[f];
                count[i]++;
            }
        }

        var p = new float[n];
        var last = -1;
        for (var i = 0; i < n; i++)
        {
            if (count[i] == 0)
            {
                continue;
            }

            p[i] = (float)(sum[i] / count[i]);
            // Lücke seit dem letzten Wert gerade auffüllen
            for (var j = last + 1; j < i; j++)
            {
                p[j] = last < 0 ? p[i] : (float)(p[last] + (p[i] - p[last]) * (j - last) / (double)(i - last));
            }

            last = i;
        }

        for (var j = last + 1; j < n && last >= 0; j++)
        {
            p[j] = p[last];
        }

        return new SpeechActivity(p);
    }

    /// <summary>
    /// Ohne Modell: aus der Lautstärke je 10 ms. Unter 15 % der typischen Sprach-Lautstärke = 0, ab 40 % = 1, dazwischen weich.
    /// Ganz leise (unter <see cref="SpeechRecognizer.SilenceRms"/>) ist nie Sprache.
    /// </summary>
    public static SpeechActivity FromLevel(float[] samples)
    {
        var n = Math.Max(1, (samples.Length + Hop - 1) / Hop);
        var rms = new double[n];
        for (var f = 0; f < n; f++)
        {
            double sum = 0;
            var a = f * Hop;
            var b = Math.Min(samples.Length, a + Hop);
            for (var i = a; i < b; i++)
            {
                sum += samples[i] * samples[i];
            }

            rms[f] = Math.Sqrt(sum / Math.Max(1, b - a));
        }

        // etwas glätten (Silben haben kurze Lücken)
        var smooth = new double[n];
        for (var f = 0; f < n; f++)
        {
            double s = 0;
            var c = 0;
            for (var g = Math.Max(0, f - 5); g <= Math.Min(n - 1, f + 5); g++)
            {
                s += rms[g];
                c++;
            }

            smooth[f] = s / c;
        }

        var loud = smooth.Where(r => r >= SpeechRecognizer.SilenceRms).OrderBy(r => r).ToArray();
        var speech = loud.Length == 0 ? SpeechRecognizer.SilenceRms * 4 : loud[(int)(loud.Length * 0.8)];
        var low = Math.Max(SpeechRecognizer.SilenceRms, speech * 0.15);
        var high = Math.Max(low * 1.5, speech * 0.4);
        var p = new float[n];
        for (var f = 0; f < n; f++)
        {
            p[f] = (float)Math.Clamp((smooth[f] - low) / (high - low), 0, 1);
        }

        return new SpeechActivity(p);
    }

    /// <summary>
    /// Stellen mit Sprache: an ab <paramref name="threshold"/>, aus erst unter threshold − 0,15 (kein Flackern).
    /// Lücken unter <paramref name="minGap"/> werden überbrückt, Stellen unter <paramref name="minSpeech"/> fallen weg.
    /// </summary>
    public List<SpeechRegion> Regions(double threshold = 0.5, double minSpeech = 0.2, double minGap = 0.3)
    {
        var raw = new List<(int A, int B)>();
        var on = false;
        var start = 0;
        var off = threshold - 0.15;
        for (var i = 0; i < _p.Length; i++)
        {
            if (!on && _p[i] >= threshold)
            {
                on = true;
                start = i;
                // Anfang: zurück bis unter die Aus-Schwelle
                while (start > 0 && _p[start - 1] >= off)
                {
                    start--;
                }
            }
            else if (on && _p[i] < off)
            {
                on = false;
                raw.Add((start, i));
            }
        }

        if (on)
        {
            raw.Add((start, _p.Length));
        }

        var merged = new List<(int A, int B)>();
        foreach (var r in raw)
        {
            if (merged.Count > 0 && r.A - merged[^1].B < minGap * Rate)
            {
                merged[^1] = (merged[^1].A, Math.Max(merged[^1].B, r.B));
            }
            else
            {
                merged.Add(r);
            }
        }

        return merged.Where(r => r.B - r.A >= minSpeech * Rate)
            .Select(r => new SpeechRegion(r.A / (double)Rate, r.B / (double)Rate))
            .ToList();
    }
}
