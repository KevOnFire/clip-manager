using System.Security.Cryptography;

namespace ClipManager.Core.Media.Ai;

/// <summary>
/// Die SAM-2-Dateien (~190 MB). Werden erst geladen, wenn man SAM 2 einschaltet (Kev 13.12.2026), von Clippys
/// GitHub-Release „ki-modelle-1“ (Kopie von huggingface.co/square-zero-labs/sam2.1-tiny-video-onnx, Apache 2.0).
/// Jede Datei wird per Prüfsumme kontrolliert.
/// </summary>
public static class Sam2Models
{
    public const string BaseUrl = "https://github.com/KevOnFire/clip-manager/releases/download/ki-modelle-1/";

    public static readonly IReadOnlyList<(string Name, long Size, string Sha256)> Files = new[]
    {
        ("sam2-constants.json", 9922L, "172edc70e892aab0aef6caedf97b8e4091fbf6c5d26dac5fd9ea69d093d927d3"),
        ("sam2-pointer_tpos.onnx", 67289L, "7e71df1d75dba09bc18dd4ae745c2a2cceebdd14d84eadea2fe65d0205f101fc"),
        ("sam2-memory_encoder.onnx", 5616496L, "580d246c109de88838f600ba7c1c0d03d1fe267f7641b06f8c88c5f0dc5834cd"),
        ("sam2-mask_decoder.onnx", 17794355L, "0461896de3db00936fe1643506f129d71cb6d5d2ae15754811756b7ea1b070c6"),
        ("sam2-memory_attention.onnx", 32259165L, "791e648ce8f5ef91ad00ba06e83066ff261ae5a645f0b042b4f46a89fd054baf"),
        ("sam2-vision_encoder.onnx", 134335567L, "aa7a8542942f042e235a993a1ab0ccf5f049918500577802a7f10ec1b39bb873"),
    };

    public static long TotalBytes => Files.Sum(f => f.Size);

    /// <summary>Sind alle Dateien da (in der richtigen Größe)?</summary>
    public static bool IsInstalled(string folder) =>
        Files.All(f =>
        {
            var p = Path.Combine(folder, f.Name);
            return File.Exists(p) && new FileInfo(p).Length == f.Size;
        });

    /// <summary>Lädt fehlende Dateien. progress = Anteil 0..1 über alle Dateien.</summary>
    public static async Task DownloadAsync(string folder, HttpClient http, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(folder);
        long done = 0;
        var total = TotalBytes;
        foreach (var (name, size, sha) in Files)
        {
            var target = Path.Combine(folder, name);
            if (File.Exists(target) && new FileInfo(target).Length == size)
            {
                done += size;
                progress?.Report((double)done / total);
                continue;
            }

            var part = target + ".part";
            using (var response = await http.GetAsync(BaseUrl + name, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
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
                if (got != sha)
                {
                    output.Close();
                    File.Delete(part);
                    throw new InvalidDataException(Tr($"{name} ist beschädigt angekommen (Prüfsumme passt nicht). Bitte nochmal versuchen.",
                        $"{name} arrived damaged (checksum doesn't match). Please try again."));
                }
            }

            File.Move(part, target, overwrite: true);
        }
    }

    /// <summary>Alles wieder löschen (Platz freigeben).</summary>
    public static void Remove(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
