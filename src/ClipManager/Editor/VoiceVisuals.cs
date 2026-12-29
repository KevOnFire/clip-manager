using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core.Editing;
using ClipManager.Core.Media;

namespace ClipManager.Editor;

/// <summary>Visualizer beim Sprechen (Variante „Balken“): tiefe Töne in der Mitte, hohe außen, nach beiden Seiten gleich.</summary>
public sealed class VoiceBars : FrameworkElement
{
    public const int Count = 32;

    private static readonly Brush[] Fills = Enumerable.Range(0, Count * 2).Select(i => Frozen(ColorAt(i / (Count * 2 - 1.0)), 255)).ToArray();
    private static readonly Brush[] Glows = Enumerable.Range(0, Count * 2).Select(i => Frozen(ColorAt(i / (Count * 2 - 1.0)), 70)).ToArray();
    private readonly double[] _shown = new double[Count];

    /// <summary>Neue Höhen (0..1). Rauf sofort, runter weich.</summary>
    /// <param name="seconds">Zeit seit dem letzten Mal, damit es auf jedem Bildschirm gleich schnell aussieht.</param>
    public void Show(double[]? bands, double seconds)
    {
        var fall = Math.Pow(0.0001, Math.Clamp(seconds, 0, 0.25)); // nach 0,25 s noch ein Zehntel
        for (var i = 0; i < Count; i++)
        {
            _shown[i] = Math.Max(bands?[i] ?? 0, _shown[i] * fall);
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var step = ActualWidth / (Count * 2);
        var width = step * 0.62;
        var mid = ActualHeight / 2;
        for (var i = 0; i < Count; i++)
        {
            var height = Math.Max(4, _shown[i] * ActualHeight * 0.92 * (1 - 0.35 * i / Count));
            Bar(Count + i, height);
            Bar(Count - 1 - i, height);
        }

        void Bar(int slot, double height)
        {
            var x = slot * step + (step - width) / 2;
            dc.DrawRoundedRectangle(Glows[slot], null, new Rect(x - 1.5, mid - height / 2 - 3, width + 3, height + 6), 5, 5);
            dc.DrawRoundedRectangle(Fills[slot], null, new Rect(x, mid - height / 2, width, height), width / 2, width / 2);
        }
    }

    /// <summary>Verlauf von Rot über Violett nach Blau.</summary>
    private static Color ColorAt(double t)
    {
        Color a = Color.FromRgb(0xFF, 0x4D, 0x6A), b = Color.FromRgb(0xB2, 0x5C, 0xFF), c = Color.FromRgb(0x36, 0xB4, 0xFF);
        var (from, to, w) = t < 0.5 ? (a, b, t * 2) : (b, c, t * 2 - 1);
        byte Mix(byte x, byte y) => (byte)Math.Round(x + (y - x) * w);
        return Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }

    private static Brush Frozen(Color color, byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Wellenform der Aufnahme zum Bearbeiten: ziehen = Stelle auswählen, Ränder der Auswahl ziehen, Klick auf eine bearbeitete Stelle
/// wählt sie wieder aus. Rot = raus, grau = stumm, blau = leiser, orange = lauter.
/// </summary>
public sealed class VoiceWave : FrameworkElement
{
    private const double Step = 4;
    private const double Grip = 8;

    private static readonly Brush Back = Frozen(0xFF, 0x17171A);
    private static readonly Brush Normal = Frozen(0xFF, 0x5FE0AC);
    private static readonly Brush CutBar = Frozen(0x66, 0xFF5A6B), CutFill = Frozen(0x2B, 0xFF5A6B);
    private static readonly Brush MuteBar = Frozen(0xFF, 0x77777F), MuteFill = Frozen(0x2B, 0x9A9AA2);
    private static readonly Brush QuietBar = Frozen(0xFF, 0x5AB0FF), QuietFill = Frozen(0x2B, 0x5AB0FF);
    private static readonly Brush LoudBar = Frozen(0xFF, 0xFFA03C), LoudFill = Frozen(0x2B, 0xFFA03C);
    private static readonly Brush SelectFill = Frozen(0x16, 0xFFFFFF);
    private static readonly Pen Hatch = FrozenPen(Frozen(0x55, 0xFF5A6B), 2);
    private static readonly Pen SelectPen = FrozenPen(Brushes.White, 2);
    private static readonly Pen HeadPen = FrozenPen(Frozen(0xFF, 0xFFD24A), 2);
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private float[] _samples = [];
    private float[] _peaks = [];
    private float _loudest = 1;
    private VoiceEdit? _edit;
    private double? _head;
    private Drag? _drag;

    private sealed class Drag
    {
        public double From;
        public int Edge; // −1 linker Rand, 1 rechter, 0 neue Auswahl
        public bool Moved;
    }

    /// <summary>Ausgewählte Stelle in Sekunden der unbearbeiteten Aufnahme.</summary>
    public (double Start, double End)? Selection { get; private set; }

    /// <summary>Die bearbeitete Stelle, die genau ausgewählt ist.</summary>
    public VoicePart? SelectedPart => Selection is { } s ? _edit?.Parts.FirstOrDefault(p => Math.Abs(p.Start - s.Start) < 0.002 && Math.Abs(p.End - s.End) < 0.002) : null;

    /// <summary>Maus gedrückt (Abspielen anhalten).</summary>
    public event EventHandler? Pressed;

    /// <summary>Auswahl oder ein Rand wurde geändert, kommt beim Loslassen.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Während ein Rand einer bearbeiteten Stelle gezogen wird.</summary>
    public event EventHandler? PartResized;

    public void Load(float[] samples, VoiceEdit edit)
    {
        _samples = samples;
        _peaks = [];
        _edit = edit;
        _head = null;
        Select(null);
    }

    public void Select((double Start, double End)? selection)
    {
        Selection = selection;
        InvalidateVisual();
    }

    /// <summary>Strich beim Anhören (Sekunden der unbearbeiteten Aufnahme), null = weg.</summary>
    public void ShowHead(double? seconds)
    {
        if (_head != seconds)
        {
            _head = seconds;
            InvalidateVisual();
        }
    }

    private double XOf(double t) => _edit is { Length: > 0 } edit ? t / edit.Length * ActualWidth : 0;

    private double TimeAt(double x) => _edit == null || ActualWidth <= 0 ? 0 : Math.Clamp(x / ActualWidth, 0, 1) * _edit.Length;

    /// <summary>Lautester Wert pro Strich, einmal je Breite.</summary>
    private void MeasurePeaks()
    {
        var count = Math.Max(1, (int)(ActualWidth / Step));
        if (_peaks.Length == count)
        {
            return;
        }

        _peaks = new float[count];
        for (var i = 0; i < count; i++)
        {
            var to = (int)((i + 1L) * _samples.Length / count);
            for (var s = (int)((long)i * _samples.Length / count); s < to; s++)
            {
                _peaks[i] = Math.Max(_peaks[i], Math.Abs(_samples[s]));
            }
        }

        _loudest = Math.Max(0.01f, _peaks.Max());
    }

    protected override void OnRender(DrawingContext dc)
    {
        var area = new Rect(RenderSize);
        dc.PushClip(new RectangleGeometry(area, 8, 8));
        dc.DrawRectangle(Back, null, area);
        if (_edit == null || area.Width < 1)
        {
            dc.Pop();
            return;
        }

        foreach (var part in _edit.Parts)
        {
            var rect = new Rect(XOf(part.Start), 0, Math.Max(1, XOf(part.End) - XOf(part.Start)), area.Height);
            dc.DrawRectangle(Look(part).Fill, null, rect);
            if (part.Kind == VoicePartKind.Cut)
            {
                dc.PushClip(new RectangleGeometry(rect));
                for (var x = rect.Left - rect.Height; x < rect.Right; x += 11)
                {
                    dc.DrawLine(Hatch, new Point(x, rect.Bottom), new Point(x + rect.Height, rect.Top));
                }

                dc.Pop();
            }
        }

        // Die lauteste Stelle lässt oben Luft, damit man sieht, was lauter wird
        MeasurePeaks();
        var mid = area.Height / 2;
        for (var i = 0; i < _peaks.Length; i++)
        {
            var part = _edit.PartAt((i + 0.5) / _peaks.Length * _edit.Length);
            var gain = part == null || part.Kind == VoicePartKind.Cut ? 1 : part.Gain;
            var level = Math.Min(1, 0.72 * Math.Pow(_peaks[i] * gain / _loudest, 0.7));
            var height = Math.Max(2.5, level * (area.Height - 16) * (part?.Kind == VoicePartKind.Cut ? 0.6 : 1));
            dc.DrawRoundedRectangle(part == null ? Normal : Look(part).Bar, null, new Rect(i * area.Width / _peaks.Length, mid - height / 2, 2.6, height), 1.3, 1.3);
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var part in _edit.Parts)
        {
            var label = part.Kind switch
            {
                VoicePartKind.Cut => Tr("raus", "cut"),
                VoicePartKind.Mute => Tr("stumm", "muted"),
                _ => DbText(part.Db),
            };
            var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11, Brushes.White, dpi);
            if (text.Width + 8 < XOf(part.End) - XOf(part.Start))
            {
                dc.DrawText(text, new Point(XOf(part.Start) + 5, 2));
            }
        }

        if (Selection is { } s)
        {
            var rect = new Rect(XOf(s.Start) + 1, 1, Math.Max(2, XOf(s.End) - XOf(s.Start) - 2), Math.Max(2, area.Height - 2));
            dc.DrawRoundedRectangle(SelectFill, SelectPen, rect, 5, 5);
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(rect.Left - 2, mid - 15, 5, 30), 2.5, 2.5);
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(rect.Right - 3, mid - 15, 5, 30), 2.5, 2.5);
        }

        if (_head is { } head)
        {
            dc.DrawLine(HeadPen, new Point(XOf(head), 0), new Point(XOf(head), area.Height));
        }

        dc.Pop();
    }

    public static string DbText(double db) => $"{(db > 0 ? "+" : db < 0 ? "−" : "")}{Math.Abs(db):0} dB";

    private static (Brush Bar, Brush Fill) Look(VoicePart part) => part.Kind switch
    {
        VoicePartKind.Cut => (CutBar, CutFill),
        VoicePartKind.Mute => (MuteBar, MuteFill),
        _ => part.Db > 0 ? (LoudBar, LoudFill) : (QuietBar, QuietFill),
    };

    private int EdgeAt(double x)
    {
        if (Selection is not { } s)
        {
            return 0;
        }

        var (left, right) = (Math.Abs(x - XOf(s.Start)), Math.Abs(x - XOf(s.End)));
        return Math.Min(left, right) > Grip ? 0 : left < right ? -1 : 1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_edit == null)
        {
            return;
        }

        Pressed?.Invoke(this, EventArgs.Empty);
        var x = e.GetPosition(this).X;
        _drag = new Drag { From = x, Edge = EdgeAt(x) };
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var x = e.GetPosition(this).X;
        if (_drag == null || _edit == null)
        {
            Cursor = EdgeAt(x) != 0 ? Cursors.SizeWE : Cursors.IBeam;
            return;
        }

        if (!_drag.Moved && Math.Abs(x - _drag.From) < 4)
        {
            return;
        }

        var part = SelectedPart;
        if (!_drag.Moved && _drag.Edge != 0 && part != null)
        {
            _edit.Remember();
        }

        _drag.Moved = true;
        var t = TimeAt(x);
        if (_drag.Edge == 0 || Selection is not { } s)
        {
            var from = TimeAt(_drag.From);
            Selection = (Math.Min(from, t), Math.Max(from, t));
        }
        else if (part != null)
        {
            var changed = _drag.Edge < 0 ? _edit.Resize(part, start: t) : _edit.Resize(part, end: t);
            Selection = (changed.Start, changed.End);
            PartResized?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            Selection = _drag.Edge < 0
                ? (Math.Min(t, s.End - VoiceEdit.MinPart), s.End)
                : (s.Start, Math.Max(t, s.Start + VoiceEdit.MinPart));
        }

        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        _drag = null;
        ReleaseMouseCapture();
        if (!drag.Moved)
        {
            // Nur geklickt: bearbeitete Stelle auswählen, sonst Auswahl weg
            var part = _edit?.PartAt(TimeAt(drag.From));
            Selection = part == null ? null : (part.Start, part.End);
        }
        else if (Selection is { } s && s.End - s.Start < VoiceEdit.MinPart)
        {
            Selection = null;
        }

        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_drag != null)
        {
            _drag = null;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static Brush Frozen(byte alpha, int rgb)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }
}
