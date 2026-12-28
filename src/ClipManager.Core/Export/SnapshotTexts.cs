using System.Globalization;

namespace ClipManager.Core.Export;

/// <summary>Texte für Standbild und GIF (Größe, Maße, Länge, Ordner), überall gleich geschrieben.</summary>
public static class SnapshotTexts
{
    /// <summary>Dateigröße kurz: "85 KB", "4,1 MB", "187 MB", "1,2 GB".</summary>
    public static string Size(long bytes)
    {
        const double kb = 1024, mb = kb * 1024, gb = mb * 1024;
        return bytes >= 999.5 * mb ? (bytes / gb).ToString("0.0", Translation.Culture) + " GB"
            : bytes >= 99.95 * mb ? (bytes / mb).ToString("0", Translation.Culture) + " MB"
            : bytes >= 0.1 * mb ? (bytes / mb).ToString("0.0", Translation.Culture) + " MB"
            : Math.Max(1, Math.Round(bytes / kb)).ToString("0", Translation.Culture) + " KB";
    }

    /// <summary>Maße eines GIFs: "480×270, 15 Bilder/s".</summary>
    public static string Dimensions(GifAttempt size) => $"{size.Width}×{size.Height}, {Fps(size.Fps)}";

    /// <summary>"15 Bilder/s".</summary>
    public static string Fps(double fps) => $"{fps.ToString("0.#", Translation.Culture)} {Tr("Bilder/s", "frames/s")}";

    /// <summary>Länge eines GIFs: "4,0 s".</summary>
    public static string Length(double seconds) => seconds.ToString("0.0", Translation.Culture) + " s";

    /// <summary>Ordner kurz, die letzten beiden Teile: "Videos › Clip Manager Exporte".</summary>
    public static string Folder(string path)
    {
        var parts = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? path : string.Join(" › ", parts.TakeLast(2));
    }
}
