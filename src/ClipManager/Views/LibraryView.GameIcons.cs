using System.Windows;
using System.Windows.Controls;
using ClipManager.Core;
using ClipManager.Core.Library;

namespace ClipManager.Views;

/// <summary>Spiel-Icons in der Bibliothek: Kacheln, Spiel-Auswahl, Kategorien und die Menüpunkte dazu.</summary>
public partial class LibraryView
{
    private readonly List<(ContentControl Icon, string Category)> _chipIcons = new();

    private GameIcon? IconOf(ClipFile clip) => ClipGames.Of(clip, _games) is { } game ? GameIcons.Get(game) : null;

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

    /// <summary>Im Menü „Spiel zuordnen“ ganz oben (die Spiele-Liste darunter ist lang): eigenes Bild fürs aktuelle Spiel oder nochmal suchen.</summary>
    private void AddIconEntries(ItemsControl menu, string? game)
    {
        if (game == null || !App.Settings.GameIcons)
        {
            return;
        }

        var own = new MenuItem
        {
            Header = $"Eigenes Icon für „{game}“ …",
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Image24 },
        };
        own.Click += async (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"Icon für „{game}“ wählen",
                Filter = "Bilder (*.png;*.jpg;*.jpeg;*.ico;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.ico;*.bmp;*.gif",
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            {
                return;
            }

            try
            {
                GameIcons.SetCustom(game, dialog.FileName);
            }
            catch (Exception ex)
            {
                Log.Error("Eigenes Spiel-Icon konnte nicht übernommen werden", ex);
                await Dialogs.ErrorAsync("Das Bild konnte nicht gelesen werden. Nimm am besten ein PNG oder JPG.");
            }
        };
        menu.Items.Add(own);

        var again = new MenuItem
        {
            Header = "Icon neu suchen",
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.ArrowClockwise24 },
        };
        again.Click += (_, _) => GameIcons.SearchAgain(game);
        menu.Items.Add(again);
        menu.Items.Add(new Separator());
    }
}
