using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core;
using ClipManager.Core.Editing;

namespace ClipManager.Editor;

/// <summary>
/// Schrift eines Text-Objekts: Knopf in der Eigenschaften-Leiste, darunter die Auswahl mit Kacheln.
/// Sie bleibt beim Anklicken offen, damit man mehrere Schriften direkt im Video ausprobieren kann.
/// </summary>
public partial class EditorView
{
    private const string OwnFonts = "eigene";

    private Popup? _fontPopup;
    private DateTime _fontPopupClosedAt;

    /// <summary>Schriftnamen auf dem Knopf an den Text anpassen (auch nach Rückgängig).</summary>
    private Action? _showFontName;

    /// <summary>Gewählte Gruppe: null = alle, sonst Name der <see cref="TextFontGroup"/> oder <see cref="OwnFonts"/>.</summary>
    private string? _fontGroup;

    /// <summary>Auswahl schließen. True, wenn sie offen war.</summary>
    private bool CloseFontPopup()
    {
        if (_fontPopup is not { IsOpen: true } popup)
        {
            return false;
        }

        popup.IsOpen = false;
        return true;
    }

    private Button BuildFontButton(string id)
    {
        var name = new TextBlock { FontSize = 13, MaxWidth = 130, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var button = new Wpf.Ui.Controls.Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    name,
                    new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.ChevronDown16, FontSize = 12, Margin = new Thickness(6, 0, 0, 0) },
                },
            },
            Height = 29,
            Padding = new Thickness(9, 0, 7, 0),
            Margin = new Thickness(0, 0, 8, 0),
            Focusable = false,
            ToolTip = Tr("Schriftart", "Font"),
        };

        void ShowName()
        {
            var font = _timeline?.FindOverlay(id)?.Font;
            name.Text = TextFontFaces.NameOf(font);
            TextFontFaces.Apply(name, font);
            if (font == null)
            {
                name.FontWeight = FontWeights.Normal;
            }
        }

        ShowName();
        _showFontName = ShowName;
        button.Click += (_, _) =>
        {
            // Klick auf den Knopf bei offener Auswahl: sie ging beim Drücken schon zu, nicht gleich wieder öffnen
            if ((DateTime.UtcNow - _fontPopupClosedAt).TotalMilliseconds >= 250)
            {
                OpenFontPopup(button, id);
            }
        };
        return button;
    }

    private void OpenFontPopup(FrameworkElement anchor, string id)
    {
        SetPlaying(false);
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var tiles = new UniformGrid { Columns = 3, VerticalAlignment = VerticalAlignment.Top };
        var scroll = new ScrollViewer
        {
            Height = 264,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = tiles,
        };
        var add = new Button
        {
            Style = (Style)FindResource("ChipButtonAdd"),
            Content = Tr("+ Eigene Schrift …", "+ Your own font …"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
            Focusable = false,
            ToolTip = Tr("Schriftdatei (.ttf oder .otf) hinzufügen", "Add a font file (.ttf or .otf)"),
        };
        var popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Bottom,
            VerticalOffset = 8,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = new Border
            {
                Width = 438,
                Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x1D, 0x1A, 0x22)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                Child = new StackPanel { Children = { chips, scroll, add } },
            },
        };

        void Pick(string? font)
        {
            if (_timeline?.FindOverlay(id) is { } item && item.Font != font)
            {
                _timeline.UpdateOverlay(id, o => o.Font = font);
            }

            Build(keepScroll: true);
        }

        void Build(bool keepScroll)
        {
            var current = _timeline?.FindOverlay(id);
            var own = App.Settings.CustomFonts.Where(TextFontFaces.Exists).ToList();
            if (_fontGroup == OwnFonts && own.Count == 0)
            {
                _fontGroup = null;
            }

            chips.Children.Clear();
            AddChip(null, Tr("Alle", "All"));
            foreach (var group in Enum.GetValues<TextFontGroup>())
            {
                AddChip(group.ToString(), TextFonts.GroupName(group));
            }

            if (own.Count > 0)
            {
                AddChip(OwnFonts, Tr("Eigene", "Yours"));
            }

            tiles.Children.Clear();
            var sample = TextFonts.Sample(current?.Text);
            if (_fontGroup == null)
            {
                AddTile(null, 1);
            }

            if (_fontGroup is null or OwnFonts)
            {
                own.ForEach(f => AddTile(f, 1));
            }

            foreach (var font in TextFonts.All.Where(f => _fontGroup == null || f.Group.ToString() == _fontGroup))
            {
                AddTile(font.Id, font.Scale);
            }

            if (!keepScroll)
            {
                scroll.ScrollToTop();
            }

            void AddChip(string? group, string text)
            {
                var chip = new Button
                {
                    Style = (Style)FindResource(_fontGroup == group ? "ChipButtonActive" : "ChipButton"),
                    Content = text,
                    Padding = new Thickness(10, 0, 10, 0),
                    Margin = new Thickness(0, 0, 6, 6),
                    Focusable = false,
                };
                chip.Click += (_, _) =>
                {
                    _fontGroup = group;
                    Build(keepScroll: false);
                };
                chips.Children.Add(chip);
            }

            void AddTile(string? font, double scale)
            {
                var preview = new TextBlock { Text = sample, FontSize = 20 * scale, Foreground = Brushes.White };
                TextFontFaces.Apply(preview, font);
                var name = TextFontFaces.NameOf(font);
                var tile = new Button
                {
                    Style = (Style)FindResource(current?.Font == font ? "FontTileActive" : "FontTile"),
                    Focusable = false,
                    ToolTip = name,
                    Content = new StackPanel
                    {
                        Children =
                        {
                            new Viewbox { Height = 34, MaxWidth = 116, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = preview },
                            new TextBlock
                            {
                                Text = name,
                                FontSize = 10.5,
                                Opacity = 0.65,
                                Foreground = Brushes.White,
                                HorizontalAlignment = HorizontalAlignment.Center,
                                TextTrimming = TextTrimming.CharacterEllipsis,
                            },
                        },
                    },
                };
                tile.Click += (_, _) => Pick(font);
                if (TextFonts.CustomFile(font) != null)
                {
                    tile.ToolTip = Tr($"{name} · Rechtsklick zum Entfernen", $"{name} · right-click to remove");
                    tile.MouseRightButtonUp += (_, e) =>
                    {
                        // Nur aus der Auswahl: Texte, die sie schon benutzen, behalten sie
                        e.Handled = true;
                        App.Settings.CustomFonts.Remove(font!);
                        SaveFontSettings();
                        Build(keepScroll: true);
                    };
                }

                tiles.Children.Add(tile);
            }
        }

        add.Click += (_, _) =>
        {
            // Läge sonst über dem Datei-Dialog und über einer Fehlermeldung
            popup.IsOpen = false;
            var font = PickFontFile();
            if (font != null)
            {
                if (!App.Settings.CustomFonts.Contains(font))
                {
                    App.Settings.CustomFonts.Add(font);
                    SaveFontSettings();
                }

                _fontGroup = OwnFonts;
                Pick(font);
                popup.IsOpen = true;
            }
        };
        popup.Closed += (_, _) => _fontPopupClosedAt = DateTime.UtcNow;
        Build(keepScroll: false);
        _fontPopup = popup;
        popup.IsOpen = true;
    }

    private static void SaveFontSettings()
    {
        try
        {
            App.SaveSettings();
        }
        catch (Exception ex)
        {
            Log.Error("Einstellungen konnten nicht gespeichert werden", ex);
        }
    }

    private static string? PickFontFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Tr("Schrift hinzufügen", "Add font"),
            Filter = Tr("Schriften|", "Fonts|") + string.Join(';', TextFonts.Extensions.Select(x => "*" + x)),
        };
        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        try
        {
            if (TextFonts.IsSupported(dialog.FileName) && TextFontFaces.Import(dialog.FileName) is { } id)
            {
                return id;
            }

            _ = Dialogs.ErrorAsync(Tr("Diese Datei ist keine Schrift, die Clippy benutzen kann.", "This file isn't a font Clippy can use."));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Error("Schrift konnte nicht übernommen werden", ex);
            _ = Dialogs.ErrorAsync(Tr($"Die Schrift konnte nicht geladen werden: {ex.Message}", $"The font couldn't be loaded: {ex.Message}"));
        }

        return null;
    }
}
