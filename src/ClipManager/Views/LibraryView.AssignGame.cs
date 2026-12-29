using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using ClipManager.Core.Library;

namespace ClipManager.Views;

/// <summary>
/// „Spiel zuordnen“: Auswahl mit Suchfeld, per Rechtsklick auf einen Clip oder über die Auswahl-Leiste.
/// Bewusst ein eigenes Popup und kein Untermenü: in Menüs nimmt jeder Eintrag unter der Maus dem Suchfeld die Tasten weg.
/// </summary>
public partial class LibraryView
{
    private IReadOnlyList<string> _assignPaths = Array.Empty<string>();
    private IReadOnlyList<GameEntry> _assignGames = Array.Empty<GameEntry>();
    private string? _assignCurrent;
    private DateTime _assignClosedAt;

    /// <summary>Rechtsklick → „Spiel zuordnen …“.</summary>
    private void MenuGame_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile)
        {
            return;
        }

        // Erst wenn das Menü zu ist: es hält bis dahin die Maus fest, und das Popup ginge gleich wieder zu.
        var path = tile.Clip.Path;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => OpenAssign(new[] { path }, null)));
    }

    /// <summary>Auswahl-Leiste → „Spiel zuordnen“ für alle ausgewählten Clips.</summary>
    private void GameSelected_Click(object sender, RoutedEventArgs e)
    {
        // Klick auf den Knopf bei offener Auswahl schließt sie nur.
        if ((DateTime.UtcNow - _assignClosedAt).TotalMilliseconds < 250)
        {
            return;
        }

        var paths = _selected.ToList();
        if (paths.Count == 0)
        {
            SummaryText.Text = Tr("Erst Clips auswählen", "Select clips first");
            return;
        }

        OpenAssign(paths, GameSelectedButton);
    }

    /// <param name="target">Knopf, unter dem die Auswahl aufgeht; null = an der Maus.</param>
    private void OpenAssign(IReadOnlyList<string> paths, UIElement? target)
    {
        _assignPaths = paths;
        var clips = _allClips.Where(c => paths.Contains(c.Path, StringComparer.OrdinalIgnoreCase)).ToList();
        var keys = clips.Select(c => ClipGames.KeyOf(c, _games)).Distinct().ToList();
        _assignCurrent = keys.Count == 1 ? keys[0] : null;
        _assignGames = ClipGames.Group(_allClips.Where(c => !_hidden.Contains(c.Path)), _games).Games;

        AssignTitle.Text = paths.Count == 1
            ? Tr("Spiel zuordnen", "Assign game")
            : Tr($"Spiel zuordnen ({paths.Count} Clips)", $"Assign game ({paths.Count} clips)");
        AssignNone.IsEnabled = _assignCurrent != ClipGames.UnknownKey;
        AssignAuto.Visibility = paths.Any(_games.ContainsKey) ? Visibility.Visible : Visibility.Collapsed;
        AssignBody.MinHeight = 0;
        AssignSearch.Text = string.Empty;
        FillAssignList();

        AssignPopup.PlacementTarget = target;
        AssignPopup.Placement = target != null ? PlacementMode.Bottom : PlacementMode.MousePoint;
        AssignPopup.VerticalOffset = target != null ? 6 : 0;
        AssignPopup.IsOpen = true;
    }

    private void FillAssignList()
    {
        var items = ClipGames.Find(_assignGames, AssignSearch.Text)
            .Select(g => new GameChoice(g.Name, Game: g.Key, Count: g.Count, IsCurrent: g.Key == _assignCurrent)
            {
                Icon = GameIcons.Get(g.Name),
                Symbol = Wpf.Ui.Controls.SymbolRegular.Empty,
            })
            .ToList();
        AssignList.ItemsSource = items;
        AssignList.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AssignNoHits.Visibility = items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (items.Count > 0)
        {
            AssignList.ScrollIntoView(items[0]);
        }

        var name = ClipGames.NewName(_assignGames, AssignSearch.Text);
        AssignNewText.Text = name != null ? Tr($"„{name}“ als neues Spiel", $"“{name}” as a new game") : Tr("Neues Spiel …", "New game …");
    }

    private void AssignPopup_Opened(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            AssignBody.MinHeight = AssignBody.ActualHeight;
            AssignSearch.Focus();
            Keyboard.Focus(AssignSearch);
            if (AssignList.Items.OfType<GameChoice>().FirstOrDefault(c => c.IsCurrent) is { } current)
            {
                AssignList.ScrollIntoView(current);
            }
        }));
    }

    private void AssignPopup_Closed(object? sender, EventArgs e) => _assignClosedAt = DateTime.UtcNow;

    private void AssignSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (AssignPopup.IsOpen)
        {
            FillAssignList();
        }
    }

    /// <summary>Esc = zu. Im Suchfeld: Enter = erster Treffer (ohne Treffer neues Spiel), Pfeil runter = in die Liste.</summary>
    private void Assign_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var first = AssignList.Items.OfType<GameChoice>().FirstOrDefault();
        switch (e.Key)
        {
            case Key.Escape:
                AssignPopup.IsOpen = false;
                e.Handled = true;
                break;
            case Key.Enter when AssignSearch.IsKeyboardFocusWithin:
                e.Handled = true;
                if (string.IsNullOrWhiteSpace(AssignSearch.Text))
                {
                    break;
                }

                if (first != null)
                {
                    Assign(first.Label);
                }
                else if (ClipGames.NewName(_assignGames, AssignSearch.Text) is { } name)
                {
                    Assign(name);
                }

                break;
            case Key.Enter when AssignList.IsKeyboardFocusWithin && AssignList.SelectedItem is GameChoice choice:
                e.Handled = true;
                Assign(choice.Label);
                break;
            case Key.Down when AssignSearch.IsKeyboardFocusWithin && first != null:
                e.Handled = true;
                AssignList.SelectedItem = first;
                AssignList.ScrollIntoView(first);
                AssignList.UpdateLayout();
                (AssignList.ItemContainerGenerator.ContainerFromItem(first) as ListBoxItem)?.Focus();
                break;
        }
    }

    private void AssignItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: GameChoice choice })
        {
            e.Handled = true;
            Assign(choice.Label);
        }
    }

    private async void AssignNew_Click(object sender, RoutedEventArgs e)
    {
        if (ClipGames.NewName(_assignGames, AssignSearch.Text) is { } typed)
        {
            Assign(typed);
            return;
        }

        var paths = _assignPaths;
        AssignPopup.IsOpen = false;
        var name = await Dialogs.PromptAsync(Tr("Spiel zuordnen", "Assign game"), Tr("Name des Spiels (z.B. Valorant, Minecraft):",
            "Name of the game (e.g. Valorant, Minecraft):"), string.Empty, Tr("Zuordnen",
            "Assign"));
        if (!string.IsNullOrWhiteSpace(name) && ClipGames.Key(name).Length > 0)
        {
            await AssignGameAsync(paths, name.Trim());
        }
    }

    private void AssignNone_Click(object sender, RoutedEventArgs e) => Assign(string.Empty);

    private void AssignAuto_Click(object sender, RoutedEventArgs e) => Assign(null);

    /// <summary>Auswahl zu und merken. null = wieder automatisch, leer = kein Spiel.</summary>
    private async void Assign(string? game)
    {
        AssignPopup.IsOpen = false;
        await AssignGameAsync(_assignPaths, game);
    }
}
