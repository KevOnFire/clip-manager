using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core;
using ClipManager.Core.Settings;
using ClipManager.Core.Splash;
using ClipManager.Splash;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.Views;

/// <summary>Einstellungen → Design → Startbildschirm: Auswahl mit Vorschau, Farben je Design (ändern, dazu, weg, sortieren).</summary>
public partial class SplashSettingsCard : UserControl
{
    private readonly SplashStage _preview = new() { Demo = true, Version = AppUpdater.CurrentVersionText, Margin = new Thickness(0, 6, 0, 6) };
    private readonly Dictionary<string, (ToggleButton Tile, SplashStage Picture)> _tiles = new();

    /// <summary>Dieses Design steht in der Vorschau (bei „Zufällig“ das zuletzt angesehene).</summary>
    private SplashDesign _shown = SplashDesigns.Find(null);

    private Button? _pressed;
    private Point _pressedAt;
    private bool _dragging;
    private SplashHost? _onScreen;

    public SplashSettingsCard()
    {
        InitializeComponent();
        PreviewHost.Content = _preview;
        foreach (var design in SplashDesigns.All)
        {
            var picture = new SplashStage { Still = true, Height = 84, Width = 124 };
            _tiles[design.Id] = (AddTile(design.Id, design.Name, design.Hint, picture), picture);
            RandomList.Children.Add(RandomChip(design));
        }

        var dice = new SymbolIcon { Symbol = SymbolRegular.ArrowShuffle24, FontSize = 34, Height = 84, HorizontalAlignment = HorizontalAlignment.Center };
        AddTile(SplashDesigns.Random, Tr("Zufällig", "Random"), Tr("Bei jedem Start ein anderer. Du suchst aus, welche mitmachen.", "A different one every time. You choose which ones take part."), dice);
        foreach (var preset in SplashDesigns.Presets)
        {
            PresetList.Children.Add(PresetButton(preset));
        }

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Refresh();
            }
        };
    }

    /// <summary>Öffnet den Farbkreis: Anker, Startfarbe, bei Änderung, beim Schließen, Entfernen (oder null).</summary>
    public Action<FrameworkElement, string, Action<string>, Action, Action?>? OpenColorWheel { get; set; }

    private static SplashSettings Settings => App.Settings.Splash;

    private void Refresh()
    {
        if (!Settings.IsRandom)
        {
            _shown = SplashDesigns.Find(Settings.Design);
        }

        foreach (var design in SplashDesigns.All)
        {
            _tiles[design.Id].Picture.Show(design.Id, Settings.ColorsFor(design));
        }

        ShowChoice();
        ShowColors();
    }

    private ToggleButton AddTile(string id, string name, string hint, UIElement picture)
    {
        var text = new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var tile = new ToggleButton
        {
            Tag = id,
            Width = 142, // drei nebeneinander, auch im kleinen Fenster
            Margin = new Thickness(0, 0, 8, 8),
            Cursor = Cursors.Hand,
            ToolTip = hint,
            Template = TileTemplate(),
            Content = new StackPanel { Children = { picture, text } },
        };
        System.Windows.Automation.AutomationProperties.SetName(tile, name);
        tile.Click += (_, _) => Choose(id);
        TileList.Children.Add(tile);
        return tile;
    }

    /// <summary>Glas-Kachel, gewählt = Rand in der Akzentfarbe.</summary>
    private static ControlTemplate TileTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Frame");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        border.SetValue(Border.PaddingProperty, new Thickness(7, 6, 7, 8));
        border.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)));
        border.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x20, 255, 255, 255)));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ToggleButton)) { VisualTree = border };
        var over = new Trigger { Property = IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255)), "Frame"));
        var chosen = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        chosen.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("AccentFillColorDefaultBrush"), "Frame"));
        template.Triggers.Add(over);
        template.Triggers.Add(chosen);
        return template;
    }

    private void Choose(string id)
    {
        Settings.Design = id;
        App.SaveSettings();
        if (id != SplashDesigns.Random)
        {
            _shown = SplashDesigns.Find(id);
            ShowColors();
            _preview.Restart();
        }

        ShowChoice();
    }

    private void ShowChoice()
    {
        var id = Settings.IsRandom ? SplashDesigns.Random : SplashDesigns.Find(Settings.Design).Id;
        foreach (var tile in TileList.Children.OfType<ToggleButton>())
        {
            tile.IsChecked = (string)tile.Tag == id;
        }

        RandomPanel.Visibility = Settings.IsRandom ? Visibility.Visible : Visibility.Collapsed;
        ShowRandom();
        ColorPanel.Visibility = Settings.IsRandom ? Visibility.Collapsed : Visibility.Visible;
        HintText.Text = Settings.IsRandom
            ? Tr("Bei jedem Start kommt ein anderer. Jeder behält seine eigenen Farben: Zum Ändern kurz den gewünschten anklicken, danach wieder „Zufällig“.",
                "A different one appears at every start. Each keeps its own colors: to change them, click the one you want, then “Random” again.")
            : _shown.Hint;
    }

    // ---------- Zufällig ----------
    private Button RandomChip(SplashDesign design)
    {
        var chip = new Button
        {
            Tag = design,
            Height = 32,
            Margin = new Thickness(0, 0, 8, 8),
            ToolTip = design.Hint,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new SymbolIcon { FontSize = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = design.Name, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        chip.Click += (_, _) =>
        {
            Settings.SetInRandom(design, !Settings.IsInRandom(design));
            App.SaveSettings();
            ShowRandom();
            // Gleich oben zeigen, worum es geht
            _shown = design;
            ShowColors();
            _preview.Restart();
        };
        return chip;
    }

    private void ShowRandom()
    {
        var count = 0;
        foreach (var chip in RandomList.Children.OfType<Button>())
        {
            var design = (SplashDesign)chip.Tag;
            var on = Settings.IsInRandom(design);
            count += on ? 1 : 0;
            chip.Style = (Style)FindResource(on ? "ChipButtonActive" : "ChipButton");
            ((SymbolIcon)((StackPanel)chip.Content).Children[0]).Symbol = on ? SymbolRegular.CheckmarkCircle24 : SymbolRegular.Circle24;
            System.Windows.Automation.AutomationProperties.SetName(chip, on ? Tr($"{design.Name}, ausgewählt", $"{design.Name}, selected") : design.Name);
        }

        var all = SplashDesigns.All.Count;
        RandomInfo.Text = count switch
        {
            0 => Tr("Nichts ausgewählt, deshalb kommen alle dran.", "Nothing selected, so all of them take turns."),
            1 => Tr("Nur einer ausgewählt, deshalb kommt immer derselbe.", "Only one selected, so it is always the same one."),
            _ when count == all => Tr($"Alle {all} sind dabei. Anklicken nimmt einen raus.", $"All {all} are included. Click one to leave it out."),
            _ => Tr($"{count} von {all} ausgewählt.", $"{count} of {all} selected."),
        };
    }

    private void RandomAll_Click(object sender, RoutedEventArgs e) => ChooseRandom(null);

    private void RandomNone_Click(object sender, RoutedEventArgs e) => ChooseRandom([]);

    private void ChooseRandom(List<string>? ids)
    {
        Settings.RandomFrom = ids;
        App.SaveSettings();
        ShowRandom();
    }

    // ---------- Farben ----------
    private void ShowColors()
    {
        var colors = Settings.ColorsFor(_shown);
        ColorTitle.Text = Tr($"Farben von „{_shown.Name}“", $"Colors of “{_shown.Name}”");
        ColorList.Children.Clear();
        for (var i = 0; i < colors.Count; i++)
        {
            ColorList.Children.Add(Swatch(colors[i], colors.Count));
        }

        if (colors.Count < SplashSettings.MaxColors)
        {
            var add = new Button { Height = 40, Margin = new Thickness(2, 0, 8, 8), Content = Tr("+ Farbe", "+ Color"), Style = (Style)FindResource("ChipButtonAdd"), ToolTip = Tr("Weitere Farbe unten anhängen",
                "Add another color at the bottom") };
            add.Click += (_, _) =>
            {
                var current = Settings.ColorsFor(_shown);
                Apply(current.Append(current[^1]));
                ShowColors();
                // Neue Farbe gleich im Farbkreis aussuchen lassen
                Dispatcher.BeginInvoke(() => EditColor(current.Count), System.Windows.Threading.DispatcherPriority.Loaded);
            };
            ColorList.Children.Add(add);
        }

        if (Settings.HasOwnColors(_shown))
        {
            var reset = new Button { Height = 40, Margin = new Thickness(2, 0, 8, 8), Content = Tr("Standardfarben", "Default colors"), Style = (Style)FindResource("ChipButton"), ToolTip = Tr("Eigene Farben für diesen Startbildschirm verwerfen",
                "Discard custom colors for this splash screen") };
            reset.Click += (_, _) =>
            {
                Settings.ResetColors(_shown);
                App.SaveSettings();
                Paint();
                ShowColors();
            };
            ColorList.Children.Add(reset);
        }

        Paint();
    }

    private Button Swatch(string hex, int count)
    {
        var swatch = new Button
        {
            Tag = hex,
            Width = 44,
            Height = 40,
            Margin = new Thickness(0, 0, 8, 8),
            Cursor = Cursors.Hand,
            ToolTip = Tr($"{hex}\nKlicken: ändern · Ziehen: verschieben", $"{hex}\nClick: change · Drag: move"),
            Template = SwatchTemplate(hex),
        };
        swatch.Click += (_, _) => EditColor(ColorList.Children.IndexOf(swatch));
        var menu = new ContextMenu();
        void Item(string text, SymbolRegular icon, bool enabled, Action action)
        {
            var item = new MenuItem { Header = text, Icon = new SymbolIcon { Symbol = icon }, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            var index = ColorList.Children.IndexOf(swatch);
            Item(Tr("Nach links", "To the left"), SymbolRegular.ArrowLeft24, index > 0, () => MoveColor(index, index - 1));
            Item(Tr("Nach rechts", "To the right"), SymbolRegular.ArrowRight24, index < count - 1, () => MoveColor(index, index + 1));
            Item(Tr("Farbe entfernen", "Remove color"), SymbolRegular.Delete24, count > SplashSettings.MinColors, () => RemoveColor(index));
        };
        // Ein leeres Menü öffnet WPF nicht
        Item(Tr("Farbe entfernen", "Remove color"), SymbolRegular.Delete24, true, () => { });
        swatch.ContextMenu = menu;
        return swatch;
    }

    private static ControlTemplate SwatchTemplate(string hex)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x60, 255, 255, 255)));
        border.SetValue(Border.BackgroundProperty, SplashPainter.Solid(hex));
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private Button PresetButton(SplashPreset preset)
    {
        var bar = new Border { Width = 86, Height = 20, CornerRadius = new CornerRadius(6), Background = Blend(preset.Colors) };
        var name = new TextBlock { Text = preset.Name, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0), FontSize = 12 };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var frame = new FrameworkElementFactory(typeof(ContentPresenter));
        var button = new Button
        {
            Margin = new Thickness(0, 0, 10, 4),
            Cursor = Cursors.Hand,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = frame },
            Content = new StackPanel { Background = Brushes.Transparent, Children = { bar, name } },
        };
        button.Click += (_, _) =>
        {
            Apply(preset.Colors);
            ShowColors();
        };
        return button;
    }

    private static Brush Blend(IReadOnlyList<string> colors)
    {
        var stops = new GradientStopCollection(colors.Select((c, i) => new GradientStop(SplashPainter.Rgb(c), colors.Count == 1 ? 0 : (double)i / (colors.Count - 1))));
        return SplashPainter.Frozen(new LinearGradientBrush(stops, new Point(0, 0.5), new Point(1, 0.5)));
    }

    private void Apply(IEnumerable<string> colors, bool save = true)
    {
        Settings.SetColors(_shown, colors.ToList());
        if (save)
        {
            App.SaveSettings();
        }

        Paint();
    }

    /// <summary>Vorschau und Kachel in den aktuellen Farben.</summary>
    private void Paint()
    {
        var colors = Settings.ColorsFor(_shown);
        _preview.Show(_shown.Id, colors);
        _tiles[_shown.Id].Picture.Show(_shown.Id, colors);
    }

    private void EditColor(int index)
    {
        var colors = Settings.ColorsFor(_shown).ToList();
        if (index < 0 || index >= colors.Count || ColorList.Children[index] is not Button swatch)
        {
            return;
        }

        var design = _shown;
        OpenColorWheel?.Invoke(
            swatch,
            colors[index],
            hex =>
            {
                if (design != _shown)
                {
                    return;
                }

                colors[index] = hex;
                swatch.Template = SwatchTemplate(hex);
                Apply(colors, save: false);
            },
            () =>
            {
                App.SaveSettings();
                ShowColors();
            },
            colors.Count > SplashSettings.MinColors
                ? () =>
                {
                    colors.RemoveAt(index);
                    Settings.SetColors(design, colors);
                }
                : null);
    }

    private void MoveColor(int from, int to)
    {
        Apply(SplashSettings.Move(Settings.ColorsFor(_shown), from, to));
        ShowColors();
    }

    private void RemoveColor(int index)
    {
        var colors = Settings.ColorsFor(_shown).ToList();
        if (index >= 0 && index < colors.Count && colors.Count > SplashSettings.MinColors)
        {
            colors.RemoveAt(index);
            Apply(colors);
            ShowColors();
        }
    }

    // Ziehen: Die Leiste hält die Maus fest, dadurch zählt es nicht als Klick auf die Farbe.
    private void ColorList_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = ColorList.Children.OfType<Button>().FirstOrDefault(b => b.Tag is string && b.IsMouseOver);
        _pressedAt = e.GetPosition(ColorList);
        _dragging = false;
    }

    private void ColorList_MouseMove(object sender, MouseEventArgs e)
    {
        if (_pressed == null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var at = e.GetPosition(ColorList);
        if (!_dragging)
        {
            if ((at - _pressedAt).Length < 6)
            {
                return;
            }

            var pressed = _pressed;
            if (!ColorList.CaptureMouse())
            {
                return;
            }

            _pressed = pressed;
            _dragging = true;
            _pressed.Opacity = 0.65;
            Mouse.OverrideCursor = Cursors.SizeAll;
        }

        // Platz mit der nächsten Mitte
        var swatches = ColorList.Children.OfType<Button>().Where(b => b.Tag is string).ToList();
        var from = swatches.IndexOf(_pressed);
        var to = swatches
            .Select((b, i) => (Index: i, Distance: (b.TranslatePoint(new Point(b.ActualWidth / 2, b.ActualHeight / 2), ColorList) - at).Length))
            .MinBy(x => x.Distance).Index;
        if (from >= 0 && to != from)
        {
            ColorList.Children.RemoveAt(from);
            ColorList.Children.Insert(to, _pressed);
            ColorList.UpdateLayout();
            Apply(SplashSettings.Move(Settings.ColorsFor(_shown), from, to), save: false);
        }

        e.Handled = true;
    }

    private void ColorList_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            e.Handled = true;
            ColorList.ReleaseMouseCapture();
        }

        _pressed = null;
    }

    private void ColorList_LostMouseCapture(object sender, MouseEventArgs e)
    {
        // Kommt auch von den Farbknöpfen hoch; nur das Ende des Ziehens zählt.
        if (!_dragging || e.OriginalSource != ColorList)
        {
            return;
        }

        _dragging = false;
        _pressed = null;
        Mouse.OverrideCursor = null;
        App.SaveSettings();
        ShowColors();
    }

    // ---------- Echt anschauen ----------
    private async void ShowOnScreen_Click(object sender, RoutedEventArgs e)
    {
        if (_onScreen != null)
        {
            return;
        }

        try
        {
            var design = Settings.IsRandom ? SplashDesigns.Pick(Settings, Random.Shared) : _shown;
            _onScreen = SplashHost.Start(design.Id, Settings.ColorsFor(design).ToList(), AppUpdater.CurrentVersionText);
            foreach (var (text, percent) in new[] { (Tr("Einstellungen laden …", "Loading settings …"), 12), (Tr("FFmpeg suchen …", "Looking for FFmpeg …"), 40), (Tr("Grafikkarte prüfen …",
                "Checking graphics card …"), 55), (Tr("Clips einlesen …",
                "Reading clips …"), 75), (Tr("Fertig",
                "Done"), 100) })
            {
                _onScreen.SetStep(text, percent);
                await Task.Delay(420);
            }

            await _onScreen.WaitUntilFinishedAsync();
            await Task.Delay(500);
            _onScreen.BeginExit();
        }
        catch (Exception ex)
        {
            Log.Error("Startbildschirm zeigen", ex);
            _onScreen?.Close();
        }
        finally
        {
            _onScreen = null;
        }
    }
}
