using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;

namespace ClipManager.Editor;

/// <summary>
/// Grüner Bereich in einer Tonspur, solange die Karte „Discord-Sound“ offen ist. Bedient sich wie der blaue GIF-Bereich im
/// Filmstreifen: Ränder ziehen ändert die Länge, in der Mitte ziehen verschiebt ihn, ein Klick springt an die Stelle.
/// </summary>
public partial class TimelineControl
{
    private static readonly Color DiscordSoundColor = Color.FromRgb(0x45, 0xD4, 0x83);
    private static readonly Brush DiscordSoundBrush = Frozen(new SolidColorBrush(DiscordSoundColor));
    private static readonly Brush DiscordSoundFillBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x38, 0x45, 0xD4, 0x83)));
    private static readonly Pen DiscordSoundPen = Frozen(new Pen(DiscordSoundBrush, 2));
    private static readonly Brush DiscordSoundTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x06, 0x21, 0x0F)));
    private static readonly Pen DiscordSoundPositionPen = Frozen(new Pen(Brushes.White, 2));

    private (int Track, TimeRange Range)? _discordSound;
    private string _discordSoundLabel = "Sound";
    private TimeSpan? _discordSoundPosition;
    private int _discordSoundEdge; // -1 = Anfang, 1 = Ende, 0 = ganzer Bereich
    private TimeSpan _discordSoundGrab;
    private TimeRange _discordSoundFrom;

    /// <summary>Bereich gezogen (Zeiten im Original).</summary>
    public event EventHandler<TimeRange>? DiscordSoundRangeChanged;

    /// <summary>Spur und Stelle für den Sound, null = keine Karte offen.</summary>
    public (int Track, TimeRange Range)? DiscordSound
    {
        get => _discordSound;
        set
        {
            if (_discordSound != value)
            {
                _discordSound = value;
                InvalidateVisual();
            }
        }
    }

    /// <summary>Schild unten links im Bereich, z.B. "Sound 2,8 s".</summary>
    public string DiscordSoundLabel
    {
        get => _discordSoundLabel;
        set
        {
            if (_discordSoundLabel != value)
            {
                _discordSoundLabel = value;
                InvalidateVisual();
            }
        }
    }

    /// <summary>Weißer Strich im Bereich, solange der Sound angehört wird (Zeit im Original).</summary>
    public TimeSpan? DiscordSoundPosition
    {
        get => _discordSoundPosition;
        set
        {
            if (_discordSoundPosition != value)
            {
                _discordSoundPosition = value;
                RenderPlayhead();
            }
        }
    }

    private Rect? DiscordSoundRect
    {
        get
        {
            if (_discordSound is not { } sound || _showObjects || _showZoom || sound.Track >= TrackCount)
            {
                return null;
            }

            var left = X(sound.Range.Start);
            return new Rect(left, LanesTop + sound.Track * LaneHeight, Math.Max(1, X(sound.Range.End) - left), LaneHeight - 4);
        }
    }

    /// <summary>Rand (−1/1) oder Mitte (0) des Bereichs unter der Maus, sonst null.</summary>
    private int? DiscordSoundPartAt(Point p)
    {
        if (DiscordSoundRect is not { } rect || p.Y < rect.Top || p.Y > rect.Bottom)
        {
            return null;
        }

        // Schmaler Bereich: die Mitte bleibt zum Verschieben, die Ränder greift man eher von außen.
        var inside = Math.Min(EdgeGrab, rect.Width / 4);
        return p.X >= rect.Left - EdgeGrab && p.X <= rect.Left + inside ? -1
            : p.X >= rect.Right - inside && p.X <= rect.Right + EdgeGrab ? 1
            : p.X > rect.Left && p.X < rect.Right ? 0
            : null;
    }

    /// <summary>Ziehen am Bereich beginnen (true = die Maus gehört jetzt dem Sound).</summary>
    private bool DiscordSoundMouseDown(Point point)
    {
        if (DiscordSoundPartAt(point) is not { } part || _discordSound is not { } sound)
        {
            return false;
        }

        _drag = DragMode.DiscordSound;
        _discordSoundEdge = part;
        _discordSoundFrom = sound.Range;
        _discordSoundGrab = TimeAt(point.X) - (part == 1 ? sound.Range.End : sound.Range.Start);
        return true;
    }

    private void DiscordSoundDragTo(TimeSpan t)
    {
        // Erst ab ein paar Pixeln, ein Klick soll nur hinspringen.
        if (_timeline is not { } tl || !_moved || _discordSound is not { } sound)
        {
            return;
        }

        var at = t - _discordSoundGrab;
        var limits = Core.Export.DiscordSound.Limits;
        var range = _discordSoundEdge switch
        {
            -1 => ClipSelection.MoveStart(_discordSoundFrom, at, tl.In, tl.KeptRanges, tl.Speeds, limits),
            1 => ClipSelection.MoveEnd(_discordSoundFrom, at, tl.Out, tl.KeptRanges, tl.Speeds, limits),
            _ => ClipSelection.Fit(ClipSelection.Shift(_discordSoundFrom, at, tl.In, tl.Out, limits), tl.In, tl.Out, tl.KeptRanges, tl.Speeds, limits),
        };
        if (range == sound.Range)
        {
            return;
        }

        DiscordSound = (sound.Track, range);
        DiscordSoundRangeChanged?.Invoke(this, range);
        SeekRequested?.Invoke(this, _discordSoundEdge == 1 ? range.End : range.Start);
    }

    private void DrawDiscordSound(DrawingContext dc, Rect strip)
    {
        if (DiscordSoundRect is not { } rect || rect.Right < strip.Left || rect.Left > strip.Right)
        {
            return;
        }

        dc.PushClip(new RectangleGeometry(new Rect(strip.Left - 1, rect.Top, strip.Width + 2, rect.Height)));
        var frame = new Rect(rect.Left + 1, rect.Top + 1, Math.Max(1, rect.Width - 2), rect.Height - 2);
        dc.DrawRoundedRectangle(DiscordSoundFillBrush, DiscordSoundPen, frame, 3, 3);

        var text = new FormattedText(
            _discordSoundLabel, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, GifFont, 10.5, DiscordSoundTextBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var width = text.Width + 10;
        var left = Math.Clamp(rect.Left + 4, strip.Left + 3, Math.Max(strip.Left + 3, strip.Right - width - 3));
        var chip = new Rect(left, rect.Bottom - 4 - 14, width, 14);
        dc.DrawRoundedRectangle(DiscordSoundBrush, null, chip, 3, 3);
        dc.DrawText(text, new Point(chip.Left + 5, chip.Top + (chip.Height - text.Height) / 2));
        dc.Pop();
    }

    /// <summary>Strich beim Anhören, in der Ebene vom Abspielkopf (kostet nicht jedes Mal die ganze Zeitleiste).</summary>
    private void DrawDiscordSoundPosition(DrawingContext dc)
    {
        if (_discordSoundPosition is { } at && DiscordSoundRect is { } rect && X(at) is var x && x >= Pad && x <= ActualWidth - Pad)
        {
            dc.DrawLine(DiscordSoundPositionPen, new Point(x, rect.Top + 2), new Point(x, rect.Bottom - 2));
        }
    }
}
