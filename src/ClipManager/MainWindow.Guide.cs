using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ClipManager.Core;
using ClipManager.Core.Guide;
using ClipManager.Core.Library;
using ClipManager.Editor;
using ClipManager.Guide;
using ClipManager.Views;
using ClipManager.Welcome;

namespace ClipManager;

// Einrichtung beim ersten Start, Tour und Anleitung
public partial class MainWindow
{
    // ---------- Einrichtung ----------

    private void ShowWelcome()
    {
        CloseGuide();
        CloseFullscreenWindow();
        CloseEditor();
        var welcome = new WelcomeView();
        welcome.Finished += async tour =>
        {
            App.Settings.WelcomePending = false;
            App.SaveSettings();
            await ShowLibrary();
            await _library.RefreshAsync();
            RefreshGameAudio();
            if (tour)
            {
                await StartTourAsync();
            }
        };
        PageHost.Content = welcome;
        UpdateChrome();
    }

    // ---------- Anleitung ----------

    private GuidePanel? _guide;

    public static void ShowGuideFrom(DependencyObject element) => (GetWindow(element) as MainWindow)?.ShowGuide();

    private void Help_Click(object sender, RoutedEventArgs e) => ShowGuide();

    private void ShowGuide(string topic = GuideTopics.Start)
    {
        if (_guide is not null || _tour is not null || PageHost.Content is WelcomeView)
        {
            return;
        }

        CloseFullscreenWindow();
        _library.StopPreviews();
        _guide = new GuidePanel(FirstSteps.Of(App.Settings, _library.HasOwnClips, App.Db.GetEditedPaths().Count > 0), topic);
        _guide.CloseRequested += CloseGuide;
        _guide.SetupRequested += ShowWelcome;
        _guide.TourRequested += () =>
        {
            CloseGuide();
            _ = StartTourAsync();
        };
        _guide.SpotRequested += (spot, from) =>
        {
            CloseGuide();
            _ = StartTourAsync(spot, from);
        };
        GuideLayer.Children.Add(_guide);
    }

    private void CloseGuide()
    {
        if (_guide is { } guide)
        {
            _guide = null;
            guide.IsHitTestVisible = false;
            Motion.FadeOut(guide, 180, () => GuideLayer.Children.Remove(guide));
        }
    }

    /// <summary>F1 geht überall. Während Tour oder Anleitung offen sind, bekommen die Seiten darunter keine Tasten.</summary>
    private bool HandleGuideKey(KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is Recording.HotkeyBox { IsWaiting: true })
        {
            return false;
        }

        if (e.Key == Key.F1)
        {
            ShowGuide();
            e.Handled = true;
        }
        else if (_guide is not null)
        {
            if (e.Key == Key.Escape)
            {
                CloseGuide();
                e.Handled = true;
            }
        }
        else if (_tour is null)
        {
            return false;
        }
        else if (!TourKey(e))
        {
            return false;
        }

        return true;
    }

    // ---------- Tour ----------

    private readonly DispatcherTimer _tourTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(80) };
    private TourOverlay? _tour;
    private int _tourAt;

    /// <summary>Nur eine Stelle zeigen und danach zurück zu diesem Thema der Anleitung.</summary>
    private string? _tourTopic;
    private TourState? _tourBefore;
    private DateTime? _tourDoneAt;
    private bool _tourRead;
    private int _tourHover;

    /// <summary>Eine einzelne Stelle direkt im Editor zeigen, der schon offen ist, ohne Beispiel-Clip.</summary>
    private bool _tourHere;

    /// <summary>Wo man vor der Tour war: dieser Clip im Editor, oder die Einstellungen.</summary>
    private string? _tourFromClip;
    private bool _tourFromSettings;

    private bool TourSingle => _tourTopic is not null;

    private async Task StartTourAsync(TourSpot? only = null, string? topic = null)
    {
        if (_tour is not null)
        {
            return;
        }

        var tour = _tour = new TourOverlay();
        var first = only is { } spot ? Tour.Steps.ToList().FindIndex(s => s.Spot == spot) : 0;
        _tourTopic = only is null ? null : topic ?? GuideTopics.Start;
        _tourHere = TourSingle && _editor is not null && Tour.Steps[first].InEditor;
        (_tourFromClip, _tourFromSettings) = (_tourHere ? null : _editor?.ClipPath, ReferenceEquals(PageHost.Content, _settings));
        (_tourAt, _tourRead, _tourDoneAt) = (first, false, null);
        tour.EndClicked += () => _ = EndTourAsync(finished: false);
        tour.BackClicked += () => GoToStep(_tourAt - 1);
        tour.NextClicked += NextStep;
        _tourTimer.Tick -= Tour_Tick;
        _tourTimer.Tick += Tour_Tick;
        if (_tourHere)
        {
            GuideLayer.Children.Add(tour);
            GoToStep(first);
            _tourTimer.Start();
            return;
        }

        try
        {
            App.Sample.Create(DateTime.Now);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Error("Beispiel-Clip für die Tour", ex);
            _tour = null;
            await Dialogs.ErrorAsync(Tr("Der Beispiel-Clip für die Tour ließ sich nicht anlegen: ", "The sample clip for the tour couldn't be created: ") + ex.Message);
            return;
        }

        GuideLayer.Children.Add(tour);
        await ShowLibrary();
        await _library.ShowSampleAsync(App.Sample.Path!);
        if (ReferenceEquals(_tour, tour))
        {
            GoToStep(first);
            _tourTimer.Start();
        }
    }

    private void GoToStep(int index)
    {
        if (_tour is null || index < 0)
        {
            return;
        }

        if (_tourHere)
        {
            _editor?.PrepareSpot(Tour.Steps[index].Spot);
            ShowCard(null);
            return;
        }

        if (App.Sample.Path is not { } sample)
        {
            return;
        }

        // Über die drei Punkte gelöscht oder umbenannt: einfach wieder hinlegen
        if (!System.IO.File.Exists(sample) && _editor is null)
        {
            try
            {
                sample = App.Sample.Create(DateTime.Now);
                _ = _library.ShowSampleAsync(sample);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                Log.Error("Beispiel-Clip für die Tour", ex);
                _ = EndTourAsync(finished: false);
                return;
            }
        }

        var step = Tour.Steps[index];
        (_tourAt, _tourBefore, _tourDoneAt, _tourRead, _tourHover) = (index, null, null, false, 0);
        if (step.InEditor)
        {
            if (!SampleOpen)
            {
                OpenEditor(_library.Find(sample) ?? new ClipFile(sample, App.Sample.Folder!, new System.IO.FileInfo(sample).Length, System.IO.File.GetLastWriteTimeUtc(sample)), null);
            }

            _editor!.PrepareSpot(step.Spot);
        }
        else if (!ReferenceEquals(PageHost.Content, _library))
        {
            _ = ShowLibrary();
        }

        ShowCard(step.Do);
    }

    private bool SampleOpen => _editor is not null && _editor.ClipPath == App.Sample.Path;

    /// <param name="task">Null = nur lesen, auch wenn es sonst etwas zu tun gäbe (schon erledigt, oder aus der Anleitung).</param>
    private void ShowCard(string? task)
    {
        var step = Tour.Steps[_tourAt];
        if (TourSingle)
        {
            _tour!.Show(new TourCard(step.Title, step.Alone ?? step.Text, null, "", Tr("Alles klar", "Got it"), CanGoBack: false, CanEnd: false));
            _tour.Place(SpotsNow(step));
            return;
        }

        _tourRead = task is null;
        var last = _tourAt == Tour.Steps.Count - 1;
        _tour!.Show(new TourCard(step.Title, step.Text, task, Tr($"{_tourAt + 1} von {Tour.Steps.Count}", $"{_tourAt + 1} of {Tour.Steps.Count}"),
            last ? Tr("Fertig", "Done") : task is null ? Tr("Weiter", "Next") : Tr("Überspringen", "Skip"), CanGoBack: _tourAt > 0, CanEnd: !last));
        _tour.Place(SpotsNow(step)); // gleich los, nicht erst beim nächsten Nachsehen
    }

    private void NextStep()
    {
        if (_tour is not { IsReady: true })
        {
            return;
        }

        if (TourSingle || _tourAt == Tour.Steps.Count - 1)
        {
            _ = EndTourAsync(finished: !TourSingle);
        }
        else
        {
            GoToStep(_tourAt + 1);
        }
    }

    private void Tour_Tick(object? sender, EventArgs e)
    {
        if (_tour is not { } tour)
        {
            _tourTimer.Stop();
            return;
        }

        if (_tourDoneAt is { } done)
        {
            tour.Place(SpotsNow(Tour.Steps[_tourAt])); // auch jetzt: Nach dem Klick auf den Clip ist die Stelle weg
            if (DateTime.UtcNow - done > TimeSpan.FromSeconds(0.9))
            {
                NextStep();
            }

            return;
        }

        var step = Tour.Steps[_tourAt];
        if (step.InEditor && !_tourHere && !SampleOpen)
        {
            GoToStep(_tourAt); // Irgendwie aus dem Beispiel-Clip herausgekommen: zurück, die Tour soll keinen eigenen Clip ändern
        }

        tour.Place(SpotsNow(step));

        // Selbst weitergeklickt (in der hellen Stelle liegt ja der echte Knopf): dort weitermachen
        if (!TourSingle && !step.InEditor && SampleOpen)
        {
            if (step.Spot != TourSpot.Open)
            {
                GoToStep(Tour.NextOnPage(_tourAt, inEditor: true));
                return;
            }
        }

        if (TourSingle || _tourRead || step.Do is null || Mouse.LeftButton == MouseButtonState.Pressed)
        {
            return;
        }

        switch (IsDone(step.Spot))
        {
            case true:
                _tourDoneAt = DateTime.UtcNow;
                tour.Praise();
                break;
            case null:
                ShowCard(null); // War schon so, zum Beispiel nach „Zurück“
                break;
        }
    }

    /// <summary>Hat man die Aufgabe gemacht? Null = war schon vorher so.</summary>
    private bool? IsDone(TourSpot spot)
    {
        switch (spot)
        {
            case TourSpot.Tile:
                // Eine Sekunde drüber bleiben: Liegt die Maus zufällig schon da, soll man die Karte trotzdem noch lesen können
                _tourHover = _library.SpotOf(spot)?.IsMouseOver == true ? _tourHover + 1 : 0;
                return _tourHover * _tourTimer.Interval > TimeSpan.FromSeconds(1);
            case TourSpot.Star:
                return _library.IsSampleStarred;
            case TourSpot.Open:
                return SampleOpen;
        }

        if (_editor?.TourState is not { } now)
        {
            return false;
        }

        if (_tourBefore is not { } before)
        {
            _tourBefore = now;
            return spot == TourSpot.Modes && now.Modes ? null : false;
        }

        return spot switch
        {
            TourSpot.Ends => now.In != before.In || now.Out != before.Out,
            TourSpot.Cut => now.Removed > before.Removed,
            TourSpot.Track => now.Tracks != before.Tracks,
            TourSpot.Modes => now.Modes,
            _ => false,
        };
    }

    private List<Rect> SpotsNow(TourStep step)
    {
        IEnumerable<(FrameworkElement Element, Rect? Part)> elements = step.InEditor ? _editor?.SpotsOf(step.Spot) ?? []
            : _editor is null && _library.SpotOf(step.Spot) is { } element ? [(element, null)] : [];
        var result = new List<Rect>();
        foreach (var (item, part) in elements)
        {
            if (!item.IsVisible || item.ActualWidth <= 0 || !IsAncestorOf(item))
            {
                continue;
            }

            var rect = item.TransformToAncestor(this).TransformBounds(part ?? new Rect(item.RenderSize));
            rect.Offset(-(Vector)GuideLayer.TranslatePoint(new Point(), this));
            rect.Intersect(new Rect(GuideLayer.RenderSize));
            if (!rect.IsEmpty)
            {
                // Ganze Pixel, sonst zittert der Rahmen beim Einblenden der Seite
                result.Add(new Rect(Math.Round(rect.X), Math.Round(rect.Y), Math.Round(rect.Width), Math.Round(rect.Height)));
            }
        }

        return result;
    }

    /// <summary>Taste während der Tour. Ergebnis false = darf ans Programm weiter.</summary>
    private bool TourKey(KeyEventArgs e)
    {
        // Alt+F4 und Tippen in ein Feld nicht anfassen
        if (e.Key == Key.System || e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase)
        {
            return false;
        }

        var reading = _tourRead || TourSingle;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Escape when _editor?.ScissorsInHand == true:
                return false;
            case Key.Escape:
                _ = EndTourAsync(finished: false);
                break;
            case Key.Enter or Key.Right when reading && !e.IsRepeat:
                NextStep();
                break;
            case Key.Left when reading && !TourSingle && _tour is { IsReady: true } && !e.IsRepeat:
                GoToStep(_tourAt - 1);
                break;

            // Was man im Editor zum Mitmachen braucht. Vollbild, Clip wechseln und Löschen gehen solange nicht
            case Key.Space or Key.OemComma or Key.OemPeriod when (SampleOpen || _tourHere) && !ctrl:
            case Key.Left or Key.Right or Key.I or Key.O or Key.S when SampleOpen && !ctrl && !reading:
            case Key.Z when SampleOpen && ctrl:
                return false;
        }

        e.Handled = true;
        return true;
    }

    private async Task EndTourAsync(bool finished)
    {
        if (_tour is not { } tour)
        {
            return;
        }

        var topic = _tourTopic;
        _tour = null;
        _tourTimer.Stop();
        tour.Close();
        if (!_tourHere)
        {
            tour.Cover(); // gleich wechselt die Seite
        }

        if (finished)
        {
            App.Settings.TourSeen = true;
            App.SaveSettings();
        }

        if (_tourHere)
        {
            ShowGuide(topic!);
            FadeTour(tour);
            return;
        }

        try
        {
            await LeaveTourAsync(topic);
        }
        finally
        {
            FadeTour(tour); // erst jetzt wieder hell, sonst blitzt beim Zurückgehen alles kurz auf
        }

        // Der Windows-Player hält die Datei manchmal noch kurz fest
        await Task.Delay(2500);
        if (_tour is null)
        {
            App.Sample.Remove();
        }
    }

    private void FadeTour(TourOverlay tour) => tour.FadeAway(() => GuideLayer.Children.Remove(tour));

    /// <summary>Beispiel-Clip wegräumen und dahin zurück, wo man vorher war.</summary>
    private async Task LeaveTourAsync(string? topic)
    {
        await ShowLibrary(); // macht den Editor zu und gibt den Clip frei
        App.Sample.Remove();
        await _library.LeaveSampleAsync();
        if (_tour is null && ReferenceEquals(PageHost.Content, _library))
        {
            if (_library.Find(_tourFromClip) is { } clip)
            {
                OpenEditor(clip, null);
            }
            else if (_tourFromSettings)
            {
                ShowSettings();
            }
        }

        if (topic is not null)
        {
            ShowGuide(topic);
        }
    }
}
