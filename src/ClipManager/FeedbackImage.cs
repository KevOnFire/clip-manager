using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipManager.Core.Feedback;

namespace ClipManager;

/// <summary>
/// Bild fürs Feedback: als JPEG neu gespeichert, damit es klein genug ist und nichts Verstecktes (z.B. der Ort eines
/// Handyfotos) mitgeht.
/// </summary>
internal static class FeedbackImage
{
    public static string DialogFilter => Tr("Bilder", "Images") + "|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff";

    private const int MaxSide = 2560;

    /// <summary>Datei einlesen; null, wenn es kein Bild ist.</summary>
    public static byte[]? FromFile(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapFrame.Create(file, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            return Encode(Rotation(frame) is var angle and not 0 ? new TransformedBitmap(frame, new RotateTransform(angle)) : frame);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException
            or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>Handyfotos liegen oft quer in der Datei und merken sich nur, wie sie gedreht gehören.</summary>
    private static int Rotation(BitmapFrame frame)
    {
        try
        {
            return (frame.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}") switch
            {
                (ushort)3 => 180,
                (ushort)6 => 90,
                (ushort)8 => 270,
                _ => 0,
            };
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or IOException
            or System.Runtime.InteropServices.COMException)
        {
            // Format ohne solche Angaben
            return 0;
        }
    }

    public static byte[] Encode(BitmapSource source)
    {
        // Ohne Durchsichtigkeit: JPEG kann keine, und Bilder aus der Zwischenablage haben sie oft falsch gesetzt
        BitmapSource image = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        for (var side = MaxSide; ; side /= 2)
        {
            var scaled = Shrink(image, side);
            foreach (var quality in new[] { 90, 75, 55 })
            {
                var encoder = new JpegBitmapEncoder { QualityLevel = quality };
                encoder.Frames.Add(BitmapFrame.Create(scaled));
                using var memory = new MemoryStream();
                encoder.Save(memory);
                if (memory.Length <= FeedbackSender.MaxImageBytes)
                {
                    return memory.ToArray();
                }
            }
        }
    }

    /// <summary>Kleines Vorschaubild.</summary>
    public static ImageSource Thumbnail(byte[] jpeg)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelHeight = 96;
        image.StreamSource = new MemoryStream(jpeg);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static BitmapSource Shrink(BitmapSource image, int maxSide)
    {
        var scale = (double)maxSide / Math.Max(image.PixelWidth, image.PixelHeight);
        return scale >= 1 ? image : new TransformedBitmap(image, new ScaleTransform(scale, scale));
    }
}
