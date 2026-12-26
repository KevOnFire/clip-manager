namespace ClipManager.Core.Library;

/// <summary>
/// Gemerkte Spiel-Icons als Dateien (<c>%LocalAppData%\ClipManager\Spiel-Icons</c>), eine pro Spiel-Schlüssel
/// (<see cref="ClipGames.Key"/>): selbst gewähltes Bild (<c>.eigen</c>) geht vor dem gefundenen (<c>.bild</c>).
/// <c>.nichts</c> = schon gesucht, nichts gefunden (nach <see cref="RetryAfter"/> wird nochmal gesucht).
/// </summary>
public sealed class GameIconStore(string folder)
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromDays(14);

    // „g-“ davor, damit Spiele wie „Con“ oder „Aux“ unter Windows keine verbotenen Dateinamen ergeben.
    private string PathOf(string key, string kind) => Path.Combine(folder, $"g-{key}.{kind}");

    /// <summary>Bilddatei des Spiels, oder null.</summary>
    public string? Find(string key) =>
        new[] { PathOf(key, "eigen"), PathOf(key, "bild") }.FirstOrDefault(File.Exists);

    /// <summary>Vor Kurzem gesucht und nichts gefunden.</summary>
    public bool IsMissing(string key, DateTime nowUtc)
    {
        var file = new FileInfo(PathOf(key, "nichts"));
        return file.Exists && (nowUtc - file.LastWriteTimeUtc).Duration() < RetryAfter;
    }

    public void SaveFound(string key, byte[] image)
    {
        Write(PathOf(key, "bild"), image);
        File.Delete(PathOf(key, "nichts"));
    }

    public void SaveCustom(string key, byte[] image) => Write(PathOf(key, "eigen"), image);

    public void MarkMissing(string key) => Write(PathOf(key, "nichts"), []);

    /// <summary>Alles zu diesem Spiel vergessen (auch das eigene Bild), damit neu gesucht wird.</summary>
    public void Forget(string key)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var kind in new[] { "eigen", "bild", "nichts" })
        {
            File.Delete(PathOf(key, kind));
        }
    }

    /// <summary>Erst daneben schreiben, dann umbenennen: nie ein halbes Bild.</summary>
    private void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(path + ".neu", bytes);
        File.Move(path + ".neu", path, overwrite: true);
    }
}
