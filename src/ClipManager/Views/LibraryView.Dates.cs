using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ClipManager.Core.Library;

namespace ClipManager.Views;

/// <summary>Über das Suchfeld zu einem Datum springen: getipptes Datum oder Kalender, danach Tag für Tag blättern.</summary>
public partial class LibraryView
{
    private static string DatePlaceholder => Tr("Suchen oder Datum …", "Search or date …");

    /// <summary>Tag, zu dem gesprungen wurde (Kacheln umrandet, Anzeige neben den Kategorien), oder null.</summary>
    private DateOnly? _jumpDay;

    // Der Sprung ist noch nicht angezeigt: Seite suchen und Kacheln aufleuchten lassen.
    private bool _jumpPending;
    // „… im Namen suchen“ gewählt: getipptes Datum als normalen Text behandeln.
    private bool _searchNamesOnly;
    private bool _calendarOpen;
    private DateOnly _calendarMonth;
    private SortedDictionary<DateOnly, int> _calendarDays = new();
    private DateTime _calendarClosedAt;
    private bool _calendarJustClosed;

    /// <summary>
    /// Merkt sich, wann der Kalender zuging. Bewusst über IsOpen statt über das Ereignis Closed: das kommt erst
    /// nach dem Ausblenden, also nach dem Klick auf den Knopf.
    /// </summary>
    private void WatchDatePopup()
    {
        DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, typeof(Popup)).AddValueChanged(DatePopup, (_, _) =>
        {
            if (!DatePopup.IsOpen && _calendarOpen)
            {
                _calendarOpen = false;
                _calendarClosedAt = DateTime.UtcNow;
            }
        });

        // Klick auf den Knopf bei offenem Kalender: der geht beim Mausdrücken schon zu, der Klick soll ihn nicht wieder öffnen.
        // (Das Preview-Ereignis kommt beim Knopf dann nicht an, und Button markiert MouseDown als erledigt.)
        CalendarButton.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) =>
            _calendarJustClosed = (DateTime.UtcNow - _calendarClosedAt).TotalMilliseconds < 150), handledEventsToo: true);
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private bool OldestFirst => SortCombo.SelectedIndex == 1;

    /// <summary>
    /// Clips für die Liste. Steht im Suchfeld ein Datum, das in keinem Namen vorkommt („12.11.“, „gestern“),
    /// bleibt die Liste stehen statt leer zu werden.
    /// </summary>
    private IReadOnlyList<ClipFile> QueryClips()
    {
        var filter = CurrentFilter();
        var clips = Query(filter);
        return clips.Count == 0 && !_searchNamesOnly && DateJump.Parse(filter.Search, Today) != null
            ? Query(filter with { Search = null })
            : clips;
    }

    private IReadOnlyList<ClipFile> Query(LibraryFilter filter) =>
        LibraryQuery.Apply(_allClips, filter, _favorites, _durations, _edited, _names, _hidden, _games);

    /// <summary>Tage mit Clips im gewählten Reiter, Spiel und Ordner, ohne den Suchtext.</summary>
    private SortedDictionary<DateOnly, int> DaysWithClips() => DateJump.CountDays(Query(CurrentFilter() with { Search = null }));

    /// <summary>Platz im Suchfeld: in schmalen Fenstern bleibt es klein, sonst fehlen die Reiter.</summary>
    private void FitSearchBox()
    {
        // Mit dem Aufnahme-Knopf wird es enger: erst wird das Feld klein, dann fällt „Clippy“ neben dem Logo weg
        var wide = ActualWidth >= 1240 && (RecordingButton.Visibility != Visibility.Visible || FreeInBar(236) >= 0);
        BrandText.Visibility = RecordingButton.Visibility == Visibility.Visible && FreeInBar(188) < 0 ? Visibility.Collapsed : Visibility.Visible;
        BrandLogo.Margin = new Thickness(0, 0, BrandText.Visibility == Visibility.Visible ? 0 : 12, 0);
        SearchBox.Width = wide ? 236 : 188;
        DatePopup.HorizontalOffset = SearchBox.Width - 326; // rechts bündig mit dem Feld
        SearchBox.PlaceholderText = wide ? DatePlaceholder : Tr("Suchen …", "Search …");

        var free = FreeInBar(SearchBox.Width);
        RecordingText.Visibility = free >= 90 ? Visibility.Visible : Visibility.Collapsed;
        RecordingText.MaxWidth = Math.Clamp(free, 90, 240);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchNamesOnly = false;
        _calendarOpen = false;
        var empty = string.IsNullOrEmpty(SearchBox.Text);
        ClearSearchButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.Padding = new Thickness(10, 8, empty ? 34 : 60, 8);
        _searchTimer.Stop();
        _searchTimer.Start();
        UpdateDatePopup();
    }

    /// <summary>Enter = zum getippten Datum springen, Esc = Vorschlag oder Kalender zu.</summary>
    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_searchNamesOnly && DateJump.Parse(SearchBox.Text, Today) is { } request)
        {
            JumpTo(request);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && DatePopup.IsOpen)
        {
            DatePopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e) => SearchBox.Text = string.Empty;

    private void Calendar_Click(object sender, RoutedEventArgs e)
    {
        if (_calendarJustClosed)
        {
            _calendarJustClosed = false;
            return;
        }

        _calendarOpen = true;
        var start = _jumpDay ?? (DaysWithClips() is { Count: > 0 } days ? days.Keys.Last() : Today);
        _calendarMonth = FirstOf(start);
        UpdateDatePopup();
    }

    private static DateOnly FirstOf(DateOnly day) => new(day.Year, day.Month, 1);

    /// <summary>Vorschlag zum getippten Datum und Kalender unter dem Suchfeld zeigen, passend zum Stand.</summary>
    private void UpdateDatePopup()
    {
        var request = DateJump.Parse(SearchBox.Text, Today);
        if (request == null && !_calendarOpen)
        {
            DatePopup.IsOpen = false;
            return;
        }

        _calendarDays = DaysWithClips();
        DateHits.Visibility = request == null ? Visibility.Collapsed : Visibility.Visible;
        if (request != null)
        {
            var target = DateJump.Find(request, _calendarDays, OldestFirst);
            DateHitTitle.Text = DateJump.Title(request);
            DateHitHint.Text = DateJump.Hint(target, Today);
            DateHitButton.IsEnabled = target != null;
            DateNameText.Text = Tr($"„{SearchBox.Text.Trim()}“ im Namen suchen", $"Search for “{SearchBox.Text.Trim()}” in names");
        }

        CalendarPanel.Visibility = _calendarOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_calendarOpen)
        {
            FillCalendar();
        }

        DatePopup.IsOpen = true;
    }

    private void FillCalendar()
    {
        CalendarTitle.Text = DateJump.MonthText(_calendarMonth);
        CalendarDays.ItemsSource = DateJump.MonthGrid(_calendarMonth, _calendarDays, Today, _jumpDay);
        var last = _calendarDays.Count > 0 && _calendarDays.Keys.Last() > Today ? _calendarDays.Keys.Last() : Today;
        CalendarBack.IsEnabled = _calendarDays.Count > 0 && FirstOf(_calendarDays.Keys.First()) < _calendarMonth;
        CalendarForward.IsEnabled = _calendarMonth < FirstOf(last);
        CalendarQuick.IsEnabled = _calendarDays.Count > 0;
    }

    private void CalendarBack_Click(object sender, RoutedEventArgs e)
    {
        _calendarMonth = _calendarMonth.AddMonths(-1);
        FillCalendar();
    }

    private void CalendarForward_Click(object sender, RoutedEventArgs e)
    {
        _calendarMonth = _calendarMonth.AddMonths(1);
        FillCalendar();
    }

    private void CalendarDay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CalendarDay { Day: { } day } })
        {
            JumpTo(day);
        }
    }

    private void JumpToday_Click(object sender, RoutedEventArgs e) => JumpTo(new DateRequest(Today, Today));

    private void JumpWeek_Click(object sender, RoutedEventArgs e) => JumpTo(new DateRequest(Today.AddDays(-7), Today.AddDays(-7)));

    private void JumpMonth_Click(object sender, RoutedEventArgs e) => JumpTo(new DateRequest(Today.AddMonths(-1), Today.AddMonths(-1)));

    private void DateHit_Click(object sender, RoutedEventArgs e)
    {
        if (DateJump.Parse(SearchBox.Text, Today) is { } request)
        {
            JumpTo(request);
        }
    }

    private void DateName_Click(object sender, RoutedEventArgs e)
    {
        _searchNamesOnly = true;
        _searchTimer.Stop();
        DatePopup.IsOpen = false;
        ApplyFilter(resetPage: true);
    }

    private void JumpTo(DateRequest request)
    {
        if (DateJump.Find(request, DaysWithClips(), OldestFirst) is { } target)
        {
            JumpTo(target.Day);
        }
    }

    /// <summary>Seite mit den Clips von diesem Tag zeigen. Die Suche wird dafür geleert, Reiter und Spiel bleiben.</summary>
    private void JumpTo(DateOnly day)
    {
        SearchBox.Text = string.Empty;
        _searchTimer.Stop();
        DatePopup.IsOpen = false;
        _calendarOpen = false;

        // Nur nach Datum sortiert liegen die Clips eines Tages beieinander.
        if (SortCombo.SelectedIndex > 1)
        {
            var before = _updatingFilters;
            _updatingFilters = true;
            SortCombo.SelectedIndex = 0;
            _updatingFilters = before;
        }

        _jumpDay = day;
        _jumpPending = true;
        ApplyFilter(resetPage: false);
    }

    /// <summary>Nach dem Filtern: Sprungziel suchen, Anzeige auffrischen. Ein neuer Filter beendet den Sprung.</summary>
    private void ApplyJump(bool filterChanged)
    {
        if (_jumpDay is not { } day)
        {
            return;
        }

        var first = filterChanged && !_jumpPending ? null : _filtered.FirstOrDefault(c => DateJump.DayOf(c) == day);
        if (first == null)
        {
            _jumpDay = null;
            _jumpPending = false;
        }
        else if (_jumpPending)
        {
            FocusClip(first.Path);
        }

        ShowJumpChip();
    }

    private void ShowJumpChip()
    {
        JumpChip.Visibility = _jumpDay == null ? Visibility.Collapsed : Visibility.Visible;
        if (_jumpDay is not { } day)
        {
            return;
        }

        var days = DateJump.CountDays(_filtered);
        JumpText.Text = $"{DateJump.DayText(day, day.Year != Today.Year)} · {DateJump.Clips(days.GetValueOrDefault(day))}";
        JumpOlder.IsEnabled = days.Keys.First() < day;
        JumpNewer.IsEnabled = days.Keys.Last() > day;
    }

    /// <summary>Kacheln vom Sprungtag umranden, direkt nach dem Sprung auch aufleuchten lassen.</summary>
    private void MarkJumpTiles(IEnumerable<ClipTileViewModel> tiles)
    {
        foreach (var tile in tiles)
        {
            tile.IsJumpDay = _jumpDay is { } day && DateJump.DayOf(tile.Clip) == day;
            if (tile.IsJumpDay && _jumpPending)
            {
                tile.IsFlashing = false;
                tile.IsFlashing = true;
            }
        }

        _jumpPending = false;
    }

    private void JumpOlder_Click(object sender, RoutedEventArgs e) => JumpToNeighbour(-1);

    private void JumpNewer_Click(object sender, RoutedEventArgs e) => JumpToNeighbour(1);

    private void JumpToNeighbour(int direction)
    {
        var days = DateJump.CountDays(_filtered).Keys;
        var next = direction < 0 ? days.Where(d => d < _jumpDay).Select(d => (DateOnly?)d).LastOrDefault() : days.Where(d => d > _jumpDay).Select(d => (DateOnly?)d).FirstOrDefault();
        if (next is { } day)
        {
            JumpTo(day);
        }
    }

    private void JumpEnd_Click(object sender, RoutedEventArgs e)
    {
        _jumpDay = null;
        ShowJumpChip();
        MarkJumpTiles(PageTiles);
    }
}
