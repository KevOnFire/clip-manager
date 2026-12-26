using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using ClipManager.Core;

namespace ClipManager;

/// <summary>
/// Bilder und Dateien so in die Zwischenablage legen, dass Discord sie mit Strg+V nimmt.
/// Standbild: nur das Bild selbst (als Bitmap und als PNG), keine Datei dazu. Liegt beides drin, hängen manche
/// Programme das Bild doppelt an. GIF: nur die Datei, als Bild käme bloß das erste Einzelbild an.
/// </summary>
internal static class ClipboardFiles
{
    /// <summary>Bild aus einer PNG-Datei kopieren. False, wenn die Zwischenablage gerade belegt ist.</summary>
    public static async Task<bool> SetImageAsync(string png)
    {
        var (bytes, bitmap) = await Task.Run(() =>
        {
            var content = File.ReadAllBytes(png);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = new MemoryStream(content);
            image.EndInit();
            image.Freeze();
            return (content, image);
        });

        var data = new DataObject();
        data.SetImage(bitmap);
        data.SetData("PNG", new MemoryStream(bytes), false);
        return await SetAsync(data);
    }

    /// <summary>Datei kopieren (wie Strg+C im Explorer). False, wenn die Zwischenablage gerade belegt ist.</summary>
    public static Task<bool> SetFileAsync(string path)
    {
        var data = new DataObject();
        data.SetFileDropList(new StringCollection { path });
        return SetAsync(data);
    }

    /// <summary>Text kopieren. False, wenn die Zwischenablage gerade belegt ist.</summary>
    public static Task<bool> SetTextAsync(string text)
    {
        var data = new DataObject();
        data.SetText(text);
        return SetAsync(data);
    }

    private static async Task<bool> SetAsync(DataObject data)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // copy: bleibt auch nach dem Beenden von Clippy drin. WPF versucht es selbst schon ein paar Mal.
                Clipboard.SetDataObject(data, copy: true);
                return true;
            }
            catch (ExternalException ex)
            {
                if (attempt == 2)
                {
                    Log.Error("Zwischenablage ist belegt", ex);
                    return false;
                }

                await Task.Delay(150);
            }
        }
    }
}
