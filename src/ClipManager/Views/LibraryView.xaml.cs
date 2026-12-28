using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClipManager.Core;
using ClipManager.Core.Editing;
using ClipManager.Core.Library;
using ClipManager.Core.Media;

namespace ClipManager.Views;

public partial class LibraryView : UserControl
{
    // Kachel 296 breit + 16 Abstand (siehe TileTemplate). Reihen pro Seite fest, Spalten je nach Fensterbreite,
    // damit die letzte Reihe voll ist.
    private const double TileSlotWidth = 312;
    private const int RowsPerPage = 5;
    private const double TileGutter = 18;
    private int _pageSize = 25;
    private readonly DispatcherTimer _resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    private int PageSize => _pageSize;

    // ffprobe-Aufrufe begrenzen, damit die Platte nicht überlastet wird.
    private static readonly SemaphoreSlim ProbeLimit = new(4);

    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private readonly List<FileSystemWatcher> _watchers = new();

    private IReadOnlyList<ClipFile> _allClips = Array.Empty<ClipFile>();
    private IReadOnlyList<ClipFile> _filtered = Array.Empty<ClipFile>();
    private HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _edited = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ClipEditState> _edits = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _games = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, TimeSpan> _durations = new(StringComparer.OrdinalIgnoreCase);
    private List<ClipCategory> _categories = new();
    private Dictionary<long, HashSet<string>> _members = new();
    private string _signature = string.Empty;
    private int _page;
    private int _refreshVersion;
    private bool _updatingFilters;
    private CancellationTokenSource? _pageCts;
    private CancellationTokenSource? _analyzeCts;

    public LibraryView()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            _resizeTimer.Stop();
            _resizeTimer.Start();
            FitSearchBox();
        };
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            UpdatePageSize();
        };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            ApplyFilter(resetPage: true);
        };
        _watchTimer.Tick += async (_, _) =>
        {
            _watchTimer.Stop();
            await RefreshAsync(onlyIfChanged: true);
        };
        Editor.EditorView.EditsSaved += OnEditsSaved;
        Editor.EditorView.FavoriteChanged += OnFavoriteChanged;
        SharedLinks.Changed += OnLinksChanged;
        _longPressTimer.Tick += LongPress_Tick;
        PreviewMouseLeftButtonUp += (_, _) => EndDragSelect();
        _previewTimer.Tick += (_, _) => UpdatePreviewProgress();
        FillShowBar(null);
        WatchDatePopup();
    }

    /// <summary>Einstellungen öffnen (Zahnrad oben rechts in der Glas-Leiste).</summary>
    public event EventHandler? SettingsRequested;

    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Neuer Nutzer will, dass Clippy selbst aufnimmt: Einstellungen → Aufnahme öffnen.</summary>
    public event EventHandler? RecordingRequested;

    private void EmptyRecord_Click(object sender, RoutedEventArgs e) => RecordingRequested?.Invoke(this, EventArgs.Empty);

    private void SelectMode_Click(object sender, RoutedEventArgs e)
    {
        SetSelecting(!_selecting);
        if (_selecting)
        {
            SelectionText.Text = Tr("Clips anklicken oder gedrückt über Clips ziehen", "Click clips or drag across them while holding the button");
        }
    }

    /// <summary>Liest die Clip-Ordner neu ein.</summary>
    public async Task RefreshAsync(bool onlyIfChanged = false)
    {
        var version = ++_refreshVersion;
        var folders = App.Settings.ClipFolders.ToList();
        UpdateWatchers(folders);

        if (folders.Count == 0)
        {
            _allClips = Array.Empty<ClipFile>();
            _signature = string.Empty;
            SummaryText.Text = string.Empty;
            UpdateGameChoices();
            ApplyFilter(resetPage: true);
            return;
        }

        if (!onlyIfChanged)
        {
            SummaryText.Text = Tr("Suche Clips …", "Searching for clips …");
        }

        var exportFolder = App.ExportFolder;
        var subfolders = App.Settings.ScanSubfolders;
        var (clips, favorites, durations, edits, names, seen, hidden, games, clipIcons) = await Task.Run(() =>
            (ClipScanner.Scan(folders, exportFolder, subfolders), App.Db.GetFavorites(), App.Db.GetDurations(), App.Db.GetEdits(), App.Db.GetDisplayNames(), App.Db.GetSeen(), App.Db.GetHidden(), App.Db.GetGames(), App.Db.GetClipIcons()));
        var edited = new HashSet<string>(edits.Keys, StringComparer.OrdinalIgnoreCase);
        _hidden = hidden;
        _games = games;
        _clipIcons = clipIcons;
        LoadCategories();

        if (version != _refreshVersion)
        {
            return;
        }

        var signature = string.Join('\n', clips.Select(c => $"{c.Path}|{c.SizeBytes}|{c.ModifiedUtc.Ticks}"));
        if (onlyIfChanged && signature == _signature)
        {
            UpdateGameChoices();
            return;
        }

        _signature = signature;
        _allClips = clips;
        _favorites = favorites;
        _durations = durations;
        _edited = edited;
        _edits = edits;
        _names = names;
        _seen = seen;
        UpdateGameChoices();
        UpdateSummary(analyzed: null);
        ApplyFilter(resetPage: false);
        _ = AnalyzeAllAsync(clips);
    }

    // ---------- Anzeige ----------

    private object? _showTag = "all";

    /// <summary>Gewählter Reiter ("all", "fav", "edited", "unedited", "hidden") oder die Id einer eigenen Kategorie.</summary>
    private object? ShowTag => _showTag;

    /// <summary>Filter "Versteckt" ist gewählt.</summary>
    private bool ShowingHidden => ShowTag is "hidden";

    /// <summary>Gewählte eigene Kategorie (oder null).</summary>
    private ClipCategory? CurrentCategory => ShowTag is long id ? _categories.FirstOrDefault(c => c.Id == id) : null;

    private LibraryFilter CurrentFilter() => new(
        FavoritesOnly: ShowTag is "fav",
        HiddenOnly: ShowingHidden,
        Edited: ShowTag switch
        {
            "edited" => EditedFilter.Edited,
            "unedited" => EditedFilter.Unedited,
            _ => EditedFilter.All,
        },
        OnlyPaths: ShowTag is long id ? _members.GetValueOrDefault(id) ?? new HashSet<string>() : null,
        Folder: _gameChoice.Folder,
        Game: _gameChoice.Game,
        Search: SearchBox.Text,
        Sort: SortCombo.SelectedIndex switch
        {
            1 => ClipSort.Oldest,
            2 => ClipSort.Longest,
            3 => ClipSort.Largest,
            4 => ClipSort.Name,
            5 => ClipSort.EditedFirst,
            _ => ClipSort.Newest,
        });

    private string? _focusPath;

    /// <summary>
    /// Beim Zurückkommen aus dem Editor: die Seite mit diesem Clip zeigen und ihn kurz aufleuchten lassen.
    /// Greift beim nächsten Anzeigen der Seite (RefreshAsync danach).
    /// </summary>
    public void FocusClip(string path) => _focusPath = path;

    /// <summary>
    /// Wieder sichtbar (zurück aus Editor oder Einstellungen): Seite mit dem zuletzt offenen Clip zeigen und nur dann
    /// alles neu einlesen und aufbauen, wenn sich an den Dateien etwas geändert hat.
    /// </summary>
    public Task ShowAgainAsync()
    {
        if (_signature.Length == 0)
        {
            return RefreshAsync();
        }

        ApplyFilter(resetPage: false);
        return RefreshAsync(onlyIfChanged: true);
    }

    /// <summary>Clips (alle Ordner, auch versteckte), die während dieses Clips gespeichert wurden.</summary>
    public IReadOnlyList<SiblingClip> SiblingsOf(ClipFile clip, TimeSpan duration) =>
        ClipOverlap.SavedDuring(clip, duration, _allClips, _durations);

    /// <summary>Bekannte Länge eines Clips, oder null.</summary>
    public TimeSpan? DurationOf(string path) => _durations.TryGetValue(path, out var d) ? d : null;

    private void ApplyFilter(bool resetPage)
    {
        _filtered = QueryClips();
        ApplyJump(filterChanged: resetPage);
        UpdateTabCounts();
        if (resetPage)
        {
            _page = 0;
        }

        if (_focusPath != null && LibraryQuery.PageOf(_filtered, _focusPath, PageSize) is { } focusPage)
        {
            _page = focusPage;
        }

        _page = Math.Clamp(_page, 0, LibraryQuery.PageCount(_filtered.Count, PageSize) - 1);
        ShowPage();
    }

    /// <summary>Seitengröße an die Spaltenzahl anpassen; die Seite mit dem bisher ersten Clip bleibt sichtbar.</summary>
    private void UpdatePageSize()
    {
        // Breite für die Kacheln: Steuerelement minus Bildlaufleiste.
        // (Innenabstand der Liste abziehen: der ist nur Platz für den Leucht-Rand, das Panel bekommt ihn nicht.)
        var width = TileList.ActualWidth > 0
            ? TileList.ActualWidth - TileList.Padding.Left - TileList.Padding.Right
            : ActualWidth - SystemParameters.VerticalScrollBarWidth;
        // Gleiche Spaltenzahl wie SpreadWrapPanel (rechts bleibt Platz für die Bildlaufleiste).
        var size = LibraryQuery.PageSizeFor(SpreadWrapPanel.UsableWidth(width, TileGutter), TileSlotWidth, RowsPerPage);
        if (size == _pageSize)
        {
            return;
        }

        _page = LibraryQuery.PageAfterResize(_page, _pageSize, size);
        _pageSize = size;
        if (_filtered.Count > 0)
        {
            _page = Math.Clamp(_page, 0, LibraryQuery.PageCount(_filtered.Count, PageSize) - 1);
            ShowPage();
        }
    }

    private void ShowPage()
    {
        _pageCts?.Cancel();
        StopPreviews();

        if (App.Settings.ClipFolders.Count == 0)
        {
            ShowEmpty(Tr("Noch keine Clip-Ordner", "No clip folders yet"), Tr("Füge den Ordner mit deinen Clips hinzu. Noch keine Clips? Dann lass Clippy oder OBS welche aufnehmen.",
                "Add the folder with your clips. No clips yet? Then let Clippy or OBS record some."));
            return;
        }

        if (_allClips.Count == 0)
        {
            ShowEmpty(Tr("Keine Clips gefunden", "No clips found"), Tr("In deinen Clip-Ordnern liegen noch keine Videos.", "There are no videos in your clip folders yet."));
            return;
        }

        if (_filtered.Count == 0 && ShowingHidden && _hidden.Count == 0)
        {
            ShowEmpty(Tr("Keine versteckten Clips", "No hidden clips"), Tr("Versteck einen Clip per Rechtsklick → „Verstecken“, dann taucht er hier auf.",
                "Hide a clip with right-click → “Hide” and it shows up here."));
            return;
        }

        if (_filtered.Count == 0)
        {
            ShowEmpty(Tr("Nichts gefunden", "Nothing found"), Tr("Kein Clip passt zu deinem Filter.", "No clip matches your filter."));
            return;
        }

        var pageClips = LibraryQuery.Page(_filtered, _page, PageSize);
        if (TryReusePage(pageClips))
        {
            return;
        }

        var tiles = pageClips
            .Select(c =>
            {
                var kept = KeptOf(c, null);
                var at = ClipPreview.ThumbnailAt(kept);
                var thumbnail = ThumbnailImages.TryGet(c, at);
                return new ClipTileViewModel(c, _favorites.Contains(c.Path), _edited.Contains(c.Path), _names.GetValueOrDefault(c.Path))
                {
                    SelectionMode = _selecting,
                    IsSelected = _selected.Contains(c.Path),
                    IsNew = NewClips.IsNew(c, App.Settings.NewClipsSince, _seen),
                    IsHidden = _hidden.Contains(c.Path),
                    HasLink = SharedLinks.For(c.Path) != null,
                    KeptRanges = kept,
                    ThumbnailAt = thumbnail == null ? null : at,
                    Thumbnail = thumbnail,
                    GameIcon = IconOf(c),
                };
            })
            .ToList();

        // Clip, aus dem man zurückkommt, kurz aufleuchten lassen und ins Bild holen
        var focus = _focusPath == null ? null : tiles.FirstOrDefault(t => string.Equals(t.Clip.Path, _focusPath, StringComparison.OrdinalIgnoreCase));
        _focusPath = null;
        if (focus != null)
        {
            focus.IsFlashing = true;
        }

        MarkJumpTiles(tiles);

        // Kacheln, die vorher nicht zu sehen waren, gestaffelt einblenden (Seitenwechsel, Filter);
        // beim bloßen Neu-Einlesen bleiben die schon sichtbaren ruhig.
        var index = 0;
        foreach (var tile in tiles)
        {
            if (!_shownPaths.Contains(tile.Clip.Path))
            {
                tile.EnterDelayMs = Math.Min(index * 22, 420);
                index++;
            }
        }

        _shownPaths = tiles.Select(t => t.Clip.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        TileList.ItemsSource = tiles;
        if (EmptyState.Visibility == Visibility.Visible)
        {
            EmptyState.Visibility = Visibility.Collapsed;
        }

        TileScroller.Visibility = Visibility.Visible;
        TileScroller.ScrollToTop();
        if (focus != null)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (TileList.ItemContainerGenerator.ContainerFromItem(focus) is FrameworkElement container)
                {
                    container.BringIntoView();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        UpdatePager();

        var cts = new CancellationTokenSource();
        _pageCts = cts;
        _ = LoadTilesAsync(tiles, cts.Token);
    }

    /// <summary>
    /// Zeigt die Seite dieselben Clips wie schon (z.B. zurück aus dem Editor, Neu-Einlesen ohne Änderung), werden nur
    /// Stern, Schere, „NEU“ usw. aufgefrischt, statt alle Kacheln samt Bildern neu zu bauen. Das spart das Ruckeln.
    /// </summary>
    private bool TryReusePage(IReadOnlyList<ClipFile> pageClips)
    {
        var current = PageTiles;
        if (current.Count == 0 || current.Count != pageClips.Count || TileScroller.Visibility != Visibility.Visible)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            var a = current[i].Clip;
            var b = pageClips[i];
            if (!string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase) || a.SizeBytes != b.SizeBytes
                || a.ModifiedUtc != b.ModifiedUtc || current[i].IsHidden != _hidden.Contains(b.Path))
            {
                return false;
            }
        }

        foreach (var tile in current)
        {
            var path = tile.Clip.Path;
            tile.IsFavorite = _favorites.Contains(path);
            tile.GameIcon = IconOf(tile.Clip);
            tile.IsEdited = _edited.Contains(path);
            tile.HasLink = SharedLinks.For(path) != null;
            tile.DisplayName = _names.GetValueOrDefault(path);
            tile.IsNew = NewClips.IsNew(tile.Clip, App.Settings.NewClipsSince, _seen);
            tile.SelectionMode = _selecting;
            tile.IsSelected = _selected.Contains(path);
        }

        MarkJumpTiles(current);

        // Schnitte geändert (z. B. im Editor den Anfang verschoben): Vorschaubild vom neuen Anfang holen
        var changed = current.Where(t => !t.KeptRanges.SequenceEqual(KeptOf(t.Clip, t.Info?.Duration))).ToList();
        if (changed.Count > 0)
        {
            _pageCts?.Cancel();
            var cts = new CancellationTokenSource();
            _pageCts = cts;
            _ = LoadTilesAsync(current, cts.Token);
        }

        // Clip, aus dem man zurückkommt: kurz aufleuchten lassen und ins Bild holen
        if (_focusPath != null)
        {
            var focus = current.FirstOrDefault(t => string.Equals(t.Clip.Path, _focusPath, StringComparison.OrdinalIgnoreCase));
            _focusPath = null;
            if (focus != null)
            {
                focus.IsFlashing = false;
                focus.IsFlashing = true;
                if (TileList.ItemContainerGenerator.ContainerFromItem(focus) is FrameworkElement container)
                {
                    container.BringIntoView();
                }
            }
        }

        UpdatePager();
        return true;
    }

    private void UpdatePager()
    {
        var pages = LibraryQuery.PageCount(_filtered.Count, PageSize);
        Pager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        PageText.Text = Tr($"von {pages}", $"of {pages}");
        PageBox.Text = (_page + 1).ToString();
        PrevButton.IsEnabled = _page > 0;
        NextButton.IsEnabled = _page < pages - 1;
    }

    private void ShowEmpty(string title, string hint)
    {
        EmptyTitle.Text = title;
        EmptyHint.Text = hint;
        EmptyRecordButton.Visibility = App.Settings.ClipFolders.Count == 0 && Recording.OwnRecorder.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        EmptyObsButton.Visibility = App.Settings.ClipFolders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TileList.ItemsSource = null;
        _shownPaths.Clear();
        TileScroller.Visibility = Visibility.Collapsed;
        Pager.Visibility = Visibility.Collapsed;
        if (EmptyState.Visibility != Visibility.Visible)
        {
            EmptyState.Visibility = Visibility.Visible;
            Motion.FadeIn(EmptyState, 12, 300);
        }
    }

    /// <summary>Neuer Nutzer ohne Clip-Ordner: OBS-Einrichtung starten (legt auch den Clip-Ordner an).</summary>
    private async void EmptyObs_Click(object sender, RoutedEventArgs e)
    {
        var window = new ClipManager.ObsSetup.ObsSetupWindow { Owner = Window.GetWindow(this) };
        window.ShowDialog();
        if (window.Applied)
        {
            await RefreshAsync();
        }
    }

    /// <summary>Clips, die gerade auf der Seite zu sehen sind (für das Einblenden nur neuer Kacheln).</summary>
    private HashSet<string> _shownPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Neue Kachel: gestaffelt einblenden und leicht hochgleiten lassen.</summary>
    private void TileRoot_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement root || root.DataContext is not ClipTileViewModel { EnterDelayMs: { } delay } tile)
        {
            return;
        }

        tile.EnterDelayMs = null;
        // Die Verschiebung kommt auf den Behälter der Kachel, die Kachel selbst wächst beim Drüberfahren.
        var target = VisualTreeHelper.GetParent(root) as UIElement ?? root;
        Motion.FadeIn(target, 14, 280, delay);
    }

    private void UpdateSummary(int? analyzed)
    {
        var folders = App.Settings.ClipFolders;
        var missing = folders.Count(f => !Directory.Exists(f));
        var counts = LibraryQuery.Count(_allClips, _favorites, _edited, _hidden);
        var text = Tr($"{counts.All} Clips · {Core.Storage.DiskUsage.FormatBytes(counts.AllBytes)} · {folders.Count} Ordner",
            $"{counts.All} clips · {Core.Storage.DiskUsage.FormatBytes(counts.AllBytes)} · {folders.Count} " +
            $"{(folders.Count == 1 ? "folder" : "folders")}");
        if (missing > 0)
        {
            text += Tr($" · {missing} Ordner nicht gefunden", $" · {missing} {(missing == 1 ? "folder" : "folders")} not found");
        }

        if (App.LocateFfmpeg() == null)
        {
            text += Tr(" · ⚠ FFmpeg fehlt, keine Vorschaubilder (siehe Einstellungen)", " · ⚠ FFmpeg is missing, no thumbnails (see Settings)");
        }

        if (analyzed is { } done)
        {
            text += Tr($" · analysiere {done} …", $" · analyzing {done} …");
        }

        SummaryText.Text = text;
    }

    // ---------- Spiel-Auswahl (Knopf + aufklappende Liste mit Suche) ----------

    private GameChoice _gameChoice = new(Tr("Alle Spiele", "All games"));
    private List<GameChoice> _gameChoices = new();
    private DateTime _gamePopupClosedAt;

    /// <summary>
    /// Baut die Einträge der Spiel-Auswahl (ersetzt „Alle Ordner“): Alle Spiele, Nicht erkannt, dann alle erkannten
    /// Spiele (meiste Clips zuerst) und die Clip-Ordner mit Unterordnern (ein einzelner ohne Unterordner wäre dasselbe wie „Alle Spiele“). Gezählt werden die nicht versteckten Clips.
    /// Die bisherige Auswahl bleibt, solange es sie noch gibt.
    /// </summary>
    private void UpdateGameChoices()
    {
        var visible = _allClips.Where(c => !_hidden.Contains(c.Path)).ToList();
        var (games, unknown) = ClipGames.Group(visible, _games);

        var items = new List<GameChoice>
        {
            new(Tr("Alle Spiele", "All games"), Count: visible.Count),
            new(Tr("Nicht erkannt", "Not recognized"), Game: ClipGames.UnknownKey, Count: unknown),
        };
        items.AddRange(games.Select(g => new GameChoice(g.Name, Game: g.Key, Count: g.Count)));

        var folders = ClipFolders.Tree(visible, App.Settings.ClipFolders);
        if (folders.Count > 1)
        {
            var arrows = folders.Any(f => f.HasChildren);
            items.AddRange(folders.Select(f => new GameChoice(f.Name, Folder: f.Path, Count: f.Count)
            {
                ParentFolder = f.Parent,
                Depth = f.Depth,
                CanExpand = f.HasChildren,
                HasArrowSpace = arrows,
            }));
        }

        _gameChoices = items;
        _gameChoice = items.FirstOrDefault(i => i.SameAs(_gameChoice)) ?? items[0];
        ShowGameChoice();
        UpdateChipIcons();
        if (GamePopup.IsOpen)
        {
            FillGameList();
        }
    }

    /// <summary>
    /// Liste im aufgeklappten Feld, passend zur Suche: oben „Alle Spiele“ und „Nicht erkannt“, dann Abschnitt SPIELE
    /// (mit Anzahl), dann ORDNER. Abschnitte nur, wenn sie Treffer haben.
    /// </summary>
    private void FillGameList()
    {
        var search = GameSearch.Text?.Trim();
        var searching = !string.IsNullOrEmpty(search);
        GameChoice Mark(GameChoice c) => c with
        {
            IsCurrent = c.SameAs(_gameChoice),
            Icon = IsGame(c) ? GameIcons.Get(c.Label) : null,
            Symbol = !App.Settings.GameIcons || IsGame(c) ? Wpf.Ui.Controls.SymbolRegular.Empty
                : c.Folder != null ? Wpf.Ui.Controls.SymbolRegular.Folder24
                : c.Game == ClipGames.UnknownKey ? Wpf.Ui.Controls.SymbolRegular.QuestionCircle24
                : Wpf.Ui.Controls.SymbolRegular.Games24,
        };

        var top = _gameChoices.Where(c => c.Game is null or ClipGames.UnknownKey && c.Folder == null)
            .Where(c => !searching || ClipGames.Matches(c.Label, search)).Select(Mark).ToList();
        var games = _gameChoices.Where(c => c.Game is { } g && g != ClipGames.UnknownKey)
            .Where(c => ClipGames.Matches(c.Label, search)).Select(Mark).ToList();

        // Ordner: normal zum Aufklappen, bei der Suche alle Treffer flach mit dem Ordner darüber dahinter.
        var folders = _gameChoices.Where(c => c.Folder != null)
            .Where(c => searching ? ClipGames.Matches(c.Label, search) : IsShownInTree(c))
            .Select(Mark)
            .Select(c => searching
                ? c with { Depth = 0, CanExpand = false, HasArrowSpace = false, Hint = FolderChoice(c.ParentFolder) is { } p ? Tr($"  in {p.Label}",
                    $"  in {p.Label}") : string.Empty }
                : c with { IsExpanded = c.CanExpand && _openFolders.Contains(c.Folder!) })
            .ToList();

        var list = new List<GameChoice>(top);
        if (games.Count > 0)
        {
            var total = _gameChoices.Count(c => c.Game is { } g && g != ClipGames.UnknownKey);
            list.Add(new GameChoice(Tr("SPIELE", "GAMES"), Count: searching ? null : total, IsHeader: true));
            list.AddRange(games);
        }

        if (folders.Count > 0)
        {
            list.Add(new GameChoice(Tr("ORDNER", "FOLDERS"), IsHeader: true));
            list.AddRange(folders);
        }

        GameList.ItemsSource = list;
        GameNoHits.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GameList.Visibility = list.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void GameButton_Click(object sender, RoutedEventArgs e)
    {
        // Klick auf den Knopf bei offener Liste: Popup hat sich beim Mausdrücken schon geschlossen, nicht gleich wieder öffnen.
        if ((DateTime.UtcNow - _gamePopupClosedAt).TotalMilliseconds < 250)
        {
            return;
        }

        OpenFoldersToSelection();
        GameSearch.Text = string.Empty;
        FillGameList();
        GamePopup.IsOpen = true;
    }

    private void GamePopup_Opened(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            GameSearch.Focus();
            Keyboard.Focus(GameSearch);
            if (GameList.Items.OfType<GameChoice>().FirstOrDefault(c => c.IsCurrent) is { } current)
            {
                GameList.ScrollIntoView(current);
            }
        }));
    }

    private void GamePopup_Closed(object? sender, EventArgs e) => _gamePopupClosedAt = DateTime.UtcNow;

    private void GameSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (GamePopup.IsOpen)
        {
            FillGameList();
        }
    }

    /// <summary>Enter = ersten Treffer nehmen, Pfeil runter = in die Liste, Esc = zu.</summary>
    private void GameSearch_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var items = GameList.Items.OfType<GameChoice>().Where(c => !c.IsHeader).ToList();
        switch (e.Key)
        {
            case Key.Enter:
                // Bei einer Suche das erste Spiel, nicht „Alle Spiele“.
                var hit = string.IsNullOrWhiteSpace(GameSearch.Text)
                    ? items.FirstOrDefault()
                    : items.FirstOrDefault(c => c.Game is { } g && g != ClipGames.UnknownKey) ?? items.FirstOrDefault();
                if (hit != null)
                {
                    PickGame(hit);
                }

                e.Handled = true;
                break;
            case Key.Down when items.Count > 0:
                GameList.SelectedItem = items[0];
                GameList.UpdateLayout();
                (GameList.ItemContainerGenerator.ContainerFromItem(items[0]) as ListBoxItem)?.Focus();
                e.Handled = true;
                break;
            case Key.Escape:
                GamePopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void GameList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && GameList.SelectedItem is GameChoice { IsHeader: false } choice)
        {
            PickGame(choice);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            GamePopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void GameItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: GameChoice { IsHeader: false } choice })
        {
            if (choice.CanExpand && IsOnArrow(e.OriginalSource as DependencyObject))
            {
                ToggleFolder(choice);
            }
            else
            {
                PickGame(choice);
            }

            e.Handled = true;
        }
    }

    private void PickGame(GameChoice choice)
    {
        GamePopup.IsOpen = false;
        _gameChoice = _gameChoices.FirstOrDefault(c => c.SameAs(choice)) ?? choice;
        ShowGameChoice();
        ApplyFilter(resetPage: true);
    }

    // ---------- Vorschaubilder und Infos ----------

    /// <summary>Behaltene Teile eines Clips laut gespeicherten Schnitten (leer = ungeschnitten).</summary>
    private IReadOnlyList<TimeRange> KeptOf(ClipFile clip, TimeSpan? duration)
    {
        if (!_edits.TryGetValue(clip.Path, out var state))
        {
            return Array.Empty<TimeRange>();
        }

        try
        {
            return ClipPreview.KeptRanges(state, duration ?? (_durations.TryGetValue(clip.Path, out var d) ? d : null));
        }
        catch (Exception ex)
        {
            Log.Error($"Schnitte für die Vorschau von \"{clip.Path}\" nicht lesbar", ex);
            return Array.Empty<TimeRange>();
        }
    }

    private async Task LoadTilesAsync(IReadOnlyList<ClipTileViewModel> tiles, CancellationToken ct)
    {
        var ffmpeg = App.LocateFfmpeg();
        if (ffmpeg == null)
        {
            Log.Error("Keine Vorschaubilder: FFmpeg nicht gefunden");
        }

        await Task.WhenAll(tiles.Select(t => LoadTileAsync(t, ffmpeg, ct)));
    }

    private async Task LoadTileAsync(ClipTileViewModel tile, FfmpegPaths? ffmpeg, CancellationToken ct)
    {
        // Infos und Vorschaubild getrennt: scheitert eins, soll das andere trotzdem kommen.
        try
        {
            tile.Info = await GetMediaInfoAsync(tile.Clip, ffmpeg, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.Error($"Clip-Infos für \"{tile.Clip.Path}\" konnten nicht gelesen werden", ex);
        }

        // Geschnittener Clip: Vorschaubild und Hover-Vorschau ab dem neuen Anfang
        tile.KeptRanges = KeptOf(tile.Clip, tile.Info?.Duration);
        var at = ClipPreview.ThumbnailAt(tile.KeptRanges);
        if (ffmpeg == null || ct.IsCancellationRequested || (tile.Thumbnail != null && Nullable.Equals(tile.ThumbnailAt, at)))
        {
            return;
        }

        try
        {
            var thumb = await App.Thumbnails.GetOrCreateAsync(ffmpeg.Ffmpeg, tile.Clip, tile.Info?.Duration, ct, at);
            if (thumb != null && !ct.IsCancellationRequested)
            {
                var image = await ThumbnailImages.LoadAsync(tile.Clip, thumb, at);
                if (!ct.IsCancellationRequested)
                {
                    tile.ThumbnailAt = at;
                    tile.Thumbnail = image;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error($"Vorschaubild für \"{tile.Clip.Path}\" konnte nicht angezeigt werden", ex);
        }
    }

    private async Task<MediaInfo?> GetMediaInfoAsync(ClipFile clip, FfmpegPaths? ffmpeg, CancellationToken ct)
    {
        var cached = await Task.Run(() => App.Db.GetMediaInfo(clip), ct);
        if (cached != null || ffmpeg?.Ffprobe == null)
        {
            return cached;
        }

        await ProbeLimit.WaitAsync(ct);
        try
        {
            var info = await new MediaInfoReader(App.ProcessRunner).ReadAsync(ffmpeg.Ffprobe, clip.Path, ct);
            if (info != null && info.Duration > TimeSpan.Zero)
            {
                await Task.Run(() => App.Db.SaveMediaInfo(clip, info), CancellationToken.None);
                _durations[clip.Path] = info.Duration;
            }

            return info;
        }
        finally
        {
            ProbeLimit.Release();
        }
    }

    /// <summary>Liest im Hintergrund die Länge aller Clips, damit "Längste zuerst" funktioniert.</summary>
    private async Task AnalyzeAllAsync(IReadOnlyList<ClipFile> clips)
    {
        _analyzeCts?.Cancel();
        var cts = new CancellationTokenSource();
        _analyzeCts = cts;

        var ffmpeg = App.LocateFfmpeg();
        if (ffmpeg?.Ffprobe == null)
        {
            return;
        }

        var missing = clips.Where(c => !_durations.ContainsKey(c.Path)).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        var done = 0;
        try
        {
            foreach (var chunk in missing.Chunk(4))
            {
                await Task.WhenAll(chunk.Select(c => GetMediaInfoAsync(c, ffmpeg, cts.Token)));
                done += chunk.Length;
                UpdateSummary(analyzed: null);
                SummaryText.Text += Tr($" · Clip-Infos {done}/{missing.Count}", $" · Clip info {done}/{missing.Count}");
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.Error("Analyse der Clips abgebrochen", ex);
        }

        if (!cts.IsCancellationRequested)
        {
            UpdateSummary(analyzed: null);
            if (CurrentFilter().Sort == ClipSort.Longest)
            {
                ApplyFilter(resetPage: false);
            }
        }
    }

    // ---------- Ordner überwachen ----------

    private void UpdateWatchers(IReadOnlyList<string> folders)
    {
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }

        _watchers.Clear();
        foreach (var folder in folders.Where(Directory.Exists))
        {
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                };
                watcher.Created += OnFolderChanged;
                watcher.Deleted += OnFolderChanged;
                watcher.Changed += OnFolderChanged;
                watcher.Renamed += OnFolderChanged;
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // Ordner nicht überwachbar (z.B. Netzlaufwerk): dann eben nur per "Aktualisieren".
            }
        }
    }

    private void OnFolderChanged(object sender, FileSystemEventArgs e)
    {
        var relevant = ClipScanner.VideoExtensions.Contains(Path.GetExtension(e.FullPath))
            || (e is RenamedEventArgs r && ClipScanner.VideoExtensions.Contains(Path.GetExtension(r.OldFullPath)));
        if (!relevant)
        {
            return;
        }

        // Kommt aus einem Hintergrund-Thread; Timer neu starten = warten, bis OBS fertig geschrieben hat.
        Dispatcher.BeginInvoke(() =>
        {
            _watchTimer.Stop();
            _watchTimer.Start();
        });
    }

    // ---------- Bedienung ----------

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FolderPicker.AddClipFolders() > 0)
        {
            await RefreshAsync();
        }
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingFilters && IsLoaded)
        {
            ApplyFilter(resetPage: true);
        }
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e)
    {
        _page--;
        ApplyFilter(resetPage: false);
    }

    private void NextPage_Click(object sender, RoutedEventArgs e)
    {
        _page++;
        ApplyFilter(resetPage: false);
    }

    // ---------- Hover-Vorschau: Clip läuft klein und stumm in der Kachel ----------

    private DispatcherTimer? _hoverTimer;
    private Grid? _hoverGrid;
    private MediaElement? _hoverPlayer;
    private ClipTileViewModel? _hoverTile;

    // Fortschrittsbalken der Hover-Vorschau nachziehen
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    private void Thumb_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_selecting || sender is not Grid grid || (grid.DataContext as ClipTileViewModel) is null)
        {
            return;
        }

        StopPreviews();
        _hoverGrid = grid;
        // Kurz warten, damit beim Drüberfahren mit der Maus nicht jede Kachel anfängt zu laden.
        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer?.Stop();
            _ = StartPreviewAsync(grid);
        };
        _hoverTimer.Start();
    }

    private void Thumb_MouseLeave(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, _hoverGrid))
        {
            StopPreviews();
        }
    }

    /// <summary>Bricht das Erstellen der abspielbaren Kopie ab, wenn die Maus vorher weitergeht.</summary>
    private CancellationTokenSource? _hoverCopy;

    /// <summary>WebM kann der Windows-Player nicht: erst die abspielbare Kopie holen, dann loslegen.</summary>
    private async Task StartPreviewAsync(Grid grid)
    {
        if (grid.DataContext is not ClipTileViewModel tile)
        {
            return;
        }

        var path = tile.Clip.Path;
        if (PlayableCopies.IsNeededFor(path))
        {
            if (App.LocateFfmpeg() is not { } ffmpeg || !File.Exists(path))
            {
                return;
            }

            var cts = _hoverCopy = new CancellationTokenSource();
            try
            {
                var copy = await App.PlayableCopies.GetOrCreateAsync(ffmpeg.Ffmpeg, tile.Clip, tile.Info, null, cts.Token);
                if (copy == null || cts.IsCancellationRequested)
                {
                    return;
                }

                path = copy;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Error($"Vorschau für \"{path}\" konnte nicht vorbereitet werden", ex);
                return;
            }
        }

        if (ReferenceEquals(grid.DataContext, tile))
        {
            StartPreview(grid, path);
        }
    }

    private void StartPreview(Grid grid, string path)
    {
        if (!ReferenceEquals(grid, _hoverGrid) || grid.DataContext is not ClipTileViewModel tile || !File.Exists(tile.Clip.Path))
        {
            return;
        }

        var player = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            IsMuted = true,
            Volume = 0,
            Stretch = Stretch.UniformToFill,
            IsHitTestVisible = false,
            Opacity = 0,
        };
        // Geschnittener Clip: erst ab dem neuen Anfang, rausgeschnittene Teile werden übersprungen
        var kept = tile.KeptRanges;
        var start = kept.Count > 0 ? kept[0].Start : TimeSpan.Zero;
        player.MediaOpened += (_, _) =>
        {
            if (start > TimeSpan.Zero)
            {
                player.Position = start;
            }

            player.Opacity = 1;
            if (ReferenceEquals(player, _hoverPlayer))
            {
                tile.PreviewProgress = 0;
                tile.IsPreviewing = true;
                _previewTimer.Start();
            }
        };
        player.MediaEnded += (_, _) =>
        {
            player.Position = start;
            player.Play();
        };
        player.MediaFailed += (_, _) => StopPreviews();
        player.Source = new Uri(path);

        // Über dem Vorschaubild, aber unter Dauer, Schere und Glasstreifen
        var index = Math.Min(2, grid.Children.Count);
        grid.Children.Insert(index, player);
        _hoverPlayer = player;
        _hoverTile = tile;
        player.Play();
    }

    /// <summary>Hält die Hover-Vorschau an und gibt die Datei frei.</summary>
    public void StopPreviews()
    {
        _hoverTimer?.Stop();
        _hoverTimer = null;
        _hoverCopy?.Cancel();
        _hoverCopy = null;
        if (_hoverPlayer is { } player)
        {
            player.Stop();
            player.Close();
            player.Source = null;
            (player.Parent as Panel)?.Children.Remove(player);
        }

        _hoverPlayer = null;
        _hoverGrid = null;
        _previewTimer.Stop();
        if (_hoverTile is { } tile)
        {
            tile.IsPreviewing = false;
            tile.PreviewProgress = 0;
        }

        _hoverTile = null;
    }

    private void UpdatePreviewProgress()
    {
        if (_hoverPlayer is not { } player || _hoverTile is not { } tile
            || ClipLength.Best(tile.Info?.Duration, player.NaturalDuration.HasTimeSpan ? player.NaturalDuration.TimeSpan : null) is not { } length)
        {
            return;
        }

        var position = player.Position;
        if (ClipPreview.JumpFrom(tile.KeptRanges, position) is { } jump)
        {
            player.Position = jump;
            position = jump;
        }

        tile.PreviewProgress = ClipPreview.Progress(tile.KeptRanges, position, length);
    }

    /// <summary>Clip neben <paramref name="path"/> in der aktuellen Reihenfolge (Filter + Sortierung), sonst null.</summary>
    public ClipFile? Neighbor(string path, int direction)
    {
        for (var i = 0; i < _filtered.Count; i++)
        {
            if (string.Equals(_filtered[i].Path, path, StringComparison.OrdinalIgnoreCase))
            {
                var j = i + direction;
                return j >= 0 && j < _filtered.Count ? _filtered[j] : null;
            }
        }

        return null;
    }

    private void Tile_Click(object sender, MouseButtonEventArgs e)
    {
        StopPreviews();
        _longPressTimer.Stop();
        // Auswahl läuft (oder lange gedrückt): kein Editor öffnen.
        if (_dragSelecting || _selecting)
        {
            EndDragSelect();
            e.Handled = true;
            return;
        }

        if (TileOf(sender) is { } tile)
        {
            (Window.GetWindow(this) as MainWindow)?.OpenEditor(tile.Clip, tile.Info);
        }
    }

    /// <summary>Der Editor hat Schnitte gespeichert oder gelöscht: Schere auf der Kachel anpassen.</summary>
    private void OnEditsSaved(object? sender, string path)
    {
        var state = App.Db.GetEdit(path);
        var edited = state != null;
        if (state != null)
        {
            _edited.Add(path);
            _edits[path] = state;
        }
        else
        {
            _edited.Remove(path);
            _edits.Remove(path);
        }

        if (TileList.ItemsSource is IEnumerable<ClipTileViewModel> tiles)
        {
            foreach (var tile in tiles.Where(t => string.Equals(t.Clip.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                tile.IsEdited = edited;
            }
        }

        UpdateTabCounts();
    }

    private void Star_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile)
        {
            return;
        }

        tile.IsFavorite = !tile.IsFavorite;
        App.Db.SetFavorite(tile.Clip.Path, tile.IsFavorite);
        if (tile.IsFavorite)
        {
            _favorites.Add(tile.Clip.Path);
        }
        else
        {
            _favorites.Remove(tile.Clip.Path);
            if (CurrentFilter().FavoritesOnly)
            {
                ApplyFilter(resetPage: false);
            }
        }

        UpdateTabCounts();
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement button && FindResource("TileMenu") is ContextMenu menu)
        {
            menu.DataContext = button.DataContext;
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }
    }

    private void MenuPlay_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is { } tile)
        {
            ShellFiles.OpenWithDefaultApp(tile.Clip.Path);
        }
    }

    private void MenuExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is { } tile)
        {
            ShellFiles.ShowInExplorer(tile.Clip.Path);
        }
    }

    /// <summary>Eigener Name nur fürs Programm: die Datei bleibt, wie sie ist.</summary>
    private async void MenuDisplayName_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile)
        {
            return;
        }

        var name = await Dialogs.PromptAsync(
            Tr("Namen im Programm ändern", "Change name in Clippy"),
            Tr($"So heißt der Clip nur hier in Clippy, die Datei bleibt \"{Path.GetFileName(tile.Clip.Path)}\". Leer lassen = Dateiname.",
                $"The clip only has this name here in Clippy, the file stays \"{Path.GetFileName(tile.Clip.Path)}\". Leave empty = file name."),
            tile.DisplayName ?? tile.Clip.Name,
            Tr("Speichern", "Save"));
        if (name == null)
        {
            return;
        }

        name = name.Trim();
        var value = name.Length == 0 || name == tile.Clip.Name ? null : name;
        App.Db.SetDisplayName(tile.Clip.Path, value);
        if (value == null)
        {
            _names.Remove(tile.Clip.Path);
        }
        else
        {
            _names[tile.Clip.Path] = value;
        }

        tile.DisplayName = value;
    }

    private async void MenuRename_Click(object sender, RoutedEventArgs e)
    {
        StopPreviews();
        if (TileOf(sender) is not { } tile)
        {
            return;
        }

        var name = await Dialogs.PromptAsync(Tr("Datei umbenennen", "Rename file"), Tr("Neuer Dateiname:", "New file name:"), tile.Clip.Name, Tr("Umbenennen", "Rename"));
        if (name == null)
        {
            return;
        }

        if (ClipFileOps.ValidateName(name) is { } problem)
        {
            await Dialogs.ErrorAsync(problem);
            return;
        }

        try
        {
            var oldPath = tile.Clip.Path;
            var newPath = ClipFileOps.Rename(oldPath, name);
            App.Db.MovePath(oldPath, newPath);
            SharedLinks.MovePath(oldPath, newPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await Dialogs.ErrorAsync(ex.Message);
        }

        await RefreshAsync();
    }

    private async void MenuCopy_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile)
        {
            return;
        }

        try
        {
            SummaryText.Text = Tr("Kopiere …", "Copying …");
            var copy = await Task.Run(() => ClipFileOps.CreateCopy(tile.Clip.Path));
            MarkSeen(copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ErrorAsync(ex.Message);
        }

        await RefreshAsync();
    }

    /// <summary>Clip gilt ab jetzt als angeschaut ("NEU" verschwindet).</summary>
    public void MarkSeen(string path)
    {
        try
        {
            App.Db.MarkSeen(new[] { path });
        }
        catch (Exception ex)
        {
            Log.Error($"\"{path}\" konnte nicht als angeschaut gemerkt werden", ex);
        }

        _seen.Add(path);
        foreach (var tile in PageTiles.Where(t => string.Equals(t.Clip.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            tile.IsNew = false;
        }
    }

    /// <summary>Alle Clips gelten als angeschaut: „neu“ sind ab jetzt nur noch Clips, die danach dazukommen.</summary>
    public void MarkAllSeen()
    {
        var now = DateTime.UtcNow;
        App.Settings.NewClipsSince = now;
        App.SaveSettings();

        var rest = NewClips.StillNewAt(_allClips, now, _seen);
        if (rest.Count > 0)
        {
            try
            {
                App.Db.MarkSeen(rest);
            }
            catch (Exception ex)
            {
                Log.Error("Clips konnten nicht als angeschaut gemerkt werden", ex);
            }

            _seen.UnionWith(rest);
        }

        foreach (var tile in PageTiles)
        {
            tile.IsNew = false;
        }
    }

    private void MenuMarkSeen_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is { } tile)
        {
            MarkSeen(tile.Clip.Path);
        }
    }

    private async void MenuDelete_Click(object sender, RoutedEventArgs e)
    {
        StopPreviews();
        if (TileOf(sender) is not { } tile)
        {
            return;
        }

        var ok = await Dialogs.ConfirmAsync(
            Tr("Clip löschen?", "Delete clip?"),
            Tr($"\"{tile.Name}\" wird in den Papierkorb verschoben. Von dort kannst du ihn wiederherstellen.",
                $"\"{tile.Name}\" will be moved to the Recycle Bin. You can restore it from there."),
            Tr("Löschen", "Delete"));
        if (!ok)
        {
            return;
        }

        try
        {
            await ShellFiles.MoveToRecycleBinWithRetryAsync(tile.Clip.Path, attempts: 3);
            App.Db.RemovePath(tile.Clip.Path);
        }
        catch (ShellFiles.RecycleCanceledException)
        {
            // Bewusst behalten, dazu braucht es keine Meldung.
        }
        catch (IOException ex)
        {
            await Dialogs.ErrorAsync(ex.Message);
        }

        await RefreshAsync();
    }

    /// <summary>Einen Clip verstecken bzw. (in der Ansicht "Versteckt") wieder anzeigen.</summary>
    private void MenuHide_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is { } tile)
        {
            SetHidden(new[] { tile.Clip.Path }, !tile.IsHidden);
        }
    }

    /// <summary>Ausgewählte Clips verstecken bzw. in der Ansicht "Versteckt" wieder anzeigen.</summary>
    private void HideSelected_Click(object sender, RoutedEventArgs e)
    {
        var paths = _selected.ToList();
        if (paths.Count == 0)
        {
            return;
        }

        SetHidden(paths, !ShowingHidden);
        _selected.Clear();
        UpdateSelectionText();
    }

    /// <summary>
    /// Verstecken wird nur gemerkt (Tabelle hidden), die Datei bleibt, wo sie ist.
    /// Wieder angezeigte Clips stehen deshalb automatisch an ihrem alten Platz in der Liste.
    /// </summary>
    private void SetHidden(IReadOnlyCollection<string> paths, bool hidden)
    {
        StopPreviews();
        try
        {
            App.Db.SetHidden(paths, hidden);
        }
        catch (Exception ex)
        {
            Log.Error("Verstecken fehlgeschlagen", ex);
            return;
        }

        foreach (var path in paths)
        {
            if (hidden)
            {
                _hidden.Add(path);
            }
            else
            {
                _hidden.Remove(path);
            }
        }

        FillShowBar(ShowTag);
        UpdateGameChoices();
        ApplyFilter(resetPage: false);
    }

    /// <summary>Alle ausgewählten Clips (auch auf anderen Seiten) in den Papierkorb verschieben.</summary>
    private async void DeleteSelected_Click(object sender, RoutedEventArgs e)
    {
        StopPreviews();
        var paths = _selected.ToList();
        if (paths.Count == 0)
        {
            return;
        }

        var what = paths.Count == 1 ? Tr("Der ausgewählte Clip wird", "The selected clip will be") : Tr($"Die {paths.Count} ausgewählten Clips werden",
            $"The {paths.Count} selected clips will be");
        var ok = await Dialogs.ConfirmAsync(
            paths.Count == 1 ? Tr("Clip löschen?", "Delete clip?") : Tr($"{paths.Count} Clips löschen?", $"Delete {paths.Count} clips?"),
            Tr($"{what} in den Papierkorb verschoben. Von dort kannst du {(paths.Count == 1 ? "ihn" : "sie")} wiederherstellen.",
                $"{what} moved to the Recycle Bin. You can restore {(paths.Count == 1 ? "it" : "them")} from there."),
            Tr("Löschen", "Delete"));
        if (!ok)
        {
            return;
        }

        var failed = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                ShellFiles.MoveToRecycleBin(path);
                App.Db.RemovePath(path);
                _selected.Remove(path);
            }
            catch (ShellFiles.RecycleCanceledException)
            {
                // „Nein“ gilt auch für den Rest, sonst fragt Windows bei jedem Clip einzeln. Alles Übrige bleibt ausgewählt.
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"\"{path}\" konnte nicht gelöscht werden", ex);
                failed.Add(Path.GetFileName(path));
            }
        }

        UpdateSelectionText();
        await RefreshAsync();
        if (failed.Count > 0)
        {
            var list = string.Join("\n", failed.Take(8)) + (failed.Count > 8 ? Tr($"\n… und {failed.Count - 8} weitere",
                $"\n… and {failed.Count - 8} more") : "");
            await Dialogs.ErrorAsync(Tr($"Diese Clips konnten nicht gelöscht werden (evtl. gerade geöffnet):\n{list}",
                $"These clips couldn't be deleted (maybe open right now):\n{list}"));
        }
    }

    // ---------- Eigene Kategorien ----------

    private const string NewCategoryTag = "new";
    private const string HeaderTag = "header";

    private void LoadCategories()
    {
        try
        {
            _categories = App.Db.GetCategories();
            _members = App.Db.GetCategoryMembers();
        }
        catch (Exception ex)
        {
            Log.Error("Kategorien konnten nicht geladen werden", ex);
        }

        FillShowBar(ShowTag);
    }

    private static readonly (string Tag, string Label, Wpf.Ui.Controls.SymbolRegular? Icon)[] Tabs =
    {
        ("all", Tr("Alle", "All"), null),
        ("fav", Tr("Favoriten", "Favorites"), Wpf.Ui.Controls.SymbolRegular.Star24),
        ("edited", Tr("Geschnitten", "Cut"), Wpf.Ui.Controls.SymbolRegular.Cut24),
        ("unedited", Tr("Ungeschnitten", "Uncut"), null),
        ("hidden", Tr("Versteckt", "Hidden"), Wpf.Ui.Controls.SymbolRegular.EyeOff24),
    };

    private readonly Dictionary<string, TextBlock> _tabCounts = new();
    private LibraryCounts _counts = new(0, 0, 0, 0, 0, 0);

    /// <summary>
    /// Reiter oben (Alle, Favoriten, Geschnitten, Ungeschnitten, Versteckt) und darunter die eigenen Kategorien
    /// als Chips, dazu "+" (neue Kategorie) und das Menü der gewählten Kategorie. Wählt <paramref name="select"/>.
    /// </summary>
    private void FillShowBar(object? select)
    {
        // Nie "Neue Kategorie" auswählen; unbekannte Kategorie (gelöscht) = "Alle".
        select ??= "all";
        if (select is NewCategoryTag || select is HeaderTag || (select is long id && _categories.All(c => c.Id != id)))
        {
            select = "all";
        }

        _showTag = select;

        ShowTabs.Children.Clear();
        _tabCounts.Clear();
        foreach (var (tag, label, icon) in Tabs)
        {
            var active = Equals(select, tag);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (icon is { } symbol)
            {
                content.Children.Add(new Wpf.Ui.Controls.SymbolIcon { Symbol = symbol, FontSize = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            }

            content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var count = new TextBlock { FontSize = 11, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
            var badge = new Border { Margin = new Thickness(7, 0, 0, 0), Padding = new Thickness(6, 0, 6, 1), CornerRadius = new CornerRadius(7), Child = count, VerticalAlignment = VerticalAlignment.Center };
            if (active)
            {
                badge.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
                count.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
            }
            else
            {
                badge.Background = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
            }

            content.Children.Add(badge);
            _tabCounts[tag] = count;
            var button = new Button { Content = content, Tag = tag };
            button.SetResourceReference(StyleProperty, active ? "TabButtonActive" : "TabButton");
            button.Click += async (_, _) => await SelectShowAsync(tag);
            ShowTabs.Children.Add(button);
        }

        CategoryChips.Children.Clear();
        _chipIcons.Clear();
        foreach (var category in _categories)
        {
            var active = Equals(select, category.Id);
            var count = _members.GetValueOrDefault(category.Id)?.Count ?? 0;
            var icon = NewGameIcon(16, new Thickness(-3, 0, 7, 0));
            var chipContent = new StackPanel { Orientation = Orientation.Horizontal };
            chipContent.Children.Add(icon);
            chipContent.Children.Add(new TextBlock { Text = $"{category.Name} · {count}", VerticalAlignment = VerticalAlignment.Center });
            _chipIcons.Add((icon, category.Name));
            var chip = new Button { Content = chipContent, Tag = category.Id, ToolTip = Tr("Rechtsklick: umbenennen oder löschen",
                "Right-click: rename or delete") };
            chip.SetResourceReference(StyleProperty, active ? "ChipButtonActive" : "ChipButton");
            var categoryId = category.Id;
            chip.Click += async (_, _) => await SelectShowAsync(Equals(ShowTag, categoryId) ? "all" : categoryId);
            chip.MouseRightButtonUp += async (_, e) =>
            {
                e.Handled = true;
                if (!Equals(ShowTag, categoryId))
                {
                    await SelectShowAsync(categoryId);
                }

                // Die Chips wurden beim Auswählen neu gebaut: Menü am neuen Chip öffnen.
                var target = CategoryChips.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, categoryId));
                ShowCategoryMenu(target ?? (UIElement)CategoryChips);
            };
            CategoryChips.Children.Add(chip);
        }

        var add = new Button
        {
            Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Add24, FontSize = 14 },
            ToolTip = Tr("Neue Kategorie", "New category"),
        };
        add.SetResourceReference(StyleProperty, "ChipButtonAdd");
        add.Click += async (_, _) => await SelectShowAsync(NewCategoryTag);
        CategoryChips.Children.Add(add);

        if (CurrentCategory != null)
        {
            var more = new Button
            {
                Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.MoreHorizontal24, FontSize = 14 },
                ToolTip = Tr("Kategorie umbenennen oder löschen", "Rename or delete category"),
            };
            more.SetResourceReference(StyleProperty, "ChipButtonAdd");
            more.Click += (_, _) => ShowCategoryMenu(more);
            CategoryChips.Children.Add(more);
        }

        UpdateChipIcons();
        UpdateTabCounts();
        UpdateCategoryButtons();
    }

    /// <summary>Zahlen in den Reitern neu zählen (nach Favorit, Schnitt, Verstecken, Einlesen).</summary>
    private void UpdateTabCounts()
    {
        _counts = LibraryQuery.Count(_allClips, _favorites, _edited, _hidden);
        void Set(string tag, int value)
        {
            if (_tabCounts.TryGetValue(tag, out var text))
            {
                text.Text = value.ToString(Translation.Culture);
            }
        }

        Set("all", _counts.All);
        Set("fav", _counts.Favorites);
        Set("edited", _counts.Edited);
        Set("unedited", _counts.Unedited);
        Set("hidden", _counts.Hidden);
    }

    private void UpdateCategoryButtons()
    {
        var category = CurrentCategory;
        RemoveFromCategoryButton.Visibility = category != null ? Visibility.Visible : Visibility.Collapsed;
        if (category != null)
        {
            RemoveFromCategoryButton.Content = Tr($"Aus „{category.Name}“ entfernen", $"Remove from “{category.Name}”");
        }
    }

    private object? _lastShowTag = "all";

    /// <summary>Reiter oder Kategorie-Chip angeklickt.</summary>
    private async Task SelectShowAsync(object tag)
    {
        if (!IsLoaded)
        {
            return;
        }

        if (tag is NewCategoryTag)
        {
            var created = await AskNewCategoryAsync();
            if (created != null)
            {
                _members = App.Db.GetCategoryMembers();
            }

            tag = created?.Id ?? _lastShowTag ?? "all";
        }

        FillShowBar(tag);
        _lastShowTag = ShowTag;
        if (_selecting)
        {
            UpdateSelectionText();
        }

        ApplyFilter(resetPage: true);
    }

    /// <summary>Fragt nach einem Namen und legt die Kategorie an (null = abgebrochen).</summary>
    private async Task<ClipCategory?> AskNewCategoryAsync()
    {
        var name = await Dialogs.PromptAsync(Tr("Neue Kategorie", "New category"), Tr("Name der Kategorie (z.B. Aces, Lustig, Fails):",
            "Name of the category (e.g. aces, funny, fails):"), string.Empty, Tr("Anlegen", "Create"));
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        try
        {
            var category = App.Db.AddCategory(name);
            _categories = App.Db.GetCategories();
            return category;
        }
        catch (Exception ex)
        {
            Log.Error("Kategorie konnte nicht angelegt werden", ex);
            await Dialogs.ErrorAsync(ex.Message);
            return null;
        }
    }

    /// <summary>Menü der gewählten Kategorie (Umbenennen, Löschen) am Chip bzw. am "…"-Knopf.</summary>
    private void ShowCategoryMenu(UIElement target)
    {
        if (CurrentCategory is not { } category)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = target };
        var rename = new MenuItem { Header = Tr("Umbenennen", "Rename"), Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Rename24 } };
        rename.Click += async (_, _) =>
        {
            var name = await Dialogs.PromptAsync(Tr("Kategorie umbenennen", "Rename category"), Tr("Neuer Name:", "New name:"), category.Name, Tr("Umbenennen", "Rename"));
            if (name == null)
            {
                return;
            }

            if (!App.Db.RenameCategory(category.Id, name))
            {
                await Dialogs.ErrorAsync(Tr("Der Name ist leer oder schon vergeben.", "The name is empty or already taken."));
                return;
            }

            LoadCategories();
        };
        var delete = new MenuItem { Header = Tr("Kategorie löschen", "Delete category"), Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Delete24 } };
        delete.Click += async (_, _) =>
        {
            var ok = await Dialogs.ConfirmAsync(
                Tr("Kategorie löschen", "Delete category"),
                Tr($"Kategorie „{category.Name}“ löschen? Die Clips selbst bleiben, sie sind nur nicht mehr in dieser Kategorie.",
                    $"Delete category “{category.Name}”? The clips themselves stay, they just aren't in this category anymore."),
                Tr("Löschen", "Delete"));
            if (!ok)
            {
                return;
            }

            App.Db.DeleteCategory(category.Id);
            _categories = App.Db.GetCategories();
            _members = App.Db.GetCategoryMembers();
            FillShowBar("all");
            ApplyFilter(resetPage: true);
        };
        menu.Items.Add(rename);
        menu.Items.Add(delete);
        menu.IsOpen = true;
    }

    // ---------- Mehrfachauswahl ----------
    // Start über das Kachel-Menü ("Auswählen") oder lange gedrückt halten (0,5 s). Danach: klicken oder
    // gedrückt über Kacheln ziehen markiert (wie in der Handy-Galerie). Ein normaler Klick öffnet nie
    // aus Versehen eine Auswahl, weil erst das lange Halten den Modus startet.

    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _longPressTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _selecting;
    private bool _dragSelecting;
    private bool _dragValue;
    private int _dragAnchor = -1;
    private Dictionary<string, bool> _dragBaseline = new(StringComparer.OrdinalIgnoreCase);
    private ClipTileViewModel? _pressTile;
    private Point _pressPoint;

    private List<ClipTileViewModel> PageTiles => (TileList.ItemsSource as IEnumerable<ClipTileViewModel>)?.ToList() ?? new List<ClipTileViewModel>();

    private void SetSelecting(bool on)
    {
        _selecting = on;
        if (!on)
        {
            _selected.Clear();
            EndDragSelect();
        }
        else
        {
            StopPreviews();
        }

        foreach (var tile in PageTiles)
        {
            tile.SelectionMode = on;
            tile.IsSelected = _selected.Contains(tile.Clip.Path);
        }

        FrameworkElement bar = on ? SelectionBar : FilterBar;
        FrameworkElement other = on ? FilterBar : SelectionBar;
        other.Visibility = Visibility.Collapsed;
        if (bar.Visibility != Visibility.Visible)
        {
            bar.Visibility = Visibility.Visible;
            Motion.FadeIn(bar, on ? -8 : 0, 200);
        }

        UpdateSelectionText();
    }

    private void UpdateSelectionText()
    {
        SelectionText.Text = _selected.Count == 1 ? Tr("1 Clip ausgewählt", "1 clip selected") : Tr($"{_selected.Count} Clips ausgewählt",
            $"{_selected.Count} clips selected");
        AddToCategoryButton.IsEnabled = _selected.Count > 0;
        RemoveFromCategoryButton.IsEnabled = _selected.Count > 0;
        DeleteSelectedButton.IsEnabled = _selected.Count > 0;
        HideSelectedButton.IsEnabled = _selected.Count > 0;
        HideSelectedButton.Content = ShowingHidden ? Tr("Wieder anzeigen", "Show again") : Tr("Verstecken", "Hide");
        HideSelectedButton.Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = ShowingHidden ? Wpf.Ui.Controls.SymbolRegular.Eye24 : Wpf.Ui.Controls.SymbolRegular.EyeOff24 };
        UpdateCategoryButtons();
    }

    private void SetSelected(ClipTileViewModel tile, bool selected)
    {
        tile.IsSelected = selected;
        if (selected)
        {
            _selected.Add(tile.Clip.Path);
        }
        else
        {
            _selected.Remove(tile.Clip.Path);
        }
    }

    private void Tile_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TileOf(sender) is not { } tile)
        {
            return;
        }

        _pressTile = tile;
        _pressPoint = e.GetPosition(this);
        if (_selecting)
        {
            BeginDragSelect(tile, !tile.IsSelected);
            return;
        }

        // Außerhalb der Auswahl: erst nach langem Halten starten.
        _longPressTimer.Stop();
        _longPressTimer.Start();
    }

    private void LongPress_Tick(object? sender, EventArgs e)
    {
        _longPressTimer.Stop();
        if (_pressTile is not { } tile || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        // Maus inzwischen weit weg bewegt: war wohl kein Halten.
        if ((Mouse.GetPosition(this) - _pressPoint).Length > 12)
        {
            return;
        }

        SetSelecting(true);
        BeginDragSelect(tile, true);
    }

    private void BeginDragSelect(ClipTileViewModel tile, bool value)
    {
        var tiles = PageTiles;
        _dragAnchor = tiles.IndexOf(tile);
        _dragValue = value;
        _dragBaseline = tiles.ToDictionary(t => t.Clip.Path, t => t.IsSelected, StringComparer.OrdinalIgnoreCase);
        _dragSelecting = true;
        SetSelected(tile, value);
        UpdateSelectionText();
    }

    private void Tile_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!_dragSelecting || e.LeftButton != MouseButtonState.Pressed || TileOf(sender) is not { } tile)
        {
            return;
        }

        var tiles = PageTiles;
        var current = tiles.IndexOf(tile);
        if (current < 0 || _dragAnchor < 0)
        {
            return;
        }

        // Alles zwischen Start und aktueller Kachel bekommt den Wert, der Rest wieder den Stand von vorher.
        var range = LibraryQuery.SelectionRange(_dragAnchor, current).ToHashSet();
        for (var i = 0; i < tiles.Count; i++)
        {
            var value = range.Contains(i) ? _dragValue : _dragBaseline.GetValueOrDefault(tiles[i].Clip.Path);
            SetSelected(tiles[i], value);
        }

        UpdateSelectionText();
    }

    private void EndDragSelect()
    {
        _longPressTimer.Stop();
        _dragSelecting = false;
        _dragAnchor = -1;
    }

    private void MenuSelect_Click(object sender, RoutedEventArgs e)
    {
        SetSelecting(true);
        if (TileOf(sender) is { } tile)
        {
            SetSelected(tile, true);
            UpdateSelectionText();
        }
    }

    private void SelectionDone_Click(object sender, RoutedEventArgs e) => SetSelecting(false);

    private void SelectPage_Click(object sender, RoutedEventArgs e)
    {
        foreach (var tile in PageTiles)
        {
            SetSelected(tile, true);
        }

        UpdateSelectionText();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        _selected.Clear();
        foreach (var tile in PageTiles)
        {
            tile.IsSelected = false;
        }

        UpdateSelectionText();
    }

    private void AddToCategory_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AddToCategoryButton };
        foreach (var category in _categories)
        {
            var item = new MenuItem { Header = category.Name, Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Tag24 } };
            item.Click += async (_, _) => await AddSelectionToAsync(category);
            menu.Items.Add(item);
        }

        if (_categories.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        var create = new MenuItem { Header = Tr("Neue Kategorie …", "New category …"), Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Add24 } };
        create.Click += async (_, _) =>
        {
            if (await AskNewCategoryAsync() is { } category)
            {
                await AddSelectionToAsync(category);
            }
        };
        menu.Items.Add(create);
        menu.IsOpen = true;
    }

    private async Task AddSelectionToAsync(ClipCategory category)
    {
        var paths = _selected.ToList();
        try
        {
            App.Db.SetInCategory(category.Id, paths, true);
        }
        catch (Exception ex)
        {
            Log.Error("Clips konnten nicht zur Kategorie hinzugefügt werden", ex);
            await Dialogs.ErrorAsync(ex.Message);
            return;
        }

        _members = App.Db.GetCategoryMembers();
        var keep = ShowTag;
        SetSelecting(false);
        FillShowBar(keep);
        SummaryText.Text = paths.Count == 1
            ? Tr($"1 Clip zu „{category.Name}“ hinzugefügt", $"1 clip added to “{category.Name}”")
            : Tr($"{paths.Count} Clips zu „{category.Name}“ hinzugefügt", $"{paths.Count} clips added to “{category.Name}”");
    }

    private async void RemoveFromCategory_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentCategory is not { } category)
        {
            return;
        }

        try
        {
            App.Db.SetInCategory(category.Id, _selected.ToList(), false);
        }
        catch (Exception ex)
        {
            Log.Error("Clips konnten nicht aus der Kategorie entfernt werden", ex);
            await Dialogs.ErrorAsync(ex.Message);
            return;
        }

        _members = App.Db.GetCategoryMembers();
        SetSelecting(false);
        FillShowBar(category.Id);
        ApplyFilter(resetPage: false);
    }

    /// <summary>Tasten aus dem Hauptfenster, solange die Bibliothek angezeigt wird.</summary>
    public void HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _selecting)
        {
            SetSelecting(false);
            e.Handled = true;
        }
    }

    // ---------- Seite eingeben ----------

    private void PageBox_GotFocus(object sender, KeyboardFocusChangedEventArgs e) => PageBox.SelectAll();

    private void PageBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            var pages = LibraryQuery.PageCount(_filtered.Count, PageSize);
            if (LibraryQuery.ParsePageInput(PageBox.Text, pages) is { } page)
            {
                _page = page;
                ApplyFilter(resetPage: false);
            }
            else
            {
                PageBox.Text = (_page + 1).ToString();
            }

            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            PageBox.Text = (_page + 1).ToString();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void PageBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => PageBox.Text = (_page + 1).ToString();

    /// <summary>Im Editor wurde ein Clip zum Favoriten gemacht (oder nicht mehr).</summary>
    private void OnFavoriteChanged(object? sender, (string Path, bool Favorite) change)
    {
        if (change.Favorite)
        {
            _favorites.Add(change.Path);
        }
        else
        {
            _favorites.Remove(change.Path);
        }

        foreach (var tile in PageTiles.Where(t => string.Equals(t.Clip.Path, change.Path, StringComparison.OrdinalIgnoreCase)))
        {
            tile.IsFavorite = change.Favorite;
        }

        UpdateTabCounts();
    }

    // ---------- Spiel zuordnen ----------

    /// <summary>Rechtsklick → „Spiel zuordnen“: Untermenü beim Aufklappen füllen.</summary>
    private void MenuGame_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || sender is not MenuItem parent || TileOf(sender) is not { } tile)
        {
            return;
        }

        FillGameMenu(parent, new[] { tile.Clip.Path });
    }

    /// <summary>Auswahl-Leiste → „Spiel zuordnen“ für alle ausgewählten Clips.</summary>
    private void GameSelected_Click(object sender, RoutedEventArgs e)
    {
        var paths = _selected.ToList();
        if (paths.Count == 0)
        {
            SummaryText.Text = Tr("Erst Clips auswählen", "Select clips first");
            return;
        }

        var menu = new ContextMenu { PlacementTarget = GameSelectedButton };
        FillGameMenu(menu, paths);
        menu.IsOpen = true;
    }

    /// <summary>
    /// Einträge: alle bekannten Spiele (aktuelles mit Haken), „Neues Spiel …“, „Kein Spiel“ (= Nicht erkannt)
    /// und „Automatisch“ (Zuordnung von Hand wieder weg, Spiel kommt aus dem Dateinamen).
    /// </summary>
    private void FillGameMenu(ItemsControl menu, IReadOnlyList<string> paths)
    {
        menu.Items.Clear();
        var clips = _allClips.Where(c => paths.Contains(c.Path, StringComparer.OrdinalIgnoreCase)).ToList();
        var currentKeys = clips.Select(c => ClipGames.KeyOf(c, _games)).Distinct().ToList();
        var current = currentKeys.Count == 1 ? currentKeys[0] : null;

        var (games, _) = ClipGames.Group(_allClips.Where(c => !_hidden.Contains(c.Path)), _games);
        foreach (var game in games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = new MenuItem
            {
                Header = game.Name,
                IsChecked = game.Key == current,
            };
            var name = game.Name;
            item.Click += async (_, _) => await AssignGameAsync(paths, name);
            menu.Items.Add(item);
        }

        if (games.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        var create = new MenuItem { Header = Tr("Neues Spiel …", "New game …"), Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Add24 } };
        create.Click += async (_, _) =>
        {
            var name = await Dialogs.PromptAsync(Tr("Spiel zuordnen", "Assign game"), Tr("Name des Spiels (z.B. Valorant, Minecraft):",
                "Name of the game (e.g. Valorant, Minecraft):"), string.Empty, Tr("Zuordnen",
                "Assign"));
            if (!string.IsNullOrWhiteSpace(name) && ClipGames.Key(name).Length > 0)
            {
                await AssignGameAsync(paths, name.Trim());
            }
        };
        menu.Items.Add(create);

        var none = new MenuItem
        {
            Header = Tr("Kein Spiel (Nicht erkannt)", "No game (not recognized)"),
            IsChecked = current == ClipGames.UnknownKey,
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.QuestionCircle24 },
        };
        none.Click += async (_, _) => await AssignGameAsync(paths, string.Empty);
        menu.Items.Add(none);

        if (paths.Any(_games.ContainsKey))
        {
            var auto = new MenuItem
            {
                Header = Tr("Automatisch (aus dem Dateinamen)", "Automatic (from the file name)"),
                Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.ArrowReset24 },
            };
            auto.Click += async (_, _) => await AssignGameAsync(paths, null);
            menu.Items.Add(auto);
        }
    }

    /// <summary>
    /// Merkt das Spiel in der Datenbank (Datei bleibt, wie sie ist). null = wieder automatisch, leer = Nicht erkannt.
    /// </summary>
    private async Task AssignGameAsync(IReadOnlyList<string> paths, string? game)
    {
        try
        {
            App.Db.SetGame(paths, game);
        }
        catch (Exception ex)
        {
            Log.Error("Spiel konnte nicht zugeordnet werden", ex);
            await Dialogs.ErrorAsync(ex.Message);
            return;
        }

        foreach (var path in paths)
        {
            if (game == null)
            {
                _games.Remove(path);
            }
            else
            {
                _games[path] = game.Trim();
            }
        }

        if (_selecting)
        {
            SetSelecting(false);
        }

        StopPreviews();
        UpdateGameChoices();
        ApplyFilter(resetPage: false);
        var count = paths.Count == 1 ? Tr("1 Clip", "1 clip") : Tr($"{paths.Count} Clips", $"{paths.Count} clips");
        SummaryText.Text = game switch
        {
            null => Tr($"{count}: Spiel wieder automatisch aus dem Namen", $"{count}: game taken from the name again"),
            "" => Tr($"{count} bei „Nicht erkannt“", $"{count} under “Not recognized”"),
            _ => Tr($"{count} zu „{game.Trim()}“ zugeordnet", $"{count} assigned to “{game.Trim()}”"),
        };
    }

    private static ClipTileViewModel? TileOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as ClipTileViewModel;

}
