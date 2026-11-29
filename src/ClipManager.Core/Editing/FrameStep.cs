namespace ClipManager.Core.Editing;

/// <summary>Einzelbild vor/zurück: rechnet die Zeit des nächsten bzw. vorherigen Bildes aus.</summary>
public static class FrameStep
{
    /// <summary>
    /// Zeit für das Bild <paramref name="direction"/> Bilder neben dem aktuellen.
    /// Landet ein Zehntel Bild hinter dem Bildanfang, damit der Player sicher genau dieses Bild zeigt
    /// und mehrfaches Drücken nicht durch Rundung hängen bleibt.
    /// </summary>
    public static TimeSpan Next(TimeSpan position, double fps, int direction, TimeSpan duration)
    {
        if (fps <= 1 || double.IsNaN(fps) || double.IsInfinity(fps))
        {
            fps = 30;
        }

        var index = (long)Math.Floor(position.TotalSeconds * fps + 1e-6);
        var lastIndex = Math.Max(0, (long)Math.Floor(duration.TotalSeconds * fps - 1e-6));
        var target = Math.Clamp(index + direction, 0, lastIndex);
        return TimeSpan.FromSeconds((target + 0.1) / fps);
    }

    /// <summary>Nummer des Bildes an dieser Stelle (ab 0).</summary>
    public static long Index(TimeSpan position, double fps) =>
        fps <= 1 ? 0 : (long)Math.Floor(position.TotalSeconds * fps + 1e-6);
}
