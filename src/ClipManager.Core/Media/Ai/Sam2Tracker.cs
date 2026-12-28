using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ClipManager.Core.Media.Ai;

/// <summary>
/// SAM 2.1 Tiny (Meta, Apache 2.0) als Video-Verfolger, ONNX-Export mit Gedächtnis (square-zero-labs/sam2.1-tiny-video-onnx).
/// Erstes Bild: Rahmen als Eingabe → Maske. Danach merkt sich das Modell die letzten Bilder (Gedächtnis) und findet
/// das Objekt im ganzen Bild wieder, auch nach kurzem Verdecken. Ablauf wie in der README des Exports:
/// Gedächtnis = Startbild (Zeit-Code Zeile 6) + bis zu 6 letzte Bilder (Zeile Abstand−1), aufgefüllt mit dem neuesten,
/// dazu 16 Objekt-Zeiger (Startbild zuerst, dann die neuesten) je als 4×64 Werte mit Zeit-Code aus pointer_tpos.
/// </summary>
public sealed class Sam2Tracker : IDisposable
{
    public const int ImageSize = 1024;
    private const int Feat = 64;
    private const int Tokens = Feat * Feat;
    private const int MemDim = 64;
    private const int Hidden = 256;
    private const int MemBlocks = 7;
    private const int Pointers = 16;

    private readonly Sam2Sessions _s;
    private readonly float[][] _tpos;
    private readonly float[] _mean;
    private readonly float[] _std;
    private readonly int _totalFrames;
    private (float[] Tokens, float[] Pos, float[] Pointer)? _cond;
    private readonly List<(int Frame, float[] Tokens, float[] Pos)> _recent = new();
    private readonly List<(int Frame, float[] Pointer)> _pointers = new();
    private int _frame;

    /// <summary>totalFrames = wie viele Bilder ungefähr kommen (für den Zeit-Code der Zeiger, wie im Original).</summary>
    public Sam2Tracker(Sam2Sessions sessions, int totalFrames)
    {
        _s = sessions;
        _totalFrames = Math.Max(2, totalFrames);
        using var doc = JsonDocument.Parse(File.ReadAllText(sessions.ConstantsPath));
        var root = doc.RootElement;
        _tpos = root.GetProperty("memory_temporal_positional_encoding").EnumerateArray()
            .Select(r => r.EnumerateArray().Select(v => v.GetSingle()).ToArray()).ToArray();
        _mean = root.GetProperty("image_mean").EnumerateArray().Select(v => v.GetSingle()).ToArray();
        _std = root.GetProperty("image_std").EnumerateArray().Select(v => v.GetSingle()).ToArray();
    }

    /// <summary>Ergebnis eines Bildes: Mitte und Rahmen (Anteile 0..1), sichtbar ja/nein, Sicherheit 0..1.</summary>
    public readonly record struct Result(double X, double Y, double W, double H, bool Visible, double Score);

    /// <summary>
    /// Nächstes Bild (RGB, 1024×1024, vom ganzen Bild gestreckt). Beim ersten Bild muss box (Anteile 0..1) gesetzt sein.
    /// </summary>
    public Result Next(byte[] rgb1024, (double X, double Y, double W, double H)? box = null)
    {
        var enc = Run(_s.Encoder, ("pixel_values", Pixels(rgb1024), new[] { 1, 3, ImageSize, ImageSize }));
        Dictionary<string, DenseTensor<float>> dec;
        var first = _cond == null;
        if (first)
        {
            if (box is not { } b)
            {
                throw new ArgumentException(Tr("Erstes Bild braucht einen Rahmen.", "The first frame needs a box."), nameof(box));
            }

            // Rahmen als zwei Punkte (Ecke oben links = 2, unten rechts = 3), wie SAM es macht
            var points = new[]
            {
                (float)(b.X * ImageSize), (float)(b.Y * ImageSize),
                (float)((b.X + b.W) * ImageSize), (float)((b.Y + b.H) * ImageSize),
            };
            dec = RunDecoder(enc, enc["feats2_no_mem"], points, new[] { 2, 3 });
        }
        else
        {
            var conditioned = Attend(enc);
            dec = RunDecoder(enc, conditioned, new float[2], new[] { -1 });
        }

        var high = dec["high_res_mask"];
        var score = dec["object_score_logits"].Buffer.Span[0];
        var mem = Run(
            _s.MemoryEncoder,
            ("feats2", enc["feats2"].Buffer.ToArray(), new[] { 1, Hidden, Feat, Feat }),
            ("high_res_mask", high.Buffer.ToArray(), new[] { 1, 1, ImageSize, ImageSize }),
            ("object_score_logits", new[] { score }, new[] { 1, 1 }),
            ("binarize", new[] { first ? 1f : 0f }, Array.Empty<int>()));
        var pointer = dec["object_pointer"].Buffer.ToArray();
        if (first)
        {
            _cond = (mem["memory_tokens"].Buffer.ToArray(), mem["memory_pos"].Buffer.ToArray(), pointer);
        }
        else
        {
            _recent.Add((_frame, mem["memory_tokens"].Buffer.ToArray(), mem["memory_pos"].Buffer.ToArray()));
            if (_recent.Count > MemBlocks - 1)
            {
                _recent.RemoveAt(0);
            }

            _pointers.Add((_frame, pointer));
            if (_pointers.Count > Pointers - 1)
            {
                _pointers.RemoveAt(0);
            }
        }

        _frame++;
        var iou = dec["iou"].Buffer.Span[0];
        return Measure(high.Buffer.Span, score > 0, iou);
    }

    public void Dispose()
    {
    }

    /// <summary>Mitte = Schwerpunkt der Maske, Rahmen = ihre Ausdehnung.</summary>
    private static Result Measure(ReadOnlySpan<float> mask, bool visible, float iou)
    {
        double sx = 0, sy = 0;
        long n = 0;
        int minX = ImageSize, minY = ImageSize, maxX = -1, maxY = -1;
        for (var y = 0; y < ImageSize; y++)
        {
            var row = mask.Slice(y * ImageSize, ImageSize);
            for (var x = 0; x < ImageSize; x++)
            {
                if (row[x] > 0)
                {
                    sx += x;
                    sy += y;
                    n++;
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                }
            }
        }

        if (n == 0 || !visible)
        {
            return new Result(0, 0, 0, 0, false, 0);
        }

        return new Result(
            (sx / n + 0.5) / ImageSize,
            (sy / n + 0.5) / ImageSize,
            (maxX - minX + 1.0) / ImageSize,
            (maxY - minY + 1.0) / ImageSize,
            true,
            Math.Clamp(iou, 0, 1));
    }

    /// <summary>Aktuelles Bild mit dem Gedächtnis verknüpfen (memory_attention).</summary>
    private DenseTensor<float> Attend(Dictionary<string, DenseTensor<float>> enc)
    {
        var cond = _cond!.Value;
        var blocks = new List<(float[] Tokens, float[] Pos, float[] Tpos)> { (cond.Tokens, cond.Pos, _tpos[MemBlocks - 1]) };
        foreach (var r in _recent)
        {
            var distance = Math.Clamp(_frame - r.Frame, 1, MemBlocks - 1);
            blocks.Add((r.Tokens, r.Pos, _tpos[distance - 1]));
        }

        while (blocks.Count < MemBlocks)
        {
            blocks.Add(blocks[^1]);
        }

        // Zeiger: Startbild zuerst, dann die neuesten; aufgefüllt mit dem letzten
        var ptrs = new List<(float[] Pointer, float Diff)> { (cond.Pointer, _frame) };
        for (var i = _pointers.Count - 1; i >= 0 && ptrs.Count < Pointers; i--)
        {
            ptrs.Add((_pointers[i].Pointer, _frame - _pointers[i].Frame));
        }

        while (ptrs.Count < Pointers)
        {
            ptrs.Add(ptrs[^1]);
        }

        var tmax = Math.Max(1, Math.Min(_totalFrames, Pointers) - 1);
        var diffs = ptrs.Select(p => p.Diff / tmax).ToArray();
        var ptrPos = Run(_s.PointerPos, ("normalized_diffs", diffs, new[] { Pointers }))["pointer_pos"].Buffer.ToArray();

        var total = MemBlocks * Tokens + Pointers * (Hidden / MemDim);
        var memory = new float[total * MemDim];
        var memoryPos = new float[total * MemDim];
        var o = 0;
        foreach (var (tokens, pos, tpos) in blocks)
        {
            Array.Copy(tokens, 0, memory, o, Tokens * MemDim);
            for (var t = 0; t < Tokens; t++)
            {
                for (var c = 0; c < MemDim; c++)
                {
                    memoryPos[o + t * MemDim + c] = pos[t * MemDim + c] + tpos[c];
                }
            }

            o += Tokens * MemDim;
        }

        for (var p = 0; p < Pointers; p++)
        {
            // 256 Werte = 4 Tokens à 64, jedes mit demselben Zeit-Code
            for (var k = 0; k < Hidden / MemDim; k++)
            {
                Array.Copy(ptrs[p].Pointer, k * MemDim, memory, o, MemDim);
                Array.Copy(ptrPos, p * MemDim, memoryPos, o, MemDim);
                o += MemDim;
            }
        }

        var feats = Transpose(enc["feats2"].Buffer.Span);
        var featPos = Transpose(enc["vision_pos_embed"].Buffer.Span);
        var outputs = Run(
            _s.MemoryAttention,
            ("current_vision_features", feats, new[] { Tokens, 1, Hidden }),
            ("current_vision_position_embeddings", featPos, new[] { Tokens, 1, Hidden }),
            ("memory", memory, new[] { total, 1, MemDim }),
            ("memory_pos", memoryPos, new[] { total, 1, MemDim }));
        return outputs["conditioned_feats"];
    }

    private Dictionary<string, DenseTensor<float>> RunDecoder(Dictionary<string, DenseTensor<float>> enc, DenseTensor<float> feats2, float[] points, int[] labels)
    {
        var n = labels.Length;
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("feats0", enc["feats0"]),
            NamedOnnxValue.CreateFromTensor("feats1", enc["feats1"]),
            NamedOnnxValue.CreateFromTensor("feats2_cond", feats2),
            NamedOnnxValue.CreateFromTensor("input_points", new DenseTensor<float>(points, new[] { 1, 1, n, 2 })),
            NamedOnnxValue.CreateFromTensor("input_labels", new DenseTensor<int>(labels, new[] { 1, 1, n })),
        };
        return Collect(_s.Decoder.Run(inputs));
    }

    /// <summary>[1,C,64,64] → [4096,1,C].</summary>
    private static float[] Transpose(ReadOnlySpan<float> chw)
    {
        var result = new float[Tokens * Hidden];
        for (var c = 0; c < Hidden; c++)
        {
            var plane = chw.Slice(c * Tokens, Tokens);
            for (var t = 0; t < Tokens; t++)
            {
                result[t * Hidden + c] = plane[t];
            }
        }

        return result;
    }

    private float[] Pixels(byte[] rgb)
    {
        const int plane = ImageSize * ImageSize;
        var result = new float[3 * plane];
        for (var i = 0; i < plane; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                result[c * plane + i] = (rgb[i * 3 + c] / 255f - _mean[c]) / _std[c];
            }
        }

        return result;
    }

    private static Dictionary<string, DenseTensor<float>> Run(InferenceSession session, params (string Name, float[] Data, int[] Shape)[] inputs)
    {
        var values = inputs.Select(i => NamedOnnxValue.CreateFromTensor(i.Name, new DenseTensor<float>(i.Data, i.Shape))).ToList();
        return Collect(session.Run(values));
    }

    private static Dictionary<string, DenseTensor<float>> Collect(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results)
    {
        using (results)
        {
            var dict = new Dictionary<string, DenseTensor<float>>();
            foreach (var r in results)
            {
                var t = r.AsTensor<float>();
                dict[r.Name] = new DenseTensor<float>(t.ToArray(), t.Dimensions.ToArray());
            }

            return dict;
        }
    }
}

/// <summary>Die fünf geöffneten SAM-2-Modelle (einmal öffnen dauert ein paar Sekunden).</summary>
public sealed class Sam2Sessions : IDisposable
{
    public Sam2Sessions(string folder, bool gpu = true)
    {
        Encoder = OnnxSessions.Open(Path.Combine(folder, "sam2-vision_encoder.onnx"), gpu);
        Device = OnnxSessions.LastDevice;
        Decoder = OnnxSessions.Open(Path.Combine(folder, "sam2-mask_decoder.onnx"), gpu);
        MemoryEncoder = OnnxSessions.Open(Path.Combine(folder, "sam2-memory_encoder.onnx"), gpu);
        MemoryAttention = OnnxSessions.Open(Path.Combine(folder, "sam2-memory_attention.onnx"), gpu);
        PointerPos = OnnxSessions.Open(Path.Combine(folder, "sam2-pointer_tpos.onnx"), gpu);
        ConstantsPath = Path.Combine(folder, "sam2-constants.json");
    }

    public InferenceSession Encoder { get; }

    public InferenceSession Decoder { get; }

    public InferenceSession MemoryEncoder { get; }

    public InferenceSession MemoryAttention { get; }

    public InferenceSession PointerPos { get; }

    public string ConstantsPath { get; }

    /// <summary>„Grafikkarte“ oder „Prozessor“.</summary>
    public string Device { get; }

    public void Dispose()
    {
        Encoder.Dispose();
        Decoder.Dispose();
        MemoryEncoder.Dispose();
        MemoryAttention.Dispose();
        PointerPos.Dispose();
    }
}
