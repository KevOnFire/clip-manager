using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace ClipManager.Core.Editing;

/// <summary>Wie die Fahrt zu einem Zoom-Keyframe aussieht.</summary>
public enum ZoomMotion
{
    /// <summary>Langsam los, schnell, langsam an (Standard).</summary>
    Smooth,

    /// <summary>Gleichmäßiges Tempo.</summary>
    Linear,

    /// <summary>Kein Übergang, springt sofort.</summary>
    Cut,
}

/// <summary>
/// Ein Zoom-Keyframe („Raute“ in der Zoom-Spur): Ab <see cref="Time"/> fährt das Bild in <see cref="Transition"/> Sekunden
/// vom gerade gezeigten Ausschnitt zu diesem und bleibt dort bis zum nächsten Keyframe.
/// Zoom 1 = ganzes Bild. X/Y = Mitte des Ausschnitts als Anteil des Bildes (0..1). Zeiten in Sekunden im Original.
/// </summary>
public sealed class ZoomKey
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public double Time { get; set; }

    public double Zoom { get; set; } = 2;

    public double X { get; set; } = 0.5;

    public double Y { get; set; } = 0.5;

    public double Transition { get; set; } = ZoomPath.DefaultTransition;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ZoomMotion Motion { get; set; } = ZoomMotion.Smooth;

    /// <summary>
    /// Erweiterter Zoom (Kev 12.12.2026): Der Ausschnitt folgt <see cref="Points"/> (Zeit + Ort + Zoom), z. B. einem fliegenden Ball.
    /// Ab <see cref="Time"/> fährt er in <see cref="Transition"/> Sekunden zum ersten Punkt (Time = erster Punkt − Transition),
    /// folgt dann den Punkten und zoomt nach dem letzten in <see cref="RampOut"/> Sekunden wieder raus (0 = bleibt).
    /// </summary>
    public bool Advanced { get; set; }

    public List<ZoomPoint> Points { get; set; } = new();

    /// <summary>Glätten 0..1: beruhigt ungenau gesetzte Punkte (Mittel über bis zu ±0,5 s).</summary>
    public double Smooth { get; set; } = 0.3;

    /// <summary>Gerade Stücke statt weicher Kurve zwischen den Punkten.</summary>
    public bool Straight { get; set; }

    /// <summary>Rauszoomen nach dem letzten Punkt (Sekunden), 0 = Ausschnitt bleibt bis zum nächsten Keyframe.</summary>
    public double RampOut { get; set; } = 0.6;

    /// <summary>Erweitert und mit mindestens einem Punkt: dann folgt der Zoom dem Pfad.</summary>
    [JsonIgnore]
    public bool HasPath => Advanced && Points.Count > 0;

    public ZoomKey Clone()
    {
        var copy = (ZoomKey)MemberwiseClone();
        copy.Points = (Points ?? new()).Select(p => p with { }).ToList();
        return copy;
    }

    /// <summary>Ganzen Keyframe samt Punkten auf eine neue Startzeit schieben.</summary>
    public void MoveTo(double time)
    {
        var delta = time - Time;
        Time = time;
        if (HasPath)
        {
            Points = Points.Select(p => p with { Time = p.Time + delta }).ToList();
        }
    }

    /// <summary>Startzeit aus dem ersten Punkt ableiten (Fahrt rein endet genau am ersten Punkt).</summary>
    public void SyncTimeToPath()
    {
        if (HasPath)
        {
            Time = Math.Max(0, Points[0].Time - (Motion == ZoomMotion.Cut ? 0 : Transition));
        }
    }

    /// <summary>Werte in gültige Grenzen bringen.</summary>
    public void Normalize(double duration)
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            Id = Guid.NewGuid().ToString("N");
        }

        Time = Fix(Time, 0, Math.Max(0, duration), 0);
        Zoom = Fix(Zoom, 1, ZoomPath.MaxZoom, 1);
        X = Fix(X, 0, 1, 0.5);
        Y = Fix(Y, 0, 1, 0.5);
        Transition = Fix(Transition, 0, ZoomPath.MaxTransition, ZoomPath.DefaultTransition);
        if (!Enum.IsDefined(Motion))
        {
            Motion = ZoomMotion.Smooth;
        }

        Smooth = Fix(Smooth, 0, 1, 0.3);
        RampOut = Fix(RampOut, 0, ZoomPath.MaxTransition, 0.6);
        Points = (Points ?? new())
            .Where(p => p != null && double.IsFinite(p.Time))
            .Select(p => p with
            {
                Time = Math.Clamp(p.Time, 0, Math.Max(0, duration)),
                X = Fix(p.X, 0, 1, 0.5),
                Y = Fix(p.Y, 0, 1, 0.5),
                Zoom = Fix(p.Zoom, 1, ZoomPath.MaxZoom, Zoom),
            })
            .OrderBy(p => p.Time)
            .ToList();

        // Zwei Punkte zur selben Zeit: der spätere gewinnt.
        for (var i = Points.Count - 1; i > 0; i--)
        {
            if (Points[i].Time - Points[i - 1].Time < ZoomPath.SamePointTime)
            {
                Points.RemoveAt(i - 1);
            }
        }

        SyncTimeToPath();
    }

    private static double Fix(double v, double min, double max, double fallback) =>
        double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
}

/// <summary>Ein Punkt des erweiterten Zooms: zu dieser Zeit (Sekunden im Original) ist die Mitte hier (Anteile), mit diesem Zoom.
/// Unsure = von der Verfolgung gesetzt, aber unsicher (rot anzeigen).</summary>
public sealed record ZoomPoint(double Time, double X, double Y, double Zoom, bool Unsure = false);

/// <summary>Ein Ausschnitt: Zoom-Stärke und Mitte (Anteile 0..1).</summary>
public readonly record struct ZoomView(double Zoom, double X, double Y)
{
    public static readonly ZoomView Full = new(1, 0.5, 0.5);

    /// <summary>Breite/Höhe des Ausschnitts als Anteil des Bildes.</summary>
    public double Size => 1 / Zoom;

    /// <summary>Mitte so verschoben, dass der Ausschnitt ganz im Bild liegt.</summary>
    public ZoomView Clamped()
    {
        var z = Math.Clamp(Zoom, 1, ZoomPath.MaxZoom);
        var h = 0.5 / z;
        return new ZoomView(z, Math.Clamp(X, h, 1 - h), Math.Clamp(Y, h, 1 - h));
    }

    /// <summary>Linke obere Ecke des (begrenzten) Ausschnitts als Anteil.</summary>
    public (double Left, double Top) Corner
    {
        get
        {
            var c = Clamped();
            return (c.X - 0.5 / c.Zoom, c.Y - 0.5 / c.Zoom);
        }
    }

    public bool IsFull => Zoom <= 1.0001;
}

/// <summary>
/// Rechnet aus den Zoom-Keyframes den Ausschnitt zu jeder Zeit (Vorschau) und den FFmpeg-Filter (Export).
/// Beide nutzen dieselbe Kurve: Zoom ändert sich gleichmäßig im Logarithmus (fühlt sich gleich schnell an),
/// die Mitte linear, beides nach der Bewegungsart geglättet.
/// </summary>
public static class ZoomPath
{
    public const double MaxZoom = 4;
    public const double MaxTransition = 3;
    public const double DefaultTransition = 0.6;

    /// <summary>Punkte näher als das gelten als gleiche Zeit (Klick ersetzt dann den Punkt).</summary>
    public const double SamePointTime = 0.02;

    private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>Geglätteter Fortschritt (p von 0 bis 1).</summary>
    public static double Ease(ZoomMotion motion, double p)
    {
        p = Math.Clamp(p, 0, 1);
        return motion switch
        {
            ZoomMotion.Cut => 1,
            ZoomMotion.Linear => p,
            _ => p < 0.5 ? 4 * p * p * p : 1 - Math.Pow(-2 * p + 2, 3) / 2,
        };
    }

    /// <summary>Keyframes nach Zeit, jeweils mit dem Ausschnitt, von dem aus die Fahrt startet.</summary>
    public static IReadOnlyList<(ZoomKey Key, ZoomView From)> Segments(IEnumerable<ZoomKey> keys)
    {
        var sorted = keys.OrderBy(k => k.Time).ToList();
        var result = new List<(ZoomKey, ZoomView)>(sorted.Count);
        var from = ZoomView.Full;
        for (var i = 0; i < sorted.Count; i++)
        {
            result.Add((sorted[i], from));
            if (i + 1 < sorted.Count)
            {
                from = Blend(from, sorted[i], sorted[i + 1].Time);
            }
        }

        return result;
    }

    /// <summary>Ausschnitt bei t (Sekunden im Original), schon so begrenzt, dass er im Bild liegt.</summary>
    public static ZoomView At(IEnumerable<ZoomKey> keys, double t)
    {
        var view = ZoomView.Full;
        foreach (var (key, from) in Segments(keys))
        {
            if (t < key.Time)
            {
                break;
            }

            view = Blend(from, key, t);
        }

        return view.Clamped();
    }

    /// <summary>Zeit, zu der die Fahrt zu diesem Keyframe fertig ist (erweitert: am ersten Punkt).</summary>
    public static double ArrivalTime(ZoomKey key) => key.HasPath
        ? key.Points[0].Time
        : key.Time + (key.Motion == ZoomMotion.Cut ? 0 : key.Transition);

    /// <summary>Ende des Keyframes in der Spur (erweitert: letzter Punkt + Rauszoomen).</summary>
    public static double EndTime(ZoomKey key) => key.HasPath
        ? key.Points[^1].Time + key.RampOut
        : ArrivalTime(key);

    private static ZoomView Mix(ZoomView a, ZoomView b, double e) => new(
        Math.Exp(Math.Log(a.Zoom) + (Math.Log(b.Zoom) - Math.Log(a.Zoom)) * e),
        a.X + (b.X - a.X) * e,
        a.Y + (b.Y - a.Y) * e);

    private static ZoomView Blend(ZoomView from, ZoomKey key, double t)
    {
        if (key.HasPath)
        {
            return PathBlend(from, key, t);
        }

        var p = key.Motion == ZoomMotion.Cut || key.Transition <= 0 ? 1 : (t - key.Time) / key.Transition;
        return Mix(from, new ZoomView(key.Zoom, key.X, key.Y), Ease(key.Motion, p));
    }

    // ---------- Erweiterter Zoom: Pfad ----------

    private static ZoomView PathBlend(ZoomView from, ZoomKey key, double t)
    {
        var pts = Smoothed(key);
        var first = pts[0];
        var last = pts[^1];
        if (t < first.Time)
        {
            var span = first.Time - key.Time;
            var p = key.Motion == ZoomMotion.Cut || span <= 0 ? 1 : (t - key.Time) / span;
            return Mix(from, new ZoomView(first.Zoom, first.X, first.Y), Ease(key.Motion, p));
        }

        if (t <= last.Time || pts.Count == 1 && t <= first.Time)
        {
            return PathAt(pts, key.Straight, t);
        }

        var end = new ZoomView(last.Zoom, last.X, last.Y);
        if (key.RampOut <= 0)
        {
            return end;
        }

        return Mix(end, ZoomView.Full, Ease(key.Motion == ZoomMotion.Cut ? ZoomMotion.Smooth : key.Motion, (t - last.Time) / key.RampOut));
    }

    /// <summary>Mitte/Zoom auf dem Pfad zur Zeit t (nach Glätten, nicht ins Bild begrenzt) – zum Zeichnen der Linie.</summary>
    public static ZoomView PathCenter(ZoomKey key, double t) =>
        key.HasPath ? PathAt(Smoothed(key), key.Straight, t) : new ZoomView(key.Zoom, key.X, key.Y);

    /// <summary>Punkte nach dem Glätten (Gauß-Mittel über die Zeit, Zoom bleibt).</summary>
    public static IReadOnlyList<ZoomPoint> Smoothed(ZoomKey key)
    {
        var pts = key.Points;
        if (key.Smooth <= 0.001 || pts.Count < 3)
        {
            return pts;
        }

        var sigma = key.Smooth * 0.5;
        var result = new List<ZoomPoint>(pts.Count);
        for (var i = 0; i < pts.Count; i++)
        {
            double sx = 0, sy = 0, sw = 0;
            foreach (var q in pts)
            {
                var d = (q.Time - pts[i].Time) / sigma;
                if (Math.Abs(d) > 3)
                {
                    continue;
                }

                var w = Math.Exp(-0.5 * d * d);
                sx += q.X * w;
                sy += q.Y * w;
                sw += w;
            }

            result.Add(pts[i] with { X = sx / sw, Y = sy / sw });
        }

        return result;
    }

    /// <summary>Stück i (zwischen Punkt i und i+1): Polynom-Beiwerte für x und y in u = 0..1 (Catmull-Rom bzw. gerade).</summary>
    internal static (double[] X, double[] Y) Coefficients(IReadOnlyList<ZoomPoint> pts, int i, bool straight)
    {
        var a = pts[i];
        var b = pts[i + 1];
        if (straight)
        {
            return (new[] { a.X, b.X - a.X, 0, 0 }, new[] { a.Y, b.Y - a.Y, 0, 0 });
        }

        var p0 = i > 0 ? pts[i - 1] : a;
        var p3 = i + 2 < pts.Count ? pts[i + 2] : b;
        return (Cr(p0.X, a.X, b.X, p3.X), Cr(p0.Y, a.Y, b.Y, p3.Y));
    }

    private static double[] Cr(double p0, double p1, double p2, double p3) => new[]
    {
        p1,
        0.5 * (p2 - p0),
        0.5 * (2 * p0 - 5 * p1 + 4 * p2 - p3),
        0.5 * (-p0 + 3 * p1 - 3 * p2 + p3),
    };

    private static ZoomView PathAt(IReadOnlyList<ZoomPoint> pts, bool straight, double t)
    {
        if (pts.Count == 1 || t <= pts[0].Time)
        {
            return new ZoomView(pts[0].Zoom, pts[0].X, pts[0].Y);
        }

        var i = 0;
        while (i < pts.Count - 2 && t > pts[i + 1].Time)
        {
            i++;
        }

        var a = pts[i];
        var b = pts[i + 1];
        var u = Math.Clamp((t - a.Time) / Math.Max(1e-6, b.Time - a.Time), 0, 1);
        var (cx, cy) = Coefficients(pts, i, straight);
        double Poly(double[] c) => c[0] + u * (c[1] + u * (c[2] + u * c[3]));
        var z = Math.Exp(Math.Log(a.Zoom) + (Math.Log(b.Zoom) - Math.Log(a.Zoom)) * u);
        return new ZoomView(z, Poly(cx), Poly(cy));
    }

    /// <summary>
    /// FFmpeg-Filter „zoompan“ für den Export, oder null ohne Zoom. offset = Sprungpunkt des Exports
    /// (Zeiten im Filter zählen ab dort). width/height = Bildgröße, fps = Bildrate des Originals.
    /// </summary>
    public static string? Filter(IReadOnlyList<ZoomKey>? keys, double offset, int width, int height, double fps)
    {
        if (keys is not { Count: > 0 })
        {
            return null;
        }

        var segments = Segments(keys);
        var anyZoom = keys.Any(k => k.HasPath ? k.Points.Any(p => p.Zoom > 1.0001) : k.Zoom > 1.0001)
            || segments.Any(s => !s.From.IsFull);
        if (!anyZoom)
        {
            return null;
        }

        var pieces = Pieces(segments, offset);
        var z = Chain(pieces, p => p.Z);
        var cx = Chain(pieces, p => p.X);
        var cy = Chain(pieces, p => p.Y);

        // zoompan: x/y = linke obere Ecke in Pixeln des Eingangs, "zoom" = gerade berechneter Zoom.
        var x = $"clip(({cx})*iw-iw/zoom/2,0,iw-iw/zoom)";
        var y = $"clip(({cy})*ih-ih/zoom/2,0,ih-ih/zoom)";
        var w = width > 0 ? width - width % 2 : 1920;
        var h = height > 0 ? height - height % 2 : 1080;
        return $"zoompan=z='{z}':x='{x}':y='{y}':d=1:s={w}x{h}:fps={F(fps > 1 ? fps : 60)}";
    }

    /// <summary>Ein Stück der Kurve: gilt ab Start (Sekunden im Filter) bis zum nächsten Stück.</summary>
    private readonly record struct Piece(double Start, string Z, string X, string Y);

    private static List<Piece> Pieces(IReadOnlyList<(ZoomKey Key, ZoomView From)> segments, double offset)
    {
        var list = new List<Piece> { new(double.NegativeInfinity, "1", "0.5", "0.5") };
        for (var s = 0; s < segments.Count; s++)
        {
            var (key, from) = segments[s];
            var next = s + 1 < segments.Count ? segments[s + 1].Key.Time : double.PositiveInfinity;
            var own = new List<(double Time, Piece Piece)>();
            if (!key.HasPath)
            {
                var e = EaseExpr(key.Motion, key.Time - offset, key.Transition);
                own.Add((key.Time, MixPiece(key.Time - offset, from, new ZoomView(key.Zoom, key.X, key.Y), e)));
            }
            else
            {
                var pts = Smoothed(key);
                var first = pts[0];
                var last = pts[^1];
                var firstView = new ZoomView(first.Zoom, first.X, first.Y);
                if (first.Time - key.Time > 1e-6)
                {
                    var e = EaseExpr(key.Motion, key.Time - offset, first.Time - key.Time);
                    own.Add((key.Time, MixPiece(key.Time - offset, from, firstView, e)));
                }

                for (var i = 0; i + 1 < pts.Count; i++)
                {
                    var a = pts[i];
                    var b = pts[i + 1];
                    var dt = Math.Max(1e-6, b.Time - a.Time);
                    var u = $"(it-{F(a.Time - offset)})*{F(1 / dt)}";
                    var (px, py) = Coefficients(pts, i, key.Straight);
                    var z = Math.Abs(a.Zoom - b.Zoom) < 1e-6
                        ? F(a.Zoom)
                        : $"exp({F(Math.Log(a.Zoom))}+{F(Math.Log(b.Zoom) - Math.Log(a.Zoom))}*{u})";
                    own.Add((a.Time, new Piece(a.Time - offset, z, Poly(px, u), Poly(py, u))));
                }

                var lastView = new ZoomView(last.Zoom, last.X, last.Y);
                if (key.RampOut > 0)
                {
                    var motion = key.Motion == ZoomMotion.Cut ? ZoomMotion.Smooth : key.Motion;
                    var e = EaseExpr(motion, last.Time - offset, key.RampOut);
                    own.Add((last.Time, MixPiece(last.Time - offset, lastView, ZoomView.Full, e)));
                    own.Add((last.Time + key.RampOut, new Piece(last.Time + key.RampOut - offset, "1", "0.5", "0.5")));
                }
                else
                {
                    own.Add((last.Time, new Piece(last.Time - offset, F(last.Zoom), F(last.X), F(last.Y))));
                }
            }

            // Was erst nach dem nächsten Keyframe käme, übernimmt der nächste.
            list.AddRange(own.Where(o => o.Time < next || s + 1 == segments.Count).Select(o => o.Piece));
        }

        return list;
    }

    private static Piece MixPiece(double start, ZoomView a, ZoomView b, string e)
    {
        var z = Math.Abs(a.Zoom - b.Zoom) < 1e-6
            ? F(b.Zoom)
            : $"exp({F(Math.Log(a.Zoom))}+{F(Math.Log(b.Zoom) - Math.Log(a.Zoom))}*{e})";
        return new Piece(start, z, Lerp(a.X, b.X, e), Lerp(a.Y, b.Y, e));
    }

    private static string Poly(double[] c, string u) =>
        Math.Abs(c[1]) + Math.Abs(c[2]) + Math.Abs(c[3]) < 1e-12
            ? F(c[0])
            : $"{F(c[0])}+{u}*({F(c[1])}+{u}*({F(c[2])}+{u}*{F(c[3])}))";

    private static string Lerp(double a, double b, string e) =>
        Math.Abs(a - b) < 1e-9 ? F(b) : $"{F(a)}+{F(b - a)}*{e}";

    /// <summary>
    /// Sucht das passende Stück durch Halbieren: if(lt(it,Mitte),linke Hälfte,rechte Hälfte) – it = Zeit des Eingangsbildes.
    /// Als einfache Kette hintereinander brach FFmpeg ab gut 90 Stücken ab (höchstens 100 Ebenen ineinander).
    /// </summary>
    private static string Chain(List<Piece> pieces, Func<Piece, string> part)
    {
        // Nie rückwärts, sonst fände das Halbieren ein anderes Stück als das Durchgehen der Reihe nach.
        var starts = new double[pieces.Count];
        for (var i = 0; i < starts.Length; i++)
        {
            starts[i] = i == 0 ? pieces[i].Start : Math.Max(starts[i - 1], pieces[i].Start);
        }

        var sb = new StringBuilder();
        Append(0, pieces.Count - 1);
        return sb.ToString();

        void Append(int first, int last)
        {
            if (first == last)
            {
                sb.Append(part(pieces[first]));
                return;
            }

            var middle = (first + last + 1) / 2;
            sb.Append($"if(lt(it,{F(starts[middle])}),");
            Append(first, middle - 1);
            sb.Append(',');
            Append(middle, last);
            sb.Append(')');
        }
    }

    private static string EaseExpr(ZoomMotion motion, double start, double duration)
    {
        if (motion == ZoomMotion.Cut || duration <= 0)
        {
            return "1";
        }

        var p = $"clip((it-{F(start)})/{F(duration)},0,1)";
        return motion == ZoomMotion.Linear
            ? p
            : $"if(lt({p},0.5),4*pow({p},3),1-pow(2-2*{p},3)/2)";
    }
}
