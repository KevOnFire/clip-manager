using System.IO;
using System.Windows.Media.Imaging;
using ClipManager.Core.Library;
using ClipManager.Core.Media;

namespace ClipManager.Views;

/// <summary>
/// Schon geladene Vorschaubilder im Speicher (die letzten ~240). Beim Zurückblättern oder Zurückkommen aus dem Editor
/// sind die Bilder sofort da, statt jedes Mal von der Platte gelesen und entpackt zu werden.
/// Entpackt wird im Hintergrund, nicht im Fenster-Thread (sonst ruckelt es). Nur aus dem Fenster-Thread benutzen.
/// </summary>
internal static class ThumbnailImages
{
    private const int MaxImages = 240;
    private static readonly Dictionary<string, LinkedListNode<KeyValuePair<string, BitmapSource>>> Map = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<KeyValuePair<string, BitmapSource>> Order = new();

    /// <summary>Ändert sich die Datei (Größe/Zeit) oder die Stelle (geschnittener Anfang), gilt das alte Bild nicht mehr.</summary>
    private static string KeyOf(ClipFile clip, TimeSpan? at) =>
        $"{clip.Path}|{clip.SizeBytes}|{clip.ModifiedUtc.Ticks}|{at?.TotalSeconds:0.##}";

    public static BitmapSource? TryGet(ClipFile clip, TimeSpan? at = null)
    {
        if (!Map.TryGetValue(KeyOf(clip, at), out var node))
        {
            return null;
        }

        Order.Remove(node);
        Order.AddFirst(node);
        return node.Value.Value;
    }

    /// <summary>Bild aus der Datei im Hintergrund entpacken und merken.</summary>
    public static async Task<BitmapSource?> LoadAsync(ClipFile clip, string file, TimeSpan? at = null)
    {
        var image = await Task.Run(() => Decode(file));
        var key = KeyOf(clip, at);
        if (Map.TryGetValue(key, out var old))
        {
            Order.Remove(old);
        }

        Map[key] = Order.AddFirst(new KeyValuePair<string, BitmapSource>(key, image));
        while (Order.Count > MaxImages && Order.Last is { } last)
        {
            Order.RemoveLast();
            Map.Remove(last.Value.Key);
        }

        return image;
    }

    /// <summary>Lädt das Bild so, dass die Datei danach nicht gesperrt bleibt.</summary>
    private static BitmapSource Decode(string path)
    {
        var bitmap = new BitmapImage();
        using (var stream = File.OpenRead(path))
        {
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = ThumbnailCache.Width;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
        }

        bitmap.Freeze();
        return bitmap;
    }
}
