namespace ClipManager.Core.Storage;

/// <summary>
/// Räumt Zwischendateien weg. Windows hält eine Datei manchmal noch einen Moment fest, obwohl das FFmpeg, das sie
/// geschrieben hat, schon beendet ist (z.B. weil der Virenscanner sie gerade ansieht). Ein einziger Versuch ließ dann nach
/// „Abbrechen“ das halbe Video liegen, deshalb wird es kurz weiter probiert.
/// </summary>
public static class TempFiles
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    /// <summary>Löscht die Datei, falls es sie gibt. Wirft nie, false = liegt noch da.</summary>
    public static Task<bool> DeleteFileAsync(string path) => RetryAsync(() => File.Delete(path), path, Patience);

    /// <summary>Löscht den Ordner samt Inhalt, falls es ihn gibt. Wirft nie, false = liegt noch da.</summary>
    public static Task<bool> DeleteFolderAsync(string path) => RetryAsync(() => Directory.Delete(path, recursive: true), path, Patience);

    /// <summary>Probiert <paramref name="delete"/>, bis es klappt oder <paramref name="patience"/> um ist.</summary>
    internal static async Task<bool> RetryAsync(Action delete, string path, TimeSpan patience)
    {
        var start = Environment.TickCount64;
        for (var pause = 20; ; pause = Math.Min(pause * 2, 250))
        {
            try
            {
                delete();
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true; // gibt es gar nicht (mehr)
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (Environment.TickCount64 - start >= patience.TotalMilliseconds)
                {
                    Log.Error($"Zwischendatei \"{path}\" konnte nicht gelöscht werden", ex);
                    return false;
                }
            }

            await Task.Delay(pause).ConfigureAwait(false);
        }
    }
}
