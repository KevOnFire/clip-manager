using ClipManager.Core.Library;

namespace ClipManager.Core.Guide;

/// <summary>
/// Der Beispiel-Clip für die Tour. Er liegt nur während der Tour in einem eigenen Ordner und steht dann ganz vorne in der Bibliothek, danach
/// verschwindet er samt allem, was die Datenbank über ihn weiß. So übt niemand an seinen echten Clips.
/// </summary>
public sealed class SampleClip(string source, string folder, LibraryDb db)
{
    /// <summary>Ordner, den die Bibliothek mit einlesen soll, null = gerade keine Tour.</summary>
    public string? Folder => Path is null ? null : folder;

    public string? Path { get; private set; }

    /// <summary>Frisch hinlegen. Der Name trägt die Uhrzeit, damit der Clip der neueste ist.</summary>
    public string Create(DateTime now)
    {
        Remove();
        Directory.CreateDirectory(folder);
        var path = System.IO.Path.Combine(folder, $"{Tr("Beispiel", "Sample")} {now:yyyy-MM-dd HH-mm-ss}.mp4");
        File.Copy(source, path, overwrite: true);
        File.SetLastWriteTime(path, now);

        // Kein Spiel: Sonst suchte Clippy bei Steam nach einem Icon für „Beispiel“
        db.SetGame([path], "");
        return Path = path;
    }

    /// <summary>Wegräumen, auch was von einer abgebrochenen Tour noch daliegt. Hält noch jemand die Datei fest, klappt es beim nächsten Start.</summary>
    public void Remove()
    {
        if (Path is { } last)
        {
            db.RemovePath(last); // auch wenn jemand die Datei schon selbst gelöscht hat
        }

        Path = null;
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(folder, "*.mp4"))
        {
            db.RemovePath(file);
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("Beispiel-Clip löschen", ex);
            }
        }
    }
}
