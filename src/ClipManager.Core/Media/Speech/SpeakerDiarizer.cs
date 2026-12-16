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
    /// <summary>Ab dieser Ähnlichkeit (Kosinus) gelten zwei Gruppen als dieselbe Person.</summary>
    public const double SameSpeaker = 0.45;

    /// <summary>Kürzere Stücke sind zu unsicher und bekommen die Person vom zeitlich nächsten Stück.</summary>
    public const double MinSeconds = 0.5;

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

    /// <summary>
    /// Ordnet Stücken (Start/Ende in Sekunden der Samples) Personen zu. Gibt pro Stück eine Nummer zurück,
    /// nach erstem Auftreten durchgezählt (erste Person = 0).
    /// </summary>
    public int[] Assign(float[] samples, IReadOnlyList<(double Start, double End)> pieces, CancellationToken ct = default)
    {
        var embeddings = new float[]?[pieces.Count];
        for (var i = 0; i < pieces.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (s, e) = pieces[i];
            if (e - s >= MinSeconds)
            {
                // Etwas Rand mitnehmen, Wort-Zeiten sind nicht ganz genau
                embeddings[i] = Embed(SpeechAudio.Slice(samples, Math.Max(0, s - 0.1), e + 0.1));
            }
        }

        return Cluster(embeddings, pieces);
    }

    /// <summary>Gruppiert Fingerabdrücke (Durchschnitts-Verknüpfung). Stücke ohne Fingerabdruck: Person des zeitlich nächsten.</summary>
    public static int[] Cluster(IReadOnlyList<float[]?> embeddings, IReadOnlyList<(double Start, double End)> pieces, double threshold = SameSpeaker)
    {
        var n = embeddings.Count;
        var labels = Enumerable.Repeat(-1, n).ToArray();
        var groups = Enumerable.Range(0, n).Where(i => embeddings[i] != null).Select(i => new List<int> { i }).ToList();
        while (groups.Count > 1)
        {
            double best = double.NegativeInfinity;
            int ba = -1, bb = -1;
            for (var a = 0; a < groups.Count; a++)
            {
                for (var b = a + 1; b < groups.Count; b++)
                {
                    double sum = 0;
                    foreach (var i in groups[a])
                    {
                        foreach (var j in groups[b])
                        {
                            sum += Dot(embeddings[i]!, embeddings[j]!);
                        }
                    }

                    var sim = sum / (groups[a].Count * groups[b].Count);
                    if (sim > best)
                    {
                        (best, ba, bb) = (sim, a, b);
                    }
                }
            }

            if (best < threshold)
            {
                break;
            }

            groups[ba].AddRange(groups[bb]);
            groups.RemoveAt(bb);
        }

        for (var g = 0; g < groups.Count; g++)
        {
            foreach (var i in groups[g])
            {
                labels[i] = g;
            }
        }

        // Ohne Fingerabdruck: zeitlich nächstes Stück mit Person
        for (var i = 0; i < n; i++)
        {
            if (labels[i] >= 0)
            {
                continue;
            }

            var mid = (pieces[i].Start + pieces[i].End) / 2;
            var nearest = Enumerable.Range(0, n).Where(j => labels[j] >= 0 && embeddings[j] != null)
                .OrderBy(j => Math.Abs((pieces[j].Start + pieces[j].End) / 2 - mid))
                .FirstOrDefault(-1);
            labels[i] = nearest >= 0 ? labels[nearest] : 0;
        }

        // Nach erstem Auftreten durchzählen
        var order = new Dictionary<int, int>();
        foreach (var i in Enumerable.Range(0, n).OrderBy(i => pieces[i].Start))
        {
            if (!order.ContainsKey(labels[i]))
            {
                order[labels[i]] = order.Count;
            }
        }

        return labels.Select(l => order[l]).ToArray();
    }

    /// <summary>Ab dieser Ähnlichkeit gehören zwei Stimmen aus verschiedenen Fenstern zur selben Person (getestet an 90 Gesprächs-Ausschnitten).</summary>
    public const double SameSpeakerWindowed = 0.35;

    /// <summary>So lange muss eine Stimme in einem Fenster allein reden, damit ihr Fingerabdruck zählt.</summary>
    public const double MinLocalSeconds = 0.4;

    /// <summary>
    /// Wer wann redet, auch bei schnellem Hin und Her ohne Pause (Kev 15.12.: „differenzieren von Stimmen noch so lala“).
    /// Ablauf wie pyannote: Fenster von 10 s (alle 1 s, bei langem Ton alle 2 s) segmentieren, für jede Stimme im Fenster
    /// einen Fingerabdruck aus den Stellen, an denen sie allein redet, Fingerabdrücke zusammenfassen (zwei Stimmen aus
    /// demselben Fenster sind nie dieselbe Person), dann pro 10 ms die Person mit den meisten Stimmen.
    /// Im Test (AMI-Meetings, 20-s-Ausschnitte): 93 % der Zeit richtig statt 84 % mit einem Fingerabdruck je Redeabschnitt.
    /// </summary>
    public SpeakerTimeline Diarize(float[] samples, SpeakerSegmenter segmenter, CancellationToken ct = default)
    {
        const int rate = SpeechAudio.Rate;
        var seconds = samples.Length / (double)rate;
        var step = seconds <= 60 ? rate : 2 * rate;
        var chunks = segmenter.Run(samples, step, ct);

        var embeddings = new List<float[]>();
        var keys = new List<(int Chunk, int Speaker)>();
        var frameSeconds = SpeakerSegmenter.FrameShift / (double)rate;
        for (var c = 0; c < chunks.Count; c++)
        {
            var chunk = chunks[c];
            for (var k = 0; k < SpeakerSegmenter.LocalSpeakers; k++)
            {
                ct.ThrowIfCancellationRequested();
                var audio = new List<float>();
                var f = 0;
                while (f < chunk.Frames)
                {
                    if (!Alone(chunk.Active, f, k))
                    {
                        f++;
                        continue;
                    }

                    var g = f;
                    while (g < chunk.Frames && Alone(chunk.Active, g, k))
                    {
                        g++;
                    }

                    var a = chunk.StartSample + f * SpeakerSegmenter.FrameShift;
                    var b = Math.Min(samples.Length, chunk.StartSample + g * SpeakerSegmenter.FrameShift + SpeakerSegmenter.FrameShift);
                    for (var i = a; i < b; i++)
                    {
                        audio.Add(samples[i]);
                    }

                    f = g;
                }

                if (audio.Count < MinLocalSeconds * rate)
                {
                    continue;
                }

                if (Embed(audio.ToArray()) is { } v)
                {
                    embeddings.Add(v);
                    keys.Add((c, k));
                }
            }
        }

        var n = (int)Math.Ceiling(seconds * SpeakerTimeline.Rate);
        var labels = Enumerable.Repeat(-1, n).ToArray();
        var clusters = embeddings.Count switch
        {
            0 => Array.Empty<int>(),
            1 => new[] { 0 },
            _ => ClusterSeparated(embeddings, keys.Select(k => k.Chunk).ToList(), SameSpeakerWindowed),
        };
        var map = new Dictionary<(int, int), int>();
        for (var i = 0; i < keys.Count; i++)
        {
            map[keys[i]] = clusters[i];
        }

        var count = clusters.Length == 0 ? 1 : clusters.Max() + 1;
        var votes = new float[count, n];
        var offset = (SpeakerSegmenter.FrameSize - SpeakerSegmenter.FrameShift) / 2.0;
        for (var c = 0; c < chunks.Count; c++)
        {
            var chunk = chunks[c];
            for (var f = 0; f < chunk.Frames; f++)
            {
                var from = (int)Math.Floor((chunk.StartSample + offset + f * (double)SpeakerSegmenter.FrameShift) / rate * SpeakerTimeline.Rate);
                var to = (int)Math.Ceiling((chunk.StartSample + offset + (f + 1) * (double)SpeakerSegmenter.FrameShift) / rate * SpeakerTimeline.Rate);
                for (var k = 0; k < SpeakerSegmenter.LocalSpeakers; k++)
                {
                    if (!chunk.Active[f, k])
                    {
                        continue;
                    }

                    // Keine Fingerabdrücke (alles sehr kurz): dann ist es eine Person
                    var cluster = clusters.Length == 0 ? 0 : map.TryGetValue((c, k), out var cl) ? cl : -1;
                    if (cluster < 0)
                    {
                        continue;
                    }

                    for (var t = Math.Max(0, from); t < Math.Min(n, to); t++)
                    {
                        votes[cluster, t] += 1;
                    }
                }
            }
        }

        for (var t = 0; t < n; t++)
        {
            float best = 0;
            for (var cl = 0; cl < count; cl++)
            {
                if (votes[cl, t] > best)
                {
                    best = votes[cl, t];
                    labels[t] = cl;
                }
            }
        }

        // Nach erstem Auftreten durchzählen
        var order = new Dictionary<int, int>();
        for (var t = 0; t < n; t++)
        {
            if (labels[t] >= 0 && !order.ContainsKey(labels[t]))
            {
                order[labels[t]] = order.Count;
            }

            if (labels[t] >= 0)
            {
                labels[t] = order[labels[t]];
            }
        }

        return new SpeakerTimeline(labels);
    }

    private static bool Alone(bool[,] active, int f, int k)
    {
        if (!active[f, k])
        {
            return false;
        }

        for (var o = 0; o < active.GetLength(1); o++)
        {
            if (o != k && active[f, o])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Durchschnitts-Verknüpfung wie <see cref="Cluster"/>, aber Fingerabdrücke aus demselben Fenster (group) kommen nie zusammen.</summary>
    public static int[] ClusterSeparated(IReadOnlyList<float[]> embeddings, IReadOnlyList<int> group, double threshold)
    {
        var n = embeddings.Count;
        var sim = new double[n, n];
        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                sim[i, j] = sim[j, i] = Dot(embeddings[i], embeddings[j]);
            }
        }

        var groups = Enumerable.Range(0, n).Select(i => new List<int> { i }).ToList();
        var windows = Enumerable.Range(0, n).Select(i => new HashSet<int> { group[i] }).ToList();
        while (groups.Count > 1)
        {
            double best = double.NegativeInfinity;
            int ba = -1, bb = -1;
            for (var a = 0; a < groups.Count; a++)
            {
                for (var b = a + 1; b < groups.Count; b++)
                {
                    if (windows[a].Overlaps(windows[b]))
                    {
                        continue;
                    }

                    double sum = 0;
                    foreach (var i in groups[a])
                    {
                        foreach (var j in groups[b])
                        {
                            sum += sim[i, j];
                        }
                    }

                    var s = sum / (groups[a].Count * groups[b].Count);
                    if (s > best)
                    {
                        (best, ba, bb) = (s, a, b);
                    }
                }
            }

            if (ba < 0 || best < threshold)
            {
                break;
            }

            groups[ba].AddRange(groups[bb]);
            windows[ba].UnionWith(windows[bb]);
            groups.RemoveAt(bb);
            windows.RemoveAt(bb);
        }

        var labels = new int[n];
        for (var g = 0; g < groups.Count; g++)
        {
            foreach (var i in groups[g])
            {
                labels[i] = g;
            }
        }

        return labels;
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
