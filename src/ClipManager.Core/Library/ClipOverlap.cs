using System.Globalization;
using System.Text.RegularExpressions;

namespace ClipManager.Core.Library;

/// <summary>Ein anderer Clip, der während dieses Clips gespeichert wurde.</summary>
/// <param name="Clip">Der andere Clip.</param>
/// <param name="At">Stelle in diesem Clip, an der der andere gespeichert wurde.</param>
/// <param name="SavedAt">Uhrzeit, zu der der andere gespeichert wurde.</param>
public sealed record SiblingClip(ClipFile Clip, TimeSpan At, DateTime SavedAt);

/// <summary>
/// Findet Clips, die sich zeitlich überschneiden. OBS benennt Replay-Clips nach dem Moment des Speicherns
/// ("Replay 2026-11-29 21-36-09"), das ist das Ende des Clips; Anfang = Ende − Länge.
/// Heißt eine Datei anders, gilt die Änderungszeit der Datei.
/// </summary>
public static partial class ClipOverlap
{
    [GeneratedRegex(@"(\d{4})-(\d{2})-(\d{2})[ _T](\d{2})-(\d{2})-(\d{2})")]
    private static partial Regex StampPattern();

    /// <summary>Speicherzeit aus dem Dateinamen (Ortszeit), oder null.</summary>
    public static DateTime? SavedAtFromName(string name)
    {
        var m = StampPattern().Match(name);
        if (!m.Success)
        {
            return null;
        }

        var text = $"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value} {m.Groups[4].Value}:{m.Groups[5].Value}:{m.Groups[6].Value}";
        return DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t
            : null;
    }

    /// <summary>Wann der Clip gespeichert wurde (= Ende der Aufnahme), Ortszeit.</summary>
    public static DateTime SavedAt(ClipFile clip) =>
        SavedAtFromName(clip.Name) ?? clip.ModifiedUtc.ToLocalTime();

    /// <summary>
    /// Andere Clips, die gespeichert wurden, während dieser Clip lief (Speicherzeit liegt in diesem Clip).
    /// Nach Stelle sortiert. Clips ohne bekannte Länge werden übergangen.
    /// </summary>
    public static IReadOnlyList<SiblingClip> SavedDuring(
        ClipFile clip,
        TimeSpan duration,
        IEnumerable<ClipFile> others,
        IReadOnlyDictionary<string, TimeSpan> durations)
    {
        if (duration <= TimeSpan.Zero)
        {
            return Array.Empty<SiblingClip>();
        }

        var end = SavedAt(clip);
        var start = end - duration;
        var result = new List<SiblingClip>();
        foreach (var other in others)
        {
            if (string.Equals(other.Path, clip.Path, StringComparison.OrdinalIgnoreCase)
                || !durations.TryGetValue(other.Path, out var otherDuration) || otherDuration <= TimeSpan.Zero)
            {
                continue;
            }

            var saved = SavedAt(other);
            // Genau gleiche Speicherzeit = Kopie desselben Clips, nicht anzeigen
            if (saved > start && saved < end)
            {
                result.Add(new SiblingClip(other, saved - start, saved));
            }
        }

        return result.OrderBy(s => s.At).ToList();
    }

    /// <summary>
    /// Wohin im anderen Clip springen, damit man dieselbe Spielstelle sieht wie bei <paramref name="position"/>
    /// in diesem Clip. Liegt die Stelle außerhalb des anderen Clips, geht es an dessen Anfang bzw. Ende.
    /// </summary>
    public static TimeSpan SamePlaceIn(ClipFile clip, TimeSpan duration, TimeSpan position, ClipFile other, TimeSpan otherDuration)
    {
        var moment = SavedAt(clip) - duration + position;
        var otherStart = SavedAt(other) - otherDuration;
        var t = moment - otherStart;
        return t < TimeSpan.Zero ? TimeSpan.Zero : t > otherDuration ? otherDuration : t;
    }
}
