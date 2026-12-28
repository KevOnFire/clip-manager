using System.Globalization;
using System.Text;

namespace ClipManager.Core.Toast;

/// <summary>
/// Ein eigenes GIF als Einblendung. Clippy zerlegt es beim Hinzufügen einmal in Einzelbilder (PNG), damit das
/// Mini-Programm später nur noch Bilder zeigen muss. Es hält immer nur das gerade sichtbare im Speicher.
/// </summary>
/// <param name="Id">Kennung in den Einstellungen, „gif:“ + Name des Ordners.</param>
/// <param name="Transparent">Hat durchsichtige Stellen: bekommt dann keine runden Ecken und keinen Schatten.</param>
/// <param name="Added">Wann hinzugefügt (für die Reihenfolge der Kacheln).</param>
public sealed record ToastGif(string Id, string Name, string Folder, double Fps, int Count, int Width, int Height, bool Transparent, long Added)
{
    /// <summary>Länge eines Durchlaufs in Sekunden, 0 = Standbild.</summary>
    public double Length => Count > 1 ? Count / Fps : 0;

    public string FramePath(int index) => FramePath(Folder, index);

    public static string FramePath(string folder, int index) =>
        Path.Combine(folder, (index + 1).ToString("0000", CultureInfo.InvariantCulture) + ".png");

    /// <summary>Welches Bild bei Sekunde t zu sehen ist (läuft in Schleife).</summary>
    public int FrameAt(double t) => Count > 1 && t > 0 ? (int)((long)Math.Floor(t * Fps + 1e-6) % Count) : 0;

    /// <summary>Wann das Bild, das bei Sekunde t zu sehen ist, angefangen hat.</summary>
    public double FrameStart(double t) => Count > 1 && t > 0 ? Math.Floor(t * Fps + 1e-6) / Fps : 0;
}

/// <summary>Die eigenen GIFs: ein Ordner je GIF mit den Bildern und einer kleinen <c>gif.txt</c>.</summary>
public static class ToastGifs
{
    public const string Prefix = "gif:";
    public const string InfoFile = "gif.txt";

    /// <summary>So groß wird ein GIF bei Größe 100 % höchstens (1080p-Monitor).</summary>
    public const double MaxWidth = 320, MaxHeight = 240;

    /// <summary>Winzige GIFs (Emotes) werden auf diese längere Seite vergrößert.</summary>
    private const double MinSide = 120;

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipManager", "Einblendung-GIFs");

    /// <summary>Nur „gif:“ + kleine Buchstaben/Ziffern, damit aus der Kennung nie ein fremder Pfad wird.</summary>
    public static bool IsGifId(string? id) =>
        id is { Length: > 4 and <= 68 } && id.StartsWith(Prefix, StringComparison.Ordinal) &&
        id.AsSpan(Prefix.Length).IndexOfAnyExcept("0123456789abcdefghijklmnopqrstuvwxyz") < 0;

    public static string FolderFor(string id, string? root = null) => Path.Combine(root ?? DefaultFolder, id[Prefix.Length..]);

    /// <summary>null = gibt es nicht (mehr) oder ist kaputt.</summary>
    public static ToastGif? Load(string? id, string? root = null)
    {
        if (!IsGifId(id))
        {
            return null;
        }

        try
        {
            var folder = FolderFor(id!, root);
            var info = Path.Combine(folder, InfoFile);
            if (!File.Exists(info))
            {
                return null;
            }

            var v = ToastSignal.ReadPairs(File.ReadAllText(info));
            double Num(string key) =>
                v.TryGetValue(key, out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : 0;

            var gif = new ToastGif(id!, v.GetValueOrDefault("name", "").Trim(), folder, Num("fps"), (int)Num("bilder"), (int)Num("breite"), (int)Num("hoehe"),
                Num("durchsichtig") > 0, (long)Num("seit"));
            return gif.Fps > 0 && gif.Count > 0 && gif.Width > 0 && gif.Height > 0 && File.Exists(gif.FramePath(gif.Count - 1)) ? gif : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Alle eigenen GIFs, zuletzt hinzugefügte am Ende.</summary>
    public static IReadOnlyList<ToastGif> All(string? root = null)
    {
        root ??= DefaultFolder;
        try
        {
            return Directory.Exists(root)
                ? Directory.GetDirectories(root).Select(d => Load(Prefix + Path.GetFileName(d), root)).OfType<ToastGif>().OrderBy(g => g.Added).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Kopie des GIFs löschen (die Datei, aus der es kam, bleibt).</summary>
    public static void Delete(string id, string? root = null)
    {
        if (IsGifId(id) && FolderFor(id, root) is var folder && Directory.Exists(folder))
        {
            // Zuerst die Info, dann gilt es auch als weg, wenn ein Bild gerade noch gelesen wird
            File.Delete(Path.Combine(folder, InfoFile));
            Directory.Delete(folder, recursive: true);
        }
    }

    public static string Info(ToastGif gif)
    {
        var sb = new StringBuilder();
        void Add(string key, string value) => sb.Append(key).Append('=').Append(value.Replace('\r', ' ').Replace('\n', ' ')).Append('\n');
        Add("name", gif.Name);
        Add("fps", gif.Fps.ToString("0.###", CultureInfo.InvariantCulture));
        Add("bilder", gif.Count.ToString(CultureInfo.InvariantCulture));
        Add("breite", gif.Width.ToString(CultureInfo.InvariantCulture));
        Add("hoehe", gif.Height.ToString(CultureInfo.InvariantCulture));
        Add("durchsichtig", gif.Transparent ? "1" : "0");
        Add("seit", gif.Added.ToString(CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    /// <summary>Das GIF als Design wie die eingebauten.</summary>
    public static ToastDesign Design(ToastGif gif)
    {
        var side = Math.Max(gif.Width, gif.Height);
        var k = Math.Min(Math.Min(MaxWidth / gif.Width, MaxHeight / gif.Height), Math.Max(1, MinSide / side));
        // Sehr schmale Streifen nicht unsichtbar dünn werden lassen
        var (w, h) = (Math.Max(8, Math.Round(gif.Width * k)), Math.Max(8, Math.Round(gif.Height * k)));
        return new ToastDesign(gif.Id, gif.Name, Tr("Dein eigenes GIF.", "Your own GIF."), w, h, false, false, false, 0, 0, FadeIn, FadeOut, 60,
            (c, t, d, s) => Draw(c, t, d, s, w, h, gif.Transparent)) { Gif = gif };
    }

    private const double FadeIn = 0.25, FadeOut = 0.25;

    private static void Draw(ToastCanvas c, double t, double d, ToastScene s, double w, double h, bool transparent)
    {
        if (s.Frame is not { } frame)
        {
            return;
        }

        static double Part(double x) => Math.Clamp(x, 0, 1);
        var fadeIn = 1 - Math.Pow(1 - Part(t / FadeIn), 3);
        var fadeOut = Math.Pow(Part((t - d + FadeOut) / FadeOut), 3);
        c.Alpha *= Math.Min(fadeIn, 1 - fadeOut);
        c.At(w / 2, h / 2, 0.92 + 0.08 * fadeIn - 0.05 * fadeOut, 0, () =>
        {
            if (transparent)
            {
                c.Image(frame, 0, 0, w);
                return;
            }

            using var body = new ToastPath().Round(-w / 2, -h / 2, w, h, Math.Min(14, Math.Min(w, h) / 4));
            c.Shadow(16, 0x80000000, 4);
            c.FillImage(body, frame, -w / 2, -h / 2, w, h);
            c.NoShadow();
        });
    }
}
