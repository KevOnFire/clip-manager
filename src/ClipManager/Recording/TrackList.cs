using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ClipManager.Core.Export;
using ClipManager.Core.Recording;
using ClipManager.Core.Settings;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.Recording;

/// <summary>
/// Alles zu den Tonspuren an einer Stelle: Farbe, Name, was drauf ist und ob sie im Editor gleich an sind. Nimmt Clippy selbst auf, steht hier auch,
/// welche Quellen auf welche Spur kommen. Mit OBS legt das OBS fest, dann geht es nur um Namen, Farben und an/aus.
/// </summary>
internal sealed class TrackList : StackPanel
{
    private const double NameWidth = 250;
    private readonly bool _own;

    /// <param name="own">Spuren der eigenen Aufnahme, sonst die für Clips aus OBS.</param>
    public TrackList(bool own) => _own = own;

    /// <summary>Spuren oder Zuordnung geändert, der Mixer muss nachziehen.</summary>
    public event Action? Changed;

    private static AppSettings App => ClipManager.App.Settings;

    private static RecordingConfig? Config => OwnRecorder.Config;

    private int Count => _own ? Config!.Audio.Tracks.Count
        : Math.Max(1, App.TrackNames.Keys.Concat(App.TrackColors.Keys).Concat(App.TrackEnabledByDefault.Keys).DefaultIfEmpty(-1).Max() + 1);

    public void Refresh()
    {
        Children.Clear();
        if (_own && Config is null)
        {
            return;
        }

        var count = Count;
        for (var i = 0; i < count; i++)
        {
            Children.Add(Row(i, count));
        }

        if (count < (_own ? RecordingConfig.MaxTracks : 16))
        {
            var add = new Wpf.Ui.Controls.Button { Content = Tr("Spur hinzufügen", "Add track"), Icon = new SymbolIcon(SymbolRegular.Add24), Margin = new Thickness(0, 4, 0, 0) };
            add.Click += (_, _) => Add(count);
            Children.Add(add);
        }
    }

    private Border Row(int track, int count)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = _own ? new GridLength(NameWidth) : new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = _own ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        void Put(UIElement element, int column)
        {
            Grid.SetColumn(element, column);
            row.Children.Add(element);
        }

        Put(ColorButton(track), 0);
        Put(NameBox(track), 1);
        if (_own)
        {
            Put(Sources(track), 2);
        }

        var on = new ToggleSwitch
        {
            Content = Tr("Im Editor an", "On in the editor"), IsChecked = IsEnabled(track, count), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 4, 0),
            ToolTip = Tr("Ist diese Spur schon an, wenn du einen Clip öffnest? Umschalten geht dort jederzeit.",
                "Is this track already on when you open a clip? You can switch it there at any time."),
        };
        on.Click += (_, _) =>
        {
            // Nur merken, was wirklich umgestellt wurde: Sonst gilt die Regel „Spur mit allem aus, Rest an“
            App.TrackEnabledByDefault[track] = on.IsChecked == true;
            ClipManager.App.SaveSettings();
        };
        Put(on, 3);

        // Bei OBS nur die letzte: Welche Spur welche Nummer hat, steht dort fest
        if (count > 1)
        {
            var remove = new Wpf.Ui.Controls.Button
            {
                Icon = new SymbolIcon(SymbolRegular.Dismiss24) { FontSize = 14 }, Width = 32, Height = 32, Padding = new Thickness(0), Appearance = ControlAppearance.Transparent,
                VerticalAlignment = VerticalAlignment.Center, ToolTip = Tr("Spur entfernen", "Remove track"), Visibility = _own || track == count - 1 ? Visibility.Visible : Visibility.Hidden,
            };
            System.Windows.Automation.AutomationProperties.SetName(remove, Tr($"Spur {track + 1} entfernen", $"Remove track {track + 1}"));
            remove.Click += async (_, _) =>
            {
                if (!_own || await Dialogs.ConfirmAsync(Tr("Spur entfernen?", "Remove track?"), Tr($"{Title(track)} gibt es in neuen Clips dann nicht mehr. Die Quellen darauf bleiben im Mixer.",
                    $"{Title(track)} will then no longer exist in new clips. The sources on it stay in the mixer."), Tr("Entfernen",
                    "Remove")))
                {
                    Remove(track);
                }
            };
            Put(remove, 4);
        }

        var frame = new Border { Child = row, Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(10, 7, 6, 7), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BackgroundProperty, "GlassDarkBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "GlassEdgeBrush");
        return frame;
    }

    private string Title(int track) => _own && Config!.Audio.Tracks[track].Name is { Length: > 0 } name ? Tr($"„{name}“ (Spur {track + 1})",
        $"“{name}” (track {track + 1})") : Tr($"Spur {track + 1}",
        $"Track {track + 1}");

    private static bool IsEnabled(int track, int count) =>
        App.TrackEnabledByDefault.TryGetValue(track, out var on) ? on : ExportPlanner.DefaultAudioTracks(count).Contains(track);

    // ---------- Farbe ----------

    /// <summary>Farbfeld mit der Nummer der Spur, Klick = Farbe wählen.</summary>
    private static Button ColorButton(int track)
    {
        var button = new Button
        {
            Width = 32, Height = 32, Margin = new Thickness(0, 0, 10, 0), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = Tr("Farbe im Editor ändern",
                "Change color in the editor"),
            VerticalAlignment = VerticalAlignment.Center, Template = Swatch(App.TrackColor(track), (track + 1).ToString(), 8),
        };
        System.Windows.Automation.AutomationProperties.SetName(button, Tr($"Farbe von Spur {track + 1}", $"Color of track {track + 1}"));
        button.Click += (_, _) => ChooseColor(button, track);
        return button;
    }

    private static void ChooseColor(Button button, int track)
    {
        var current = App.TrackColor(track);
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        var swatches = new WrapPanel { Width = 6 * 32 };
        void Take(string? hex)
        {
            if (hex is null || hex == AppSettings.DefaultTrackColor(track))
            {
                App.TrackColors.Remove(track);
            }
            else
            {
                App.TrackColors[track] = hex;
            }

            menu.IsOpen = false;
            button.Template = Swatch(App.TrackColor(track), (track + 1).ToString(), 8);
            ClipManager.App.SaveSettings();
        }

        foreach (var hex in AppSettings.Palette)
        {
            var swatch = new Button { Width = 26, Height = 26, Margin = new Thickness(3), Cursor = System.Windows.Input.Cursors.Hand, Template = Swatch(hex, hex == current ? "✓" : "", 6) };
            swatch.Click += (_, _) => Take(hex);
            swatches.Children.Add(swatch);
        }

        menu.Items.Add(new System.Windows.Controls.MenuItem { Header = swatches, StaysOpenOnClick = true });
        if (App.TrackColors.ContainsKey(track))
        {
            var reset = new System.Windows.Controls.MenuItem { Header = Tr("Standardfarbe", "Default color") };
            reset.Click += (_, _) => Take(null);
            menu.Items.Add(reset);
        }

        menu.IsOpen = true;
    }

    private static ControlTemplate Swatch(string hex, string text, double radius)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        frame.SetValue(Border.BackgroundProperty, new SolidColorBrush(color));
        frame.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)));
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetValue(TextBlock.TextProperty, text);
        label.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
        label.SetValue(TextBlock.ForegroundProperty, (color.R * 299 + color.G * 587 + color.B * 114) / 1000 > 140 ? Brushes.Black : Brushes.White);
        label.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        label.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        frame.AppendChild(label);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = frame };
        template.Seal();
        return template;
    }

    // ---------- Name ----------

    private Wpf.Ui.Controls.TextBox NameBox(int track)
    {
        var name = _own ? Config!.Audio.Tracks[track].Name : App.TrackNames.GetValueOrDefault(track) ?? "";
        var box = new Wpf.Ui.Controls.TextBox
        {
            Text = name, MaxLength = 40, ClearButtonEnabled = false, VerticalAlignment = VerticalAlignment.Center, PlaceholderText = track == 0 ? Tr("z. B. Alles",
                "e.g. Everything") : Tr($"Spur {track + 1}",
                $"Track {track + 1}"),
            ToolTip = Tr("So heißt die Spur im Editor", "This is the track's name in the editor"),
        };
        System.Windows.Automation.AutomationProperties.SetName(box, Tr($"Name von Spur {track + 1}", $"Name of track {track + 1}"));
        box.LostKeyboardFocus += (_, _) =>
        {
            var wanted = box.Text.Trim();
            if (wanted == name)
            {
                return;
            }

            name = wanted;
            if (_own)
            {
                Config!.Audio.Tracks[track].Name = wanted;
                OwnRecorder.Save();
                OwnRecorder.PassTrackNamesOn();
            }
            else if (wanted.Length > 0)
            {
                App.TrackNames[track] = wanted;
            }
            else
            {
                App.TrackNames.Remove(track);
            }

            ClipManager.App.SaveSettings();
            Changed?.Invoke();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                System.Windows.Input.Keyboard.ClearFocus();
            }
        };
        return box;
    }

    // ---------- Was ist drauf? ----------

    /// <summary>Alle Quellen als kleine Knöpfe, leuchtend = ist auf dieser Spur.</summary>
    private WrapPanel Sources(int track)
    {
        var panel = new WrapPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var source in Config!.Sources)
        {
            var chip = new Button { Content = new TextBlock { Text = source.Name }, FontSize = 13, Padding = new Thickness(11, 4, 11, 5), Margin = new Thickness(0, 2, 6, 2), Cursor = System.Windows.Input.Cursors.Hand };
            void Look()
            {
                var on = source.IsOn(track);
                chip.SetResourceReference(BackgroundProperty, on ? "AccentButtonBackground" : "GlassBrush");
                chip.SetResourceReference(Control.ForegroundProperty, on ? "AccentButtonForeground" : "TextFillColorSecondaryBrush");
                chip.ToolTip = on ? Tr($"„{source.Name}“ ist auf dieser Spur. Klick = runternehmen",
                    $"“{source.Name}” is on this track. Click = remove") : Tr($"„{source.Name}“ ist nicht auf dieser Spur. Klick = draufnehmen",
                    $"“{source.Name}” isn't on this track. Click = add");
                System.Windows.Automation.AutomationProperties.SetName(chip, chip.ToolTip.ToString());
            }

            chip.Click += (_, _) =>
            {
                source.SetTrack(track, !source.IsOn(track));
                Look();
                OwnRecorder.Save();
                Changed?.Invoke();
            };
            Look();
            panel.Children.Add(chip);
        }

        return panel;
    }

    // ---------- Dazu und weg ----------

    private void Add(int count)
    {
        if (_own)
        {
            Config!.Audio.Tracks.Add(new RecordingTrack { Name = Tr($"Spur {count + 1}", $"Track {count + 1}"), Bitrate = Config.Audio.Tracks[0].Bitrate });
            Save();
            return;
        }

        // Mit einem Eintrag für die neue Spur bleibt sie auch ohne Namen in der Liste. Die anderen richten sich weiter nach der Regel
        App.TrackEnabledByDefault[count] = true;
        ClipManager.App.SaveSettings();
        Refresh();
    }

    private void Remove(int track)
    {
        App.RemoveTrack(track, Count);
        if (_own)
        {
            Config!.RemoveTrack(track);
            Save();
            return;
        }

        ClipManager.App.SaveSettings();
        Refresh();
    }

    private void Save()
    {
        OwnRecorder.Save();
        OwnRecorder.PassTrackNamesOn();
        ClipManager.App.SaveSettings();
        Refresh();
        Changed?.Invoke();
    }
}
