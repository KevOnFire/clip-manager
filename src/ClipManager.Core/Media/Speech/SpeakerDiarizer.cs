using System.Numerics;
using ClipManager.Core.Media.Ai;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ClipManager.Core.Media.Speech;

/// <summary>
/// Merkmale wie Kaldi (80 Mel-Bänder, 25 ms Fenster, 10 ms Schritt, Povey-Fenster), so wie die WeSpeaker-Modelle
/// trainiert sind. Samples als −1..1, werden intern auf den 16-Bit-Bereich gebracht.
/// </summary>
public static class Fbank
{
    public const int Bins = 80;
    private const int FrameLength = 400;
    private const int FrameShift = 160;
    private const int FftSize = 512;
    private const double LowFreq = 20;
    private const double HighFreq = SpeechAudio.Rate / 2.0;

    private static readonly double[] Window = Enumerable.Range(0, FrameLength)
        .Select(i => Math.Pow(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FrameLength - 1)), 0.85))
        .ToArray();

    private static readonly (int Offset, double[] Weights)[] MelBanks = CreateMelBanks();

    private static double Mel(double f) => 1127.0 * Math.Log(1 + f / 700.0);

    private static (int, double[])[] CreateMelBanks()
    {
        const int fftBins = FftSize / 2;
        var binWidth = (double)SpeechAudio.Rate / FftSize;
        var melLow = Mel(LowFreq);
        var melHigh = Mel(HighFreq);
        var delta = (melHigh - melLow) / (Bins + 1);
        var banks = new (int, double[])[Bins];
        for (var b = 0; b < Bins; b++)
        {
            var left = melLow + b * delta;
            var center = melLow + (b + 1) * delta;
            var right = melLow + (b + 2) * delta;
            var weights = new double[fftBins];
            int first = -1, last = -1;
            for (var i = 0; i < fftBins; i++)
            {
                var mel = Mel(binWidth * i);
                if (mel > left && mel < right)
                {
                    weights[i] = mel <= center ? (mel - left) / (center - left) : (right - mel) / (right - center);
                    if (first < 0)
                    {
                        first = i;
                    }

                    last = i;
                }
            }

            banks[b] = first < 0 ? (0, Array.Empty<double>()) : (first, weights[first..(last + 1)]);
        }

        return banks;
    }

    /// <summary>Merkmale [Bilder, 80]. Zu kurzer Ton (unter 25 ms) = keine Bilder.</summary>
    public static float[,] Compute(ReadOnlySpan<float> samples)
    {
        var frames = samples.Length < FrameLength ? 0 : 1 + (samples.Length - FrameLength) / FrameShift;
        var result = new float[frames, Bins];
        var frame = new double[FrameLength];
        var spectrum = new Complex[FftSize];
        var power = new double[FftSize / 2 + 1];
        for (var f = 0; f < frames; f++)
        {
            var start = f * FrameShift;
            double mean = 0;
            for (var i = 0; i < FrameLength; i++)
            {
                frame[i] = samples[start + i] * 32768.0;
                mean += frame[i];
            }

            mean /= FrameLength;
            for (var i = 0; i < FrameLength; i++)
            {
                frame[i] -= mean;
            }

            for (var i = FrameLength - 1; i > 0; i--)
            {
                frame[i] -= 0.97 * frame[i - 1];
            }

            frame[0] -= 0.97 * frame[0];
            for (var i = 0; i < FftSize; i++)
            {
                spectrum[i] = i < FrameLength ? new Complex(frame[i] * Window[i], 0) : Complex.Zero;
            }

            Fft(spectrum);
            for (var i = 0; i <= FftSize / 2; i++)
            {
                power[i] = spectrum[i].Real * spectrum[i].Real + spectrum[i].Imaginary * spectrum[i].Imaginary;
            }

            for (var b = 0; b < Bins; b++)
            {
                var (offset, weights) = MelBanks[b];
                double energy = 0;
                for (var k = 0; k < weights.Length; k++)
                {
                    energy += weights[k] * power[offset + k];
                }

                result[f, b] = (float)Math.Log(Math.Max(energy, 1.1920928955078125e-07));
            }
        }

        return result;
    }

    /// <summary>Schnelle Fourier-Transformation (Länge = Zweierpotenz), an Ort und Stelle.</summary>
    private static void Fft(Complex[] a)
    {
        var n = a.Length;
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
                (a[i], a[j]) = (a[j], a[i]);
            }
        }

        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = -2 * Math.PI / len;
            var wl = new Complex(Math.Cos(angle), Math.Sin(angle));
            for (var i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (var j = 0; j < len / 2; j++)
                {
                    var u = a[i + j];
                    var v = a[i + j + len / 2] * w;
                    a[i + j] = u + v;
                    a[i + j + len / 2] = u - v;
                    w *= wl;
                }
            }
        }
    }
}

/// <summary>
/// Unterscheidet Stimmen: macht aus jedem Stück Ton einen „Stimm-Fingerabdruck“ (WeSpeaker ResNet34, ONNX)
/// und fasst ähnliche zusammen. Ergebnis: pro Stück eine Nummer (0, 1, 2 …), gleiche Nummer = gleiche Person.
/// </summary>
public sealed class SpeakerDiarizer : IDisposable
{
    private readonly InferenceSession _session;
    private readonly string _input;

    public SpeakerDiarizer(string modelPath, bool gpu = true)
    {
        _session = OnnxSessions.Open(modelPath, gpu);
        _input = _session.InputMetadata.Keys.First();
    }

    public string Device => OnnxSessions.LastDevice;

    /// <summary>Fingerabdruck einer Stimme (Länge 1), null wenn zu kurz.</summary>
    public float[]? Embed(ReadOnlySpan<float> samples)
    {
        var feats = Fbank.Compute(samples);
        var frames = feats.GetLength(0);
        if (frames < 20)
        {
            return null;
        }

        // Mittelwert über die Zeit abziehen (wie beim Training)
        var tensor = new DenseTensor<float>(new[] { 1, frames, Fbank.Bins });
        for (var b = 0; b < Fbank.Bins; b++)
        {
            double mean = 0;
            for (var f = 0; f < frames; f++)
            {
                mean += feats[f, b];
            }

            mean /= frames;
            for (var f = 0; f < frames; f++)
            {
                tensor[0, f, b] = (float)(feats[f, b] - mean);
            }
        }

        using var results = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_input, tensor) });
        var output = results.First().AsEnumerable<float>().ToArray();
        var norm = Math.Sqrt(output.Sum(v => (double)v * v));
        if (norm < 1e-9)
        {
            return null;
        }

        for (var i = 0; i < output.Length; i++)
        {
            output[i] = (float)(output[i] / norm);
        }

        return output;
    }

    /// <summary>Länge der Fenster für die Stimm-Fingerabdrücke.</summary>
    public const double WindowSeconds = 1.5;

    /// <summary>Abstand der Fenster (bei langem Ton mehr, höchstens <see cref="MaxWindows"/> Fenster).</summary>
    public const double WindowHop = 0.25;

    /// <summary>Höchstens so viele Fenster (10 min Ton bei 0,5 s Abstand).</summary>
    public const int MaxWindows = 1200;

    /// <summary>Höchstens so viele Fenster gehen ins Clustering (gleichmäßig ausgedünnt), die übrigen werden danach zugeordnet.</summary>
    public const int MaxClusterWindows = 300;

    /// <summary>Strafe für einen Personenwechsel zwischen zwei Nachbar-Fenstern beim Glätten (Ähnlichkeit zählt mal 10).</summary>
    public const double SwitchPenalty = 1.0;

    /// <summary>
    /// Bis zu dieser durchschnittlichen Ähnlichkeit (Kosinus) werden Gruppen von Fenstern zusammengelegt. Getestet an
    /// 1 bis 4 echten Stimmen (sauber, Discord-Ton, Lärm) und Meeting-Ausschnitten: 0,25 legte zwei ähnliche Stimmen
    /// zusammen, 0,4 zerteilte verrauschte Stimmen; 0,35 mit <see cref="MinShare"/> war über alles am besten.
    /// </summary>
    public const double SameWindows = 0.35;

    /// <summary>Gruppen mit weniger Fenstern (Anteil, höchstens <see cref="MaxMinWindows"/>, mindestens 4) sind keine eigene Person.</summary>
    public const double MinShare = 0.12;

    /// <summary>Obergrenze für die Mindestgröße einer Person: 40 Fenster ≈ 10 s Sprache (sonst gingen Leute in langen Clips verloren).</summary>
    public const int MaxMinWindows = 40;

    /// <summary>
    /// Wer wann redet, nur nach Stimme (Kev 19.12.: „unterscheiden immer noch so lala“). Die Segmentierung von pyannote warf
    /// im Test ähnliche Stimmen innerhalb eines Fensters zusammen (3 echte Personen mit schnellen Wechseln: nur 63 % richtig),
    /// die Fingerabdrücke selbst trennen dieselben Personen aber gut. Darum: alle 0,25 s ein Fingerabdruck von 1,5 s Ton
    /// (nur Fenster, die mindestens zur Hälfte Sprache sind), ähnliche Fenster zu Personen zusammenfassen
    /// (<see cref="ClusterWindows"/>), Glättung per Viterbi (ein Wechsel kostet etwas), dann pro 10 ms die Person mit
    /// den meisten Stimmen der Fenster darüber (Fenstermitte zählt mehr). Im Test 94 % richtig statt 63 % (3 Personen),
    /// 98 % bei 1, 2 und 4 Personen, 92 % bei Meeting-Ausschnitten von 20 s.
    /// </summary>
    public SpeakerTimeline DiarizeWindows(float[] samples, SpeechActivity activity, CancellationToken ct = default)
    {
        var seconds = samples.Length / (double)SpeechAudio.Rate;
        var n = (int)Math.Ceiling(seconds * SpeakerTimeline.Rate);
        var regions = activity.Regions();
        var speech = new bool[n];
        foreach (var r in regions)
        {
            for (var t = Math.Max(0, (int)Math.Floor(r.Start * SpeakerTimeline.Rate)); t < Math.Min(n, (int)Math.Ceiling(r.End * SpeakerTimeline.Rate)); t++)
            {
                speech[t] = true;
            }
        }

        var hop = Math.Max(WindowHop, Math.Ceiling(seconds / MaxWindows / WindowHop) * WindowHop);
        var windows = new List<(double Start, double End)>();
        var embeddings = new List<float[]>();
        for (var t = 0.0; t + WindowSeconds <= seconds + 1e-9; t += hop)
        {
            ct.ThrowIfCancellationRequested();
            var (a, b) = (t, t + WindowSeconds);
            var inside = regions.Sum(r => Math.Max(0, Math.Min(b, r.End) - Math.Max(a, r.Start)));
            if (inside < 0.5 * WindowSeconds)
            {
                continue;
            }

            if (Embed(SpeechAudio.Slice(samples, a, b)) is { } e)
            {
                windows.Add((a, b));
                embeddings.Add(e);
            }
        }

        var labels = new int[n];
        for (var t = 0; t < n; t++)
        {
            labels[t] = speech[t] ? 0 : -1;
        }

        if (embeddings.Count < 2)
        {
            return new SpeakerTimeline(labels);
        }

        // Clustering auf höchstens MaxClusterWindows gleichmäßig verteilten Fenstern
        var every = Math.Max(1, (int)Math.Ceiling(embeddings.Count / (double)MaxClusterWindows));
        var picked = Enumerable.Range(0, embeddings.Count).Where(i => i % every == 0).ToList();
        var groups = ClusterWindows(picked.Select(i => embeddings[i]).ToList());
        var count = groups.Max() + 1;
        var centers = Enumerable.Range(0, count)
            .Select(c => Center(picked.Where((_, j) => groups[j] == c).Select(i => embeddings[i])))
            .ToList();
        var path = Smooth(embeddings, windows, centers, hop);

        // Stimmen je 10 ms
        var votes = new float[count, n];
        for (var i = 0; i < windows.Count; i++)
        {
            var a = (int)Math.Floor(windows[i].Start * SpeakerTimeline.Rate);
            var b = Math.Min(n, (int)Math.Floor(windows[i].End * SpeakerTimeline.Rate));
            var middle = (a + b) / 2.0;
            var half = Math.Max(1, (b - a) / 2.0);
            for (var t = Math.Max(0, a); t < b; t++)
            {
                votes[path[i], t] += (float)(1 - 0.8 * Math.Abs(t - middle) / half);
            }
        }

        var known = new List<int>();
        for (var t = 0; t < n; t++)
        {
            labels[t] = -1;
            if (!speech[t])
            {
                continue;
            }

            float best = 0;
            for (var c = 0; c < count; c++)
            {
                if (votes[c, t] > best)
                {
                    best = votes[c, t];
                    labels[t] = c;
                }
            }

            if (labels[t] >= 0)
            {
                known.Add(t);
            }
        }

        // Sprache ohne Fenster (kurzes „ja“ allein): Person der nächsten Stelle
        if (known.Count > 0)
        {
            var copy = (int[])labels.Clone();
            for (var t = 0; t < n; t++)
            {
                if (!speech[t] || copy[t] >= 0)
                {
                    continue;
                }

                var index = known.BinarySearch(t);
                index = index < 0 ? ~index : index;
                var right = known[Math.Min(index, known.Count - 1)];
                var left = known[Math.Max(0, index - 1)];
                labels[t] = copy[Math.Abs(t - left) <= Math.Abs(right - t) ? left : right];
            }
        }

        return new SpeakerTimeline(Renumber(labels));
    }

    /// <summary>Wie oben, Sprache aus der fertigen Segmentierung (die Sprach-Erkennung braucht sie auch, so läuft sie nur einmal).</summary>
    public SpeakerTimeline DiarizeWindows(float[] samples, IReadOnlyList<SegmentChunk> chunks, CancellationToken ct = default) =>
        DiarizeWindows(samples, SpeechActivity.FromSegments(chunks, samples.Length), ct);

    /// <summary>
    /// Viterbi über die Fenster: jedes Fenster passt zu jeder Person so gut wie die Ähnlichkeit zu ihrer Mitte (× 10),
    /// ein Wechsel zwischen direkt benachbarten Fenstern kostet <paramref name="penalty"/> (nach einer Pause ist er frei).
    /// </summary>
    internal static int[] Smooth(IReadOnlyList<float[]> embeddings, IReadOnlyList<(double Start, double End)> windows, IReadOnlyList<float[]> centers, double hop, double penalty = SwitchPenalty)
    {
        const double scale = 10;
        var n = embeddings.Count;
        var k = centers.Count;
        var back = new int[n, k];
        var score = new double[k];
        for (var c = 0; c < k; c++)
        {
            score[c] = Dot(embeddings[0], centers[c]) * scale;
        }

        for (var i = 1; i < n; i++)
        {
            var cost = windows[i].Start - windows[i - 1].Start < hop * 1.5 ? penalty : 0;
            var next = new double[k];
            for (var c = 0; c < k; c++)
            {
                var best = double.MinValue;
                var from = 0;
                for (var o = 0; o < k; o++)
                {
                    var s = score[o] - (o == c ? 0 : cost);
                    if (s > best)
                    {
                        best = s;
                        from = o;
                    }
                }

                back[i, c] = from;
                next[c] = best + Dot(embeddings[i], centers[c]) * scale;
            }

            score = next;
        }

        var path = new int[n];
        for (var c = 1; c < k; c++)
        {
            if (score[c] > score[path[n - 1]])
            {
                path[n - 1] = c;
            }
        }

        for (var i = n - 1; i > 0; i--)
        {
            path[i - 1] = back[i, path[i]];
        }

        return path;
    }

    /// <summary>
    /// Fenster zu Personen: Durchschnitts-Verknüpfung (Ähnlichkeiten werden beim Zusammenlegen nach Größe gemittelt),
    /// bis keine zwei Gruppen mehr im Schnitt <paramref name="threshold"/> ähnlich sind. Danach dreimal jedes Fenster der
    /// ähnlichsten Person zuordnen; zu kleine Gruppen (<see cref="MinShare"/>) zählen dabei nicht als Person.
    /// Gibt je Fenster die Person zurück (nach erstem Auftreten durchgezählt).
    /// </summary>
    public static int[] ClusterWindows(IReadOnlyList<float[]> embeddings, double threshold = SameWindows, double minShare = MinShare)
    {
        var n = embeddings.Count;
        if (n < 2)
        {
            return new int[n];
        }

        var sim = new double[n][];
        for (var i = 0; i < n; i++)
        {
            sim[i] = new double[n];
            for (var j = 0; j < i; j++)
            {
                sim[i][j] = sim[j][i] = Dot(embeddings[i], embeddings[j]);
            }
        }

        var size = Enumerable.Repeat(1, n).ToArray();
        var owner = Enumerable.Range(0, n).ToArray();
        var alive = Enumerable.Range(0, n).ToList();
        while (alive.Count > 1)
        {
            var best = double.MinValue;
            int ba = -1, bb = -1;
            for (var x = 0; x < alive.Count; x++)
            {
                var row = sim[alive[x]];
                for (var y = x + 1; y < alive.Count; y++)
                {
                    if (row[alive[y]] > best)
                    {
                        best = row[alive[y]];
                        (ba, bb) = (alive[x], alive[y]);
                    }
                }
            }

            if (best < threshold)
            {
                break;
            }

            // b geht in a auf: neue Ähnlichkeit = nach Größe gewichteter Mittelwert
            foreach (var c in alive)
            {
                if (c != ba && c != bb)
                {
                    sim[ba][c] = sim[c][ba] = (size[ba] * sim[ba][c] + size[bb] * sim[bb][c]) / (size[ba] + size[bb]);
                }
            }

            size[ba] += size[bb];
            alive.Remove(bb);
            for (var i = 0; i < n; i++)
            {
                if (owner[i] == bb)
                {
                    owner[i] = ba;
                }
            }
        }

        // Nachsortieren: jedes Fenster zur ähnlichsten (ausreichend großen) Person
        var minWindows = Math.Max(4, Math.Min((int)(minShare * n), MaxMinWindows));
        var labels = owner;
        for (var round = 0; round < 3; round++)
        {
            var groups = labels.Distinct().ToList();
            var big = groups.Where(g => labels.Count(l => l == g) >= minWindows).ToList();
            if (big.Count == 0)
            {
                big = groups;
            }

            var centers = big.Select(g => Center(Enumerable.Range(0, n).Where(i => labels[i] == g).Select(i => embeddings[i]))).ToList();
            labels = Enumerable.Range(0, n).Select(i =>
            {
                var bestGroup = 0;
                var bestSim = double.MinValue;
                for (var c = 0; c < centers.Count; c++)
                {
                    var d = Dot(embeddings[i], centers[c]);
                    if (d > bestSim)
                    {
                        bestSim = d;
                        bestGroup = c;
                    }
                }

                return bestGroup;
            }).ToArray();
        }

        return Renumber(labels);
    }

    /// <summary>Nummern nach erstem Auftreten (erste Person = 0), Lücken fallen weg, −1 bleibt.</summary>
    internal static int[] Renumber(IReadOnlyList<int> labels)
    {
        var order = new Dictionary<int, int>();
        var result = new int[labels.Count];
        for (var i = 0; i < labels.Count; i++)
        {
            if (labels[i] < 0)
            {
                result[i] = labels[i];
                continue;
            }

            if (!order.TryGetValue(labels[i], out var number))
            {
                order[labels[i]] = number = order.Count;
            }

            result[i] = number;
        }

        return result;
    }

    private static float[] Center(IEnumerable<float[]> vectors)
    {
        float[]? sum = null;
        foreach (var v in vectors)
        {
            sum ??= new float[v.Length];
            for (var k = 0; k < v.Length; k++)
            {
                sum[k] += v[k];
            }
        }

        sum ??= Array.Empty<float>();
        var norm = Math.Sqrt(sum.Sum(x => (double)x * x));
        return norm < 1e-9 ? sum : sum.Select(x => (float)(x / norm)).ToArray();
    }

    private static double Dot(float[] a, float[] b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++)
        {
            sum += a[i] * b[i];
        }

        return sum;
    }

    public void Dispose() => _session.Dispose();
}
