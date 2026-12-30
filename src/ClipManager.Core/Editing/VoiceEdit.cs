namespace ClipManager.Core.Editing;

/// <summary>Was mit einer Stelle in einer Sprachaufnahme passiert.</summary>
public enum VoicePartKind
{
    /// <summary>Rausgeschnitten: was danach kommt, rückt nach vorne.</summary>
    Cut,

    /// <summary>Stumm, die Länge bleibt.</summary>
    Mute,

    /// <summary>Leiser oder lauter (<see cref="VoicePart.Db"/>).</summary>
    Volume,
}

/// <summary>Eine bearbeitete Stelle, Zeiten in Sekunden der unbearbeiteten Aufnahme.</summary>
public sealed record VoicePart(double Start, double End, VoicePartKind Kind, double Db = 0)
{
    public double Gain => Kind == VoicePartKind.Volume ? Math.Pow(10, Db / 20) : 0;
}

/// <summary>
/// Bearbeitung einer Sprachaufnahme (Kev, 30.12.2026): Stellen rausschneiden, stumm, leiser oder lauter machen.
/// Die Aufnahme selbst bleibt immer ganz, daraus wird eine zweite Datei gerechnet (<see cref="Media.VoiceFile"/>).
/// Stellen überschneiden sich nie, eine neue ersetzt, was darunter liegt.
/// </summary>
public sealed class VoiceEdit
{
    public const double MinDb = -24;
    public const double MaxDb = 12;

    /// <summary>Kürzere Stellen gibt es nicht (Sekunden).</summary>
    public const double MinPart = 0.05;

    private readonly Stack<VoicePart[]> _undo = new();
    private VoicePart[] _parts;

    public VoiceEdit(double length, IEnumerable<VoicePart>? parts = null)
    {
        Length = Math.Max(0, length);
        _parts = (parts ?? [])
            .Where(p => double.IsFinite(p.Start) && double.IsFinite(p.End) && double.IsFinite(p.Db))
            .Select(p => p with { Start = Math.Clamp(p.Start, 0, Length), End = Math.Clamp(p.End, 0, Length), Db = Math.Clamp(p.Db, MinDb, MaxDb) })
            .Where(p => p.End - p.Start > 0.001)
            .OrderBy(p => p.Start)
            .ToArray();
    }

    /// <summary>Länge der unbearbeiteten Aufnahme (Sekunden).</summary>
    public double Length { get; }

    /// <summary>Bearbeitete Stellen, nach Zeit sortiert.</summary>
    public IReadOnlyList<VoicePart> Parts => _parts;

    public bool CanUndo => _undo.Count > 0;

    public VoicePart? PartAt(double t) => _parts.FirstOrDefault(p => t >= p.Start && t < p.End);

    /// <summary>Stand merken, damit Rückgängig hierher zurückkommt. Beim Ziehen und Regeln nur einmal am Anfang.</summary>
    public void Remember() => _undo.Push(_parts);

    public bool Undo()
    {
        if (!_undo.TryPop(out var before))
        {
            return false;
        }

        _parts = before;
        return true;
    }

    /// <summary>Setzt die Stelle. Lautstärke 0 dB macht sie wieder normal.</summary>
    public void Set(double start, double end, VoicePartKind kind, double db = 0)
    {
        db = kind == VoicePartKind.Volume ? Math.Clamp(db, MinDb, MaxDb) : 0;
        Clear(start, end);
        (start, end) = (Math.Max(0, start), Math.Min(Length, end));
        if (end - start > 0.001 && (kind != VoicePartKind.Volume || Math.Abs(db) > 0.01))
        {
            _parts = _parts.Append(new VoicePart(start, end, kind, db)).OrderBy(p => p.Start).ToArray();
        }
    }

    /// <summary>Macht den Bereich wieder normal. Was von anderen Stellen übersteht, bleibt.</summary>
    public void Clear(double start, double end) =>
        _parts = _parts
            .SelectMany(p => p.End <= start || p.Start >= end
                ? [p]
                : new[] { p with { End = Math.Min(p.End, start) }, p with { Start = Math.Max(p.Start, end) } }.Where(q => q.End - q.Start > 0.02))
            .OrderBy(p => p.Start)
            .ToArray();

    /// <summary>Verschiebt einen Rand der Stelle, höchstens bis zur nächsten. Gibt die Stelle danach zurück.</summary>
    public VoicePart Resize(VoicePart part, double? start = null, double? end = null)
    {
        var index = Array.IndexOf(_parts, part);
        if (index < 0)
        {
            return part;
        }

        var from = index > 0 ? _parts[index - 1].End : 0;
        var to = index < _parts.Length - 1 ? _parts[index + 1].Start : Length;
        var changed = part with
        {
            Start = start is { } s ? Math.Max(from, Math.Min(s, part.End - MinPart)) : part.Start,
            End = end is { } e ? Math.Min(to, Math.Max(e, part.Start + MinPart)) : part.End,
        };
        _parts = _parts.Select((p, i) => i == index ? changed : p).ToArray();
        return changed;
    }

    /// <summary>Was nach dem Rausschneiden übrig bleibt.</summary>
    public IReadOnlyList<(double Start, double End)> Kept()
    {
        var list = new List<(double, double)>();
        var at = 0.0;
        foreach (var cut in _parts.Where(p => p.Kind == VoicePartKind.Cut))
        {
            if (cut.Start > at + 0.0005)
            {
                list.Add((at, cut.Start));
            }

            at = cut.End;
        }

        if (at < Length - 0.0005)
        {
            list.Add((at, Length));
        }

        return list;
    }

    /// <summary>Länge der fertigen Aufnahme (Sekunden).</summary>
    public double OutputLength => Kept().Sum(k => k.End - k.Start);

    /// <summary>Stelle in der unbearbeiteten Aufnahme zu einer Stelle in der fertigen.</summary>
    public double ToSource(double output)
    {
        foreach (var (start, end) in Kept())
        {
            if (output <= end - start)
            {
                return start + Math.Max(0, output);
            }

            output -= end - start;
        }

        return Length;
    }

    /// <summary>Stelle der Aufnahme → Stelle in der fertigen Fassung. In einem rausgeschnittenen Teil: dessen Kante.</summary>
    public double ToOutput(double source) => Kept().Sum(k => Math.Clamp(source, k.Start, k.End) - k.Start);

    /// <summary>Lautstärke-Faktor bei t, ohne auf Schnitte zu achten.</summary>
    public double GainAt(double t) => PartAt(t) is { Kind: not VoicePartKind.Cut } part ? part.Gain : 1;
}

/// <summary>Legt eine fertige Sprachaufnahme als Balken in den Clip.</summary>
public static class VoiceLayout
{
    /// <summary>
    /// Beim Sprechen läuft der Clip so, wie er am Ende aussieht: ohne die rausgeschnittenen Teile und mit Zeitlupe. Damit jedes
    /// Wort dort bleibt, wo es gesagt wurde, gibt es pro behaltenem Teil einen Balken; der nächste macht in der Aufnahme genau da
    /// weiter, wo der davor aufgehört hat. Ohne Schnitt dazwischen ist es einer. Leer, wenn ab <paramref name="start"/> nichts übrig ist.
    /// </summary>
    /// <param name="template">Datei, Name, Lautstärke usw.; Zeiten setzt diese Funktion.</param>
    /// <param name="offset">Ab hier in der fertigen Aufnahme (Sekunden).</param>
    /// <param name="until">Bis hier in der fertigen Aufnahme, null = bis zum Ende.</param>
    public static List<OverlayItem> Place(OverlayItem template, double start, IReadOnlyList<TimeRange> kept, IReadOnlyList<SpeedRange> speeds, double duration,
        double offset = 0, double? until = null)
    {
        var result = new List<OverlayItem>();
        var elapsed = offset;
        var last = Math.Min(template.SoundLength, until ?? template.SoundLength);
        var min = EditTimeline.MinSegment.TotalSeconds;
        foreach (var range in kept)
        {
            var from = Math.Max(start, range.Start.TotalSeconds);
            var to = range.End.TotalSeconds;
            if (to <= from)
            {
                continue;
            }

            if (elapsed >= last - min)
            {
                break;
            }

            var item = template.Clone();
            item.Id = Guid.NewGuid().ToString("N");
            item.Start = from;
            item.End = to;
            item.SoundOffset = elapsed;
            item.KeepSpeed = true;
            item.WishLength = null;
            item.Loop = false;
            item.SoundLength = last; // begrenzt MaxEnd
            item.End = Math.Min(to, SoundTiming.MaxEnd(item, speeds, duration));
            item.SoundLength = template.SoundLength;
            elapsed += new SoundTiming(item, speeds).Total;

            // In starker Zeitlupe steckt in einem winzigen Balken viel Gesprochenes: verlängern statt weglassen
            item.End = Math.Max(item.End, Math.Min(duration, item.Start + min));
            if (item.End - item.Start >= min - 0.0005)
            {
                result.Add(item);
            }
        }

        FadeWhole(result, template);
        return result;
    }

    /// <summary>Ein- und Ausblenden gilt für die ganze Aufnahme, nicht für jeden Balken.</summary>
    private static void FadeWhole(List<OverlayItem> result, OverlayItem template)
    {
        for (var i = 0; i < result.Count; i++)
        {
            result[i].FadeIn = i == 0 ? template.FadeIn : 0;
            result[i].FadeOut = i == result.Count - 1 ? template.FadeOut : 0;
        }
    }

    /// <summary>
    /// Aufnahme nach dem Einfügen geändert: neue Balken an der Stelle der alten. Hat man die Balken im Clip gekürzt, bleiben Anfang
    /// und Ende an derselben Stelle der Aufnahme. Hat man sie verschoben, einen gelöscht oder den Clip danach anders geschnitten,
    /// bleibt jeder Balken, wo er ist, und bekommt nur die geänderte Fassung.
    /// </summary>
    /// <param name="bars">Die Balken, die es von dieser Aufnahme gibt (mindestens einer).</param>
    public static List<OverlayItem> Replace(IReadOnlyList<OverlayItem> bars, OverlayItem template, VoiceEdit before, VoiceEdit after,
        IReadOnlyList<TimeRange> kept, IReadOnlyList<SpeedRange> speeds, double duration)
    {
        bars = bars.OrderBy(b => b.Start).ToList();
        var first = bars[0];
        var last = bars[^1];
        var offset = first.SoundOffset <= 0.002 ? 0 : after.ToOutput(before.ToSource(first.SoundOffset));

        // Nur von Hand gekürzt: ging es bis zum Ende der Aufnahme oder bis zu einem Schnitt, darf es auch wieder länger werden
        double? until = null;
        var end = last.SoundOffset + new SoundTiming(last, speeds).Total;
        if (end < last.SoundLength - 0.05 && last.End < duration - 0.05 && !kept.Any(k => Math.Abs(k.End.TotalSeconds - last.End) < 0.05))
        {
            until = after.ToOutput(before.ToSource(end));
        }

        var untouched = Place(first, first.Start, kept, speeds, duration, first.SoundOffset, until == null ? null : end);
        if (untouched.Count == bars.Count && untouched.Zip(bars).All(p =>
            Math.Abs(p.First.Start - p.Second.Start) < 0.02 && Math.Abs(p.First.End - p.Second.End) < 0.02 && Math.Abs(p.First.SoundOffset - p.Second.SoundOffset) < 0.02))
        {
            return Place(template, first.Start, kept, speeds, duration, offset, until);
        }

        var result = new List<OverlayItem>();
        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var to = i + 1 < bars.Count && bars[i + 1].Start > bar.Start ? bars[i + 1].Start : duration;
            var stop = bar.SoundOffset + new SoundTiming(bar, speeds).Total;
            result.AddRange(Place(
                template, bar.Start, [new TimeRange(TimeSpan.FromSeconds(bar.Start), TimeSpan.FromSeconds(to))], speeds, duration,
                after.ToOutput(before.ToSource(bar.SoundOffset)), stop >= bar.SoundLength - 0.05 ? null : after.ToOutput(before.ToSource(stop))));
        }

        FadeWhole(result, template);
        return result;
    }
}
