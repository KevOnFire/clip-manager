using System.Windows.Documents;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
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
/// </summary>
public sealed class TourOverlay : Canvas
{
    private const double Around = 7, Gap = 18, Edge = 12;

    private readonly Path _dark = new() { Fill = Frozen(Color.FromArgb(0xB4, 6, 6, 10)) };
    private readonly Canvas _spots = new() { IsHitTestVisible = false };
    private readonly Canvas _block = new();
    private readonly Border _card;
    private readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _text = new() { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
    private readonly Border _doBox = new() { Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(11, 9, 11, 9), CornerRadius = new CornerRadius(9) };
    private readonly SymbolIcon _doIcon = new() { FontSize = 18, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _doText = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _place = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly Button _end = Plain(Tr("Beenden", "End tour")), _back = Plain(Tr("Zurück", "Back")), _next = Plain("");
    private IReadOnlyList<Rect> _shown = [];
    private Size _shownSize;
    private bool _open;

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

        var panel = new StackPanel();
        foreach (var part in new UIElement[] { _title, _text, _doBox, buttons })
        {
            panel.Children.Add(part);
        }

        _card = new Border
        {
            Width = 380,
            Padding = new Thickness(18, 15, 18, 16),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Background = Frozen(Color.FromRgb(0x20, 0x20, 0x26)),
            Child = panel,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.6 },
        };
        _card.SetResourceReference(Border.BorderBrushProperty, "AccentLineBrush");
        _card.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        _end.Click += (_, _) => EndClicked?.Invoke();
        _back.Click += (_, _) => BackClicked?.Invoke();
        _next.Click += (_, _) => NextClicked?.Invoke();
        Background = _dark.Fill;
        _card.Visibility = Visibility.Hidden;
        Children.Add(_dark);
        Children.Add(_block);
        Children.Add(_spots);
        Children.Add(_card);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_doText, System.Windows.Automation.AutomationLiveSetting.Polite);
    }

    /// <summary>Die erste Karte ist da. Bis dahin (Bibliothek lädt noch) ist einfach alles dunkel und gesperrt.</summary>
    public bool IsReady { get; private set; }

    public event Action? EndClicked, BackClicked, NextClicked;

    public void Show(TourCard card)
    {
        IsReady = true;
        Background = null;
        _card.Visibility = Visibility.Visible;
        (_title.Text, _text.Text, _place.Text, _next.Content) = (card.Title, card.Text, card.Place, card.Next);
        _back.Visibility = card.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
        _end.Visibility = card.CanEnd ? Visibility.Visible : Visibility.Collapsed;
        _open = card.Do is not null;
        _next.Appearance = _open ? ControlAppearance.Secondary : ControlAppearance.Primary;
        _next.IsEnabled = true;
        _doBox.Visibility = _open ? Visibility.Visible : Visibility.Collapsed;
        _doText.Text = card.Do ?? "";
        _doIcon.Symbol = SymbolRegular.CursorClick24;
        _doBox.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        _shown = [];
        Motion.FadeIn(_card, 8, 200);
    }

    /// <summary>Aufgabe geschafft: kurz loben, gleich geht es weiter.</summary>
    public void Praise()
    {
        _doText.Text = Tr("Genau so!", "Just like that!");
        _doIcon.Symbol = SymbolRegular.CheckmarkCircle24;
        _doBox.Background = Frozen(Color.FromArgb(0x55, 0x2F, 0xB4, 0x6E));
        _next.IsEnabled = false;
    }

    /// <summary>Helle Stellen setzen (in Koordinaten dieser Ebene). Ohne Stelle sitzt die Karte in der Mitte.</summary>
    public void Place(IReadOnlyList<Rect> spots)
    {
        var size = new Size(ActualWidth, ActualHeight);
        if (size.Width <= 0 || (_shownSize == size && _shown.Count > 0 && spots.SequenceEqual(_shown)))
        {
            return;
        }

        (_shown, _shownSize) = (spots.ToList(), size);
        var all = new RectangleGeometry(new Rect(size));
        var holes = spots.Select(s => Rect.Inflate(s, Around, Around)).ToList();
        Geometry dark = all;
        foreach (var hole in holes)
        {
            dark = new CombinedGeometry(GeometryCombineMode.Exclude, dark, new RectangleGeometry(hole, 10, 10));
        }

        _dark.Data = dark;
        _block.Children.Clear();
        _spots.Children.Clear();
        foreach (var hole in holes)
        {
            if (!_open)
            {
                Put(_block, new Rectangle { Fill = Brushes.Transparent }, hole);
            }

            var ring = new Rectangle { RadiusX = 10, RadiusY = 10, StrokeThickness = 2.5 };
            ring.SetResourceReference(Shape.StrokeProperty, "AccentFillColorDefaultBrush");
            Put(_spots, ring, hole);
            if (_open && Motion.Enabled)
            {
                ring.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            }
        }

        PlaceCard(holes, size);
    }

    /// <summary>Karte unter die Stelle, sonst darüber, sonst daneben, je nachdem, wo Platz ist.</summary>
    private void PlaceCard(List<Rect> holes, Size size)
    {
        _card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var (w, h) = (_card.DesiredSize.Width, _card.DesiredSize.Height);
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

        SetLeft(_card, Math.Clamp(at.X, Edge, Math.Max(Edge, size.Width - w - Edge)));
        SetTop(_card, Math.Clamp(at.Y, Edge, Math.Max(Edge, size.Height - h - Edge)));
    }

    private static void Put(Canvas canvas, Rectangle shape, Rect at)
    {
        (shape.Width, shape.Height) = (at.Width, at.Height);
        SetLeft(shape, at.Left);
        SetTop(shape, at.Top);
        canvas.Children.Add(shape);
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
