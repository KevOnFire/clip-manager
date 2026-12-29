using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClipManager.Core.Guide;
using ClipManager.Views;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.Guide;

/// <summary>Anleitung am rechten Rand (Fragezeichen oder F1). Was drinsteht, steht in <see cref="GuideTopics"/>.</summary>
public partial class GuidePanel : UserControl
{
    private readonly FirstSteps _steps;
    private bool _filling;

    public GuidePanel(FirstSteps steps, string topic)
    {
        InitializeComponent();
        _steps = steps;
        Fill(topic);
        Loaded += (_, _) =>
        {
            Motion.FadeIn(Sheet, 0, 200, fromX: 24);
            SearchBox.Focus();
        };
    }

    public event Action? CloseRequested, SetupRequested, TourRequested;

    /// <summary>„Zeig mir, wo das ist“, dazu das Thema, zu dem es danach zurückgeht.</summary>
    public event Action<TourSpot, string>? SpotRequested;

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void Outside_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseRequested?.Invoke();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => Fill(GuideTopics.Best(SearchBox.Text));

    /// <summary>Liste links, nach Gruppen.</summary>
    private void Fill(string selected)
    {
        _filling = true;
        var found = GuideTopics.Find(SearchBox.Text);
        Topics.Items.Clear();
        var group = "";
        foreach (var topic in found)
        {
            if (topic.Group != group)
            {
                group = topic.Group;
                var header = new TextBlock { Text = group, Margin = new Thickness(14, Topics.Items.Count == 0 ? 0 : 10, 0, 5), FontSize = 12, FontWeight = FontWeights.SemiBold };
                header.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
                Topics.Items.Add(new ListBoxItem { IsEnabled = false, Focusable = false, Template = HeaderTemplate(), Content = header });
            }

            Topics.Items.Add(new ListBoxItem
            {
                Tag = topic,
                Height = 32,
                Margin = new Thickness(0, 0, 12, 0),
                Style = (Style)FindResource("GlassNavItem"),
                Content = new TextBlock { Text = topic.Title, TextTrimming = TextTrimming.CharacterEllipsis },
                IsSelected = topic.Id == selected,
            });
        }

        _filling = false;
        NoHits.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowTopic();
    }

    private static ControlTemplate HeaderTemplate() => new(typeof(ListBoxItem)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };

    private void Topics_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling)
        {
            ShowTopic();
        }
    }

    private void ShowTopic()
    {
        Content1.Children.Clear();
        Page.ScrollToTop();
        if ((Topics.SelectedItem as ListBoxItem)?.Tag is not GuideTopic topic)
        {
            return;
        }

        Add(Text(topic.Title, 22, "TextFillColorPrimaryBrush", FontWeights.SemiBold));
        if (topic.Id == GuideTopics.Start)
        {
            ShowFirstSteps(topic);
            return;
        }

        Add(Text(topic.Intro, 14, "TextFillColorSecondaryBrush"), top: 6);
        if (topic.Id == GuideTopics.Keys)
        {
            foreach (var (keys, what) in GuideTopics.Shortcuts)
            {
                var key = new Border { Width = 150, HorizontalAlignment = HorizontalAlignment.Left, Child = Key(keys) };
                Add(Line(key, Text(what, 14, "TextFillColorPrimaryBrush")), top: 10);
            }

            return;
        }

        foreach (var (index, step) in topic.Steps.Index())
        {
            var number = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
            number.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
            var digit = Text((index + 1).ToString(), 13, "TextFillColorPrimaryBrush", FontWeights.SemiBold);
            (digit.HorizontalAlignment, digit.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
            number.Child = digit;
            Add(Line(number, Text(step, 14, "TextFillColorPrimaryBrush")), top: 14);
        }

        if (topic.Spot is { } spot)
        {
            var show = new Button { Content = Tr("Zeig mir, wo das ist", "Show me where that is"), Appearance = ControlAppearance.Primary, Icon = new SymbolIcon { Symbol = SymbolRegular.Location24 } };
            show.Click += (_, _) => SpotRequested?.Invoke(spot, topic.Id);
            Add(show, top: 22);
        }
    }

    private void ShowFirstSteps(GuideTopic topic)
    {
        Add(Text(Tr($"{_steps.Done} von {FirstSteps.Count} geschafft", $"{_steps.Done} of {FirstSteps.Count} done"), 14, "TextFillColorSecondaryBrush"), top: 6);
        void Step(bool done, string text, string button, Action action)
        {
            var icon = new SymbolIcon { Symbol = done ? SymbolRegular.CheckmarkCircle24 : SymbolRegular.Circle24, Filled = done, FontSize = 20, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(ForegroundProperty, done ? "AccentFillColorDefaultBrush" : "TextFillColorTertiaryBrush");
            var row = new DockPanel { MinHeight = 34 };
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            if (!done)
            {
                var go = new Button { Content = button };
                go.Click += (_, _) => action();
                DockPanel.SetDock(go, Dock.Right);
                row.Children.Add(go);
            }

            var label = Text(text, 14, "TextFillColorPrimaryBrush");
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            Add(row, top: 8);
        }

        var how = Tr("Wie?", "How?");
        Step(_steps.SetUp, Tr("Clippy eingerichtet", "Set up Clippy"), Tr("Einrichten", "Set up"), () => SetupRequested?.Invoke());
        Step(_steps.HasClip, Tr("Ersten Clip gemacht", "Made your first clip"), how, () => Select(GuideTopics.Clip));
        Step(_steps.TourSeen, Tr("Tour angesehen", "Taken the tour"), Tr("Starten", "Start"), () => TourRequested?.Invoke());
        Step(_steps.HasCut, Tr("Einen Clip geschnitten", "Cut a clip"), how, () => Select(GuideTopics.Cut));
        Step(_steps.HasExported, Tr("Einen Clip exportiert", "Exported a clip"), how, () => Select(GuideTopics.Export));

        Add(Text(topic.Intro, 13, "TextFillColorSecondaryBrush"), top: 24);
        var tour = new Button { Content = Tr("Tour starten", "Start tour"), Icon = new SymbolIcon { Symbol = SymbolRegular.Play24 } };
        tour.Click += (_, _) => TourRequested?.Invoke();
        var setup = new Button { Content = Tr("Einrichtung öffnen", "Open setup"), Margin = new Thickness(8, 0, 0, 0), Icon = new SymbolIcon { Symbol = SymbolRegular.Settings24 } };
        setup.Click += (_, _) => SetupRequested?.Invoke();
        Add(new WrapPanel { Children = { tour, setup } }, top: 10);
    }

    private void Select(string id)
    {
        SearchBox.Text = "";
        Fill(id);
    }

    private void Add(FrameworkElement element, double top = 0)
    {
        element.Margin = new Thickness(element.Margin.Left, top, element.Margin.Right, 0);
        Content1.Children.Add(element);
    }

    private static DockPanel Line(FrameworkElement left, TextBlock text)
    {
        DockPanel.SetDock(left, Dock.Left);
        text.VerticalAlignment = VerticalAlignment.Center;
        return new DockPanel { Children = { left, text } };
    }

    private static Border Key(string keys)
    {
        var border = new Border { Padding = new Thickness(9, 3, 9, 4), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = Text(keys, 13, "TextFillColorPrimaryBrush", FontWeights.SemiBold) };
        border.SetResourceReference(Border.BackgroundProperty, "GlassBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        return border;
    }

    private static TextBlock Text(string text, double size, string brush, FontWeight? weight = null)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = weight ?? FontWeights.Normal };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }
}
