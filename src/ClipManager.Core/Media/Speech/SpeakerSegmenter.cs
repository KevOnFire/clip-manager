using ClipManager.Core.Media.Ai;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ClipManager.Core.Media.Speech;

/// <summary>Ergebnis der Segmentierung eines 10-s-Fensters: welche der (bis zu 3) Stimmen in jedem Bild redet.</summary>
public sealed record SegmentChunk(int StartSample, bool[,] Active)
{
    public int Frames => Active.GetLength(0);
}

/// <summary>
/// Erkennt in 10-s-Fenstern, wann welche Stimme redet, auch ohne Pause dazwischen und wenn zwei gleichzeitig reden
/// (pyannote segmentation-3.0, MIT, ONNX-Fassung von sherpa-onnx, 6 MB). Die Stimmen sind nur innerhalb eines
/// Fensters nummeriert; wer wer ist, entscheiden danach die Stimm-Fingerabdrücke (<see cref="SpeakerDiarizer.Diarize"/>).
/// </summary>
public sealed class SpeakerSegmenter : IDisposable
{
    public const int Window = 160000;
    public const int FrameShift = 270;
    public const int FrameSize = 991;
    public const int LocalSpeakers = 3;

    /// <summary>Powerset-Klassen → Stimmen: nichts, A, B, C, A+B, A+C, B+C.</summary>
    private static readonly int[][] Classes = { Array.Empty<int>(), new[] { 0 }, new[] { 1 }, new[] { 2 }, new[] { 0, 1 }, new[] { 0, 2 }, new[] { 1, 2 } };

    private readonly InferenceSession _session;
    private readonly string _input;

    public SpeakerSegmenter(string modelPath, bool gpu = true)
    {
        _session = OnnxSessions.Open(modelPath, gpu);
        _input = _session.InputMetadata.Keys.First();
    }

    /// <summary>Mitte von Bild f eines Fensters in Samples ab Fensteranfang.</summary>
    public static double FrameCenter(int f) => f * (double)FrameShift + FrameSize / 2.0;

    /// <summary>Anfänge der Fenster: alle step Samples, das letzte endet genau am Ende (kurzer Ton = ein Fenster, mit Stille aufgefüllt).</summary>
    public static List<int> ChunkStarts(int length, int step)
    {
        var starts = new List<int>();
        if (length <= Window)
        {
            starts.Add(0);
            return starts;
        }

        for (var s = 0; s + Window <= length; s += step)
        {
            starts.Add(s);
        }

        if (starts[^1] + Window < length)
        {
            starts.Add(length - Window);
        }

        return starts;
    }

    public List<SegmentChunk> Run(float[] samples, int step, CancellationToken ct = default)
    {
        var starts = ChunkStarts(samples.Length, step);
        var result = new List<SegmentChunk>();
        const int batch = 8;
        for (var b = 0; b < starts.Count; b += batch)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(batch, starts.Count - b);
            var tensor = new DenseTensor<float>(new[] { count, 1, Window });
            for (var c = 0; c < count; c++)
            {
                var s = starts[b + c];
                var n = Math.Min(Window, samples.Length - s);
                for (var i = 0; i < n; i++)
                {
                    tensor[c, 0, i] = samples[s + i];
                }
            }

            using var output = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_input, tensor) });
            var y = output.First().AsTensor<float>();
            var frames = y.Dimensions[1];
            var classes = y.Dimensions[2];
            for (var c = 0; c < count; c++)
            {
                var active = new bool[frames, LocalSpeakers];
                for (var f = 0; f < frames; f++)
                {
                    var best = 0;
                    for (var k = 1; k < classes && k < Classes.Length; k++)
                    {
                        if (y[c, f, k] > y[c, f, best])
                        {
                            best = k;
                        }
                    }

                    foreach (var sp in Classes[best])
                    {
                        active[f, sp] = true;
                    }
                }

                result.Add(new SegmentChunk(starts[b + c], active));
            }
        }

        return result;
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>Wer wann redet (Personen ab 0, nach erstem Auftreten durchgezählt), in Schritten von 10 ms.</summary>
public sealed class SpeakerTimeline
{
    public const int Rate = 100;

    private readonly int[] _labels;

    public SpeakerTimeline(int[] labels) => _labels = labels;

    public int Count => _labels.Length == 0 ? 0 : _labels.Max() + 1;

    /// <summary>Person, die im Zeitraum [from, to) (Sekunden ab Anfang der Samples) am meisten redet; −1 = niemand in der Nähe.</summary>
    public int At(double from, double to)
    {
        if (_labels.Length == 0)
        {
            return -1;
        }

        var a = Math.Clamp((int)Math.Floor(from * Rate), 0, _labels.Length - 1);
        var b = Math.Clamp((int)Math.Ceiling(to * Rate), a + 1, _labels.Length);
        var votes = new Dictionary<int, int>();
        for (var i = a; i < b; i++)
        {
            if (_labels[i] >= 0)
            {
                votes[_labels[i]] = votes.GetValueOrDefault(_labels[i]) + 1;
            }
        }

        if (votes.Count > 0)
        {
            return votes.MaxBy(v => v.Value).Key;
        }

        // Nichts erkannt (z. B. leise): nächste Stelle mit Person, höchstens 2 s weg
        for (var d = 1; d <= 2 * Rate; d++)
        {
            if (a - d >= 0 && _labels[a - d] >= 0)
            {
                return _labels[a - d];
            }

            if (b - 1 + d < _labels.Length && _labels[b - 1 + d] >= 0)
            {
                return _labels[b - 1 + d];
            }
        }

        return -1;
    }
}
