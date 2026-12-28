using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core;
using ClipManager.Core.Editing;

namespace ClipManager.Editor;

/// <summary>
/// Schere („Schneiden“ oder Taste S): Stelle in einem Zug ziehen oder Anfang und Ende anklicken, der Teil ist dann weg.
/// Danach ist die Schere wieder aus, Rechtsklick und Esc legen sie weg.
/// </summary>
public partial class TimelineControl
{
    /// <summary>So nah am Abspielkopf oder an Anfang/Ende rastet die Schere ein.</summary>
    private const double CutSnapPixels = 6;

    private static readonly Brush CutFillBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x80, 0xE8, 0x40, 0x4C)));
    private static readonly Pen CutPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x68)), 2));
    private static readonly Brush CutLabelBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xE6, 0x18, 0x10, 0x12)));
    private static readonly Lazy<Cursor> ScissorsCursor = new(LoadScissors);

    private readonly ScissorCut _cut = new();
    private readonly DrawingVisual _cutLayer = new();
    private bool _cutMode;
    private double? _cutX;
    private bool _cutFailed;

    /// <summary>Schere in die Hand genommen oder weggelegt.</summary>
    public event EventHandler? CutModeChanged;

    public bool CutMode
    {
        get => _cutMode;
        set
        {
            if (_cutMode == value)
            {
                return;
            }

            _cutMode = value;
            _cut.Reset();
            _cutFailed = false;
            _cutX = null;
            if (_drag == DragMode.Cut)
            {
                FinishDrag(null);
            }

            if (value && IsMouseOver)
            {
                CutHover(Mouse.GetPosition(this));
            }
            else
            {
                Cursor = null;
                RenderCut();
            }

            CutModeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static Cursor LoadScissors()
    {
        try
        {
            using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/schere.cur")).Stream;
            return new Cursor(stream, scaleWithDpi: true);
        }
        catch (Exception ex)
        {
            Log.Error("Scheren-Mauszeiger lässt sich nicht laden", ex);
            return Cursors.Cross;
        }
    }

    private void CutHover(Point point)
    {
        Cursor = ScissorsCursor.Value;
        ToolTip = null;
        _cutX = point.X;
        RenderCut();
    }

    private void CutMouseDown(Point point)
    {
        _drag = DragMode.Cut;
        _downX = _lastDragX = point.X;
        _moved = false;
        _cutFailed = false;
        ClearSelection();
        var at = CutTimeAt(point.X);
        _cut.Press(at);
        CaptureMouse();
        ScrubbingChanged?.Invoke(this, true);
        SeekRequested?.Invoke(this, at); // das Video zeigt, wo geschnitten wird
        CutHover(point);
    }

    private void CutDragTo(double x)
    {
        _cutX = x;
        SeekRequested?.Invoke(this, TimeAt(x));
        RenderCut();
    }

    private void FinishCut(Point? up)
    {
        ScrubbingChanged?.Invoke(this, false);
        if (up is { } p && _cut.Release(_moved ? TimeAt(p.X) : CutTimeAt(p.X), _moved) is { } range)
        {
            if (_timeline?.RemoveRange(range.Start, range.End) == true)
            {
                CutMode = false;
                return;
            }

            _cutFailed = true;
        }

        RenderCut();
    }

    /// <summary>Zeit unter der Maus, rastet am Abspielkopf und an Anfang/Ende des Clips ein.</summary>
    private TimeSpan CutTimeAt(double x)
    {
        var time = TimeAt(x);
        if (_timeline is not { } tl)
        {
            return time;
        }

        foreach (var target in new[] { _position, tl.In, tl.Out })
        {
            // Der Abspielkopf steht nach dem ersten Klick genau dort, da soll der zweite nicht kleben bleiben.
            var usable = _cut.First is not { } first || (target - first).Duration() >= EditTimeline.MinSegment;
            if (usable && Math.Abs(X(target) - x) <= CutSnapPixels)
            {
                return target;
            }
        }

        return time;
    }

    /// <summary>Strich an der Maus, gewählte Stelle in Rot und ein Schild, was als Nächstes kommt.</summary>
    private void RenderCut()
    {
        using var dc = _cutLayer.RenderOpen();
        if (!_cutMode || _timeline is not { } tl || tl.Duration <= TimeSpan.Zero || ActualWidth <= 0)
        {
            return;
        }

        var bottom = LanesHeight > 0 && ActualHeight > LanesTop ? Math.Min(ActualHeight, LanesTop + LanesHeight) : StripTop + StripHeight;
        dc.PushClip(new RectangleGeometry(new Rect(Pad, 0, Math.Max(0, ActualWidth - 2 * Pad), ActualHeight)));
        TimeSpan? hover = _cutX is { } mouse ? (_drag == DragMode.Cut && _moved ? TimeAt(mouse) : CutTimeAt(mouse)) : null;
        if (_cut.First is { } first)
        {
            var a = X(first);
            if (hover is { } end)
            {
                var b = X(end);
                dc.DrawRectangle(CutFillBrush, null, new Rect(Math.Min(a, b), StripTop, Math.Abs(b - a), bottom - StripTop));
            }

            dc.DrawLine(CutPen, new Point(a, StripTop), new Point(a, bottom));
        }

        if (hover is { } at)
        {
            var x = X(at);
            dc.DrawLine(CutPen, new Point(x, StripTop), new Point(x, bottom));
        }

        dc.Pop();
        DrawCutLabel(dc, hover);
    }

    private void DrawCutLabel(DrawingContext dc, TimeSpan? hover)
    {
        string label;
        if (_cutFailed)
        {
            label = Tr("Geht nicht, vom Clip muss etwas übrig bleiben", "Not possible, some of the clip has to remain");
        }
        else if (_cut.First is not { } first)
        {
            label = Tr("Stelle ziehen oder Anfang anklicken", "Drag over a part or click its start");
        }
        else if (hover is { } end && (end - first).Duration() >= EditTimeline.MinSegment)
        {
            var length = TimeText.Format((end - first).Duration());
            label = _drag == DragMode.Cut ? Tr($"{length} rausschneiden", $"Cut out {length}") : Tr($"{length} rausschneiden: Ende anklicken", $"Cut out {length}: click the end");
        }
        else
        {
            label = Tr("Jetzt das Ende anklicken", "Now click the end");
        }

        var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var width = text.Width + 16;
        var anchor = hover is { } h ? X(h) : _cut.First is { } f ? X(f) : ActualWidth / 2;

        // Neben der Schere, rechts am Rand auf die andere Seite
        var left = anchor + 18 + width > ActualWidth - Pad ? anchor - 18 - width : anchor + 18;
        left = Math.Clamp(left, Pad, Math.Max(Pad, ActualWidth - Pad - width));
        var box = new Rect(left, StripTop + 6, width, text.Height + 6);
        dc.DrawRoundedRectangle(CutLabelBrush, null, box, 6, 6);
        dc.DrawText(text, new Point(box.Left + 8, box.Top + 3));
    }
}
