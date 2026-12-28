using System.Security.Cryptography;
using System.Text;

namespace ClippyRekorder;

/// <summary>
/// <c>dateien.txt</c> neben der Aufnahme: alle ihre Dateien mit Prüfsumme und die Nummer des Builds. Schreibt der Build
/// (<c>dateien-auflisten.ps1</c>), GitHub bescheinigt sie (<see cref="Origin"/>).
/// </summary>
internal sealed record FileList(int Build, IReadOnlyDictionary<string, string> Hashes)
{
    public const string Name = "dateien.txt", ProofName = "herkunft.json", StampName = "stand.txt";

    /// <returns>null = kaputt oder mit Pfaden, die aus dem Ordner hinausführen.</returns>
    public static FileList? Parse(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2 || !lines[0].StartsWith("build=", StringComparison.Ordinal) || !int.TryParse(lines[0][6..], out var build))
        {
            return null;
        }

        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (line.Length < 67 || line[64] != ' ' || line[..64].Any(c => !char.IsAsciiHexDigitLower(c)))
            {
                return null;
            }

            var path = line[65..].Trim();
            if (path.IndexOfAny([':', '\\', '*', '?', '<', '>', '|', '"']) >= 0 || path.Split('/').Any(p => p.Trim(' ', '.').Length == 0) || !hashes.TryAdd(path, line[..64]))
            {
                return null;
            }
        }

        return hashes.ContainsKey(StampName) ? new FileList(build, hashes) : null;
    }

    public static FileList? Read(string folder)
    {
        try
        {
            return Parse(File.ReadAllText(Path.Combine(folder, Name), Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string HashOf(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
