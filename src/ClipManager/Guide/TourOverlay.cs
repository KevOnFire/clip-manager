using System.Windows.Documents;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ClipManager.Core.Guide;
using ClipManager.Views;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.Guide;

/// <summary>Was die Karte gerade zeigt.</summary>
/// <param name="Do">Aufgabe zum Selbermachen, null = nur lesen.</param>
/// <param name="Place">„3 von 13“, leer bei einer einzelnen Stelle aus der Anleitung.</param>
public sealed record TourCard(string Title, string Text, string? Do, string Place, string Next, bool CanGoBack, bool CanEnd);

/// <summary>
/// Dunkelt alles ab bis auf die Stelle, um die es geht, und erklärt sie auf einer Karte daneben. Soll man dort selbst etwas tun, gehen
/// Klicks durch die helle Stelle hindurch ans Programm, sonst nicht. Alles andere ist solange gesperrt.
/// Dunkel bleibt es die ganze Zeit: Helle Stelle und Karte fliegen von Punkt zu Punkt, und solange die nächste Stelle noch nicht da ist
/// (Editor lädt), ist die helle Stelle zu (Kev 29.12.2026: „man sieht kurz, dass es hell wird“).
/// </summary>
public sealed class TourOverlay : Canvas
{
    private const double Around = 7, Gap = 18, Edge = 12;

    /// <summary>Wie zügig Karte und helle Stelle fliegen, und wie schnell sich die Stelle schließt, wenn die Seite wechselt.</summary>
    private const double Flight = 10, Shut = 24;

    private readonly Path _dark = new() { Fill = Frozen(Color.FromArgb(0xB4, 6, 6, 10)) };
    private readonly RectangleGeometry _all = new();
    private readonly Hole[] _holes = [new(), new()];
    private readonly Grid _flying = new() { Width = 380, Visibility = Visibility.Hidden };
    private readonly TranslateTransform _cardAt = new();
    private readonly Spring _x = new(), _y = new(), _height = new();
    private readonly Border _card;
    private readonly StackPanel _panel = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _text = new() { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
    private readonly Border _doBox = new() { Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(11, 9, 11, 9), CornerRadius = new CornerRadius(9) };
    private readonly SymbolIcon _doIcon = new() { FontSize = 18, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _doText = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _place = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly Button _end = Plain(Tr("Beenden", "End tour")), _back = Plain(Tr("Zurück", "Back")), _next = Plain("");
    private IReadOnlyList<Rect>? _shown;
    private Size _shownSize;
    private bool _open, _moving, _closing;
    private TimeSpan _lastFrame;
    private DateTime _waitingSince;

    public TourOverlay()
    {
        _text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _place.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        var task = new DockPanel();
        DockPanel.SetDock(_doIcon, Dock.Left);
        task.Children.Add(_doIcon);
        task.Children.Add(_doText);
        _doBox.Child = task;

        var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        buttons.Children.Add(_place);
        foreach (var button in new[] { _next, _back, _end })
        {
            button.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(button, Dock.Right);
            buttons.Children.Add(button);
        }

        foreach (var part in new UIElement[] { _title, _text, _doBox, buttons })
        {
            _panel.Children.Add(part);
        }

        _card = new Border
        {
            Padding = new Thickness(18, 15, 18, 16),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Background = Frozen(Color.FromRgb(0x20, 0x20, 0x26)),
            Child = _panel,
            ClipToBounds = true,
        };
        // Der Schatten ist ein eigenes, fertiges Bild: Beim Fliegen wird er nur verschoben, nicht jedes Mal neu gerechnet
        var shadow = new Border
        {
            CornerRadius = _card.CornerRadius,
            Background = _card.Background,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.6 },
            CacheMode = new BitmapCache(),
        };
        _flying.Children.Add(shadow);
        _flying.Children.Add(_card);
        _flying.RenderTransform = _cardAt;
        _card.SetResourceReference(Border.BorderBrushProperty, "AccentLineBrush");
        _card.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        _end.Click += (_, _) => EndClicked?.Invoke();
        _back.Click += (_, _) => BackClicked?.Invoke();
        _next.Click += (_, _) => NextClicked?.Invoke();
        Background = Brushes.Transparent;
        Geometry dark = _all;
        foreach (var hole in _holes)
        {
            dark = new CombinedGeometry(GeometryCombineMode.Exclude, dark, hole.Shape);
        }

        _dark.Data = dark;
        Children.Add(_dark);
        foreach (var hole in _holes)
        {
            Children.Add(hole.Ring);
        }

        Children.Add(_flying);
        SizeChanged += (_, _) => _all.Rect = new Rect(RenderSize);
        Loaded += (_, _) => Motion.FadeIn(this, 0, 220);
        Unloaded += (_, _) => Stop();
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_doText, System.Windows.Automation.AutomationLiveSetting.Polite);
    }

    /// <summary>Die erste Karte ist da. Bis dahin (Bibliothek lädt noch) ist einfach alles dunkel und gesperrt.</summary>
    public bool IsReady { get; private set; }

    public event Action? EndClicked, BackClicked, NextClicked;

    public void Show(TourCard card)
    {
        var first = !IsReady;
        IsReady = true;
        (_title.Text, _text.Text, _place.Text, _next.Content) = (card.Title, card.Text, card.Place, card.Next);
        _back.Visibility = card.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
        _end.Visibility = card.CanEnd ? Visibility.Visible : Visibility.Collapsed;
        _open = card.Do is not null;
        Background = _open ? null : Brushes.Transparent; // nur lesen: auch die helle Stelle nimmt keine Klicks an
        _next.Appearance = _open ? ControlAppearance.Secondary : ControlAppearance.Primary;
        _next.IsEnabled = true;
        _doBox.Visibility = _open ? Visibility.Visible : Visibility.Collapsed;
        _doText.Text = card.Do ?? "";
        _doIcon.Symbol = SymbolRegular.CursorClick24;
        _doBox.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        _shown = null;
        foreach (var hole in _holes)
        {
            hole.Pulse(_open);
        }

        // Die Karte selbst bleibt stehen, nur ihr Inhalt wechselt weich
        if (!first)
        {
            Motion.FadeIn(_panel, 0, 260);
        }
    }

    /// <summary>Aufgabe geschafft: kurz loben, gleich geht es weiter.</summary>
    public void Praise()
    {
        _doText.Text = Tr("Genau so!", "Just like that!");
        _doIcon.Symbol = SymbolRegular.CheckmarkCircle24;
        _doBox.Background = Frozen(Color.FromArgb(0x55, 0x2F, 0xB4, 0x6E));
        _next.IsEnabled = false;
    }

    /// <summary>
    /// Helle Stellen setzen (in Koordinaten dieser Ebene, höchstens zwei), Karte und helle Stelle fliegen hin. Ohne Stelle bleibt die Karte
    /// erst einmal, wo sie ist, und geht in die Mitte, wenn so schnell keine kommt.
    /// </summary>
    public void Place(IReadOnlyList<Rect> spots)
    {
        var size = new Size(ActualWidth, ActualHeight);
        if (size.Width <= 0 || _closing)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (spots.Count > 0 || _shown is not { Count: 0 })
        {
            _waitingSince = now;
        }

        var lost = spots.Count == 0 && now - _waitingSince > TimeSpan.FromSeconds(1.2);
        if (_shownSize == size && _shown is not null && spots.SequenceEqual(_shown) && !lost)
        {
            return;
        }

        var jump = !Motion.Enabled || (_shownSize != size && _shownSize != default); // Fenster wird größer gezogen: gleich mitgehen
        (_shown, _shownSize) = (spots.ToList(), size);
        var around = spots.Take(_holes.Length).Select(s => Rect.Inflate(s, Around, Around)).ToList();
        for (var i = 0; i < _holes.Length; i++)
        {
            if (around.Count == 0)
            {
                _holes[i].Close(Shut);
            }
            else
            {
                // Gibt es nur eine Stelle, liegen beide übereinander und fliegen gemeinsam
                _holes[i].MoveTo(around[Math.Min(i, around.Count - 1)], Flight);
            }
        }

        if (around.Count > 0 || lost)
        {
            PlaceCard(around, size, jump);
        }

        if (jump)
        {
            foreach (var spring in Springs)
            {
                spring.Jump();
            }
        }

        Apply();
        Start();
    }

    /// <summary>Die Seite darunter wechselt: helle Stelle sofort zu, sonst sieht man darin die leere Seite, bis die neue geladen ist.</summary>
    public void Cover()
    {
        foreach (var hole in _holes)
        {
            hole.Close(Shut);
            hole.Jump();
        }

        _shown = null;
        Apply();
    }

    /// <summary>Karte weg und helle Stelle zu, bleibt aber dunkel. Danach mit <see cref="FadeAway"/> ausblenden.</summary>
    public void Close()
    {
        _closing = true;
        Background = Brushes.Transparent;
        foreach (var hole in _holes)
        {
            hole.Close(Shut);
            if (!Motion.Enabled)
            {
                hole.Jump();
            }
        }

        _flying.IsHitTestVisible = false;
        Motion.FadeOut(_flying, 140);
        Apply();
        Start();
    }

    /// <summary>Weich ausblenden, hält dabei schon nichts mehr auf.</summary>
    public void FadeAway(Action done)
    {
        IsHitTestVisible = false;
        Motion.FadeOut(this, 220, done);
    }

    /// <summary>Karte unter die Stelle, sonst darüber, sonst daneben, je nachdem, wo Platz ist.</summary>
    private void PlaceCard(List<Rect> holes, Size size, bool jump)
    {
        var w = _flying.Width;
        _panel.UpdateLayout(); // sonst misst WPF bei neuem Text noch die Höhe vom alten, und unten fehlen die Knöpfe
        var frame = _card.Padding.Left + _card.Padding.Right + _card.BorderThickness.Left * 2;
        _panel.Measure(new Size(w - frame, double.PositiveInfinity));
        var h = Math.Ceiling(_panel.DesiredSize.Height + _card.Padding.Top + _card.Padding.Bottom + _card.BorderThickness.Top * 2);
        var at = new Point((size.Width - w) / 2, (size.Height - h) / 2);
        if (holes.Count > 0)
        {
            // Bei zwei Stellen (Filmstreifen und Schere) zählt für die Karte alles dazwischen mit
            var area = holes.Aggregate(Rect.Union);
            at.X = area.Left + (area.Width - w) / 2;
            if (area.Bottom + Gap + h <= size.Height - Edge)
            {
                at.Y = area.Bottom + Gap;
            }
            else if (area.Top - Gap - h >= Edge)
            {
                at.Y = area.Top - Gap - h;
            }
            else
            {
                at.Y = area.Top;
                at.X = area.Right + Gap + w <= size.Width - Edge ? area.Right + Gap : area.Left - Gap - w;
            }
        }

        _x.To(Math.Round(Math.Clamp(at.X, Edge, Math.Max(Edge, size.Width - w - Edge))), Flight);
        _y.To(Math.Round(Math.Clamp(at.Y, Edge, Math.Max(Edge, size.Height - h - Edge))), Flight);
        _height.To(h, Flight);
        if (_flying.Visibility != Visibility.Visible)
        {
            // Das erste Mal: nicht von irgendwo angeflogen kommen, sondern dort erscheinen
            foreach (var spring in new[] { _x, _y, _height })
            {
                spring.Jump();
            }

            _flying.Visibility = Visibility.Visible;
            if (!jump)
            {
                Motion.FadeIn(_card, 0, 240);
            }
        }
    }

    private IEnumerable<Spring> Springs => [_x, _y, _height, .. _holes.SelectMany(h => h.Springs)];

    private void Start()
    {
        if (!_moving)
        {
            (_moving, _lastFrame) = (true, TimeSpan.Zero);
            CompositionTarget.Rendering += Frame;
        }
    }

    private void Stop()
    {
        _moving = false;
        CompositionTarget.Rendering -= Frame;
    }

    private void Frame(object? sender, EventArgs e)
    {
        var time = ((RenderingEventArgs)e).RenderingTime;
        if (time == _lastFrame)
        {
            return; // WPF meldet dasselbe Bild manchmal doppelt
        }

        // Hat das Programm kurz gehangen (Editor öffnet), geht der Flug danach weiter, statt zu springen
        var seconds = _lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Min((time - _lastFrame).TotalSeconds, 1 / 30.0);
        _lastFrame = time;
        var moving = false;
        foreach (var spring in Springs)
        {
            moving |= spring.Step(seconds);
        }

        Apply();
        if (!moving)
        {
            Stop();
        }
    }

    private void Apply()
    {
        (_cardAt.X, _cardAt.Y) = (_x.Value, _y.Value);
        _flying.Height = Math.Max(0, _height.Value);
        foreach (var hole in _holes)
        {
            hole.Apply();
        }
    }

    /// <summary>Eine helle Stelle mit leuchtendem Rand.</summary>
    private sealed class Hole
    {
        private readonly Spring _x = new(), _y = new(), _width = new(), _height = new();
        private bool _used;

        public Hole()
        {
            Ring = new Path { Data = Shape, StrokeThickness = 2.5, IsHitTestVisible = false, Visibility = Visibility.Hidden };
            Ring.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentFillColorDefaultBrush");
            Springs = [_x, _y, _width, _height];
        }

        public RectangleGeometry Shape { get; } = new(new Rect(), 10, 10);

        public Path Ring { get; }

        public Spring[] Springs { get; }

        public void MoveTo(Rect at, double speed)
        {
            // Mitte statt Ecke, damit sie sich um die Mitte herum öffnet und schließt
            _x.To(at.X + at.Width / 2, speed);
            _y.To(at.Y + at.Height / 2, speed);
            if (!_used)
            {
                _used = true;
                _x.Jump();
                _y.Jump();
            }

            _width.To(at.Width, speed);
            _height.To(at.Height, speed);
        }

        public void Close(double speed)
        {
            _x.To(_x.Value, speed);
            _y.To(_y.Value, speed);
            _width.To(0, speed);
            _height.To(0, speed);
        }

        public void Jump() => Array.ForEach(Springs, s => s.Jump());

        public void Pulse(bool on) => Ring.BeginAnimation(OpacityProperty, on && Motion.Enabled
            ? new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
            : null);

        public void Apply()
        {
            var (w, h) = (Math.Max(0, _width.Value), Math.Max(0, _height.Value));
            var open = w > 4 && h > 4;
            Shape.Rect = open ? new Rect(_x.Value - w / 2, _y.Value - h / 2, w, h) : new Rect(_x.Value, _y.Value, 0, 0);
            Ring.Visibility = open ? Visibility.Visible : Visibility.Hidden;
        }
    }

    // Kein Tastatur-Fokus: Leertaste soll im Editor abspielen, statt hier einen Knopf zu drücken. Enter, Esc und Pfeile gehen trotzdem
    private static Button Plain(string text) => new() { Content = text, Focusable = false };

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
