using System.Windows;
using System.Windows.Controls;
using ClipManager.Core;
using ClipManager.Core.Library;

namespace ClipManager.Views;

/// <summary>Spiel-Icons in der Bibliothek: Kacheln, Spiel-Auswahl, Kategorien und die Menüpunkte dazu.</summary>
public partial class LibraryView
{
    private readonly List<(ContentControl Icon, string Category)> _chipIcons = new();

    private Dictionary<string, string> _clipIcons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Icon nur für diesen Clip, sonst das des Spiels.</summary>
    private GameIcon? IconOf(ClipFile clip)
    {
        var game = ClipGames.Of(clip, _games);
        return _clipIcons.TryGetValue(clip.Path, out var own) ? GameIcons.GetForClip(own, game)
            : game != null ? GameIcons.Get(game)
            : null;
    }

    private static bool IsGame(GameChoice choice) => choice is { IsHeader: false, Folder: null, Game: { } game } && game != ClipGames.UnknownKey;

    private static ContentControl NewGameIcon(double size, Thickness margin)
    {
        var icon = new ContentControl
        {
            Width = size,
            Height = size,
            Margin = margin,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            Visibility = Visibility.Collapsed,
        };
        icon.SetResourceReference(ContentControl.ContentTemplateProperty, "GameIconTemplate");
        return icon;
    }

    private static void ShowIcon(ContentControl target, GameIcon? icon)
    {
        target.Content = icon;
        target.Visibility = icon != null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Gewähltes Spiel auf dem Knopf der Spiel-Auswahl zeigen.</summary>
    private void ShowGameChoice()
    {
        GameButtonText.Text = _gameChoice.Label;
        GameButtonCount.Text = _gameChoice.CountText;
        ShowIcon(GameButtonIcon, IsGame(_gameChoice) ? GameIcons.Get(_gameChoice.Label) : null);
        GameButtonSymbol.Symbol = _gameChoice.Folder != null ? Wpf.Ui.Controls.SymbolRegular.Folder24 : Wpf.Ui.Controls.SymbolRegular.Games24;
        GameButtonSymbol.Visibility = GameButtonIcon.Content == null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Kategorien, die wie eines der erkannten Spiele heißen, bekommen dessen Icon.</summary>
    private void UpdateChipIcons()
    {
        foreach (var (icon, category) in _chipIcons)
        {
            var key = ClipGames.Key(category);
            var game = key.Length == 0 ? null : _gameChoices.FirstOrDefault(c => IsGame(c) && c.Game == key);
            ShowIcon(icon, game != null ? GameIcons.Get(game.Label) : null);
        }
    }

    // ---------- Icon ändern (Rechtsklick) ----------

    /// <summary>Rechtsklick → „Icon ändern“: Untermenü beim Aufklappen füllen.</summary>
    private void MenuIcon_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || sender is not MenuItem parent || TileOf(sender) is not { } tile)
        {
            return;
        }

        parent.Items.Clear();
        if (!App.Settings.GameIcons)
        {
            parent.Items.Add(new MenuItem { Header = Tr("Spiel-Icons sind in den Einstellungen aus", "Game icons are turned off in Settings"), IsEnabled = false });
            return;
        }

        var path = tile.Clip.Path;
        var game = ClipGames.Of(tile.Clip, _games);
        void Add(string header, Wpf.Ui.Controls.SymbolRegular symbol, Func<Task> action)
        {
            var item = new MenuItem { Header = header, Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = symbol } };
            item.Click += async (_, _) =>
            {
                try
                {
                    await action();
                }
                catch (Exception ex)
                {
                    Log.Error("Icon konnte nicht geändert werden", ex);
                    await Dialogs.ErrorAsync(Tr("Das Icon konnte nicht geändert werden. Nimm am besten ein PNG, ein JPG oder die .exe des Programms.",
                        "The icon couldn't be changed. It's best to use a PNG, a JPG or the program's .exe."));
                }
            };
            parent.Items.Add(item);
        }

        Add(Tr("Bild oder Programm wählen …", "Choose image or program …"), Wpf.Ui.Controls.SymbolRegular.Image24, () => ChooseIconAsync(path, game));
        if (game != null)
        {
            Add(Tr($"Bei „{game}“ nur den Buchstaben zeigen", $"Show only the letter for “{game}”"), Wpf.Ui.Controls.SymbolRegular.TextFont24, () =>
            {
                GameIcons.SetLetterOnly(game);
                SetClipIcon(path, null);
                return Task.CompletedTask;
            });
        }

        if (_clipIcons.ContainsKey(path))
        {
            Add(game != null ? Tr($"Wieder das Icon von „{game}“ nehmen", $"Use the icon of “{game}” again") : Tr("Eigenes Icon entfernen", "Remove custom icon"), Wpf.Ui.Controls.SymbolRegular.ArrowReset24, () =>
            {
                SetClipIcon(path, null);
                return Task.CompletedTask;
            });
        }
        else if (game != null)
        {
            Add(Tr($"Icon für „{game}“ neu suchen", $"Search again for an icon for “{game}”"), Wpf.Ui.Controls.SymbolRegular.ArrowClockwise24, () =>
            {
                GameIcons.SearchAgain(game);
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>Datei wählen, dann fragen: ab jetzt immer für dieses Spiel oder nur für diesen Clip?</summary>
    private async Task ChooseIconAsync(string path, string? game)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = game != null ? Tr($"Icon für „{game}“ wählen", $"Choose icon for “{game}”") : Tr("Icon wählen", "Choose icon"),
            Filter = Tr("Bilder und Programme|*.png;*.jpg;*.jpeg;*.ico;*.bmp;*.gif;*.exe",
                "Images and programs|*.png;*.jpg;*.jpeg;*.ico;*.bmp;*.gif;*.exe"),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        var png = GameIcons.ReadChosen(dialog.FileName);
        var always = game == null
            ? false
            : await Dialogs.AskAsync(
                Tr("Icon ändern", "Change icon"),
                Tr($"Soll „{game}“ ab jetzt immer dieses Icon haben? Das gilt für alle Clips davon, auch für neue.",
                    $"Should “{game}” always have this icon from now on? This applies to all its clips, including new ones."),
                Tr("Ja, immer", "Yes, always"),
                Tr("Nur dieser Clip", "Only this clip"));
        if (always == null)
        {
            return;
        }

        if (always == true)
        {
            GameIcons.SetCustom(game!, png);
            SetClipIcon(path, null);
        }
        else
        {
            SetClipIcon(path, GameIcons.SaveForClip(png));
        }
    }

    /// <summary>Icon nur für diesen Clip setzen (null = Icon des Spiels) und die Kacheln auffrischen.</summary>
    private void SetClipIcon(string path, string? icon)
    {
        if (icon != null || _clipIcons.ContainsKey(path))
        {
            App.Db.SetClipIcon(path, icon);
            if (icon != null)
            {
                _clipIcons[path] = icon;
            }
            else
            {
                _clipIcons.Remove(path);
            }
        }

        foreach (var tile in PageTiles)
        {
            tile.GameIcon = IconOf(tile.Clip);
        }
    }
}
