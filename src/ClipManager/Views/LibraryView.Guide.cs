using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClipManager.Core.Guide;
using ClipManager.Core.Library;

namespace ClipManager.Views;

// Was Tour und Anleitung von der Bibliothek brauchen
public partial class LibraryView
{
    /// <summary>Clip-Ordner, während der Tour auch der mit dem Beispiel-Clip.</summary>
    private static List<string> Folders => App.Sample.Folder is { } sample ? [.. App.Settings.ClipFolders, sample] : [.. App.Settings.ClipFolders];

    public bool HasOwnClips => _allClips.Any(c => c.RootFolder != App.Sample.Folder);

    public ClipFile? Find(string? path) => path is null ? null : _allClips.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));

    private void Help_Click(object sender, RoutedEventArgs e) => MainWindow.ShowGuideFrom(this);

    private (object? Tag, int Sort, string Search, GameChoice Game)? _beforeSample;

    /// <summary>Tour vorbei: Reiter, Sortierung, Suche und Spiel wie vorher.</summary>
    public Task LeaveSampleAsync()
    {
        if (_beforeSample is { } before)
        {
            _beforeSample = null;
            _searchTimer.Stop();
            SearchBox.Text = before.Search;
            _searchTimer.Stop();
            SortCombo.SelectedIndex = before.Sort;
            _gameChoice = before.Game;
            _showTag = before.Tag ?? "all";
            FillShowBar(_showTag);
        }

        return RefreshAsync();
    }

    /// <summary>Alles anzeigen, neueste zuerst, damit der Beispiel-Clip vorne steht.</summary>
    public async Task ShowSampleAsync(string path)
    {
        _beforeSample ??= (ShowTag, SortCombo.SelectedIndex, SearchBox.Text, _gameChoice);
        SetSelecting(false);
        _searchTimer.Stop();
        SearchBox.Text = "";
        _showTag = "all";
        SortCombo.SelectedIndex = 0;
        if (_gameChoices.Count > 0)
        {
            _gameChoice = _gameChoices[0];
        }

        FocusClip(path);
        await RefreshAsync();
        FillShowBar(_showTag);
    }

    /// <summary>Wo eine Stelle gerade zu sehen ist, null = gar nicht.</summary>
    public FrameworkElement? SpotOf(TourSpot spot) => spot switch
    {
        TourSpot.Tile or TourSpot.Open => SampleTile(),
        TourSpot.Star => SampleTile() is { } tile ? FindNamed(tile, "StarButton") : null,
        TourSpot.Search => SearchBox,
        TourSpot.Game => GameButton,
        TourSpot.Dock => StatusHost,
        TourSpot.Help => HelpButton,
        _ => null,
    };

    public bool IsSampleStarred => PageTiles.Any(t => t.IsFavorite && t.Clip.Path == App.Sample.Path);

    private FrameworkElement? SampleTile() =>
        App.Sample.Path is { } path && PageTiles.FirstOrDefault(t => t.Clip.Path == path) is { } tile
            && TileList.ItemContainerGenerator.ContainerFromItem(tile) is FrameworkElement container ? FindNamed(container, "TileRoot") : null;

    private static FrameworkElement? FindNamed(DependencyObject parent, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement element && element.Name == name)
            {
                return element;
            }

            if (FindNamed(child, name) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }
}
