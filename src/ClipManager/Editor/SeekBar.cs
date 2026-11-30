using System.Windows;
using System.Windows.Media;
using ClipManager.Core.Editing;

namespace ClipManager.Editor;

/// <summary>
/// Spul-Leiste im Vollbild. Zeigt wie die große Zeitleiste, was geschnitten ist:
/// gelbe Striche an Anfang/Ende, abgeschnittene und rausgeschnittene Teile dunkel und rot schraffiert,
/// der behaltene Teil hell. Die Maus wird im Editor ausgewertet (x / Breite = Anteil).
/// </summary>
public sealed class SeekBar : FrameworkElement
{
    private const double BarHeight = 6;

    private static readonly Brush TrackBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush KeptBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush PlayedBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));
    private static readonly Brush TrimmedBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x00, 0x00)));
    private static readonly Brush RemovedBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xD0, 0xE8, 0x40, 0x4C)));
    private static readonly Brush HandleBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3D)));
    private static readonly Brush KnobBrush = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Pen KnobPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x00, 0x00, 0x00)), 1));

    private TimeSpan _duration;
    private TimeSpan _position;
    private TimeSpan _in;
    private TimeSpan _out;
    private IReadOnlyList<TimelineSegment> _segments = Array.Empty<TimelineSegment>();

    public SeekBar()
    {
        Height = 22;
        Cursor = System.Windows.Input.Cursors.Hand;
    }

    public TimeSpan Position
    {
        get => _position;
        set
        {
            if (_position != value)
            {
                _position = value;
                InvalidateVisual();
            }
        }
    }

    /// <summary>Schnitte übernehmen (Dauer, Anfang/Ende, Teile mit "rausgeschnitten").</summary>
    public void SetCuts(TimeSpan duration, TimeSpan start, TimeSpan end, IReadOnlyList<TimelineSegment> segments)
    {
        _duration = duration;
        _in = start;
        _out = end;
        _segments = segments;
        InvalidateVisual();
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    // Hintergrund durchsichtig, aber klickbar über die volle Höhe
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        var total = Math.Max(0.001, _duration.TotalSeconds);
        double X(TimeSpan t) => Math.Clamp(t.TotalSeconds / total, 0, 1) * w;
        var y = (h - BarHeight) / 2;

        // Ganze Leiste, dann behaltene Teile hell, rausgeschnittene rot
        dc.DrawRoundedRectangle(TrackBrush, null, new Rect(0, y, w, BarHeight), 3, 3);
        if (_duration > TimeSpan.Zero)
        {
            foreach (var segment in _segments)
            {
                var x1 = X(segment.Start);
                var x2 = X(segment.End);
                if (x2 - x1 < 0.5)
                {
                    continue;
                }

                dc.DrawRectangle(segment.Removed ? RemovedBrush : KeptBrush, null, new Rect(x1, y, x2 - x1, BarHeight));
            }

            // Abgeschnittener Anfang/Ende abdunkeln
            var xi = X(_in);
            var xo = X(_out);
            dc.DrawRectangle(TrimmedBrush, null, new Rect(0, y, xi, BarHeight));
            dc.DrawRectangle(TrimmedBrush, null, new Rect(xo, y, Math.Max(0, w - xo), BarHeight));

            // Gespielter Teil (nur innerhalb des Behaltenen gut sichtbar)
            var xp = X(_position);
            if (xp > xi)
            {
                var playedEnd = Math.Min(xp, xo);
                foreach (var segment in _segments.Where(s => !s.Removed))
                {
                    var x1 = X(segment.Start);
                    var x2 = Math.Min(X(segment.End), playedEnd);
                    if (x2 > x1)
                    {
                        dc.DrawRectangle(PlayedBrush, null, new Rect(x1, y, x2 - x1, BarHeight));
                    }
                }
            }

            // Gelbe Griffe an Anfang und Ende (nur wenn gekürzt)
            if (_in > TimeSpan.Zero)
            {
                dc.DrawRoundedRectangle(HandleBrush, null, new Rect(xi - 2, y - 5, 4, BarHeight + 10), 2, 2);
            }

            if (_out < _duration)
            {
                dc.DrawRoundedRectangle(HandleBrush, null, new Rect(xo - 2, y - 5, 4, BarHeight + 10), 2, 2);
            }

            // Abspielkopf
            dc.DrawEllipse(KnobBrush, KnobPen, new Point(xp, h / 2), 7, 7);
        }
    }
}
