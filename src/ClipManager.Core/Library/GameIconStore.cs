using System.Security.Cryptography;

namespace ClipManager.Core.Library;

/// <summary>
/// Gemerkte Spiel-Icons als Dateien (<c>%LocalAppData%\ClipManager\Spiel-Icons</c>), eine pro Spiel-Schlüssel
/// (<see cref="KeyOf"/>): selbst gewähltes Bild (<c>.eigen</c>) geht vor dem gefundenen (<c>.bild</c>),
/// das vor dem vom Fenster des Spiels (<c>.fenster</c>, merkt sich das Mini-Programm bei Minecraft).
/// <c>.buchstabe</c> = bewusst nur der Anfangsbuchstabe, es wird nicht gesucht.
/// Das Mini-Programm liest hier das Logo für „Recording: Spiel“, die Datei wird dort mit eingebaut und benutzt deshalb nichts anderes aus Core.
/// <c>.nichts</c> = schon gesucht, nichts gefunden (nach <see cref="RetryAfter"/> wird nochmal gesucht).
/// </summary>
public sealed class GameIconStore(string folder)
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromDays(14);

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipManager", "Spiel-Icons");

    /// <summary>Schlüssel eines Spiels: nur Buchstaben und Ziffern, klein („R.E.P.O.“ = „R.E.P.O“ = „repo“).</summary>
    public static string KeyOf(string game) =>
        new(game.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    // „g-“ davor, damit Spiele wie „Con“ oder „Aux“ unter Windows keine verbotenen Dateinamen ergeben.
    private string PathOf(string key, string kind) => Path.Combine(folder, $"g-{key}.{kind}");

    /// <summary>Bilddatei des Spiels, oder null.</summary>
    public string? Find(string key) => IsLetterOnly(key)
        ? null
        : new[] { PathOf(key, "eigen"), PathOf(key, "bild"), PathOf(key, "fenster") }.FirstOrDefault(File.Exists);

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

    /// <summary>Icon vom Fenster des Spiels merken. Schreibt nur, wenn es sich geändert hat.</summary>
    public void SaveWindow(string key, byte[] image)
    {
        var path = PathOf(key, "fenster");
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(image))
        {
            Write(path, image);
        }
    }

    public void SaveCustom(string key, byte[] image)
    {
        Write(PathOf(key, "eigen"), image);
        File.Delete(PathOf(key, "buchstabe"));
    }

    /// <summary>Bild nur für einzelne Clips ablegen. Liefert den Schlüssel („clip-…“, kann kein Spiel sein, die haben keinen Strich).</summary>
    public string SaveForClip(byte[] image)
    {
        var key = "clip-" + Convert.ToHexStringLower(SHA256.HashData(image))[..32];
        SaveCustom(key, image);
        return key;
    }

    /// <summary>Für dieses Spiel kein Bild zeigen, nur den Anfangsbuchstaben.</summary>
    public void SetLetterOnly(string key) => Write(PathOf(key, "buchstabe"), []);

    public bool IsLetterOnly(string key) => File.Exists(PathOf(key, "buchstabe"));

    public void MarkMissing(string key) => Write(PathOf(key, "nichts"), []);

    /// <summary>Alles zu diesem Spiel vergessen (auch das eigene Bild), damit neu gesucht wird.</summary>
    public void Forget(string key)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var kind in new[] { "eigen", "bild", "fenster", "nichts", "buchstabe" })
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
