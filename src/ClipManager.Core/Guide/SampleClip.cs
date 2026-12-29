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
    /// Im Beispiel hört man nur das Spiel. Mikro, Discord und Musik (Spur 3 bis 5) sind stumm, die erzeugten Stimmen klangen schrecklich
    /// (Kev 29.12.2026). Damit man auf den Spuren trotzdem etwas sieht, ist ihr Ausschlag gemalt: je Zeichen 0,1 s, 0 bis 9.
    /// </summary>
    private static readonly Dictionary<int, string> Silent = new()
    {
        [2] = "00000666666600000000000000000665665554000000000000000000000000000000000000000066677660000000006656655556000000000000000000000555554433330000",
        [3] = "00000000000003333434330000000000000000000004334433333330000000000044344443440000000000000000000000000000003334433320000000000003333322222110",
        [4] = "01100211004210021100411002110041100211004110021100411002110041100211004110021100421002110042100211004110021100411002110041100211004110021000",
    };

    /// <summary>Gemalte Wellenform einer stummen Spur, so viele Werte (0..1) wie verlangt. Null = die Spur hat echten Ton.</summary>
    public static float[]? SilentPeaks(int track, int buckets)
    {
        if (!Silent.TryGetValue(track, out var shape))
        {
            return null;
        }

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
