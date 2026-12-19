using System.Security.Cryptography;

namespace ClipManager.Core.Media.Speech;

/// <summary>Eine Datei eines Sprachmodells.</summary>
public sealed record SpeechModelFile(string Name, long Size, string Sha256);

/// <summary>
/// Die Modelle für Untertitel. Werden erst geladen, wenn man zum ersten Mal Text erkennen lässt, von Clippys
/// GitHub-Release „sprach-modelle-1“ (angelegt vom Workflow sprach-modelle.yml). Jede Datei wird per Prüfsumme kontrolliert.
/// Whisper (OpenAI, MIT) als ggml-Datei von whisper.cpp, für Deutsch die nachtrainierte Fassung von primeline (Apache 2.0); Stimmen-Erkennung: WeSpeaker ResNet34 (Apache 2.0, ONNX von sherpa-onnx).
/// </summary>
public static class SpeechModels
{
    public const string BaseUrl = "https://github.com/KevOnFire/clip-manager/releases/download/sprach-modelle-1/";

    /// <summary>„Schnell“: Whisper small (q5_1).</summary>
    public static readonly SpeechModelFile Fast = new("ggml-small-q5_1.bin", 190085487L, "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb");

    /// <summary>„Genau“: Whisper large-v3-turbo (q5_0).</summary>
    public static readonly SpeechModelFile Accurate = new("ggml-large-v3-turbo-q5_0.bin", 574041195L, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2");

    /// <summary>„Genau“ auf Deutsch: large-v3-turbo, von primeline extra auf Deutsch nachtrainiert (Apache 2.0, ggml von cstr), deutlich weniger Fehler.</summary>
    public static readonly SpeechModelFile AccurateGerman = new("ggml-large-v3-turbo-german-q5_0.bin", 574041195L, "15e92e3db0993c52fffa781513eec9253475331c1be808f8fb409285c9d9d030");

    /// <summary>Stimmen unterscheiden: Fingerabdruck einer Stimme (256 Zahlen pro Stück Ton).</summary>
    public static readonly SpeechModelFile Speakers = new("wespeaker_en_voxceleb_resnet34.onnx", 26534404L, "6928c40c3b5c695352998c261cb6f2250c4e52a991e324c0f63c2e10fe7c31f8");

    /// <summary>Wer wann redet (Sprecherwechsel auch ohne Pause): pyannote segmentation-3.0 (MIT), ONNX von sherpa-onnx.</summary>
    public static readonly SpeechModelFile Segmentation = new("pyannote-segmentation-3.0.onnx", 5992913L, "220ad67ca923bef2fa91f2390c786097bf305bceb5e261d4af67b38e938e1079");

    /// <summary>Modell für Genauigkeit + Sprache: „Genau“ auf Deutsch nimmt das deutsche Modell.</summary>
    public static SpeechModelFile Whisper(string quality, string? language = null) =>
        quality == "fast" ? Fast : language == "de" ? AccurateGerman : Accurate;

    /// <summary>Für die Anzeige: „ca. 190 MB“.</summary>
    public static string SizeText(long bytes) =>
        bytes >= 1_000_000_000 ? $"ca. {bytes / 1e9:0.0} GB".Replace('.', ',') : $"ca. {Math.Round(bytes / 1e6 / 10) * 10:0} MB";

    public static bool IsInstalled(string folder, SpeechModelFile file)
    {
        var p = Path.Combine(folder, file.Name);
        return File.Exists(p) && new FileInfo(p).Length == file.Size;
    }

    public static string PathOf(string folder, SpeechModelFile file) => Path.Combine(folder, file.Name);

    /// <summary>
    /// Welche Dateien für diese Einstellung noch fehlen. Die Segmentierung (6 MB) braucht es immer: sie findet, wo geredet wird.
    /// </summary>
    public static List<SpeechModelFile> Missing(string folder, string quality, string? language, bool diarize)
    {
        var need = new List<SpeechModelFile> { Whisper(quality, language), Segmentation };
        if (diarize)
        {
            need.Add(Speakers);
        }

        return need.Where(f => !IsInstalled(folder, f)).ToList();
    }

    /// <summary>Lädt die Dateien. progress = Anteil 0..1 über alle.</summary>
    public static async Task DownloadAsync(string folder, IReadOnlyList<SpeechModelFile> files, HttpClient http, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(folder);
        long done = 0;
        var total = Math.Max(1, files.Sum(f => f.Size));
        foreach (var file in files)
        {
            var target = Path.Combine(folder, file.Name);
            if (IsInstalled(folder, file))
            {
                done += file.Size;
                progress?.Report((double)done / total);
                continue;
            }

            var part = target + ".part";
            using (var response = await http.GetAsync(BaseUrl + file.Name, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var output = File.Create(part);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 16];
                int n;
                while ((n = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, n);
                    done += n;
                    progress?.Report(Math.Min(1, (double)done / total));
                }

                var got = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (got != file.Sha256)
                {
                    output.Close();
                    File.Delete(part);
                    throw new InvalidDataException($"{file.Name} ist beschädigt angekommen (Prüfsumme passt nicht). Bitte nochmal versuchen.");
                }
            }

            File.Move(part, target, overwrite: true);
        }
    }

    /// <summary>Größe aller geladenen Modelle (für die Einstellungen).</summary>
    public static long InstalledBytes(string folder) =>
        new[] { Fast, Accurate, AccurateGerman, Speakers, Segmentation }.Where(f => IsInstalled(folder, f)).Sum(f => f.Size);

    public static void Remove(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
