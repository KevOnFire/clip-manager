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

    /// <summary>
    /// Ausschlag der fünf Spuren (Alles, Spiel, Mikro, Discord, Musik), je Zeichen 0,1 s, 0 bis 9. Der Clip selbst ist stumm (Kev 29.12.2026),
    /// ohne die Wellenformen wäre auf den Spuren aber nichts zu sehen.
    /// </summary>
    private static readonly string[] Shapes =
    [
        "00100555455512333433441123142555554553113215443322535332111131100243335433341144655552112134215556545546223333443322214241112456665544532110",
        "00000000000000000010000022152111221532112214311102215211100000000000000000000000000000002215212215212214211122152112215311102216543321111000",
        "00000666666600000000000000000665665554000000000000000000000000000000000000000066677660000000006656655556000000000000000000000555554433330000",
        "00000000000003333434330000000000000000000004334433333330000000000044344443440000000000000000000000000000003334433320000000000003333322222110",
        "01100211004210021100411002110041100211004110021100411002110041100211004110021100421002110042100211004110021100411002110041100211004110021000",
    ];

    /// <summary>Gemalte Wellenform einer Spur, so viele Werte (0..1) wie verlangt.</summary>
    public static float[] Peaks(int track, int buckets)
    {
        var shape = Shapes[Math.Clamp(track, 0, Shapes.Length - 1)];
        var peaks = new float[buckets];
        for (var i = 0; i < buckets; i++)
        {
            var at = (double)i / buckets * shape.Length;
            var (left, right) = (shape[(int)at] - '0', shape[Math.Min((int)at + 1, shape.Length - 1)] - '0');
            var ripple = 0.55 + 0.45 * Math.Abs(Math.Sin((int)(at * 5) * 12.9898)); // sonst sähe es nach Treppe aus
            peaks[i] = (float)((left + (right - left) * (at - (int)at)) / 10 * ripple);
        }

        return peaks;
    }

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
