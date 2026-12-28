namespace ClipManager.Core.Editing;

/// <summary>
/// Grenzen für eine kurze Stelle: kürzeste Länge (im Original), höchste Länge (im Ergebnis) und auf wie viele Sekunden die
/// Zeiten gerundet werden.
/// </summary>
public sealed record ClipSelectionLimits(double MinSeconds, double MaxSeconds, double StepSeconds);

/// <summary>
/// Kurze Stelle für ein GIF (oder mit eigenen Grenzen für einen Discord-Sound): welcher Teil des Clips genommen wird. Rausgeschnittene Stellen fehlen auch im GIF,
/// Zeitlupe/Zeitraffer zählt mit (die Längen hier sind Längen im fertigen GIF).
/// </summary>
public static class ClipSelection
{
    /// <summary>Ohne Auswahl: so viele Sekunden vor dem Abspielkopf …</summary>
    public const double DefaultBefore = 0.5;

    /// <summary>… und so viele danach.</summary>
    public const double DefaultAfter = 3.5;

    /// <summary>Ab dieser Länge (fertiges GIF) gibt es einen Hinweis, dass es groß wird.</summary>
    public const double WarnSeconds = 8;

    /// <summary>Länger geht nicht (fertiges GIF): GIFs werden sonst riesig und das Rechnen dauert ewig.</summary>
    public const double MaxSeconds = 30;

    /// <summary>Kürzer lässt sich die Stelle nicht ziehen (im Original gemessen).</summary>
    public const double MinSeconds = 0.5;

    /// <summary>Grenzen fürs GIF, gelten ohne andere Angabe.</summary>
    private static readonly ClipSelectionLimits Gif = new(MinSeconds, MaxSeconds, 0.1);

    private static readonly TimeSpan Tenth = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Anfang der Stelle verschieben, das Ende bleibt: nicht vor <paramref name="first"/> (Anfang des Clips),
    /// mindestens <see cref="MinSeconds"/> und höchstens <see cref="MaxSeconds"/> lang. Für die Höchstlänge zählt das
    /// fertige GIF: ohne Rausgeschnittenes (<paramref name="kept"/>) und mit Zeitlupe/Zeitraffer.
    /// </summary>
    public static TimeRange MoveStart(
        TimeRange range, TimeSpan start, TimeSpan first, IReadOnlyList<TimeRange>? kept = null, IReadOnlyList<SpeedRange>? speeds = null,
        ClipSelectionLimits? limits = null) =>
        new(Limit(Neat(start, first, first, limits), Later(first, EarliestStart(range.End, kept, speeds, limits)), Later(first, range.End - Min(limits))), range.End);

    /// <summary>Ende der Stelle verschieben, der Anfang bleibt (nicht hinter <paramref name="last"/>, das Ende des Clips).</summary>
    public static TimeRange MoveEnd(
        TimeRange range, TimeSpan end, TimeSpan last, IReadOnlyList<TimeRange>? kept = null, IReadOnlyList<SpeedRange>? speeds = null,
        ClipSelectionLimits? limits = null) =>
        new(range.Start, Limit(Neat(end, last, last, limits), Earlier(last, range.Start + Min(limits)), Earlier(last, LatestEnd(range.Start, kept, speeds, limits))));

    /// <summary>Ganze Stelle verschieben, die Länge bleibt.</summary>
    public static TimeRange Shift(TimeRange range, TimeSpan start, TimeSpan first, TimeSpan last, ClipSelectionLimits? limits = null)
    {
        var length = Earlier(range.Duration, last - first);
        var from = Limit(Neat(start, first, last - length, limits), first, last - length);
        return new TimeRange(from, from + length);
    }

    /// <summary>
    /// Stelle nach einer Änderung am Clip (neuer Anfang oder neues Ende) wieder zwischen <paramref name="first"/> und
    /// <paramref name="last"/> bringen: was raussteht, fällt weg; bleibt zu wenig übrig, rückt sie hinein. Wird das GIF
    /// länger als <see cref="MaxSeconds"/>, fällt hinten etwas weg.
    /// </summary>
    public static TimeRange Fit(
        TimeRange range, TimeSpan first, TimeSpan last, IReadOnlyList<TimeRange>? kept = null, IReadOnlyList<SpeedRange>? speeds = null,
        ClipSelectionLimits? limits = null)
    {
        var min = Min(limits);
        var neat = new TimeRange(Neat(range.Start, first, last, limits), Neat(range.End, first, last, limits));
        if (neat.Duration < Tenth)
        {
            neat = new TimeRange(neat.Start, neat.Start + min); // nur einen Hauch aufgezogen
        }

        var cut = new TimeRange(Limit(neat.Start, first, last), Limit(neat.End, first, last));
        if (LatestEnd(cut.Start, kept, speeds, limits) is var latest && cut.End > latest)
        {
            cut = new TimeRange(cut.Start, latest);
        }

        var least = Earlier(Earlier(min, neat.Duration), last - first);
        return cut.Duration >= least ? cut : Shift(new TimeRange(cut.Start, cut.Start + Later(least, Earlier(min, last - first))), cut.Start, first, last, limits);
    }

    /// <summary>Weiter vorne darf eine Stelle bis <paramref name="end"/> nicht anfangen, sonst wird das GIF zu lang.</summary>
    private static TimeSpan EarliestStart(TimeSpan end, IReadOnlyList<TimeRange>? kept, IReadOnlyList<SpeedRange>? speeds, ClipSelectionLimits? limits)
    {
        if (kept is not { Count: > 0 })
        {
            return end - Max(limits);
        }

        var pieces = Pieces(kept, speeds);
        var from = SpeedMap.ToOutput(pieces, end).TotalSeconds - Max(limits).TotalSeconds;
        return from <= 0 ? TimeSpan.Zero : FromOutput(pieces, from, false);
    }

    /// <summary>Weiter hinten darf eine Stelle ab <paramref name="start"/> nicht aufhören, sonst wird das GIF zu lang.</summary>
    private static TimeSpan LatestEnd(TimeSpan start, IReadOnlyList<TimeRange>? kept, IReadOnlyList<SpeedRange>? speeds, ClipSelectionLimits? limits)
    {
        if (kept is not { Count: > 0 })
        {
            return start + Max(limits);
        }

        var pieces = Pieces(kept, speeds);
        var to = SpeedMap.ToOutput(pieces, start).TotalSeconds + Max(limits).TotalSeconds;
        return to >= SpeedMap.OutputDuration(pieces).TotalSeconds ? TimeSpan.MaxValue : FromOutput(pieces, to, true);
    }

    /// <summary>
    /// Runden (GIF: Zehntelsekunden), damit Zeiten und Länge auf der Karte genau zusammenpassen. Dicht am Anfang oder Ende
    /// des Clips rastet es dort ein.
    /// </summary>
    private static TimeSpan Neat(TimeSpan t, TimeSpan first, TimeSpan last, ClipSelectionLimits? limits) =>
        (t - first).Duration() < Tenth / 2 ? first
        : (t - last).Duration() < Tenth / 2 ? last
        : TimeSpan.FromMilliseconds(Math.Round(t.TotalMilliseconds / Step(limits)) * Step(limits));

    private static double Step(ClipSelectionLimits? limits) => (limits ?? Gif).StepSeconds * 1000;

    private static TimeSpan Min(ClipSelectionLimits? limits) => TimeSpan.FromSeconds((limits ?? Gif).MinSeconds);

    private static TimeSpan Max(ClipSelectionLimits? limits) => TimeSpan.FromSeconds((limits ?? Gif).MaxSeconds);

    private static TimeSpan Limit(TimeSpan value, TimeSpan lowest, TimeSpan highest) =>
        highest <= lowest ? lowest : value < lowest ? lowest : value > highest ? highest : value;

    private static TimeSpan Earlier(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static TimeSpan Later(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>Die behaltenen Teile von <paramref name="kept"/> zwischen <paramref name="from"/> und <paramref name="to"/>.</summary>
    public static List<TimeRange> KeptWithin(IReadOnlyList<TimeRange> kept, TimeSpan from, TimeSpan to)
    {
        if (to < from)
        {
            (from, to) = (to, from);
        }

        var result = new List<TimeRange>();
        foreach (var range in kept)
        {
            var start = range.Start > from ? range.Start : from;
            var end = range.End < to ? range.End : to;
            if (end - start >= TimeSpan.FromMilliseconds(1))
            {
                result.Add(new TimeRange(start, end));
            }
        }

        return result;
    }

    /// <summary>Länge im fertigen GIF (mit Zeitlupe/Zeitraffer).</summary>
    public static TimeSpan OutputLength(IReadOnlyList<TimeRange> ranges, IReadOnlyList<SpeedRange>? speeds) =>
        SpeedMap.OutputDuration(Pieces(ranges, speeds));

    /// <summary>
    /// Bereich ohne Auswahl: <paramref name="before"/> Sekunden vor bis <paramref name="after"/> Sekunden nach dem
    /// Abspielkopf (gemessen im fertigen Clip, rausgeschnittene Stellen zählen nicht). Am Anfang oder Ende wird er
    /// verschoben statt gekürzt. Ist alles Behaltene kürzer, ist es der ganze behaltene Teil.
    /// </summary>
    public static TimeRange DefaultRange(
        TimeSpan position,
        IReadOnlyList<TimeRange> kept,
        IReadOnlyList<SpeedRange>? speeds = null,
        double before = DefaultBefore,
        double after = DefaultAfter)
    {
        if (kept.Count == 0)
        {
            return new TimeRange(position, position);
        }

        var pieces = Pieces(kept, speeds);
        var total = SpeedMap.OutputDuration(pieces).TotalSeconds;
        var length = before + after;
        if (total <= length)
        {
            return new TimeRange(kept[0].Start, kept[^1].End);
        }

        var at = SpeedMap.ToOutput(pieces, position).TotalSeconds;
        var from = at - before;
        var to = at + after;
        if (from < 0)
        {
            (from, to) = (0, length);
        }
        else if (to > total)
        {
            (from, to) = (total - length, total);
        }

        return new TimeRange(FromOutput(pieces, from, false), FromOutput(pieces, to, true));
    }

    /// <summary>Wo im Original die Stelle <paramref name="seconds"/> des Ergebnisses aus diesen Bereichen liegt.</summary>
    public static TimeSpan OriginalAt(IReadOnlyList<TimeRange> ranges, IReadOnlyList<SpeedRange>? speeds, double seconds) =>
        FromOutput(Pieces(ranges, speeds), seconds, false);

    /// <summary>
    /// Wo im Original die Stelle <paramref name="seconds"/> des fertigen Clips liegt. Genau auf einer Grenze zwischen
    /// zwei behaltenen Teilen: Ende des vorderen (<paramref name="preferEnd"/>) oder Anfang des hinteren.
    /// </summary>
    public static TimeSpan FromOutput(IReadOnlyList<SpeedPiece> pieces, double seconds, bool preferEnd)
    {
        if (pieces.Count == 0)
        {
            return TimeSpan.Zero;
        }

        var rest = Math.Max(0, seconds);
        foreach (var piece in pieces)
        {
            var length = piece.Range.Duration.TotalSeconds / piece.Speed;
            if (rest < length - 1e-9 || (preferEnd && rest <= length + 1e-9))
            {
                return piece.Range.Start + TimeSpan.FromSeconds(Math.Min(rest, length) * piece.Speed);
            }

            rest -= length;
        }

        return pieces[^1].Range.End;
    }

    private static IReadOnlyList<SpeedPiece> Pieces(IReadOnlyList<TimeRange> ranges, IReadOnlyList<SpeedRange>? speeds) =>
        speeds is { Count: > 0 }
            ? SpeedMap.Pieces(ranges, speeds)
            : ranges.Select(r => new SpeedPiece(r, 1, false)).ToList();
}
