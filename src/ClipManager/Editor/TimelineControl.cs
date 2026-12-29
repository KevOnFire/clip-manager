using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClipManager.Core.Editing;
using ClipManager.Core.Library;
using ClipManager.Core.Media;

namespace ClipManager.Editor;

/// <summary>
/// Die Zeitleiste im Editor. Zeichnet Filmstreifen, behaltene und entfernte Teile,
/// Anfang/Ende-Griffe, Schnittpunkte und den Abspielkopf. Selbst gezeichnet (OnRender),
/// weil das schneller und einfacher ist als viele einzelne Steuerelemente.
/// </summary>
public sealed partial class TimelineControl : FrameworkElement
{
    // Oben 12 px frei: dort liegt reingezoomt der Rollbalken und wird beim Drüberfahren nach oben dicker (Kev 13.12.)
    private const double StripTop = 12;
    private const double StripHeight = 64;
    private const double RulerHeight = 18;

    /// <summary>Wo die Spur-Zeilen anfangen und wie hoch jede ist (der Editor richtet die Spur-Köpfe danach aus).</summary>
    public const double LanesTop = StripTop + StripHeight + RulerHeight + 4;
    public const double LaneHeight = 34;

    /// <summary>Höhe einer Objekt-Reihe (Boxen, Text … als Balken).</summary>
    public const double ObjectLaneHeight = 26;

    private static readonly Brush LaneBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2E)));
    private static readonly Brush WaveBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5A, 0xB0, 0xFF)));
    private static readonly Brush WaveOffBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x5A)));
    private static readonly Brush LaneMutedBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0x30, 0x10, 0x14)));
    private static readonly Pen LaneMutedPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xE8, 0x40, 0x4C)), 1.5));
    private const double HandleWidth = 10;
    private const double GrabDistance = 9;
    private const double EdgeGrab = 6;

    // Stellen mit geänderter Lautstärke: blau = leiser, orange = lauter, Linie zeigt den Verlauf.
    private static readonly Brush LaneDuckBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0x20, 0x40, 0x90)));
    private static readonly Pen DuckLinePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x6C, 0xB4, 0xFF)), 2));
    private static readonly Brush DuckGripBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x6C, 0xB4, 0xFF)));
    private static readonly Brush LaneBoostBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x60, 0x90, 0x50, 0x10)));
    private static readonly Pen BoostLinePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x50)), 2));
    private static readonly Brush BoostGripBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x50)));
    private static readonly Pen DuckMidPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Brush DuckTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xCF, 0xE6, 0xFF)));
    // Plugin-Bereiche (VST nur in einem Zeitraum): grün
    private static readonly Color FxRangeColor = Color.FromRgb(0x4A, 0xD6, 0x8A);
    private static readonly Brush FxRangeBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x38, 0x4A, 0xD6, 0x8A)));
    private static readonly Brush FxRangeLineBrush = Frozen(new SolidColorBrush(FxRangeColor));
    private static readonly Brush FxRangeTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC8, 0xF5, 0xDA)));
    private string? _dragFxId;
    private bool _showEffectRanges = true;

    /// <summary>Plugin-Bereiche zeigen und bedienbar (aus, wenn VST-Plugins in den Einstellungen aus sind).</summary>
    public bool ShowEffectRanges
    {
        get => _showEffectRanges;
        set
        {
            _showEffectRanges = value;
            InvalidateVisual();
        }
    }

    // Alt + ziehen: ganze Stelle verschieben (0 = stumm, 1 = Lautstärke, 2 = Plugin-Bereich)
    private int _blockKind;
    private TimeSpan _blockGrab;
    private IReadOnlyList<TimeRange> _blockMuted = Array.Empty<TimeRange>();
    private IReadOnlyList<DuckRange> _blockDucks = Array.Empty<DuckRange>();
    private static readonly Brush MutedGripBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xE8, 0x40, 0x4C)));
    private static readonly Brush RemovedGripBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)));
    private static readonly Pen GripOutlinePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0x10, 0x10, 0x10)), 1));
    private static readonly Pen GripLinePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x00, 0x00, 0x00)), 1));
    private static readonly Brush SelectionBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xC8, 0x3D)));
    private static readonly Pen SelectionPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3D)), 1.5));

    /// <summary>Rand links/rechts, damit die Griffe außerhalb des Filmstreifens Platz haben.</summary>
    private const double Pad = HandleWidth;

    private static readonly Brush Background = Frozen(new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)));
    private static readonly Brush OutsideBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xC8, 0x10, 0x10, 0x10)));
    private static readonly Brush RemovedBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0x5A, 0x10, 0x14)));
    private static readonly Pen RemovedPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xE8, 0x40, 0x4C)), 2));
    private static readonly Brush AccentBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3D)));
    private static readonly Pen AccentPen = Frozen(new Pen(AccentBrush, 3));
    private static readonly Pen SplitPen = Frozen(new Pen(Brushes.White, 2));
    private static readonly Brush PlayheadBrush = Brushes.White;
    private static readonly Pen PlayheadPen = Frozen(new Pen(Brushes.White, 2));
    private static readonly Pen TickPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x70, 0x70, 0x70)), 1));
    private static readonly Brush TickTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA0)));
    private static readonly Typeface Font = new("Segoe UI");

    private EditTimeline? _timeline;
    private ImageSource? _filmstrip;
    private TimeSpan _position;
    private DragMode _drag;
    private TimeSpan _dragValue;
    private double _downX;
    private bool _moved;
    private int _dragTrack;
    private int _dragRange;
    private bool _dragStart;
    private int _selTrack = -1;
    private TimeSpan _selStart;
    private TimeSpan _selEnd;
    private IReadOnlyList<float[]?>? _peaks;
    private readonly Dictionary<int, (double Width, double Zoom, double Offset, Geometry Geometry)> _waveCache = new();

    // Zoom (Strg + Mausrad) und Verschieben des sichtbaren Ausschnitts
    private readonly TimelineZoom _zoom = new();
    private readonly DispatcherTimer _autoScroll = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private double _lastDragX;
    private bool _panning;
    private double _panStartX;
    private double _panStartOffset;
    private bool _thumbDrag;
    private double _thumbGrab;
    private BitmapSource[]? _stripFrames;

    /// <summary>Höhe der Fläche über dem Filmstreifen, in der beim Zoomen der Rollbalken liegt.</summary>
    private const double ThumbBottom = StripTop - 2;
    private const double ThumbHeight = 4;
    /// <summary>Mit der Maus drüber wächst der Rollbalken weich nach oben (nie in den Filmstreifen), Kev 13.12.</summary>
    private const double ThumbHotHeight = 10;
    private bool _thumbHot;
    /// <summary>0 = dünn, 1 = dick; läuft per Animation hin und her.</summary>
    private double _thumbGrow;
    private bool _thumbAnimating;
    private TimeSpan _thumbLastFrame;
    private static readonly Brush ThumbTrackBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush ThumbBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush ZoomTextBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush ZoomTextBackBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xA0, 0x10, 0x10, 0x10)));

    // Objekt-Reihen
    private bool _showObjects;
    private string? _selectedOverlay;
    private string? _hoverOverlay;
    private Dictionary<string, int> _overlayLanes = new();
    private int _overlayLaneCount;
    private string? _dragOverlay;
    private double _dragOverlayStart;
    private double _dragOverlayEnd;
    private double _dragOverlayOffset;
    private bool _dragOverlayFull;
    private double _dragOverlayLength;
    private TimeSpan _dragDownTime;
    private double? _snapLine;

    /// <summary>Wie nah (in Bildschirm-Pixeln) ein Balken-Rand kommen muss, damit er einrastet.</summary>
    private const double SnapPixels = 8;

    /// <summary>Auswahl per Rechtsklick-Ziehen auf dem Filmstreifen (statt in einer Spur).</summary>
    private const int StripSelection = -2;

    // Ebenen: zwischengespeichertes Bild von allem außer dem Abspielkopf, darüber der Abspielkopf.
    private readonly DrawingVisual _content = new() { CacheMode = new BitmapCache { SnapsToDevicePixels = true } };
    private readonly DrawingVisual _playhead = new();

    public TimelineControl()
    {
        Height = LanesTop;
        Focusable = false;
        ClipToBounds = true;
        AddVisualChild(_content);
        AddVisualChild(_playhead);
        AddVisualChild(_cutLayer);
        _autoScroll.Tick += (_, _) => AutoScrollTick();
    }

    private enum DragMode
    {
        None,
        Playhead,
        In,
        Out,
        LaneSelect,
        SplitEdge,
        MutedEdge,
        DuckEdge,
        FxEdge,
        BlockMove,
        StripSelect,
        OverlayMove,
        OverlayStart,
        OverlayEnd,
        ZoomMove,
        SpeedEdge,
        SpeedMove,
        TrackRange,
        GifRange,
        DiscordSound,
        Cut,
    }

    // Tempo-Stellen (Zeitlupe/Zeitraffer) als Band in der Zeitskala unter dem Filmstreifen.
    private const double TempoTop = StripTop + StripHeight + 1;
    private const double TempoHeight = RulerHeight - 1;
    private static readonly Color SlowColor = Color.FromRgb(0x2D, 0xD4, 0xBF);
    private static readonly Color FastColor = Color.FromRgb(0xFF, 0x5C, 0x8A);
    private static readonly Brush TempoTextBrush = Brushes.White;
    private int _dragSpeedIndex = -1;
    private bool _dragSpeedStart;
    private TimeSpan _dragSpeedGrab; // beim Verschieben: Abstand Maus ↔ Anfang der Stelle

    /// <summary>Tempo-Stelle angeklickt (links oder rechts): Menü zum Ändern/Löschen, Zeit im Original.</summary>
    public event EventHandler<TimeSpan>? SpeedClicked;

    /// <summary>Mit Rechtsklick auf dem Filmstreifen ein Bereich aufgezogen (Anfang, Ende).</summary>
    public event EventHandler<(TimeSpan Start, TimeSpan End)>? StripRangeSelected;

    /// <summary>Balken eines Objekts angeklickt (Id), oder null für Klick auf eine leere Stelle der Objekt-Reihen.</summary>
    public event EventHandler<string?>? OverlayPressed;

    /// <summary>Maus über einem Objekt-Balken (Id) oder nicht mehr (null).</summary>
    public event EventHandler<string?>? OverlayHovered;

    /// <summary>Rechtsklick auf einen Objekt-Balken (Menü mit Löschen usw.).</summary>
    public event EventHandler<string>? OverlayMenuRequested;

    /// <summary>Unter dem Filmstreifen die Objekt-Reihen statt der Tonspuren zeigen.</summary>
    public bool ShowObjects
    {
        get => _showObjects;
        set
        {
            if (_showObjects != value)
            {
                _showObjects = value;
                UpdateHeight();
                InvalidateVisual();
            }
        }
    }

    public string? SelectedOverlay
    {
        get => _selectedOverlay;
        set
        {
            if (_selectedOverlay != value)
            {
                _selectedOverlay = value;
                InvalidateVisual();
            }
        }
    }

    public string? HoverOverlay
    {
        get => _hoverOverlay;
        set
        {
            if (_hoverOverlay != value)
            {
                _hoverOverlay = value;
                InvalidateVisual();
            }
        }
    }

    /// <summary>Anzahl der Objekt-Reihen (immer eine leere mehr als nötig, mindestens 3).</summary>
    public int ObjectLaneRows => Math.Max(3, _overlayLaneCount + 1);

    /// <summary>Höhe des Bereichs unter dem Filmstreifen (Tonspuren oder Objekt-Reihen).</summary>
    /// <remarks>
    /// Ton, Objekte und Zoom sind gleich hoch (mindestens so hoch wie die Tonspuren), damit das Video beim
    /// Umschalten nicht springt (Kev, 12.12.2026). Nur viele Objekt-Reihen machen es höher.
    /// </remarks>
    public double LanesHeight => _showObjects && !_showZoom
        ? Math.Max(ObjectLaneRows * ObjectLaneHeight, BaseLanesHeight)
        : BaseLanesHeight;

    private double BaseLanesHeight => Math.Max(TrackCount * LaneHeight, Math.Max(3 * ObjectLaneHeight, ZoomLaneHeight));

    /// <summary>Der Nutzer hat auf der Zeitleiste geklickt oder gezogen.</summary>
    public event EventHandler<TimeSpan>? SeekRequested;

    /// <summary>Klick auf ein blaues Symbol: anderer Clip, der an dieser Stelle gespeichert wurde.</summary>
    public event EventHandler<SiblingClip>? SiblingClicked;

    private IReadOnlyList<SiblingClip> _siblings = Array.Empty<SiblingClip>();

    /// <summary>Andere Clips, die während dieses Clips gespeichert wurden (blaue Symbole oben im Filmstreifen).</summary>
    public IReadOnlyList<SiblingClip> Siblings
    {
        get => _siblings;
        set
        {
            _siblings = value;
            InvalidateVisual();
        }
    }

    private const double SiblingSize = 16;
    private static readonly Brush SiblingBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x4D, 0xA3, 0xFF)));
    private static readonly Pen SiblingLinePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0x4D, 0xA3, 0xFF)), 2));
    private static readonly Pen SiblingIconPen = Frozen(new Pen(Brushes.White, 1.4));
    private static readonly Pen SiblingOutlinePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0x00, 0x00, 0x00)), 1));

    private Rect SiblingRect(SiblingClip s) =>
        new(X(s.At) - SiblingSize / 2, StripTop + 2, SiblingSize, SiblingSize);

    private SiblingClip? SiblingAt(Point p) =>
        _siblings.FirstOrDefault(s => { var r = SiblingRect(s); r.Inflate(3, 3); return r.Contains(p); });

    /// <summary>Blaues Symbol mit Strich durch den Filmstreifen: hier wurde ein anderer Clip gespeichert.</summary>
    private void DrawSiblings(DrawingContext dc)
    {
        foreach (var s in _siblings)
        {
            var r = SiblingRect(s);
            var cx = r.Left + r.Width / 2;
            dc.DrawLine(SiblingLinePen, new Point(cx, r.Bottom), new Point(cx, StripTop + StripHeight));
            dc.DrawRoundedRectangle(SiblingBrush, SiblingOutlinePen, r, 4, 4);
            // Kleines Kamera-/Clip-Symbol
            dc.DrawRectangle(null, SiblingIconPen, new Rect(r.Left + 3.5, r.Top + 5, 6.5, 6));
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(new Point(r.Left + 10.5, r.Top + 8), true, true);
                g.LineTo(new Point(r.Right - 3, r.Top + 5.5), true, false);
                g.LineTo(new Point(r.Right - 3, r.Top + 10.5), true, false);
            }

            tri.Freeze();
            dc.DrawGeometry(Brushes.White, null, tri);
        }
    }

    /// <summary>Ziehen des Abspielkopfs beginnt/endet (der Player pausiert dabei).</summary>
    public event EventHandler<bool>? ScrubbingChanged;

    public EditTimeline? Timeline
    {
        get => _timeline;
        set
        {
            if (_timeline != null)
            {
                _timeline.Changed -= OnTimelineChanged;
            }

            _timeline = value;
            CutMode = false;
            if (_timeline != null)
            {
                _timeline.Changed += OnTimelineChanged;
            }

            _zoom.Reset(_timeline?.Duration.TotalSeconds ?? 0);
            _waveCache.Clear();

            UpdateOverlayLanes();
            UpdateHeight();
            InvalidateVisual();
        }
    }

    /// <summary>In einer Spur wurde ein Bereich aufgezogen (Spur, Anfang, Ende).</summary>
    public event EventHandler<(int Track, TimeSpan Start, TimeSpan End)>? RangeSelected;

    /// <summary>Klick auf einen stummen Bereich einer Spur.</summary>
    public event EventHandler<(int Track, TimeSpan Time)>? MutedClicked;

    /// <summary>Klick auf eine leiser gemachte Stelle einer Spur.</summary>
    public event EventHandler<(int Track, TimeSpan Time)>? DuckClicked;

    /// <summary>Klick auf einen Plugin-Bereich einer Spur (Id).</summary>
    public event EventHandler<string>? EffectRangeClicked;

    /// <summary>Rechtsklick auf einen Plugin-Bereich einer Spur (Id).</summary>
    public event EventHandler<string>? EffectRangeMenuRequested;

    /// <summary>Klick auf einen rausgeschnittenen Teil.</summary>
    public event EventHandler<TimeSpan>? RemovedClicked;

    /// <summary>Lautstärke-Spitzen pro Spur (0..1) für die Wellenform.</summary>
    public IReadOnlyList<float[]?>? Peaks
    {
        get => _peaks;
        set
        {
            _peaks = value;
            _waveCache.Clear();
            InvalidateVisual();
        }
    }

    /// <summary>Farbe pro Spur für die Wellenform.</summary>
    public IReadOnlyList<Color>? TrackColors
    {
        get => _trackColors;
        set
        {
            _trackColors = value;
            _waveBrushes.Clear();
            InvalidateVisual();
        }
    }

    private IReadOnlyList<Color>? _trackColors;
    private readonly Dictionary<int, Brush> _waveBrushes = new();

    private Brush WaveBrushFor(int track)
    {
        if (_trackColors == null || track >= _trackColors.Count)
        {
            return WaveBrush;
        }

        if (!_waveBrushes.TryGetValue(track, out var brush))
        {
            brush = Frozen(new SolidColorBrush(_trackColors[track]));
            _waveBrushes[track] = brush;
        }

        return brush;
    }

    private int TrackCount => _timeline?.Tracks.Count ?? 0;

    public ImageSource? Filmstrip
    {
        get => _filmstrip;
        set
        {
            _filmstrip = value;
            _stripFrames = null;
            InvalidateVisual();
        }
    }

    public TimeSpan Position
    {
        get => _position;
        set
        {
            if (_position != value)
            {
                var previous = _position;
                _position = value;

                // Reingezoomt: läuft der Abspielkopf aus dem sichtbaren Teil raus, wird umgeblättert.
                if (_drag == DragMode.None && !_panning && !_thumbDrag && _zoom.Follow(previous.TotalSeconds, value.TotalSeconds))
                {
                    InvalidateVisual();
                }
                else
                {
                    RenderPlayhead();
                }
            }
        }
    }

    /// <summary>
    /// Zeichnen in zwei Ebenen: Alles außer dem Abspielkopf (Filmstreifen, Wellenformen, Balken) liegt in
    /// <see cref="_content"/> und wird als Bild zwischengespeichert. Beim Abspielen ändert sich nur der
    /// Abspielkopf (<see cref="_playhead"/>, ein paar Linien). Früher wurde 40-mal pro Sekunde alles neu
    /// gezeichnet, bei sehr breiten Fenstern (Ultrawide, maximiert) mit allen Wellenformen ruckelte dann das Video.
    /// </summary>
    protected override void OnRender(DrawingContext dc)
    {
        // Durchsichtige Fläche, damit Mausklicks überall ankommen
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        using (var content = _content.RenderOpen())
        {
            // Reingezoomt liegen Griffe, Rahmen, Schnitte und Balken weit außerhalb. Ohne diesen Rand würde das
            // zwischengespeicherte Bild so breit wie der ganze gezoomte Clip, und Windows verkleinert es dann auf
            // die größte erlaubte Bildbreite: alles unscharf (Kev, 27.12.2026). ClipToBounds reicht dafür nicht.
            content.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
            RenderContent(content);
            content.Pop();
        }

        RenderPlayhead();
        if (_cutMode)
        {
            RenderCut();
        }

        Rendered?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Neu gezeichnet (Zoom/Verschieben der Zeitleiste): z. B. Zoom-Karte an die Raute rücken.</summary>
    public event EventHandler? Rendered;

    protected override int VisualChildrenCount => 3;

    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => _content,
        1 => _playhead,
        _ => _cutLayer,
    };

    /// <summary>Nur den Abspielkopf neu zeichnen (läuft bei jedem Timer-Tick).</summary>
    private void RenderPlayhead()
    {
        using var dc = _playhead.RenderOpen();
        if (_timeline is not { } tl || tl.Duration <= TimeSpan.Zero || ActualWidth <= 0)
        {
            return;
        }

        // Abspielkopf: nur innerhalb des Filmstreifens, nicht darüber
        var px = X(_position);
        if (px < Pad - 1 || px > ActualWidth - Pad + 1)
        {
            return; // reingezoomt und gerade nicht im sichtbaren Teil
        }

        var lanesHeight = LanesHeight;
        var playheadBottom = lanesHeight > 0 ? LanesTop + lanesHeight - 4 : StripTop + StripHeight;
        dc.DrawLine(PlayheadPen, new Point(px, StripTop), new Point(px, StripTop + StripHeight));
        if (lanesHeight > 0)
        {
            dc.DrawLine(PlayheadPen, new Point(px, LanesTop), new Point(px, playheadBottom));
        }

        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(new Point(px - 6, StripTop), true, true);
            g.LineTo(new Point(px + 6, StripTop), true, false);
            g.LineTo(new Point(px, StripTop + 8), true, false);
        }

        head.Freeze();
        dc.DrawGeometry(PlayheadBrush, null, head);
        DrawDiscordSoundPosition(dc);
    }

    private void RenderContent(DrawingContext dc)
    {
        var width = ActualWidth;
        // strip = der sichtbare Teil (beim Zoomen nur ein Ausschnitt des Clips)
        var strip = new Rect(Pad, StripTop, Math.Max(0, width - 2 * Pad), StripHeight);
        dc.DrawRectangle(Background, null, new Rect(0, 0, width, ActualHeight));
        if (_timeline is not { } tl || tl.Duration <= TimeSpan.Zero || width <= 0)
        {
            return;
        }

        _zoom.Duration = tl.Duration.TotalSeconds;
        DrawFilmstrip(dc, tl, strip);

        var inTime = _drag == DragMode.In ? _dragValue : tl.In;
        var outTime = _drag == DragMode.Out ? _dragValue : tl.Out;
        var inX = X(inTime);
        var outX = X(outTime);

        // Weggeschnittener Anfang und Ende abdunkeln
        if (inX > strip.Left)
        {
            dc.DrawRectangle(OutsideBrush, null, new Rect(strip.Left, StripTop, inX - strip.Left, StripHeight));
        }

        if (outX < strip.Right)
        {
            dc.DrawRectangle(OutsideBrush, null, new Rect(outX, StripTop, strip.Right - outX, StripHeight));
        }

        // Entfernte Teile rot mit Kreuz
        foreach (var segment in tl.Segments.Where(s => s.Removed))
        {
            var start = Math.Max(X(segment.Start), inX);
            var end = Math.Min(X(segment.End), outX);
            if (end <= start)
            {
                continue;
            }

            var rect = new Rect(start, StripTop, end - start, StripHeight);
            dc.DrawRectangle(RemovedBrush, null, rect);
            dc.PushClip(new RectangleGeometry(rect));
            dc.DrawLine(RemovedPen, rect.TopLeft, rect.BottomRight);
            dc.DrawLine(RemovedPen, rect.BottomLeft, rect.TopRight);
            dc.Pop();
        }

        // Rahmen um den behaltenen Bereich
        dc.DrawLine(AccentPen, new Point(inX, StripTop + 1.5), new Point(outX, StripTop + 1.5));
        dc.DrawLine(AccentPen, new Point(inX, StripTop + StripHeight - 1.5), new Point(outX, StripTop + StripHeight - 1.5));

        foreach (var split in tl.VisibleSplits)
        {
            var x = X(split);
            if (x > inX && x < outX)
            {
                dc.DrawLine(SplitPen, new Point(x, StripTop), new Point(x, StripTop + StripHeight));
            }
        }

        foreach (var edge in tl.RemovedEdges)
        {
            var x = X(edge);
            if (x > inX && x < outX)
            {
                DrawEdgeGrip(dc, x, StripTop, StripHeight, RemovedGripBrush);
            }
        }

        DrawHandle(dc, inX, isIn: true);
        DrawHandle(dc, outX, isIn: false);
        DrawRuler(dc, tl.Duration, width);
        DrawTempo(dc, tl, strip);
        if (_showZoom)
        {
            DrawZoomLane(dc, tl, strip, inX, outX);
        }
        else if (_showObjects)
        {
            DrawObjectLanes(dc, tl, strip, inX, outX);
        }
        else
        {
            DrawLanes(dc, tl, strip, inX, outX);
        }

        if (_selTrack == StripSelection)
        {
            var a = X(Min(_selStart, _selEnd));
            var b = X(Max(_selStart, _selEnd));
            dc.DrawRectangle(SelectionBrush, SelectionPen, new Rect(a, StripTop, Math.Max(1, b - a), StripHeight));
            if (_showObjects)
            {
                dc.DrawRectangle(SelectionBrush, null, new Rect(a, LanesTop, Math.Max(1, b - a), LanesHeight - 4));
            }
        }
        else if (!_showObjects && _selTrack >= 0 && _selTrack < tl.Tracks.Count)
        {
            var a = X(Min(_selStart, _selEnd));
            var b = X(Max(_selStart, _selEnd));
            var sel = new Rect(a, LanesTop + _selTrack * LaneHeight, Math.Max(1, b - a), LaneHeight - 4);
            dc.DrawRectangle(SelectionBrush, SelectionPen, sel);
            // Oben im Filmstreifen andeuten, was das im Bild wäre
            dc.DrawRectangle(SelectionBrush, null, new Rect(a, StripTop, Math.Max(1, b - a), StripHeight));
        }

        DrawGifRange(dc, strip);
        DrawDiscordSound(dc, strip);
        DrawSiblings(dc);
        DrawZoomBar(dc, width);
    }

    /// <summary>
    /// Filmstreifen. Ohne Zoom das ganze Bild auf die Breite gezogen (wie immer). Reingezoomt würden die
    /// Vorschaubilder sonst extrem breit gezogen, deshalb wird jedes Bild in seinem Zeitabschnitt mehrmals
    /// in normaler Breite nebeneinander gezeichnet.
    /// </summary>
    private void DrawFilmstrip(DrawingContext dc, EditTimeline tl, Rect strip)
    {
        if (_filmstrip == null)
        {
            return;
        }

        if (!_zoom.IsZoomed || StripFrames() is not { Length: > 0 } frames)
        {
            var full = new Rect(X(TimeSpan.Zero), StripTop, X(tl.Duration) - X(TimeSpan.Zero), StripHeight);
            dc.PushClip(new RectangleGeometry(strip));
            dc.DrawImage(_filmstrip, full);
            dc.Pop();
            return;
        }

        var natural = StripHeight * frames[0].PixelWidth / Math.Max(1.0, frames[0].PixelHeight);
        var per = tl.Duration.TotalSeconds / frames.Length;
        dc.PushClip(new RectangleGeometry(strip));
        for (var i = 0; i < frames.Length; i++)
        {
            var x0 = X(TimeSpan.FromSeconds(i * per));
            var x1 = X(TimeSpan.FromSeconds((i + 1) * per));
            if (x1 < strip.Left || x0 > strip.Right)
            {
                continue;
            }

            var count = Math.Max(1, (int)Math.Round((x1 - x0) / natural));
            var w = (x1 - x0) / count;
            for (var k = 0; k < count; k++)
            {
                var left = x0 + k * w;
                if (left + w < strip.Left || left > strip.Right)
                {
                    continue;
                }

                dc.DrawImage(frames[i], new Rect(left, StripTop, w + 0.5, StripHeight));
            }
        }

        dc.Pop();
    }

    /// <summary>Die einzelnen Vorschaubilder aus dem Filmstreifen-Bild (einmal ausgeschnitten).</summary>
    private BitmapSource[]? StripFrames()
    {
        if (_stripFrames != null || _filmstrip is not BitmapSource bitmap)
        {
            return _stripFrames;
        }

        var count = FilmstripCache.Frames;
        var w = bitmap.PixelWidth / count;
        if (w < 1)
        {
            return null;
        }

        try
        {
            _stripFrames = Enumerable.Range(0, count)
                .Select(i =>
                {
                    var crop = new CroppedBitmap(bitmap, new Int32Rect(i * w, 0, w, bitmap.PixelHeight));
                    crop.Freeze();
                    return (BitmapSource)crop;
                })
                .ToArray();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            _stripFrames = Array.Empty<BitmapSource>();
        }

        return _stripFrames;
    }

    /// <summary>Reingezoomt: dünner Rollbalken über dem Filmstreifen und rechts oben, wie stark gezoomt ist.</summary>
    private void DrawZoomBar(DrawingContext dc, double width)
    {
        if (!_zoom.IsZoomed)
        {
            return;
        }

        var track = ThumbTrackRect(width);
        var radius = track.Height / 2;
        dc.DrawRoundedRectangle(ThumbTrackBrush, null, track, radius, radius);
        dc.DrawRoundedRectangle(ThumbBrush, null, ThumbRect(width), radius, radius);

        var text = new FormattedText(
            $"{_zoom.Zoom:0.#}×",
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Font,
            10,
            ZoomTextBrush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var box = new Rect(width - Pad - text.Width - 8, StripTop + StripHeight - text.Height - 4, text.Width + 6, text.Height + 1);
        dc.DrawRoundedRectangle(ZoomTextBackBrush, null, box, 3, 3);
        dc.DrawText(text, new Point(box.Left + 3, box.Top));
    }

    private Rect ThumbTrackRect(double width)
    {
        var ease = 1 - Math.Pow(1 - _thumbGrow, 3);
        var h = ThumbHeight + (ThumbHotHeight - ThumbHeight) * ease;
        return new Rect(Pad, ThumbBottom - h, Math.Max(1, width - 2 * Pad), h);
    }

    /// <summary>Liegt der Punkt (reingezoomt) auf dem Rollbalken bzw. in seiner Nähe?</summary>
    private bool OnThumbBar(Point point)
    {
        if (!_zoom.IsZoomed)
        {
            return false;
        }

        var track = ThumbTrackRect(ActualWidth);
        return point.Y < StripTop && point.X >= track.Left && point.X <= track.Right;
    }

    /// <summary>Rollbalken dicker machen, sobald die Maus oben in die Nähe kommt.</summary>
    private void UpdateThumbHot(Point point)
    {
        SetThumbHot(_zoom.IsZoomed && point.Y >= 0 && point.Y < StripTop
            && point.X >= Pad && point.X <= ActualWidth - Pad);
    }

    private void SetThumbHot(bool hot)
    {
        _thumbHot = hot;
        var target = _thumbHot || _thumbDrag ? 1.0 : 0.0;
        if (!_thumbAnimating && Math.Abs(target - _thumbGrow) > 1e-6)
        {
            _thumbAnimating = true;
            _thumbLastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += ThumbAnimate;
        }
    }

    /// <summary>Dicker/dünner werden in ~140 ms, Bild für Bild.</summary>
    private void ThumbAnimate(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        var dt = _thumbLastFrame == TimeSpan.Zero ? 1.0 / 60 : Math.Clamp((now - _thumbLastFrame).TotalSeconds, 0, 0.1);
        _thumbLastFrame = now;
        var target = _thumbHot || _thumbDrag ? 1.0 : 0.0;
        var step = dt / 0.14;
        _thumbGrow = target > _thumbGrow ? Math.Min(target, _thumbGrow + step) : Math.Max(target, _thumbGrow - step);
        InvalidateVisual();
        if (Math.Abs(_thumbGrow - target) < 1e-6)
        {
            _thumbAnimating = false;
            CompositionTarget.Rendering -= ThumbAnimate;
        }
    }

    private Rect ThumbRect(double width)
    {
        var track = ThumbTrackRect(width);
        var (start, length) = _zoom.Thumb;
        var w = Math.Max(16, track.Width * length);
        var left = track.Left + (track.Width - w) * (length >= 1 ? 0 : start / Math.Max(1e-9, 1 - length));
        return new Rect(left, track.Top, w, track.Height);
    }

    /// <summary>
    /// Strg + Mausrad = rein-/rauszoomen an der Stelle unter der Maus (wie in Audio-Programmen).
    /// Reingezoomt verschiebt das Mausrad ohne Strg (oder mit Shift) den Ausschnitt.
    /// </summary>
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (_timeline == null || ActualWidth <= 2 * Pad)
        {
            return;
        }

        var x = e.GetPosition(this).X - Pad;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (_zoom.ZoomWheel(x, Usable, e.Delta))
            {
                _waveCache.Clear();
                InvalidateVisual();
                RefreshDrag();
            }

            e.Handled = true;
            return;
        }

        if (_zoom.IsZoomed)
        {
            if (_zoom.ScrollBy(-e.Delta / 120.0 * _zoom.VisibleSeconds * 0.15))
            {
                InvalidateVisual();
                RefreshDrag();
            }

            e.Handled = true;
        }
    }

    /// <summary>Mittlere Maustaste gedrückt halten und ziehen = Ausschnitt verschieben.</summary>
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Middle || !_zoom.IsZoomed || _drag != DragMode.None)
        {
            return;
        }

        _panning = true;
        _panStartX = e.GetPosition(this).X;
        _panStartOffset = _zoom.Offset;
        Cursor = Cursors.ScrollWE;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == MouseButton.Middle && _panning)
        {
            StopPan();
            e.Handled = true;
        }
    }

    private void StopPan()
    {
        if (!_panning && !_thumbDrag)
        {
            return;
        }

        _panning = false;
        var wasThumbDrag = _thumbDrag;
        _thumbDrag = false;
        if (wasThumbDrag)
        {
            UpdateThumbHot(Mouse.GetPosition(this));
        }

        Cursor = null;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    private double Usable => Math.Max(1, ActualWidth - 2 * Pad);

    /// <summary>Beim Ziehen über den linken/rechten Rand hinaus mitscrollen, solange die Maus draußen ist.</summary>
    private double Overshoot(double x) =>
        x < Pad ? x - Pad : x > ActualWidth - Pad ? x - (ActualWidth - Pad) : 0;

    private void AutoScrollTick()
    {
        if (_drag == DragMode.None || !_zoom.IsZoomed)
        {
            _autoScroll.Stop();
            return;
        }

        if (_zoom.AutoScroll(Overshoot(_lastDragX), Usable))
        {
            _waveCache.Clear();
            InvalidateVisual();
            DragTo(_lastDragX);
        }
        else
        {
            _autoScroll.Stop();
        }
    }

    /// <summary>Nach Zoom/Scrollen während eines Ziehens: Wert an der Mausposition neu berechnen.</summary>
    private void RefreshDrag()
    {
        if (_drag != DragMode.None && IsMouseCaptured)
        {
            _lastDragX = Mouse.GetPosition(this).X;
            DragTo(_lastDragX);
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_timeline == null)
        {
            return;
        }

        var point = e.GetPosition(this);
        if (OnThumbBar(point))
        {
            // Rollbalken: am Griff ziehen, daneben klicken = dorthin springen
            var thumb = ThumbRect(ActualWidth);
            if (!thumb.Contains(new Point(point.X, thumb.Top + 1)))
            {
                var rail = ThumbTrackRect(ActualWidth);
                var ratio = Math.Clamp((point.X - rail.Left) / rail.Width, 0, 1);
                _zoom.CenterOn(ratio * _zoom.Duration);
                InvalidateVisual();
                thumb = ThumbRect(ActualWidth);
            }

            _thumbDrag = true;
            _thumbGrab = point.X - thumb.Left;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        if (_cutMode)
        {
            CutMouseDown(point);
            e.Handled = true;
            return;
        }

        if (SiblingAt(point) is { } sibling)
        {
            SiblingClicked?.Invoke(this, sibling);
            e.Handled = true;
            return;
        }

        var x = point.X;
        _downX = x;
        _moved = false;
        ClearSelection();

        // Zoom wird bearbeitet und es wird woanders hingeklickt (Filmstreifen, Griffe …): Bearbeitung beenden.
        if (_showZoom && _selectedZoom != null && point.Y < LanesTop)
        {
            ZoomPressed?.Invoke(this, null);
        }

        if (_showZoom && point.Y >= LanesTop && ZoomMouseDown(point, e))
        {
            return;
        }

        if (_showObjects && point.Y >= LanesTop)
        {
            if (OverlayBarAt(point) is { } bar)
            {
                OverlayPressed?.Invoke(this, bar.Id);
                if (_timeline.FindOverlay(bar.Id) is { } item)
                {
                    _drag = bar.Edge < 0 ? DragMode.OverlayStart : bar.Edge > 0 ? DragMode.OverlayEnd : DragMode.OverlayMove;
                    _dragOverlay = item.Id;
                    _dragOverlayStart = item.Start;
                    _dragOverlayEnd = item.End;
                    _dragOverlayOffset = item.SoundOffset;
                    _dragOverlayLength = item.WishLength ?? item.End - item.Start;
                    _dragOverlayFull = SoundTiming.IsFull(item, _timeline.Speeds, _timeline.Duration.TotalSeconds);
                    _dragDownTime = TimeAt(x);
                    _timeline.BeginChange();
                    CaptureMouse();
                    ScrubbingChanged?.Invoke(this, true);
                    e.Handled = true;
                    return;
                }
            }
            else
            {
                OverlayPressed?.Invoke(this, null);
            }
        }

        if (GifMouseDown(point) || DiscordSoundMouseDown(point))
        {
            CaptureMouse();
            ScrubbingChanged?.Invoke(this, true);
            e.Handled = true;
            return;
        }

        if (InTempoBand(point.Y) && SpeedEdgeAt(x) is { } speedEdge)
        {
            // Rand einer Tempo-Stelle ziehen
            _drag = DragMode.SpeedEdge;
            _dragSpeedIndex = speedEdge.Index;
            _dragSpeedStart = speedEdge.Start;
            _timeline.BeginChange();
            CaptureMouse();
            ScrubbingChanged?.Invoke(this, true);
            e.Handled = true;
            return;
        }

        if (InTempoBand(point.Y) && _timeline.SpeedRangeIndexAt(TimeAt(x)) is var speedIndex and >= 0)
        {
            // Ganze Tempo-Stelle mit links verschieben (Menü gibt es per Rechtsklick).
            _drag = DragMode.SpeedMove;
            _dragSpeedIndex = speedIndex;
            _dragSpeedGrab = TimeAt(x) - _timeline.Speeds[speedIndex].Range.Start;
            _timeline.BeginChange();
            CaptureMouse();
            ScrubbingChanged?.Invoke(this, true);
            e.Handled = true;
            return;
        }

        var lane = LaneAt(point.Y);
        if (lane is { } blockTrack && (Keyboard.Modifiers & ModifierKeys.Alt) != 0 && StartBlockMove(blockTrack, TimeAt(x)))
        {
            // Alt + ziehen: ganze Stelle verschieben
        }
        else if (lane is { } track && MutedEdgeAt(track, x) is { } edge)
        {
            // Rand eines stummen Bereichs ziehen
            _drag = DragMode.MutedEdge;
            _dragTrack = track;
            _dragRange = edge.Range;
            _dragStart = edge.Start;
            _timeline.BeginChange();
        }
        else if (lane is { } duckTrack && DuckEdgeAt(duckTrack, x) is { } duckEdge)
        {
            // Rand einer leiser gemachten Stelle ziehen
            _drag = DragMode.DuckEdge;
            _dragTrack = duckTrack;
            _dragRange = duckEdge.Range;
            _dragStart = duckEdge.Start;
            _timeline.BeginChange();
        }
        else if (lane is { } fxTrack && FxEdgeAt(fxTrack, x) is { } fxEdge)
        {
            // Rand eines Plugin-Bereichs ziehen
            _drag = DragMode.FxEdge;
            _dragTrack = fxTrack;
            _dragFxId = fxEdge.Id;
            _dragStart = fxEdge.Start;
            _timeline.BeginChange();
        }
        else if (RemovedEdgeAt(x) is { } split)
        {
            // Rand eines rausgeschnittenen Teils ziehen (in Spur oder oben)
            _drag = DragMode.SplitEdge;
            _dragValue = split;
            _timeline.BeginChange();
        }
        else if (lane is { } selectTrack)
        {
            // In einer Spur ziehen = Bereich auswählen
            _drag = DragMode.LaneSelect;
            _selTrack = selectTrack;
            _selStart = _selEnd = TimeAt(x);
            CaptureMouse();
            e.Handled = true;
            return;
        }
        else
        {
            _drag = HitTest(x);
            _dragValue = TimeAt(x);
            if (_drag == DragMode.In)
            {
                _dragValue = _timeline.In;
            }
            else if (_drag == DragMode.Out)
            {
                _dragValue = _timeline.Out;
            }
        }

        CaptureMouse();
        ScrubbingChanged?.Invoke(this, true);
        if (_drag == DragMode.Playhead)
        {
            SeekRequested?.Invoke(this, _dragValue);
        }

        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_timeline == null)
        {
            return;
        }

        var point = e.GetPosition(this);
        var x = point.X;
        if (_panning)
        {
            if (_zoom.ScrollTo(_panStartOffset - (x - _panStartX) / Usable * _zoom.VisibleSeconds))
            {
                InvalidateVisual();
            }

            return;
        }

        if (_thumbDrag)
        {
            var track = ThumbTrackRect(ActualWidth);
            var thumb = ThumbRect(ActualWidth);
            var free = Math.Max(1, track.Width - thumb.Width);
            var ratio = Math.Clamp((x - _thumbGrab - track.Left) / free, 0, 1);
            if (_zoom.ScrollTo(ratio * (_zoom.Duration - _zoom.VisibleSeconds)))
            {
                InvalidateVisual();
            }

            return;
        }

        if (_drag == DragMode.None && !_panning)
        {
            UpdateThumbHot(point);
        }

        if (_drag == DragMode.None && OnThumbBar(point))
        {
            Cursor = Cursors.Hand;
            return;
        }

        if (_cutMode && _drag == DragMode.None)
        {
            CutHover(point);
            return;
        }

        if (_drag == DragMode.None && SiblingAt(point) is { } sibling)
        {
            Cursor = Cursors.Hand;
            var tip = Tr($"Hier hast du auch geclippt: {sibling.Clip.Name} ({sibling.SavedAt:HH:mm:ss})\nKlick öffnet diesen Clip an derselben Stelle",
                $"You also clipped here: {sibling.Clip.Name} ({sibling.SavedAt:HH:mm:ss})\nClick opens that clip at the same point");
            if (!Equals(ToolTip, tip))
            {
                ToolTip = tip;
            }

            return;
        }

        if (ToolTip != null)
        {
            ToolTip = null;
        }

        if (_drag == DragMode.None)
        {
            Cursor = HoverCursor(point);
            UpdateZoomHover(point);
            if (_showObjects)
            {
                var hover = point.Y >= LanesTop ? OverlayBarAt(point)?.Id : null;
                if (hover != _hoverOverlay)
                {
                    HoverOverlay = hover;
                    OverlayHovered?.Invoke(this, hover);
                }
            }

            return;
        }

        if (Math.Abs(x - _downX) >= 3)
        {
            _moved = true;
        }

        _lastDragX = x;
        if (_zoom.IsZoomed && Overshoot(x) != 0 && !_autoScroll.IsEnabled)
        {
            _autoScroll.Start();
        }

        DragTo(x);
    }

    /// <summary>Ziehen an Stelle x fortsetzen (auch vom Mitscrollen am Rand aufgerufen).</summary>
    private void DragTo(double x)
    {
        if (_timeline == null || _drag == DragMode.None)
        {
            return;
        }

        var t = TimeAt(x);
        switch (_drag)
        {
            case DragMode.Playhead:
                SeekRequested?.Invoke(this, t);
                return;

            case DragMode.Cut:
                CutDragTo(x);
                return;

            case DragMode.ZoomMove:
                ZoomDragTo(t);
                return;

            case DragMode.TrackRange:
                TrackDragTo(t);
                return;

            case DragMode.GifRange:
                GifDragTo(t);
                return;

            case DragMode.DiscordSound:
                DiscordSoundDragTo(t);
                return;

            case DragMode.LaneSelect:
            case DragMode.StripSelect:
                _selEnd = t;
                InvalidateVisual();
                return;

            case DragMode.OverlayMove:
            case DragMode.OverlayStart:
            case DragMode.OverlayEnd:
                MoveOverlayBar(t);
                return;

            case DragMode.SplitEdge:
                if (_timeline.MoveSplit(_dragValue, t, recordUndo: false) is { } moved)
                {
                    _dragValue = moved;
                    SeekRequested?.Invoke(this, moved);
                }

                return;

            case DragMode.MutedEdge:
                if (_timeline.MoveMutedEdge(_dragTrack, _dragRange, _dragStart, t, recordUndo: false) is { } edge)
                {
                    // Nach dem Zusammenlegen kann sich die Nummer des Bereichs ändern.
                    var muted = _timeline.Tracks[_dragTrack].Muted;
                    for (var i = 0; i < muted.Count; i++)
                    {
                        if ((_dragStart ? muted[i].Start : muted[i].End) == edge)
                        {
                            _dragRange = i;
                            break;
                        }
                    }

                    SeekRequested?.Invoke(this, edge);
                }

                return;

            case DragMode.SpeedMove:
                if (_timeline.MoveSpeedRange(_dragSpeedIndex, t - _dragSpeedGrab, recordUndo: false) is { } moveStart)
                {
                    SeekRequested?.Invoke(this, moveStart);
                }

                return;

            case DragMode.SpeedEdge:
                if (_timeline.MoveSpeedEdge(_dragSpeedIndex, _dragSpeedStart, t, recordUndo: false) is { } speedEdge)
                {
                    SeekRequested?.Invoke(this, speedEdge);
                }

                return;

            case DragMode.BlockMove:
                var newStart = t - _blockGrab;
                var blockStart = _blockKind switch
                {
                    0 => _timeline.MoveMutedRange(_dragTrack, _blockMuted, _dragRange, newStart, recordUndo: false),
                    1 => _timeline.MoveDuckRange(_dragTrack, _blockDucks, _dragRange, newStart, recordUndo: false),
                    _ => _dragFxId != null ? _timeline.MoveEffectRange(_dragFxId, newStart, recordUndo: false) : null,
                };
                if (blockStart is { } movedStart)
                {
                    SeekRequested?.Invoke(this, movedStart);
                }

                return;

            case DragMode.FxEdge:
                if (_dragFxId != null && _timeline.MoveEffectRangeEdge(_dragFxId, _dragStart, t, recordUndo: false) is { } fxEdge)
                {
                    SeekRequested?.Invoke(this, fxEdge);
                }

                return;

            case DragMode.DuckEdge:
                if (_timeline.MoveDuckEdge(_dragTrack, _dragRange, _dragStart, t, recordUndo: false) is { } duckEdge)
                {
                    var ducked = _timeline.Tracks[_dragTrack].Ducked;
                    for (var i = 0; i < ducked.Count; i++)
                    {
                        if ((_dragStart ? ducked[i].Range.Start : ducked[i].Range.End) == duckEdge)
                        {
                            _dragRange = i;
                            break;
                        }
                    }

                    SeekRequested?.Invoke(this, duckEdge);
                }

                return;
        }

        // Anfang/Ende beim Ziehen nur in der Vorschau verschieben, übernommen wird beim Loslassen
        // (sonst landet jeder Pixel einzeln im Rückgängig-Verlauf).
        _dragValue = _drag == DragMode.In
            ? Min(t, _timeline.Out - EditTimeline.MinSegment)
            : Max(t, _timeline.In + EditTimeline.MinSegment);
        SeekRequested?.Invoke(this, _dragValue);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_thumbDrag)
        {
            StopPan();
            e.Handled = true;
            return;
        }

        FinishDrag(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_cutMode && _drag == DragMode.None)
        {
            _cutX = null;
            RenderCut();
        }

        if (!_thumbDrag)
        {
            SetThumbHot(false);
        }

        if (_hoverOverlay != null && _drag == DragMode.None)
        {
            HoverOverlay = null;
            OverlayHovered?.Invoke(this, null);
        }
    }

    /// <summary>Rechtsklick gedrückt halten und ziehen (Filmstreifen oder Objekt-Reihen): Bereich markieren.</summary>
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (_cutMode)
        {
            CutMode = false;
            e.Handled = true;
            return;
        }

        var point = e.GetPosition(this);
        if (_timeline != null && _drag == DragMode.None && _showZoom && point.Y >= LanesTop)
        {
            if (ZoomKeyAt(point) is { } zoomKey)
            {
                ZoomMenuRequested?.Invoke(this, zoomKey.Id);
            }
            else
            {
                ZoomAddRequested?.Invoke(this, TimeAt(point.X));
            }

            e.Handled = true;
            return;
        }

        // Rechtsklick auf einen Plugin-Bereich in einer Spur: Menü.
        if (_timeline != null && _drag == DragMode.None && LaneAt(point.Y) is { } fxLane
            && FxRangeAt(fxLane, TimeAt(point.X)) is { } fxHit)
        {
            EffectRangeMenuRequested?.Invoke(this, fxHit.Id);
            e.Handled = true;
            return;
        }

        if (_timeline == null || _drag != DragMode.None || (point.Y >= LanesTop && !_showObjects))
        {
            return;
        }

        if (_showObjects && point.Y >= LanesTop && OverlayBarAt(point) is { } bar)
        {
            OverlayMenuRequested?.Invoke(this, bar.Id);
            e.Handled = true;
            return;
        }

        // Rechtsklick auf eine Tempo-Stelle: Menü ändern/löschen.
        if (InTempoBand(point.Y) && _timeline.SpeedRangeIndexAt(TimeAt(point.X)) >= 0)
        {
            SpeedClicked?.Invoke(this, TimeAt(point.X));
            e.Handled = true;
            return;
        }

        _downX = point.X;
        _moved = false;
        _drag = DragMode.StripSelect;
        _selTrack = StripSelection;
        _selStart = _selEnd = TimeAt(point.X);
        CaptureMouse();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (_drag == DragMode.StripSelect)
        {
            FinishDrag(e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _panning = false;
        _thumbDrag = false;
        SetThumbHot(_thumbHot && IsMouseOver);
        _autoScroll.Stop();
        FinishDrag(null);
    }

    /// <summary>Entfernt die markierte Auswahl (nachdem das Menü dazu zu ist).</summary>
    public void ClearSelection()
    {
        // Schließt sich das alte Menü erst, während schon neu gezogen wird, die neue Auswahl behalten.
        if (_selTrack != -1 && _drag != DragMode.LaneSelect && _drag != DragMode.StripSelect)
        {
            _selTrack = -1;
            InvalidateVisual();
        }
    }

    private void FinishDrag(Point? up)
    {
        var mode = _drag;
        if (mode == DragMode.None)
        {
            return;
        }

        _drag = DragMode.None;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        var t = up is { } p ? TimeAt(p.X) : _selEnd;
        switch (mode)
        {
            case DragMode.Cut:
                FinishCut(up);
                return;
            case DragMode.In:
                _timeline?.SetIn(_dragValue);
                break;
            case DragMode.Out:
                _timeline?.SetOut(_dragValue);
                break;
            case DragMode.SpeedEdge:
            case DragMode.SpeedMove:
                if (!_moved)
                {
                    // Nur angeklickt: leeren Rückgängig-Schritt wieder weg, Abspielkopf dorthin.
                    _timeline?.Undo();
                    SeekRequested?.Invoke(this, t);
                }

                _dragSpeedIndex = -1;
                break;
            case DragMode.BlockMove:
                if (!_moved)
                {
                    _timeline?.Undo();
                }

                _dragFxId = null;
                break;
            case DragMode.FxEdge:
                if (!_moved)
                {
                    _timeline?.Undo();
                    if (_dragFxId != null)
                    {
                        EffectRangeClicked?.Invoke(this, _dragFxId);
                    }
                }

                _dragFxId = null;
                break;
            case DragMode.SplitEdge:
            case DragMode.MutedEdge:
            case DragMode.DuckEdge:
                if (!_moved)
                {
                    // Nur geklickt, nichts verschoben: den leeren Rückgängig-Schritt wieder weg.
                    _timeline?.Undo();
                    if (mode == DragMode.MutedEdge)
                    {
                        MutedClicked?.Invoke(this, (_dragTrack, t));
                    }
                    else if (mode == DragMode.DuckEdge)
                    {
                        DuckClicked?.Invoke(this, (_dragTrack, t));
                    }
                    else if (_timeline?.SegmentAt(t) is { Removed: true })
                    {
                        RemovedClicked?.Invoke(this, t);
                    }
                }

                break;
            case DragMode.StripSelect:
                if (_moved && up != null && (_selEnd - _selStart).Duration() >= EditTimeline.MinSegment)
                {
                    InvalidateVisual();
                    StripRangeSelected?.Invoke(this, (Min(_selStart, _selEnd), Max(_selStart, _selEnd)));
                    return; // Auswahl bleibt sichtbar, bis das Menü zu ist.
                }

                ClearSelection();
                return;

            case DragMode.ZoomMove:
                FinishZoomDrag();
                break;

            case DragMode.OverlayMove:
            case DragMode.OverlayStart:
            case DragMode.OverlayEnd:
                if (!_moved)
                {
                    // Nur angeklickt: leeren Rückgängig-Schritt wieder weg.
                    _timeline?.Undo();
                }

                _dragOverlay = null;
                _snapLine = null;
                InvalidateVisual();
                break;

            case DragMode.GifRange:
            case DragMode.DiscordSound:
                if (_moved)
                {
                    break;
                }

                // Nur geklickt: wie sonst im Filmstreifen (hinspringen, auf Rausgeschnittenem das Menü)
                SeekRequested?.Invoke(this, t);
                goto case DragMode.Playhead;

            case DragMode.Playhead:
                if (!_moved && up != null && _timeline?.SegmentAt(t) is { Removed: true })
                {
                    RemovedClicked?.Invoke(this, t);
                }

                break;
            case DragMode.LaneSelect:
                var track = _selTrack;
                if (track < 0 || track >= TrackCount)
                {
                    ClearSelection();
                    return;
                }

                if (_moved && up != null && (_selEnd - _selStart).Duration() >= EditTimeline.MinSegment)
                {
                    InvalidateVisual();
                    RangeSelected?.Invoke(this, (track, Min(_selStart, _selEnd), Max(_selStart, _selEnd)));
                    return; // Auswahl bleibt sichtbar, bis das Menü zu ist.
                }

                ClearSelection();
                if (up == null)
                {
                    return;
                }

                // Nur geklickt: auf stummem Bereich → Menü, auf entferntem Teil → Menü, sonst springen.
                if (_timeline?.MutedRangeIndexAt(track, t) >= 0)
                {
                    MutedClicked?.Invoke(this, (track, t));
                }
                else if (_timeline?.DuckRangeIndexAt(track, t) >= 0)
                {
                    DuckClicked?.Invoke(this, (track, t));
                }
                else if (FxRangeAt(track, t) is { } fxRange)
                {
                    EffectRangeClicked?.Invoke(this, fxRange.Id);
                }
                else if (_timeline?.SegmentAt(t) is { Removed: true })
                {
                    RemovedClicked?.Invoke(this, t);
                }
                else
                {
                    SeekRequested?.Invoke(this, t);
                }

                return;
        }

        if (mode != DragMode.LaneSelect)
        {
            ScrubbingChanged?.Invoke(this, false);
        }

        InvalidateVisual();
    }

    private Cursor HoverCursor(Point point)
    {
        if (_showZoom && point.Y >= LanesTop)
        {
            var part = TrackPartAt(point);
            if (part != null && (ZoomKeyAt(point) == null || point.Y >= LanesTop + TrackHandleTop))
            {
                return part == 0 ? Cursors.SizeAll : Cursors.SizeWE;
            }

            return ZoomKeyAt(point) != null ? Cursors.SizeWE : Cursors.Hand;
        }

        if (_showObjects && point.Y >= LanesTop)
        {
            return OverlayBarAt(point) is { } bar ? (bar.Edge != 0 ? Cursors.SizeWE : Cursors.SizeAll) : Cursors.Hand;
        }

        if ((GifPartAt(point) ?? DiscordSoundPartAt(point)) is { } gifPart)
        {
            return gifPart == 0 ? Cursors.SizeAll : Cursors.SizeWE;
        }

        if (InTempoBand(point.Y) && _timeline != null)
        {
            if (SpeedEdgeAt(point.X) != null)
            {
                return Cursors.SizeWE;
            }

            if (_timeline.SpeedRangeIndexAt(TimeAt(point.X)) >= 0)
            {
                return Cursors.SizeAll;
            }
        }

        var lane = LaneAt(point.Y);
        if (lane is { } altTrack && (Keyboard.Modifiers & ModifierKeys.Alt) != 0 && _timeline is { } altTl
            && (altTl.MutedRangeIndexAt(altTrack, TimeAt(point.X)) >= 0 || altTl.DuckRangeIndexAt(altTrack, TimeAt(point.X)) >= 0
                || FxRangeAt(altTrack, TimeAt(point.X)) != null))
        {
            return Cursors.SizeAll;
        }

        if ((lane is { } track && (MutedEdgeAt(track, point.X) != null || DuckEdgeAt(track, point.X) != null || FxEdgeAt(track, point.X) != null)) || RemovedEdgeAt(point.X) != null)
        {
            return Cursors.SizeWE;
        }

        if (lane != null)
        {
            return Cursors.IBeam;
        }

        return HitTest(point.X) == DragMode.Playhead ? Cursors.Hand : Cursors.SizeWE;
    }

    private static bool InTempoBand(double y) => y >= TempoTop && y < TempoTop + TempoHeight;

    /// <summary>Rand einer Tempo-Stelle unter x (Nummer, Anfang/Ende).</summary>
    private (int Index, bool Start)? SpeedEdgeAt(double x)
    {
        if (_timeline is not { } tl)
        {
            return null;
        }

        var speeds = tl.Speeds;
        for (var i = 0; i < speeds.Count; i++)
        {
            if (Math.Abs(X(speeds[i].Range.Start) - x) <= EdgeGrab)
            {
                return (i, true);
            }

            if (Math.Abs(X(speeds[i].Range.End) - x) <= EdgeGrab)
            {
                return (i, false);
            }
        }

        return null;
    }

    /// <summary>
    /// Tempo-Stellen: farbiges Band (türkis = Zeitlupe, pink = Zeitraffer) unter dem Filmstreifen, an den
    /// Übergängen blasser, in der Mitte das Tempo als Text. Im Filmstreifen ein dünner Strich in derselben Farbe.
    /// </summary>
    private void DrawTempo(DrawingContext dc, EditTimeline tl, Rect strip)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var speed in tl.Speeds)
        {
            var a = X(speed.Range.Start);
            var b = X(speed.Range.End);
            if (b < strip.Left || a > strip.Right)
            {
                continue;
            }

            var left = Math.Max(a, strip.Left);
            var right = Math.Min(b, strip.Right);
            if (right - left < 1)
            {
                continue;
            }

            var color = speed.IsSlow ? SlowColor : FastColor;
            var band = new Rect(left, TempoTop, right - left, TempoHeight);

            // Verlauf: blass am Rand, kräftig wo das volle Tempo erreicht ist.
            var (rampIn, rampOut) = speed.Ramps;
            var width = Math.Max(1, b - a);
            var inStop = Math.Clamp((X(speed.Range.Start + TimeSpan.FromSeconds(rampIn)) - a) / width, 0, 1);
            var outStop = Math.Clamp((X(speed.Range.End - TimeSpan.FromSeconds(rampOut)) - a) / width, 0, 1);
            var weak = Color.FromArgb(0x40, color.R, color.G, color.B);
            var strong = Color.FromArgb(0xB0, color.R, color.G, color.B);
            // Verlauf auf den ganzen Bereich bezogen, auch wenn reingezoomt nur ein Teil sichtbar ist.
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(a, 0),
                EndPoint = new Point(a + width, 0),
                MappingMode = BrushMappingMode.Absolute,
                GradientStops =
                {
                    new GradientStop(weak, 0),
                    new GradientStop(strong, inStop),
                    new GradientStop(strong, outStop),
                    new GradientStop(weak, 1),
                },
            };

            brush.Freeze();
            dc.DrawRoundedRectangle(brush, null, band, 3, 3);

            var line = new Pen(new SolidColorBrush(color), 2);
            line.Freeze();
            dc.DrawLine(line, new Point(left, StripTop + StripHeight - 1), new Point(right, StripTop + StripHeight - 1));

            var text = new FormattedText(
                SpeedRange.Format(speed.Speed),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(Font.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                11,
                TempoTextBrush,
                dpi);
            if (text.Width + 6 < band.Width)
            {
                dc.DrawText(text, new Point(band.Left + (band.Width - text.Width) / 2, band.Top + (band.Height - text.Height) / 2));
            }

            var grip = new SolidColorBrush(color);
            grip.Freeze();
            if (a >= strip.Left)
            {
                DrawEdgeGrip(dc, a, TempoTop, TempoHeight, grip);
            }

            if (b <= strip.Right)
            {
                DrawEdgeGrip(dc, b, TempoTop, TempoHeight, grip);
            }
        }
    }

    /// <summary>Stelle unter t für Alt + ziehen suchen und das Verschieben starten (oben liegende Stelle zuerst).</summary>
    private bool StartBlockMove(int track, TimeSpan t)
    {
        if (_timeline is not { } tl || track >= tl.Tracks.Count)
        {
            return false;
        }

        var edit = tl.Tracks[track];
        if (edit.Enabled && tl.MutedRangeIndexAt(track, t) is var mi and >= 0)
        {
            _blockKind = 0;
            _dragRange = mi;
            _blockMuted = edit.Muted.ToList();
            _blockGrab = t - edit.Muted[mi].Start;
        }
        else if (edit.Enabled && tl.DuckRangeIndexAt(track, t) is var di and >= 0)
        {
            _blockKind = 1;
            _dragRange = di;
            _blockDucks = edit.Ducked.ToList();
            _blockGrab = t - edit.Ducked[di].Range.Start;
        }
        else if (FxRangeAt(track, t) is { } fx)
        {
            _blockKind = 2;
            _dragFxId = fx.Id;
            _blockGrab = t - TimeSpan.FromSeconds(fx.Start);
        }
        else
        {
            return false;
        }

        _drag = DragMode.BlockMove;
        _dragTrack = track;
        tl.BeginChange();
        return true;
    }

    private EffectRange? FxRangeAt(int track, TimeSpan t) => _showEffectRanges ? _timeline?.EffectRangeAt(track, t) : null;

    /// <summary>Rand eines Plugin-Bereichs in einer Spur unter x (Id, Anfang/Ende).</summary>
    private (string Id, bool Start)? FxEdgeAt(int track, double x)
    {
        if (!_showEffectRanges || _timeline is not { } tl || track >= tl.Tracks.Count)
        {
            return null;
        }

        foreach (var range in tl.EffectRangesOf(track))
        {
            if (Math.Abs(x - X(TimeSpan.FromSeconds(range.Start))) <= EdgeGrab)
            {
                return (range.Id, true);
            }

            if (Math.Abs(x - X(TimeSpan.FromSeconds(range.End))) <= EdgeGrab)
            {
                return (range.Id, false);
            }
        }

        return null;
    }

    /// <summary>Plugin-Bereich: grün getönt, Strich oben, Namen der Plugins, Griffe an den Rändern.</summary>
    private void DrawEffectRange(DrawingContext dc, EditTimeline tl, EffectRange range, Rect lane, Rect strip)
    {
        var startX = X(TimeSpan.FromSeconds(range.Start));
        var endX = X(TimeSpan.FromSeconds(range.End));
        var left = Math.Max(startX, strip.Left);
        var right = Math.Min(endX, strip.Right);
        if (right <= left)
        {
            return;
        }

        dc.DrawRectangle(FxRangeBrush, null, new Rect(left, lane.Top, right - left, lane.Height));
        dc.DrawRectangle(FxRangeLineBrush, null, new Rect(left, lane.Top, right - left, 3));

        if (right - left > 30)
        {
            var names = tl.EffectsFor(range.Track, range.Id).Select(e => e.Enabled ? e.Name : e.Name + Tr(" (aus)", " (off)")).ToList();
            var text = new FormattedText(
                "FX" + (names.Count > 0 ? " · " + string.Join(", ", names) : string.Empty),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                Font,
                10,
                FxRangeTextBrush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, right - left - 10),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            dc.DrawText(text, new Point(left + 6, lane.Top + 5));
        }

        if (startX >= strip.Left)
        {
            DrawEdgeGrip(dc, startX, lane.Top, lane.Height, FxRangeLineBrush);
        }

        if (endX <= strip.Right)
        {
            DrawEdgeGrip(dc, endX, lane.Top, lane.Height, FxRangeLineBrush);
        }
    }

    /// <summary>Rand einer leiser gemachten Stelle in einer Spur unter x (Bereich-Nummer, Anfang/Ende).</summary>
    private (int Range, bool Start)? DuckEdgeAt(int track, double x)
    {
        if (_timeline is not { } tl || track >= tl.Tracks.Count || !tl.Tracks[track].Enabled)
        {
            return null;
        }

        var ducked = tl.Tracks[track].Ducked;
        for (var i = 0; i < ducked.Count; i++)
        {
            if (Math.Abs(x - X(ducked[i].Range.Start)) <= EdgeGrab)
            {
                return (i, true);
            }

            if (Math.Abs(x - X(ducked[i].Range.End)) <= EdgeGrab)
            {
                return (i, false);
            }
        }

        return null;
    }

    /// <summary>Rand eines stummen Bereichs in einer Spur unter x (Bereich-Nummer, Anfang/Ende).</summary>
    private (int Range, bool Start)? MutedEdgeAt(int track, double x)
    {
        if (_timeline is not { } tl || track >= tl.Tracks.Count || !tl.Tracks[track].Enabled)
        {
            return null;
        }

        var muted = tl.Tracks[track].Muted;
        for (var i = 0; i < muted.Count; i++)
        {
            if (Math.Abs(x - X(muted[i].Start)) <= EdgeGrab)
            {
                return (i, true);
            }

            if (Math.Abs(x - X(muted[i].End)) <= EdgeGrab)
            {
                return (i, false);
            }
        }

        return null;
    }

    /// <summary>Schnittpunkt am Rand eines rausgeschnittenen Teils unter x.</summary>
    private TimeSpan? RemovedEdgeAt(double x)
    {
        if (_timeline is not { } tl)
        {
            return null;
        }

        foreach (var edge in tl.RemovedEdges)
        {
            if (Math.Abs(x - X(edge)) <= EdgeGrab)
            {
                return edge;
            }
        }

        return null;
    }

    private DragMode HitTest(double x)
    {
        if (_timeline == null)
        {
            return DragMode.None;
        }

        var inDist = Math.Abs(x - (X(_timeline.In) - HandleWidth / 2));
        var outDist = Math.Abs(x - (X(_timeline.Out) + HandleWidth / 2));
        if (Math.Min(inDist, outDist) > GrabDistance)
        {
            return DragMode.Playhead;
        }

        return inDist <= outDist ? DragMode.In : DragMode.Out;
    }

    private void DrawHandle(DrawingContext dc, double x, bool isIn)
    {
        // Griffe liegen außen am behaltenen Bereich, damit der Abspielkopf am Anfang
        // innerhalb des gelben Rahmens steht und nicht unter dem Griff.
        var left = isIn ? x - HandleWidth : x;
        dc.DrawRoundedRectangle(AccentBrush, null, new Rect(left, StripTop, HandleWidth, StripHeight), 3, 3);
        var mid = left + HandleWidth / 2;
        var grip = new Pen(new SolidColorBrush(Color.FromRgb(0x40, 0x30, 0x00)), 1.5);
        dc.DrawLine(grip, new Point(mid - 1.5, StripTop + 24), new Point(mid - 1.5, StripTop + StripHeight - 24));
        dc.DrawLine(grip, new Point(mid + 1.5, StripTop + 24), new Point(mid + 1.5, StripTop + StripHeight - 24));
    }

    private void DrawRuler(DrawingContext dc, TimeSpan duration, double width)
    {
        // Abstand der Markierungen so wählen, dass ca. alle 80 Pixel eine Zahl steht.
        // Reingezoomt zählt nur der sichtbare Teil, dann auch Zehntelsekunden.
        var seconds = duration.TotalSeconds;
        double[] steps = { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600 };
        var usable = Math.Max(1, width - 2 * Pad);
        var visible = _zoom.VisibleSeconds > 0 ? _zoom.VisibleSeconds : seconds;
        var step = steps.FirstOrDefault(s => usable / (visible / s) >= 80, 3600);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var y = StripTop + StripHeight;
        var first = Math.Floor(_zoom.Offset / step);
        for (var n = first; n * step <= Math.Min(seconds, _zoom.End + step); n++)
        {
            var s = Math.Round(n * step, 3);
            var x = X(TimeSpan.FromSeconds(s));
            if (x < Pad - 1 || x > width - Pad + 1)
            {
                continue;
            }

            dc.DrawLine(TickPen, new Point(x, y), new Point(x, y + 4));
            var text = new FormattedText(
                TimeText.Format(TimeSpan.FromSeconds(s), tenths: step < 1),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                Font,
                10,
                TickTextBrush,
                dpi);
            var tx = Math.Clamp(x - text.Width / 2, 0, Math.Max(0, width - text.Width));
            dc.DrawText(text, new Point(tx, y + 3));
        }
    }

    /// <summary>
    /// Stelle mit geänderter Lautstärke: Fläche getönt (blau = leiser, orange = lauter), darüber die Lautstärke
    /// als Linie (Mitte = normal, tiefer = leiser, höher = lauter, mit Übergängen), Griffe an den Rändern und dB.
    /// </summary>
    private void DrawDuck(DrawingContext dc, DuckRange duck, Rect lane, Rect strip)
    {
        var startX = X(duck.Range.Start);
        var endX = X(duck.Range.End);
        var left = Math.Max(startX, strip.Left);
        var right = Math.Min(endX, strip.Right);
        if (right <= left)
        {
            return;
        }

        var louder = duck.Db > 0;
        dc.DrawRectangle(louder ? LaneBoostBrush : LaneDuckBrush, null, new Rect(left, lane.Top, right - left, lane.Height));

        var mid = lane.Top + lane.Height / 2;
        var half = lane.Height / 2 - 3;
        var level = louder
            ? mid - Math.Clamp(duck.Db / DuckRange.MaxDb, 0.15, 1) * half
            : mid + Math.Clamp(duck.Db / DuckRange.MinDb, 0.15, 1) * half;
        var (fadeIn, fadeOut) = duck.Fades;
        var inPx = X(duck.Range.Start + TimeSpan.FromSeconds(fadeIn)) - startX;
        var outPx = endX - X(duck.Range.End - TimeSpan.FromSeconds(fadeOut));
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(startX, mid), false, false);
            ctx.LineTo(new Point(startX + inPx, level), true, true);
            ctx.LineTo(new Point(endX - outPx, level), true, true);
            ctx.LineTo(new Point(endX, mid), true, true);
        }

        geometry.Freeze();
        var pen = louder ? BoostLinePen : DuckLinePen;
        dc.PushClip(new RectangleGeometry(new Rect(left, lane.Top, right - left, lane.Height)));
        dc.DrawLine(DuckMidPen, new Point(startX, mid), new Point(endX, mid));
        dc.DrawGeometry(null, pen, geometry);
        dc.Pop();

        if (right - left > 40)
        {
            var text = new FormattedText(
                (louder ? "+" : "") + duck.Db.ToString("0.#", CultureInfo.InvariantCulture) + " dB",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                Font,
                10,
                DuckTextBrush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var y = louder ? Math.Min(level + 2, lane.Bottom - text.Height) : Math.Max(level - text.Height - 1, lane.Top);
            dc.DrawText(text, new Point(left + Math.Max(inPx, 4) + 2, y));
        }

        var grip = louder ? BoostGripBrush : DuckGripBrush;
        if (startX >= strip.Left)
        {
            DrawEdgeGrip(dc, startX, lane.Top, lane.Height, grip);
        }

        if (endX <= strip.Right)
        {
            DrawEdgeGrip(dc, endX, lane.Top, lane.Height, grip);
        }
    }

    private double X(TimeSpan t) =>
        _timeline is { Duration.TotalSeconds: > 0 }
            ? Pad + _zoom.ToX(t.TotalSeconds, Math.Max(0, ActualWidth - 2 * Pad))
            : Pad;

    private TimeSpan TimeAt(double x)
    {
        if (_timeline is not { } tl || ActualWidth <= 0)
        {
            return TimeSpan.Zero;
        }

        _zoom.Duration = tl.Duration.TotalSeconds;
        return TimeSpan.FromSeconds(_zoom.ToSeconds(Math.Clamp(x - Pad, 0, Usable), Usable));
    }

    private void OnTimelineChanged(object? sender, EventArgs e)
    {
        UpdateOverlayLanes();
        UpdateHeight();
        InvalidateVisual();
    }

    private void UpdateHeight()
    {
        var lanes = LanesHeight;
        var height = lanes > 0 ? LanesTop + lanes : LanesTop;
        if (Math.Abs(Height - height) > 0.5)
        {
            Height = height;
        }
    }

    private int? LaneAt(double y)
    {
        if (_showObjects || _showZoom || TrackCount == 0 || y < LanesTop)
        {
            return null;
        }

        var lane = (int)((y - LanesTop) / LaneHeight);
        return lane < TrackCount ? lane : null;
    }

    /// <summary>Spur-Zeilen: Wellenform, stumme Stellen, abgedunkelt was nicht im Export ist.</summary>
    private void DrawLanes(DrawingContext dc, EditTimeline tl, Rect strip, double inX, double outX)
    {
        for (var i = 0; i < tl.Tracks.Count; i++)
        {
            var track = tl.Tracks[i];
            var lane = new Rect(strip.Left, LanesTop + i * LaneHeight, strip.Width, LaneHeight - 4);
            dc.DrawRoundedRectangle(LaneBrush, null, lane, 4, 4);

            if (WaveGeometry(i, strip.Width) is { } wave)
            {
                dc.PushTransform(new TranslateTransform(lane.Left, lane.Top + lane.Height / 2));
                dc.PushTransform(new ScaleTransform(1, lane.Height / 2 - 2));
                dc.DrawGeometry(track.Enabled ? WaveBrushFor(i) : WaveOffBrush, null, wave);
                dc.Pop();
                dc.Pop();
            }

            foreach (var fxRange in _showEffectRanges ? tl.EffectRangesOf(i) : Array.Empty<EffectRange>())
            {
                DrawEffectRange(dc, tl, fxRange, lane, strip);
            }

            if (track.Enabled)
            {
                foreach (var duck in track.Ducked)
                {
                    DrawDuck(dc, duck, lane, strip);
                }

                foreach (var muted in track.Muted)
                {
                    var start = Math.Max(X(muted.Start), strip.Left);
                    var end = Math.Min(X(muted.End), strip.Right);
                    if (end <= start)
                    {
                        continue;
                    }

                    var rect = new Rect(start, lane.Top, end - start, lane.Height);
                    dc.DrawRectangle(LaneMutedBrush, null, rect);
                    dc.DrawLine(LaneMutedPen, new Point(start, lane.Top + lane.Height / 2), new Point(end, lane.Top + lane.Height / 2));

                    // Griffe an beiden Rändern: zeigen, dass man sie ziehen kann
                    if (X(muted.Start) >= strip.Left)
                    {
                        DrawEdgeGrip(dc, X(muted.Start), lane.Top, lane.Height, MutedGripBrush);
                    }

                    if (X(muted.End) <= strip.Right)
                    {
                        DrawEdgeGrip(dc, X(muted.End), lane.Top, lane.Height, MutedGripBrush);
                    }
                }
            }
            else
            {
                dc.DrawRoundedRectangle(OutsideBrush, null, lane, 4, 4);
            }

            // Was nicht im Export landet, wie oben abdunkeln
            if (inX > strip.Left)
            {
                dc.DrawRectangle(OutsideBrush, null, new Rect(strip.Left, lane.Top, inX - strip.Left, lane.Height));
            }

            if (outX < strip.Right)
            {
                dc.DrawRectangle(OutsideBrush, null, new Rect(outX, lane.Top, strip.Right - outX, lane.Height));
            }

            foreach (var segment in tl.Segments.Where(s => s.Removed))
            {
                var start = Math.Max(X(segment.Start), inX);
                var end = Math.Min(X(segment.End), outX);
                if (end > start)
                {
                    dc.DrawRectangle(OutsideBrush, null, new Rect(start, lane.Top, end - start, lane.Height));
                }
            }

            foreach (var split in tl.VisibleSplits)
            {
                var x = X(split);
                dc.DrawLine(TickPen, new Point(x, lane.Top), new Point(x, lane.Bottom));
            }
        }
    }

    private void UpdateOverlayLanes()
    {
        if (_timeline == null)
        {
            _overlayLanes = new();
            _overlayLaneCount = 0;
            return;
        }

        (_overlayLanes, _overlayLaneCount) = OverlayLayout.AssignLanes(_timeline.Overlays);
    }

    /// <summary>Balken eines Objekts verschieben oder an einem Ende länger/kürzer ziehen.</summary>
    private void MoveOverlayBar(TimeSpan t)
    {
        if (_timeline is not { } tl || _dragOverlay is not { } id)
        {
            return;
        }

        var duration = tl.Duration.TotalSeconds;
        var delta = (t - _dragDownTime).TotalSeconds;
        var min = EditTimeline.MinSegment.TotalSeconds * 3;
        double start = _dragOverlayStart, end = _dragOverlayEnd;

        // Einrasten an den Rändern anderer Objekte, Anfang/Ende und Abspielkopf (Alt gedrückt = frei ziehen).
        var pxPerSecond = X(TimeSpan.FromSeconds(1)) - X(TimeSpan.Zero);
        var snap = pxPerSecond > 0 && (Keyboard.Modifiers & ModifierKeys.Alt) == 0;
        var tolerance = snap ? SnapPixels / pxPerSecond : 0;
        var targets = snap ? OverlaySnap.Targets(tl.Overlays, id, duration, _position.TotalSeconds) : new List<double>();
        double? line = null;

        // Sound: linker Rand schneidet den Anfang weg (nicht vor den Anfang der Datei), rechter Rand nicht über ihr Ende
        // (außer mit Wiederholen).
        var sound = tl.FindOverlay(id) is { IsSound: true } snd ? snd : null;
        var minStart = 0.0;
        var maxEnd = duration;
        OverlayItem? dragged = null;
        if (sound != null)
        {
            // Stand beim Anfassen: "Zeitlupe ignorieren" rechnet mit dem Tempo unter dem Balken.
            dragged = sound.Clone();
            dragged.Start = _dragOverlayStart;
            dragged.End = _dragOverlayEnd;
            dragged.SoundOffset = _dragOverlayOffset;
            minStart = SoundTiming.MinStart(dragged, tl.Speeds);
            maxEnd = SoundTiming.MaxEnd(dragged, tl.Speeds, duration);
        }

        switch (_drag)
        {
            case DragMode.OverlayMove:
                var length = end - start;
                start = Math.Clamp(start + delta, 0, Math.Max(0, duration - length));
                (start, end, line) = snap ? OverlaySnap.Move(start, start + length, targets, tolerance, duration) : (start, start + length, null);
                break;
            case DragMode.OverlayStart:
                // Sehr kurze Sounds: der Anfang kann dann gar nicht weiter nach rechts
                var maxStart = Math.Max(minStart, end - min);
                start = Math.Clamp(start + delta, minStart, maxStart);
                if (snap)
                {
                    (start, line) = OverlaySnap.Edge(start, targets, tolerance, minStart, maxStart);
                }

                break;
            default:
                end = Math.Clamp(end + delta, start + min, Math.Max(start + min, maxEnd));
                if (snap)
                {
                    (end, line) = OverlaySnap.Edge(end, targets, tolerance, start + min, Math.Max(start + min, maxEnd));
                }

                break;
        }

        _snapLine = line;

        var offset = dragged != null && _drag == DragMode.OverlayStart
            ? SoundTiming.OffsetFor(dragged, tl.Speeds, start)
            : (double?)null;

        double? wish = null;
        if (dragged is { KeepSpeed: true } && _drag == DragMode.OverlayMove && !_dragOverlayFull)
        {
            wish = _dragOverlayLength; // unterwegs evtl. kürzer (Zeitlupe), danach wieder so lang wie vorher
        }

        // Verschoben: ein Sound, der bis zum Ende seiner Datei ging, geht auch an der neuen Stelle genau bis dahin
        // (in einer Zeitlupe ist sein Balken kürzer als daneben).
        if (dragged is { KeepSpeed: true } && _drag == DragMode.OverlayMove && _dragOverlayFull)
        {
            dragged.Start = start;
            end = SoundTiming.MaxEnd(dragged, tl.Speeds, duration);
        }

        tl.UpdateOverlay(id, o =>
        {
            o.Start = start;
            o.End = end;
            o.WishLength = wish;
            if (offset is { } off)
            {
                o.SoundOffset = off;
            }
        }, recordUndo: false);
        // Kein Springen: der Abspielkopf bleibt stehen, während der Balken verschoben wird.
    }

    private Rect OverlayBarRect(OverlayItem item)
    {
        var lane = _overlayLanes.TryGetValue(item.Id, out var l) ? l : 0;
        var left = X(TimeSpan.FromSeconds(item.Start));
        var right = X(TimeSpan.FromSeconds(item.End));
        return new Rect(left, LanesTop + lane * ObjectLaneHeight + 1, Math.Max(6, right - left), ObjectLaneHeight - 6);
    }

    /// <summary>Objekt-Balken unter dem Punkt; Edge −1 = linker Rand, 1 = rechter Rand, 0 = Mitte.</summary>
    private (string Id, int Edge)? OverlayBarAt(Point p)
    {
        if (_timeline is not { } tl)
        {
            return null;
        }

        // Vorne liegende zuerst (falls sich Balken berühren)
        for (var i = tl.Overlays.Count - 1; i >= 0; i--)
        {
            var item = tl.Overlays[i];
            var rect = OverlayBarRect(item);
            var hit = new Rect(rect.Left - 3, rect.Top, rect.Width + 6, rect.Height);
            if (!hit.Contains(p))
            {
                continue;
            }

            var edge = rect.Width >= 18 && p.X <= rect.Left + EdgeGrab ? -1
                : rect.Width >= 18 && p.X >= rect.Right - EdgeGrab ? 1
                : 0;
            return (item.Id, edge);
        }

        return null;
    }

    /// <summary>Grün der Sound-Balken (wie in der Vorschau).</summary>
    public static readonly Color SoundColor = Color.FromRgb(0x26, 0xB0, 0x7A);

    /// <summary>Wellenformen der Sounds (Spitzen, <see cref="SoundPeakRate"/> pro Sekunde), nach Pfad der WAV-Kopie.</summary>
    public static readonly Dictionary<string, float[]> SoundPeaks = new(StringComparer.OrdinalIgnoreCase);

    public const int SoundPeakRate = 50;

    /// <summary>Balken eines Objekts in Koordinaten dieser Zeitleiste (null, wenn die Objekt-Spur nicht zu sehen ist).</summary>
    public Rect? OverlayBarBounds(string id) =>
        _showObjects && !_showZoom && _timeline?.FindOverlay(id) is { } item ? OverlayBarRect(item) : null;

    /// <summary>Wellenform in einen Sound-Balken (lauter = höher, Ein-/Ausblenden und Lautstärke sieht man mit).</summary>
    private void DrawSoundWave(DrawingContext dc, OverlayItem item, Rect rect)
    {
        if (item.SoundPath == null || !SoundPeaks.TryGetValue(item.SoundPath, out var peaks) || peaks.Length == 0)
        {
            return;
        }

        var geometry = new StreamGeometry();
        var mid = rect.Top + rect.Height / 2;
        var half = rect.Height / 2 - 3;
        var left = Math.Max(rect.Left + 1, 0);
        var right = Math.Min(rect.Right - 1, ActualWidth);
        var timing = new SoundTiming(item, _timeline?.Speeds ?? Array.Empty<SpeedRange>());
        using (var g = geometry.Open())
        {
            for (var x = left; x < right; x += 2)
            {
                var t = TimeAt(x).TotalSeconds;
                if (timing.FileTimeAt(t) is not { } at)
                {
                    continue;
                }

                var index = (int)(at * SoundPeakRate);
                if (index < 0 || index >= peaks.Length)
                {
                    continue;
                }

                var h = Waveform.DisplayHeight(peaks[index]) * Math.Min(1, timing.GainAt(t)) * half;
                if (h < 0.5)
                {
                    continue;
                }

                g.BeginFigure(new Point(x, mid - h), false, false);
                g.LineTo(new Point(x, mid + h), true, false);
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, SoundWavePen, geometry);
    }

    private static readonly Pen SoundWavePen = CreateSoundWavePen();

    private static Pen CreateSoundWavePen()
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)), 1.2);
        pen.Freeze();
        return pen;
    }

    /// <summary>Farbe des Balkens: Objektfarbe, zu dunkle/helle etwas angepasst, damit man sie sieht.</summary>
    public static Color BarColor(OverlayItem item)
    {
        if (item.Kind == OverlayKind.Blur)
        {
            return Color.FromRgb(0x6B, 0x7A, 0x90);
        }

        if (item.Kind == OverlayKind.Image)
        {
            return Color.FromRgb(0x4F, 0x8A, 0x8B);
        }

        if (item.Kind == OverlayKind.Sound)
        {
            return SoundColor;
        }

        var c = (Color)ColorConverter.ConvertFromString(item.Color);
        var lum = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        if (lum < 0.18)
        {
            return Color.FromRgb(0x4A, 0x44, 0x52);
        }

        return lum > 0.88 ? Color.FromRgb(0x8D, 0x87, 0x96) : c;
    }

    /// <summary>Objekt-Reihen: pro Objekt ein Balken in seiner Farbe, mit Ebenen-Nummer (1 = ganz vorne) und Namen.</summary>
    private void DrawObjectLanes(DrawingContext dc, EditTimeline tl, Rect strip, double inX, double outX)
    {
        var rows = ObjectLaneRows;
        for (var i = 0; i < rows; i++)
        {
            var lane = new Rect(strip.Left, LanesTop + i * ObjectLaneHeight, strip.Width, ObjectLaneHeight - 4);
            dc.DrawRoundedRectangle(LaneBrush, null, lane, 4, 4);
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var count = tl.Overlays.Count;
        for (var i = 0; i < count; i++)
        {
            var item = tl.Overlays[i];
            var rect = OverlayBarRect(item);
            var color = BarColor(item);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var selected = item.Id == _selectedOverlay;
            var hovered = item.Id == _hoverOverlay;
            var pen = selected ? new Pen(Brushes.White, 2) : hovered ? new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)), 1.5) : new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), 1);
            dc.DrawRoundedRectangle(brush, pen, rect, 4, 4);
            if (item.IsSound)
            {
                dc.PushClip(new RectangleGeometry(rect, 4, 4));
                DrawSoundWave(dc, item, rect);
                dc.Pop();
            }

            var lum = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255;
            var textBrush = lum > 0.6 && !item.IsSound ? Brushes.Black : Brushes.White;
            var text = new FormattedText(
                item.IsVoice ? $"🎤  {item.Label}" : item.IsSound ? $"♪  {item.Label}" : $"{count - i}  {item.Label}",
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                new Typeface(Font.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                11,
                textBrush,
                dpi);
            dc.PushClip(new RectangleGeometry(new Rect(rect.Left + 4, rect.Top, Math.Max(0, rect.Width - 8), rect.Height)));
            dc.DrawText(text, new Point(rect.Left + 7, rect.Top + (rect.Height - text.Height) / 2));
            dc.Pop();

            // Kleine Griffe an den Enden, wenn ausgewählt
            if (selected && rect.Width >= 18)
            {
                var grip = new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), 1);
                dc.DrawLine(grip, new Point(rect.Left + 3, rect.Top + 4), new Point(rect.Left + 3, rect.Bottom - 4));
                dc.DrawLine(grip, new Point(rect.Right - 3, rect.Top + 4), new Point(rect.Right - 3, rect.Bottom - 4));
            }
        }

        // Was nicht im Export landet, wie oben abdunkeln
        var top = LanesTop;
        var height = rows * ObjectLaneHeight - 4;

        // Hilfslinie, solange ein Balken eingerastet ist
        if (_snapLine is { } snapAt && _dragOverlay != null)
        {
            var sx = Math.Round(X(TimeSpan.FromSeconds(snapAt))) + 0.5;
            dc.DrawLine(SnapPen, new Point(sx, 6), new Point(sx, top + height));
        }

        if (inX > strip.Left)
        {
            dc.DrawRectangle(OutsideBrush, null, new Rect(strip.Left, top, inX - strip.Left, height));
        }

        if (outX < strip.Right)
        {
            dc.DrawRectangle(OutsideBrush, null, new Rect(outX, top, strip.Right - outX, height));
        }
    }

    private static readonly Pen SnapPen = CreateSnapPen();

    private static Pen CreateSnapPen()
    {
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xCC, 0x33)), 1.5) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) };
        pen.Freeze();
        return pen;
    }

    /// <summary>Kleiner Griff (Balken mit Rillen) an einem ziehbaren Rand.</summary>
    private static void DrawEdgeGrip(DrawingContext dc, double x, double top, double height, Brush brush)
    {
        const double width = 8;
        var h = Math.Min(height - 4, 26);
        var rect = new Rect(x - width / 2, top + (height - h) / 2, width, h);
        dc.DrawRoundedRectangle(brush, GripOutlinePen, rect, 3, 3);
        var mid = rect.Top + rect.Height / 2;
        dc.DrawLine(GripLinePen, new Point(x - 1.5, mid - 5), new Point(x - 1.5, mid + 5));
        dc.DrawLine(GripLinePen, new Point(x + 1.5, mid - 5), new Point(x + 1.5, mid + 5));
    }

    /// <summary>Wellenform als Fläche, 0..width breit und -1..1 hoch. Wird pro Breite zwischengespeichert.</summary>
    private Geometry? WaveGeometry(int track, double width)
    {
        if (_peaks == null || track >= _peaks.Count || _peaks[track] is not { Length: > 0 } peaks || width < 2)
        {
            return null;
        }

        if (_waveCache.TryGetValue(track, out var cached) && Math.Abs(cached.Width - width) < 0.5
            && cached.Zoom == _zoom.Zoom && cached.Offset == _zoom.Offset)
        {
            return cached.Geometry;
        }

        // Nur den sichtbaren Ausschnitt berechnen (reingezoomt wäre der ganze Clip viel zu breit).
        var columns = (int)width;
        var values = new double[columns];
        var duration = Math.Max(1e-9, _zoom.Duration);
        for (var x = 0; x < columns; x++)
        {
            var from = (int)(_zoom.ToSeconds(x, width) / duration * peaks.Length);
            var to = Math.Max(from + 1, (int)(_zoom.ToSeconds(x + 1, width) / duration * peaks.Length));
            from = Math.Min(from, peaks.Length - 1);
            float max = 0;
            for (var b = from; b < to && b < peaks.Length; b++)
            {
                max = Math.Max(max, peaks[b]);
            }

            values[x] = Math.Max(0.02, Waveform.DisplayHeight(max));
        }

        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(0, -values[0]), true, true);
            for (var x = 1; x < columns; x++)
            {
                g.LineTo(new Point(x, -values[x]), false, false);
            }

            for (var x = columns - 1; x >= 0; x--)
            {
                g.LineTo(new Point(x, values[x]), false, false);
            }
        }

        geometry.Freeze();
        _waveCache[track] = (width, _zoom.Zoom, _zoom.Offset, geometry);
        return geometry;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static T Frozen<T>(T freezable)
        where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
