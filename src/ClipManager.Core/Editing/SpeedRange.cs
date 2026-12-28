namespace ClipManager.Core.Editing;

/// <summary>
/// Eine Stelle mit anderem Tempo (Zeitlupe unter 1, Zeitraffer über 1), Zeiten im Original.
/// Am Anfang geht das Tempo über <see cref="RampIn"/> Sekunden weich von 1 auf <see cref="Speed"/>,
/// am Ende über <see cref="RampOut"/> zurück (beides innerhalb des Bereichs, 0 = sofort).
/// Der Übergang ist gleichmäßig im Verhältnis (1× → 0,5× → 0,25× fühlt sich gleich schnell an).
/// <see cref="Smooth"/> = flüssige Zeitlupe: Zwischenbilder berechnen statt Bilder doppelt zeigen.
/// </summary>
public sealed record SpeedRange(TimeRange Range, double Speed, double RampIn = SpeedRange.RampSeconds, double RampOut = SpeedRange.RampSeconds, bool Smooth = false)
{
    public const double MinSpeed = 0.1;
    public const double MaxSpeed = 4;
    public const double RampSeconds = 0.3;
    public const double MaxRamp = 3;

    /// <summary>Werte auf den erlaubten Bereich bringen (0,1×–4×, Übergänge 0–3 s).</summary>
    public static SpeedRange Create(TimeRange range, double speed, double rampIn = RampSeconds, double rampOut = RampSeconds, bool smooth = false) =>
        new(range,
            Math.Round(Math.Clamp(double.IsFinite(speed) && speed > 0 ? speed : 1, MinSpeed, MaxSpeed), 2),
            Math.Round(Math.Clamp(double.IsFinite(rampIn) ? rampIn : RampSeconds, 0, MaxRamp), 2),
            Math.Round(Math.Clamp(double.IsFinite(rampOut) ? rampOut : RampSeconds, 0, MaxRamp), 2),
            smooth);

    public bool IsSlow => Speed < 1;

    /// <summary>Tatsächliche Übergänge: passen beide nicht in den Bereich, werden sie anteilig gekürzt.</summary>
    public (double In, double Out) Ramps
    {
        get
        {
            var duration = Range.Duration.TotalSeconds;
            var total = RampIn + RampOut;
            return total <= duration || total <= 0
                ? (RampIn, RampOut)
                : (RampIn * duration / total, RampOut * duration / total);
        }
    }

    /// <summary>Anteil (0–1) des vollen Tempos bei t: 0 außerhalb, steigt am Anfang, fällt am Ende.</summary>
    public double WeightAt(double seconds)
    {
        var start = Range.Start.TotalSeconds;
        var end = Range.End.TotalSeconds;
        if (seconds < start || seconds >= end)
        {
            return 0;
        }

        var (rampIn, rampOut) = Ramps;
        var up = rampIn > 0 ? (seconds - start) / rampIn : 1;
        var down = rampOut > 0 ? (end - seconds) / rampOut : 1;
        return Math.Clamp(Math.Min(up, down), 0, 1);
    }

    /// <summary>Tempo bei t (1 außerhalb des Bereichs).</summary>
    public double SpeedAt(double seconds)
    {
        var w = WeightAt(seconds);
        return w <= 0 ? 1 : Math.Pow(Speed, w);
    }

    /// <summary>Text wie "0,5×" oder "2×".</summary>
    public static string Format(double speed) =>
        speed.ToString("0.##", Translation.Culture) + "×";
}

/// <summary>Ein Stück mit festem Tempo (für Export und Vorschau).</summary>
public readonly record struct SpeedPiece(TimeRange Range, double Speed, bool Smooth)
{
    /// <summary>So lange dauert das Stück im fertigen Clip.</summary>
    public TimeSpan OutputDuration => TimeSpan.FromSeconds(Range.Duration.TotalSeconds / Speed);

    public bool IsNormal => Math.Abs(Speed - 1) < 0.0001;
}

/// <summary>Rechnet Tempo-Stellen in Stücke mit festem Tempo um und Zeiten zwischen Original und Ergebnis.</summary>
public static class SpeedMap
{
    /// <summary>Übergänge werden in Stufen dieser Länge zerlegt (Sekunden).</summary>
    public const double RampStep = 0.1;

    /// <summary>Tempo bei t (Sekunden im Original), 1 ohne Tempo-Stelle.</summary>
    public static double SpeedAt(IReadOnlyList<SpeedRange> speeds, double seconds)
    {
        // Schleife per Index: die Ton-Vorschau fragt aus einem eigenen Thread, während der Editor ändert.
        for (var i = 0; i < speeds.Count; i++)
        {
            var s = i < speeds.Count ? speeds[i] : null;
            if (s != null && seconds >= s.Range.Start.TotalSeconds && seconds < s.Range.End.TotalSeconds)
            {
                return s.SpeedAt(seconds);
            }
        }

        return 1;
    }

    /// <summary>
    /// Die behaltenen Bereiche als Stücke mit festem Tempo, in Reihenfolge. Ohne Tempo-Stellen genau die Bereiche.
    /// Übergänge werden in kurze Stufen zerlegt (Tempo der Stufe = Tempo in ihrer Mitte).
    /// </summary>
    public static IReadOnlyList<SpeedPiece> Pieces(IReadOnlyList<TimeRange> kept, IReadOnlyList<SpeedRange> speeds)
    {
        var result = new List<SpeedPiece>();
        foreach (var range in kept)
        {
            var a = range.Start.TotalSeconds;
            var b = range.End.TotalSeconds;
            var cuts = new SortedSet<double> { a, b };
            foreach (var s in speeds)
            {
                var start = s.Range.Start.TotalSeconds;
                var end = s.Range.End.TotalSeconds;
                if (end <= a || start >= b)
                {
                    continue;
                }

                var (rampIn, rampOut) = s.Ramps;
                AddSteps(cuts, start, start + rampIn, a, b);
                AddSteps(cuts, end - rampOut, end, a, b);
            }

            var points = cuts.ToList();
            for (var i = 0; i < points.Count - 1; i++)
            {
                var (from, to) = (points[i], points[i + 1]);
                if (to - from < 0.0005)
                {
                    continue;
                }

                var mid = (from + to) / 2;
                var owner = speeds.FirstOrDefault(s => mid >= s.Range.Start.TotalSeconds && mid < s.Range.End.TotalSeconds);
                var speed = Math.Round(owner?.SpeedAt(mid) ?? 1, 4);
                var smooth = owner?.Smooth == true && speed < 1;
                var piece = new SpeedPiece(new TimeRange(TimeSpan.FromSeconds(from), TimeSpan.FromSeconds(to)), speed, smooth);

                // Gleiches Tempo direkt dahinter: zusammenlegen.
                if (result.Count > 0 && result[^1].Range.End == piece.Range.Start
                    && Math.Abs(result[^1].Speed - speed) < 0.0001 && result[^1].Smooth == smooth)
                {
                    result[^1] = result[^1] with { Range = result[^1].Range with { End = piece.Range.End } };
                }
                else
                {
                    result.Add(piece);
                }
            }
        }

        return result;
    }

    /// <summary>Länge des fertigen Clips.</summary>
    public static TimeSpan OutputDuration(IReadOnlyList<SpeedPiece> pieces) =>
        TimeSpan.FromSeconds(pieces.Sum(p => p.Range.Duration.TotalSeconds / p.Speed));

    /// <summary>Wo im fertigen Clip die Stelle t (Original) landet. Vor/zwischen Stücken = Anfang des nächsten.</summary>
    public static TimeSpan ToOutput(IReadOnlyList<SpeedPiece> pieces, TimeSpan t)
    {
        var sum = 0.0;
        foreach (var p in pieces)
        {
            if (t <= p.Range.Start)
            {
                break;
            }

            if (t < p.Range.End)
            {
                sum += (t - p.Range.Start).TotalSeconds / p.Speed;
                break;
            }

            sum += p.Range.Duration.TotalSeconds / p.Speed;
        }

        return TimeSpan.FromSeconds(sum);
    }

    private static void AddSteps(SortedSet<double> cuts, double from, double to, double min, double max)
    {
        if (to - from <= 0)
        {
            Add(cuts, from, min, max);
            return;
        }

        var steps = Math.Max(1, (int)Math.Ceiling((to - from) / RampStep - 1e-9));
        for (var i = 0; i <= steps; i++)
        {
            Add(cuts, from + (to - from) * i / steps, min, max);
        }
    }

    private static void Add(SortedSet<double> cuts, double value, double min, double max)
    {
        if (value > min && value < max)
        {
            cuts.Add(Math.Round(value, 6));
        }
    }
}
