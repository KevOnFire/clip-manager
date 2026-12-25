using System.Text;
using ClipManager.Core.Storage;

namespace ClipManager.Core.Export;

/// <summary>
/// Windows erlaubt höchstens 32.767 Zeichen pro Befehlszeile. Viele Zeitlupen mit Übergang oder viele Zoom-Punkte
/// machen den Filter länger, FFmpeg startete dann gar nicht erst. Zu lange Filter gehen deshalb über eine Datei.
/// </summary>
internal static class LongFilter
{
    /// <summary>Ab dieser Länge kommt der Filter in eine Datei (etwas Luft für den Pfad von FFmpeg).</summary>
    public const int MaxCommandLength = 30_000;

    private const string Inline = "-filter_complex";

    /// <summary>Schreibweise ab FFmpeg 7.</summary>
    private const string FromFile = "-/filter_complex";

    /// <summary>Schreibweise davor, in neuen Versionen entfernt.</summary>
    private const string FromFileOld = "-filter_complex_script";

    public static bool IsTooLong(IReadOnlyList<string> args) =>
        args.Contains(Inline) && args.Sum(a => a.Length + 3) > MaxCommandLength;

    /// <summary>Startet FFmpeg über <paramref name="run"/>, wenn nötig mit dem Filter aus einer Zwischendatei.</summary>
    public static async Task<T> RunAsync<T>(
        IReadOnlyList<string> args,
        Func<IReadOnlyList<string>, Task<T>> run,
        Func<T, (int ExitCode, string StdErr)> outcome)
    {
        if (!IsTooLong(args))
        {
            return await run(args).ConfigureAwait(false);
        }

        var file = Path.Combine(Path.GetTempPath(), $"clippy-filter-{Guid.NewGuid():N}.txt");
        try
        {
            var index = args.ToList().IndexOf(Inline);
            // Ohne BOM, die würde FFmpeg für einen Teil des Filters halten.
            await File.WriteAllTextAsync(file, args[index + 1], new UTF8Encoding(false)).ConfigureAwait(false);
            var result = await run(Replace(args, index, FromFile, file)).ConfigureAwait(false);
            var (exitCode, stdErr) = outcome(result);
            if (exitCode != 0 && stdErr.Contains("Unrecognized option '/filter_complex'", StringComparison.Ordinal))
            {
                result = await run(Replace(args, index, FromFileOld, file)).ConfigureAwait(false);
            }

            return result;
        }
        finally
        {
            await TempFiles.DeleteFileAsync(file).ConfigureAwait(false);
        }
    }

    private static List<string> Replace(IReadOnlyList<string> args, int index, string option, string file)
    {
        var copy = args.ToList();
        copy[index] = option;
        copy[index + 1] = file;
        return copy;
    }
}
