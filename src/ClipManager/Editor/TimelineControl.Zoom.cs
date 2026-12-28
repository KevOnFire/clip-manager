using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core.Editing;

namespace ClipManager.Editor;

/// <summary>
/// Zoom-Spur unter dem Filmstreifen: Linie = Zoom-Stärke über die Zeit, Rauten = Keyframes,
/// Balken oben = Dauer der Fahrt. Raute anklicken = auswählen, ziehen = Zeit ändern, Rechtsklick = Menü,
/// Rechtsklick daneben = neuer Zoom an der Stelle. Die Spur ist so hoch wie die Tonspuren; Rauten und Kurve
/// liegen im oberen Band, darunter ist Platz für die Einstellungs-Karte (<c>EditorView.Zoom.cs</c>).
/// </summary>
public sealed partial class TimelineControl
{
    public const double ZoomLaneHeight = 64;
    private const double DiamondSize = 20;

    /// <summary>Erst ab so vielen Pixeln wird eine Raute verschoben (Klick soll sie nicht versehentlich bewegen).</summary>
    private const double ZoomDragThreshold = 8;

    private static readonly Color ZoomColor = Color.FromRgb(0xB4, 0x6B, 0xFF);
    private static readonly Brush ZoomFillBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x38, 0xB4, 0x6B, 0xFF)));
    private static readonly Pen ZoomLinePen = Frozen(new Pen(new SolidColorBrush(ZoomColor), 2) { LineJoin = PenLineJoin.Round });
    private static readonly Brush ZoomBarBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0xB4, 0x6B, 0xFF)));
    private static readonly Brush ZoomDiamondBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x1C, 0x18, 0x24)));
    private static readonly Brush ZoomSelectedBrush = Frozen(new SolidColorBrush(ZoomColor));
    private static readonly Pen ZoomDiamondPen = Frozen(new Pen(Brushes.White, 1.6));
    private static readonly Pen ZoomHoverPen = Frozen(new Pen(new SolidColorBrush(ZoomColor), 3));
    private static readonly Brush ZoomGlowBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x50, 0xB4, 0x6B, 0xFF)));
    private static readonly Pen ZoomGuidePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0xB4, 0x6B, 0xFF)), 1.5) { DashStyle = DashStyles.Dash });
    private static readonly Pen ZoomBandPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), 1));
    private static readonly Brush ZoomPathBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0xB4, 0x6B, 0xFF)));
    private static readonly Pen ZoomPathPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0xB4, 0x6B, 0xFF)), 1));
    private static readonly Brush ZoomUnsureBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x5A, 0x5A)));
    private static readonly Brush ZoomLabelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xD8, 0xD0, 0xE6)));

    private bool _showZoom;
    private string? _selectedZoom;
    private string? _hoverZoom;
    private string? _dragZoom;
    private double _dragZoomGrab;
    private bool _zoomDragArmed;

    // Bereich fürs automatische Verfolgen (orange, Ränder ziehbar, oben am Schild verschieben)
    private static readonly Color TrackColor = Color.FromRgb(0xFF, 0x9B, 0x6A);
    private static readonly Brush TrackFillBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x2C, 0xFF, 0x9B, 0x6A)));
    private static readonly Brush TrackHandleBrush = Frozen(new SolidColorBrush(TrackColor));

    // Schon verfolgter Teil: schräge Streifen (wie ein Ladebalken)
    private static readonly Brush TrackDoneBrush = Frozen(new LinearGradientBrush
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(10, 10),
        MappingMode = BrushMappingMode.Absolute,
        SpreadMethod = GradientSpreadMethod.Repeat,
        GradientStops =
        {
            new GradientStop(Color.FromArgb(0xD0, 0xF7, 0xA2, 0x7D), 0),
            new GradientStop(Color.FromArgb(0xD0, 0xF7, 0xA2, 0x7D), 0.5),
            new GradientStop(Color.FromArgb(0xD0, 0xFF, 0xC0, 0x9E), 0.5),
            new GradientStop(Color.FromArgb(0xD0, 0xFF, 0xC0, 0x9E), 1),
        },
    });

    private double? _trackDone;

    /// <summary>Beim Verfolgen: bis hierhin ist schon verfolgt (Sekunden im Original), null = nichts zeigen.</summary>
    public double? TrackDone
    {
        get => _trackDone;
        set
        {
            if (_trackDone != value)
            {
                _trackDone = value;
                InvalidateVisual();
            }
        }
    }
    private static readonly Pen TrackEdgePen = Frozen(new Pen(new SolidColorBrush(TrackColor), 1.5));
    private static readonly Pen AttentionHandlePen = Frozen(new Pen(new SolidColorBrush(TrackColor), 2));
    private static readonly Pen AttentionGripPen = Frozen(new Pen(new SolidColorBrush(TrackColor), 1.2));
    private bool _trackAttention;

    /// <summary>Griffe des Verfolgen-Balkens hervorheben (Zeitraum noch nicht festgelegt).</summary>
    public bool TrackRangeAttention
    {
        get => _trackAttention;
        set
        {
            if (_trackAttention != value)
            {
                _trackAttention = value;
                InvalidateVisual();
            }
        }
    }

    private static readonly Brush TrackLabelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x1C, 0x18, 0x24)));
    private const double TrackLabelTop = 12;
    private const double TrackLabelHeight = 15;
    private const double TrackHandleTop = 44; // unter Raute + Beschriftung: dort gewinnt der Rand gegen die Raute
    private (double From, double To)? _trackRange;
    private int _trackDragEdge; // -1 = Anfang, 1 = Ende, 0 = ganzer Bereich
    private double _trackDragGrab;
    private (double From, double To) _trackDragOrig;

    /// <summary>Bereich fürs Verfolgen geändert (gezogen), Zeiten in Sekunden im Original.</summary>
    public event EventHandler<(double From, double To)>? TrackRangeChanged;

    /// <summary>Bereich fürs automatische Verfolgen, null = nicht anzeigen.</summary>
    public (double From, double To)? TrackRange
    {
        get => _trackRange;
        set
        {
            if (_trackRange != value)
            {
                _trackRange = value;
                InvalidateVisual();
            }
        }
    }

    /// <summary>Wo der orange Balken gerade liegt (in Koordinaten der Zeitleiste), null = nicht da.</summary>
    public Rect? TrackRangeRect =>
        _trackRange is { } r && _showZoom
            ? new Rect(new Point(X(TimeSpan.FromSeconds(r.From)), LanesTop), new Point(X(TimeSpan.FromSeconds(r.To)), ZoomBandBottom))
            : null;

    /// <summary>Rand (−1/1) oder Schild (0) des Verfolgen-Bereichs unter der Maus, sonst null.</summary>
    private int? TrackPartAt(Point p)
    {
        if (_trackRange is not { } r || p.Y < LanesTop || p.Y > ZoomBandBottom)
        {
            return null;
        }

        var xs = X(TimeSpan.FromSeconds(r.From));
        var xe = X(TimeSpan.FromSeconds(r.To));
        if (Math.Abs(p.X - xe) <= 7)
        {
            return 1;
        }

        if (Math.Abs(p.X - xs) <= 7)
        {
            return -1;
        }

        return p.X > xs && p.X < xe && p.Y >= LanesTop + TrackLabelTop - 2 && p.Y <= LanesTop + TrackLabelTop + TrackLabelHeight + 2 ? 0 : null;
    }

    private void DrawTrackRange(DrawingContext dc, Rect band)
    {
        if (_trackRange is not { } r)
        {
            return;
        }

        var xs = X(TimeSpan.FromSeconds(r.From));
        var xe = X(TimeSpan.FromSeconds(r.To));
        if (xe < band.Left || xs > band.Right)
        {
            return;
        }

        dc.DrawRectangle(TrackFillBrush, null, new Rect(xs, band.Top, Math.Max(1, xe - xs), band.Height));
        if (_trackDone is { } done && done > r.From)
        {
            var xd = Math.Min(xe, X(TimeSpan.FromSeconds(done)));
            dc.DrawRectangle(TrackDoneBrush, null, new Rect(xs, band.Top, Math.Max(1, xd - xs), band.Height));
        }

        dc.DrawLine(TrackEdgePen, new Point(xs, band.Top), new Point(xs, band.Bottom));
        dc.DrawLine(TrackEdgePen, new Point(xe, band.Top), new Point(xe, band.Bottom));
        foreach (var x in new[] { xs, xe })
        {
            var handle = new Rect(x - 3.5, band.Top + TrackHandleTop, 7, Math.Max(8, band.Height - TrackHandleTop - 2));
            if (_trackAttention)
            {
                // Zeitraum fehlt noch: Griffe weiß, breiter, mit Rillen, damit sie im Leuchten auffallen (Kev 14.12.)
                handle = new Rect(x - 5.5, band.Top + TrackHandleTop - 6, 11, Math.Max(14, band.Height - TrackHandleTop + 4));
                dc.DrawRoundedRectangle(Brushes.White, AttentionHandlePen, handle, 4, 4);
                var mid = handle.Top + handle.Height / 2;
                for (var i = -1; i <= 1; i++)
                {
                    dc.DrawLine(AttentionGripPen, new Point(x - 2.5, mid + i * 3), new Point(x + 2.5, mid + i * 3));
                }
            }
            else
            {
                dc.DrawRoundedRectangle(TrackHandleBrush, null, handle, 3, 3);
            }
        }

        var label = new FormattedText(
            Tr("Verfolgen", "Track"),
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            Font,
            10.5,
            TrackLabelBrush,
            1.0);
        var w = label.Width + 10;
        if (xe - xs >= w + 8)
        {
            var box = new Rect(xs + 5, band.Top + TrackLabelTop, w, TrackLabelHeight);
            dc.DrawRoundedRectangle(TrackHandleBrush, null, box, 4, 4);
            dc.DrawText(label, new Point(box.Left + 5, box.Top + (box.Height - label.Height) / 2));
        }
    }

    private void TrackDragTo(TimeSpan t)
    {
        if (_timeline == null)
        {
            return;
        }

        var duration = _timeline.Duration.TotalSeconds;
        var now = t.TotalSeconds;
        var (from, to) = _trackDragOrig;
        const double min = 0.3;
        const double max = 30;
        switch (_trackDragEdge)
        {
            case -1:
                from = Math.Clamp(now, Math.Max(0, to - max), to - min);
                break;
            case 1:
                to = Math.Clamp(now, from + min, Math.Min(duration, from + max));
                break;
            default:
                var len = to - from;
                from = Math.Clamp(now - _trackDragGrab, 0, Math.Max(0, duration - len));
                to = from + len;
                break;
        }

        _trackRange = (from, to);
        InvalidateVisual();
        TrackRangeChanged?.Invoke(this, (from, to));
        SeekRequested?.Invoke(this, TimeSpan.FromSeconds(_trackDragEdge == 1 ? to : from));
    }

    /// <summary>Raute angeklickt (Id), oder null für Klick auf eine leere Stelle der Zoom-Spur.</summary>
    public event EventHandler<string?>? ZoomPressed;

    /// <summary>Rechtsklick auf eine Raute.</summary>
    public event EventHandler<string>? ZoomMenuRequested;

    /// <summary>Rechtsklick auf eine leere Stelle der Zoom-Spur: dort einen Zoom anlegen.</summary>
    public event EventHandler<TimeSpan>? ZoomAddRequested;

    /// <summary>Unterkante des Bands mit Kurve und Rauten (darunter ist die Spur frei).</summary>
    public static double ZoomBandBottom => LanesTop + ZoomLaneHeight;

    /// <summary>Mitte der Raute in Koordinaten der Zeitleiste, null wenn es sie nicht gibt.</summary>
    public Point? ZoomDiamondPoint(string id) =>
        _timeline?.FindZoom(id) is { } key ? DiamondCenter(key) : null;

    /// <summary>Unter dem Filmstreifen die Zoom-Spur zeigen (statt Tonspuren/Objekten).</summary>
    public bool ShowZoom
    {
        get => _showZoom;
        set
        {
            if (_showZoom != value)
            {
                _showZoom = value;
                UpdateHeight();
                InvalidateVisual();
            }
        }
    }

    public string? SelectedZoom
    {
        get => _selectedZoom;
        set
        {
            if (_selectedZoom != value)
            {
                _selectedZoom = value;
                InvalidateVisual();
            }
        }
    }

    private Rect ZoomLaneRect(Rect strip) => new(strip.Left, LanesTop, strip.Width, Math.Max(ZoomLaneHeight, LanesHeight) - 4);

    private Point DiamondCenter(ZoomKey key) => new(X(TimeSpan.FromSeconds(key.Time)), LanesTop + 32);

    private ZoomKey? ZoomKeyAt(Point p)
    {
        if (_timeline == null || p.Y < LanesTop)
        {
            return null;
        }

        // Großzügig: im ganzen oberen Band, links/rechts 14 px um die Raute.
        ZoomKey? best = null;
        var bestDist = 14.0;
        foreach (var key in _timeline.Zooms)
        {
            var c = DiamondCenter(key);
            var d = Math.Abs(c.X - p.X);
            if (d <= bestDist && p.Y <= ZoomBandBottom)
            {
                best = key;
                bestDist = d;
            }
        }

        return best;
    }

    private void DrawZoomLane(DrawingContext dc, EditTimeline tl, Rect strip, double inX, double outX)
    {
        var lane = ZoomLaneRect(strip);
        dc.DrawRoundedRectangle(LaneBrush, null, lane, 4, 4);
        dc.PushClip(new RectangleGeometry(lane, 4, 4));

        // Oberes Band (Kurve + Rauten) etwas abheben, darunter ist Platz für die Karte.
        var band = new Rect(lane.Left, lane.Top, lane.Width, ZoomLaneHeight - 4);
        if (lane.Height > band.Height + 2)
        {
            dc.DrawLine(ZoomBandPen, new Point(lane.Left, band.Bottom + 0.5), new Point(lane.Right, band.Bottom + 0.5));
        }

        // Zoom-Stärke als Linie (unten = 1×, oben = 4×)
        var bottom = band.Bottom - 3;
        var span = band.Height - 20;
        double YOf(double zoom) => bottom - (zoom - 1) / (ZoomPath.MaxZoom - 1) * span;
        var geo = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var g = geo.Open())
        using (var f = fill.Open())
        {
            var first = true;
            for (var x = lane.Left; x <= lane.Right + 0.5; x += 2)
            {
                var z = tl.ZoomAt(TimeAt(x)).Zoom;
                var pt = new Point(x, YOf(z));
                if (first)
                {
                    g.BeginFigure(pt, false, false);
                    f.BeginFigure(new Point(x, band.Bottom), true, true);
                    f.LineTo(pt, false, false);
                    first = false;
                }
                else
                {
                    g.LineTo(pt, true, false);
                    f.LineTo(pt, false, false);
                }
            }

            if (!first)
            {
                f.LineTo(new Point(lane.Right, band.Bottom), false, false);
            }
        }

        geo.Freeze();
        fill.Freeze();
        dc.DrawGeometry(ZoomFillBrush, null, fill);
        dc.DrawGeometry(null, ZoomLinePen, geo);

        // Was nicht im Export ist, abdunkeln
        if (inX > lane.Left)
        {
            dc.DrawRectangle(OutsideBrush, null, new Rect(lane.Left, lane.Top, inX - lane.Left, lane.Height));
        }

        if (outX < lane.Right)
        {
            dc.DrawRectangle(OutsideBrush, null, new Rect(outX, lane.Top, lane.Right - outX, lane.Height));
        }

        DrawTrackRange(dc, band);

        // Fahrt-Balken + Rauten
        foreach (var key in tl.Zooms)
        {
            var c = DiamondCenter(key);
            var end = X(TimeSpan.FromSeconds(ZoomPath.ArrivalTime(key)));
            if (end - c.X > 1)
            {
                dc.DrawRoundedRectangle(ZoomBarBrush, null, new Rect(c.X, lane.Top + 4, end - c.X, 5), 2.5, 2.5);
            }

            if (key.HasPath)
            {
                // Erweitert: Band über die ganze Fahrt, Punkte als Kreise (rot = von der Verfolgung, unsicher)
                var pathEnd = X(TimeSpan.FromSeconds(ZoomPath.EndTime(key)));
                var bandTop = lane.Top + 2.5;
                if (pathEnd - end > 1)
                {
                    dc.DrawRoundedRectangle(ZoomPathBrush, ZoomPathPen, new Rect(end, bandTop, pathEnd - end, 8), 4, 4);
                }

                foreach (var p in key.Points)
                {
                    var px = X(TimeSpan.FromSeconds(p.Time));
                    dc.DrawEllipse(p.Unsure ? ZoomUnsureBrush : Brushes.White, null, new Point(px, bandTop + 4), 2.6, 2.6);
                }
            }

            var selected = key.Id == _selectedZoom || key.Id == _dragZoom;
            var r = DiamondSize / 2;
            var diamond = new StreamGeometry();
            using (var g = diamond.Open())
            {
                g.BeginFigure(new Point(c.X, c.Y - r), true, true);
                g.LineTo(new Point(c.X + r, c.Y), true, false);
                g.LineTo(new Point(c.X, c.Y + r), true, false);
                g.LineTo(new Point(c.X - r, c.Y), true, false);
            }

            diamond.Freeze();
            if (selected)
            {
                // Ausgewählt: Leuchten + senkrechte Linie nach unten zur Karte
                dc.DrawLine(ZoomGuidePen, new Point(c.X, c.Y + r), new Point(c.X, lane.Bottom));
                dc.DrawEllipse(ZoomGlowBrush, null, c, r + 6, r + 6);
            }
            else if (key.Id == _hoverZoom)
            {
                dc.DrawEllipse(ZoomGlowBrush, null, c, r + 4, r + 4);
                dc.DrawGeometry(null, ZoomHoverPen, diamond);
            }

            dc.DrawGeometry(selected ? ZoomSelectedBrush : ZoomDiamondBrush, ZoomDiamondPen, diamond);
            var label = new FormattedText(
                key.Zoom.ToString("0.0", Translation.Culture) + "×" + (key.HasPath ? Tr(" · Pfad", " · path") : string.Empty),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                Font,
                10.5,
                ZoomLabelBrush,
                1.0);
            dc.DrawText(label, new Point(c.X - label.Width / 2, c.Y + r + 2));
        }

        if (_selectedZoom == null && lane.Height > band.Height + 24)
        {
            var hint = new FormattedText(
                tl.Zooms.Count == 0
                    ? Tr("Noch kein Zoom. Rechtsklick in die Spur = Zoom an dieser Stelle (oder links „+ Zoom hier“).",
                        "No zoom yet. Right-click the track = zoom at this point (or “+ Zoom here” on the left).")
                    : Tr("Raute anklicken = einstellen · ziehen = Zeit ändern · Rechtsklick in die Spur = neuer Zoom",
                        "Click a diamond = adjust · drag = change timing · right-click the track = new zoom"),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                Font,
                12,
                TickTextBrush,
                1.0);
            dc.DrawText(hint, new Point(lane.Left + 10, band.Bottom + (lane.Bottom - band.Bottom - hint.Height) / 2));
        }
        else if (tl.Zooms.Count == 0)
        {
            var hint = new FormattedText(
                Tr("Noch kein Zoom. Rechtsklick in die Spur = Zoom an dieser Stelle.", "No zoom yet. Right-click the track = zoom at this point."),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                Font,
                12,
                TickTextBrush,
                1.0);
            dc.DrawText(hint, new Point(lane.Left + 10, band.Top + (band.Height - hint.Height) / 2));
        }

        dc.Pop();
    }

    /// <summary>Linke Maustaste in der Zoom-Spur. True = erledigt.</summary>
    private bool ZoomMouseDown(Point point, MouseButtonEventArgs e)
    {
        if (_timeline == null)
        {
            return false;
        }

        if (TrackPartAt(point) is { } part && _trackRange is { } range && (ZoomKeyAt(point) == null || point.Y >= LanesTop + TrackHandleTop))
        {
            // Verfolgen-Bereich: Rand = länger/kürzer, Schild = verschieben (Auswahl bleibt)
            _drag = DragMode.TrackRange;
            _trackDragEdge = part;
            _trackDragOrig = range;
            _trackDragGrab = TimeAt(point.X).TotalSeconds - range.From;
            CaptureMouse();
            ScrubbingChanged?.Invoke(this, true);
            e.Handled = true;
            return true;
        }

        if (ZoomKeyAt(point) is { } key)
        {
            ZoomPressed?.Invoke(this, key.Id);
            _drag = DragMode.ZoomMove;
            _dragZoom = key.Id;
            _dragZoomGrab = key.Time - TimeAt(point.X).TotalSeconds;
            _zoomDragArmed = false;
            _timeline.BeginChange();
            CaptureMouse();
            ScrubbingChanged?.Invoke(this, true);
            e.Handled = true;
            return true;
        }

        // Leere Stelle: Auswahl weg, Abspielkopf dorthin (und weiterziehen wie im Filmstreifen).
        ZoomPressed?.Invoke(this, null);
        _drag = DragMode.Playhead;
        _dragValue = TimeAt(point.X);
        CaptureMouse();
        ScrubbingChanged?.Invoke(this, true);
        SeekRequested?.Invoke(this, _dragValue);
        e.Handled = true;
        return true;
    }

    private void ZoomDragTo(TimeSpan t)
    {
        if (_timeline == null || _dragZoom == null)
        {
            return;
        }

        if (!_zoomDragArmed)
        {
            if (Math.Abs(_lastDragX - _downX) < ZoomDragThreshold)
            {
                return; // nur angeklickt, nicht verschieben
            }

            _zoomDragArmed = true;
        }

        var time = Math.Clamp(t.TotalSeconds + _dragZoomGrab, 0, _timeline.Duration.TotalSeconds);
        _timeline.UpdateZoom(_dragZoom, k => k.MoveTo(time), recordUndo: false);
        SeekRequested?.Invoke(this, TimeSpan.FromSeconds(time));
    }

    private void FinishZoomDrag()
    {
        if (!_zoomDragArmed)
        {
            // Nur angeklickt: leeren Rückgängig-Schritt wieder weg.
            _timeline?.Undo();
        }

        _dragZoom = null;
        _zoomDragArmed = false;
        InvalidateVisual();
    }

    private void UpdateZoomHover(Point point)
    {
        var hover = _showZoom && point.Y >= LanesTop ? ZoomKeyAt(point)?.Id : null;
        if (hover != _hoverZoom)
        {
            _hoverZoom = hover;
            InvalidateVisual();
        }
    }
}
