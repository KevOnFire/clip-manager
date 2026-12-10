using ClipManager.Core.Editing;

namespace ClipManager.Core.Library;

/// <summary>
/// Vorschau eines geschnittenen Clips in der Bibliothek: Vorschaubild und Hover-Vorschau zeigen, was nach dem
/// Schneiden übrig bleibt (Kev, 10.12.2026), nicht den Anfang des Originals.
/// </summary>
public static class ClipPreview
{
    /// <summary>Behaltene Teile laut gespeicherten Schnitten. Leer = nichts bekannt (dann wie ungeschnitten).</summary>
    public static IReadOnlyList<TimeRange> KeptRanges(ClipEditState? state, TimeSpan? duration)
    {
        if (state == null)
        {
            return Array.Empty<TimeRange>();
        }

        // Länge unbekannt (Clip noch nicht untersucht): so lang wie die Schnitte reichen
        var end = new[] { state.Out }.Concat(state.Splits).Concat(state.Removed).DefaultIfEmpty(0).Max();
        var length = duration is { } d && d.TotalSeconds > end ? d : TimeSpan.FromSeconds(end);
        if (length <= TimeSpan.Zero)
        {
            return Array.Empty<TimeRange>();
        }

        var timeline = new EditTimeline(length);
        timeline.Load(state);
        return timeline.KeptRanges;
    }

    /// <summary>
    /// Stelle für das Vorschaubild. Null = wie bei ungeschnittenen Clips (<see cref="Media.ThumbnailCache.SeekPosition"/>).
    /// Vorne abgeschnitten: genau der neue Anfang (ein Hauch dahinter, damit dieses Bild kommt).
    /// </summary>
    public static TimeSpan? ThumbnailAt(IReadOnlyList<TimeRange> kept)
    {
        if (kept.Count == 0)
        {
            return null;
        }

        var first = kept[0];
        if (first.Start <= TimeSpan.Zero)
        {
            // Anfang nicht geschnitten: Standardstelle (2 s), außer der erste Teil ist kürzer (dahinter rausgeschnitten)
            return first.End > TimeSpan.FromSeconds(2) ? null : first.Start + first.Duration / 2;
        }

        return first.Start + TimeSpan.FromSeconds(Math.Min(0.05, first.Duration.TotalSeconds / 2));
    }

    /// <summary>
    /// Hover-Vorschau: wohin springen, wenn die Stelle nicht (mehr) im behaltenen Teil liegt. Vor/zwischen den Teilen
    /// zum nächsten Teil, hinter dem letzten wieder zum ersten. Null = weiterlaufen lassen.
    /// </summary>
    public static TimeSpan? JumpFrom(IReadOnlyList<TimeRange> kept, TimeSpan position)
    {
        if (kept.Count == 0)
        {
            return null;
        }

        foreach (var range in kept)
        {
            if (position < range.Start)
            {
                return range.Start;
            }

            if (position < range.End)
            {
                return null;
            }
        }

        return kept[0].Start;
    }

    /// <summary>Fortschritt der Hover-Vorschau (0..1) bezogen auf das geschnittene Ergebnis.</summary>
    public static double Progress(IReadOnlyList<TimeRange> kept, TimeSpan position, TimeSpan duration)
    {
        if (kept.Count == 0)
        {
            return duration > TimeSpan.Zero ? Math.Clamp(position / duration, 0, 1) : 0;
        }

        var total = kept.Aggregate(TimeSpan.Zero, (sum, r) => sum + r.Duration);
        if (total <= TimeSpan.Zero)
        {
            return 0;
        }

        var done = TimeSpan.Zero;
        foreach (var range in kept)
        {
            if (position >= range.End)
            {
                done += range.Duration;
                continue;
            }

            if (position > range.Start)
            {
                done += position - range.Start;
            }

            break;
        }

        return Math.Clamp(done / total, 0, 1);
    }
}
