namespace ClipManager.Core.Media;

/// <summary>Größe einer Vorschau, in die das Video genau hineinpasst, also ohne schwarze Ränder.</summary>
public static class FrameFit
{
    /// <summary>
    /// So breit wie erlaubt, sehr hohe Videos (Hochformat) so hoch wie erlaubt. Ohne brauchbare Videogröße zählt 16:9.
    /// </summary>
    public static (double Width, double Height) Inside(double videoWidth, double videoHeight, double maxWidth, double maxHeight)
    {
        var ratio = videoWidth > 0 && videoHeight > 0 ? videoWidth / videoHeight : 16 / 9d;
        return ratio * maxHeight < maxWidth
            ? (Math.Round(ratio * maxHeight), maxHeight)
            : (maxWidth, Math.Round(maxWidth / ratio));
    }
}
