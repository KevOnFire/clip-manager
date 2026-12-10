using System.Globalization;

namespace ClipManager.Core.Library;

/// <summary>Kurze Texte für die Kacheln der Bibliothek.</summary>
public static class ClipLabels
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Dateigröße kurz: "187 MB" oder "1,2 GB".</summary>
    public static string Size(long bytes) =>
        bytes >= 1024L * 1024 * 1024
            ? (bytes / (1024d * 1024 * 1024)).ToString("0.0", German) + " GB"
            : (bytes / (1024d * 1024)).ToString("0", German) + " MB";

    /// <summary>Datum kurz: im laufenden Jahr ohne Jahreszahl ("10.12. 01:12"), sonst "10.12.25 01:12".</summary>
    public static string ShortDate(DateTime local, DateTime nowLocal) =>
        local.ToString(local.Year == nowLocal.Year ? "dd.MM. HH:mm" : "dd.MM.yy HH:mm", German);

    /// <summary>Auflösung und Bilder pro Sekunde, z.B. "1080p60", oder null wenn unbekannt.</summary>
    public static string? Format(int height, double fps) =>
        height <= 0 ? null : fps > 0 && double.IsFinite(fps) ? $"{height}p{Math.Round(fps)}" : $"{height}p";

    /// <summary>
    /// Zweite Zeile auf der Kachel, so kurz, dass sie auf den Glasstreifen passt: Datum · Format · Größe.
    /// Die Größe steht immer drin (die Spuren stehen im Tooltip).
    /// </summary>
    public static string TileLine(DateTime local, DateTime nowLocal, string? format, long bytes) =>
        format == null
            ? $"{ShortDate(local, nowLocal)} · {Size(bytes)}"
            : $"{ShortDate(local, nowLocal)} · {format} · {Size(bytes)}";
}
