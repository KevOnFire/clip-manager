namespace ClipManager.Core.Editing;

/// <summary>
/// Zeitrechnung für Sounds, die von Zeitlupe/Zeitraffer nicht beeinflusst werden (<see cref="OverlayItem.KeepSpeed"/>).
/// Der Balken liegt wie alles andere im Original. In einer Zeitlupe vergeht dort im fertigen Clip mehr Zeit, der Sound
/// kommt also unter demselben Balken weiter (bei 0,5× doppelt so weit), im Zeitraffer weniger weit.
/// "Gelaufen" = Sekunden, die der Sound seit dem Anfang des Balkens wirklich zu hören war.
/// </summary>
public sealed class SoundTiming
{
    private readonly OverlayItem _item;
    private readonly IReadOnlyList<SpeedPiece>? _pieces;

    public SoundTiming(OverlayItem item, IReadOnlyList<SpeedRange> speeds)
    {
        _item = item;
        _pieces = IsFree(item, speeds) ? SpeedMap.Pieces(new[] { item.Range }, speeds) : null;
        Total = ElapsedAt(item.End);
    }

    /// <summary>So lange ist der Sound zu hören (Sekunden).</summary>
    public double Total { get; }

    /// <summary>
    /// Läuft der Sound neben dem Tempo her? Nur wenn eingestellt und wirklich eine Tempo-Stelle unter dem Balken liegt,
    /// sonst ist er ein ganz normaler Sound (und läuft z.B. durch die Plugins für „Alle Spuren“).
    /// </summary>
    public static bool IsFree(OverlayItem item, IReadOnlyList<SpeedRange> speeds) =>
        item.IsSound && item.KeepSpeed
        && speeds.Any(s => s.Range.End.TotalSeconds > item.Start && s.Range.Start.TotalSeconds < item.End);

    /// <summary>Wie lange der Sound bei t (Sekunden im Original) schon läuft, zwischen 0 und <see cref="Total"/>.</summary>
    public double ElapsedAt(double t)
    {
        t = Math.Clamp(t, _item.Start, _item.End);
        return _pieces == null ? t - _item.Start : SpeedMap.ToOutput(_pieces, TimeSpan.FromSeconds(t)).TotalSeconds;
    }

    /// <summary>Stelle in der Sound-Datei zu t, null außerhalb des Balkens.</summary>
    public double? FileTimeAt(double t) => t < _item.Start || t >= _item.End ? null : _item.SoundTimeAfter(ElapsedAt(t));

    /// <summary>Lautstärke-Faktor bei t (mit Ein-/Ausblenden), 0 außerhalb des Balkens.</summary>
    public double GainAt(double t) => t < _item.Start || t >= _item.End ? 0 : GainAfter(ElapsedAt(t));

    /// <summary>Lautstärke-Faktor, wenn der Sound schon so lange läuft.</summary>
    public double GainAfter(double elapsed) => _item.SoundGainAfter(elapsed, Total);

    /// <summary>
    /// Bis wohin der Balken höchstens reichen darf: Ende der Datei oder des Clips. Mit Wiederholen (oder unbekannter Länge)
    /// nur bis zum Ende des Clips.
    /// </summary>
    public static double MaxEnd(OverlayItem item, IReadOnlyList<SpeedRange> speeds, double duration)
    {
        if (!item.IsSound || item.Loop || item.SoundLength <= 0 || item.Start >= duration)
        {
            return duration;
        }

        return Math.Min(duration, FileEnd(item, speeds, duration));
    }

    /// <summary>Wo im Original die Sound-Datei zu Ende ist, auch wenn das hinter dem Ende des Clips liegt.</summary>
    private static double FileEnd(OverlayItem item, IReadOnlyList<SpeedRange> speeds, double duration)
    {
        var left = Math.Max(0, item.SoundLength - item.SoundOffset);
        if (!item.KeepSpeed || speeds.Count == 0)
        {
            return item.Start + left;
        }

        var rest = new TimeRange(TimeSpan.FromSeconds(item.Start), TimeSpan.FromSeconds(duration));
        foreach (var piece in SpeedMap.Pieces(new[] { rest }, speeds))
        {
            var length = piece.OutputDuration.TotalSeconds;
            if (left <= length)
            {
                return piece.Range.Start.TotalSeconds + left * piece.Speed;
            }

            left -= length;
        }

        return duration + left;
    }

    /// <summary>Linker Rand: so weit nach vorne geht es höchstens (dort fängt die Datei an).</summary>
    public static double MinStart(OverlayItem item, IReadOnlyList<SpeedRange> speeds)
    {
        var left = item.SoundOffset;
        if (!item.KeepSpeed || speeds.Count == 0)
        {
            return Math.Max(0, item.Start - left);
        }

        var before = new TimeRange(TimeSpan.Zero, TimeSpan.FromSeconds(item.Start));
        foreach (var piece in SpeedMap.Pieces(new[] { before }, speeds).Reverse())
        {
            var length = piece.OutputDuration.TotalSeconds;
            if (left <= length)
            {
                return Math.Max(0, piece.Range.End.TotalSeconds - left * piece.Speed);
            }

            left -= length;
        }

        return 0;
    }

    /// <summary>
    /// Stelle in der Datei am Balken-Anfang, wenn der linke Rand nach <paramref name="start"/> gezogen wird
    /// (der Rest des Sounds bleibt dabei liegen, wo er ist).
    /// </summary>
    public static double OffsetFor(OverlayItem item, IReadOnlyList<SpeedRange> speeds, double start)
    {
        var (a, b) = (Math.Min(start, item.Start), Math.Max(start, item.Start));
        var moved = b - a;
        if (item.KeepSpeed && speeds.Count > 0 && moved > 0)
        {
            var range = new TimeRange(TimeSpan.FromSeconds(a), TimeSpan.FromSeconds(b));
            moved = SpeedMap.OutputDuration(SpeedMap.Pieces(new[] { range }, speeds)).TotalSeconds;
        }

        return Math.Max(0, item.SoundOffset + (start < item.Start ? -moved : moved));
    }

    /// <summary>
    /// Soll der Balken bis zum Ende der Datei gehen? Dann soll er das nach einer Tempo-Änderung auch wieder. Nicht gemeint:
    /// Balken, die nur am Ende des Clips aufhören oder gerade kürzer sein müssen als gewünscht.
    /// </summary>
    public static bool IsFull(OverlayItem item, IReadOnlyList<SpeedRange> speeds, double duration) =>
        item.IsSound && !item.Loop && item.SoundLength > 0 && item.WishLength == null
        && item.End >= FileEnd(item, speeds, duration) - 0.002;

    /// <summary>
    /// Balken an die Tempo-Stellen anpassen: nicht über das Ende der Datei hinaus, mit <paramref name="full"/> genau bis dahin.
    /// Muss er dafür kürzer werden, merkt er sich seine Länge (<see cref="OverlayItem.WishLength"/>).
    /// </summary>
    public static void Fit(OverlayItem item, IReadOnlyList<SpeedRange> speeds, double duration, bool full = false)
    {
        if (!item.IsSound || item.Loop || item.SoundLength <= 0)
        {
            item.WishLength = null;
            return;
        }

        if (!item.KeepSpeed && !full && item.WishLength == null)
        {
            return; // normaler Sound, das Ende begrenzt schon Normalize
        }

        var max = MaxEnd(item, speeds, duration);
        var min = Math.Min(duration, item.Start + EditTimeline.MinSegment.TotalSeconds);
        var length = item.WishLength is { } wish && double.IsFinite(wish) && wish > 0 ? wish : item.End - item.Start;
        item.End = Math.Max(min, full ? max : Math.Min(item.Start + length, max));
        item.WishLength = item.KeepSpeed && !full && item.Start + length > item.End + 0.002 ? length : null;
    }
}
