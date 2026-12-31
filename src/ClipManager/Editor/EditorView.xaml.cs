using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClipManager.Core;
using ClipManager.Core.Editing;
using ClipManager.Core.Library;
using ClipManager.Core.Media;
using Wpf.Ui.Controls;

namespace ClipManager.Editor;

/// <summary>
/// Editor für einen Clip: Vorschau, Zeitleiste, Anfang/Ende, Stellen rausschneiden, Tonspuren einzeln.
/// Das Bild kommt vom Windows-Player (MediaElement, stumm). Der Ton kommt aus den einzeln
/// herausgeholten Spuren (TrackPlayer), gemischt wie beim Export. Bis die Spuren bereit sind
/// (oder falls das nicht klappt), spielt der Windows-Player Spur 1 ab.
/// </summary>
public partial class EditorView : System.Windows.Controls.UserControl
{
    private readonly ClipFile _clip;
    private MediaInfo? _info;
    private TrackPlayer? _audio;
    private List<TrackRowViewModel> _trackRows = new();
    private DateTime _lastAudioSync = DateTime.MinValue;
    private readonly DispatcherTimer _timer;
    private EditTimeline? _timeline;
    private bool _playing;
    private bool _scrubbing;
    private bool _resumeAfterScrub;
    private double _fps = 60;
    private DateTime _lastSeekAt = DateTime.MinValue;
    private TimeSpan? _pendingSeek;

    public EditorView(ClipFile clip, MediaInfo? info)
    {
        // Vorher lesen: InitializeComponent setzt den Regler auf den Startwert und löst ValueChanged aus.
        var volume = Math.Clamp(App.Settings.PreviewVolume, 0, 1);
        InitializeComponent();
        VolumeSlider.Value = volume;
        _clip = clip;
        _info = info;
        if (info is { Fps: > 1 })
        {
            _fps = info.Fps;
        }

        ClipTitle.Text = App.Db.GetDisplayName(clip.Path) ?? clip.Name;
        _isFavorite = App.Db.GetFavorites().Contains(clip.Path);
        ShowFavorite();
        Loaded += (_, _) =>
        {
            SharedLinks.Changed += OnLinksChanged;
            ShowLink();
        };
        Unloaded += (_, _) => SharedLinks.Changed -= OnLinksChanged;

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(25) };
        _timer.Tick += Timer_Tick;

        TimelineView.SeekRequested += (_, t) => ScrubTo(t);
        TimelineView.CutModeChanged += (_, _) => CutButton.Appearance = TimelineView.CutMode
            ? Wpf.Ui.Controls.ControlAppearance.Primary
            : Wpf.Ui.Controls.ControlAppearance.Secondary;
        TimelineView.SiblingClicked += TimelineView_SiblingClicked;
        TimelineView.ScrubbingChanged += Timeline_ScrubbingChanged;
        TimelineView.RangeSelected += (_, e) => ShowRangeMenu(e.Track, e.Start, e.End);
        TimelineView.MutedClicked += (_, e) => ShowMenu(
            (Tr("Lautstärke ändern …", "Change volume …"), Wpf.Ui.Controls.SymbolRegular.Speaker224, () => _ = EditMutedAsync(e.Track, e.Time)),
            (Tr("Wieder laut machen", "Unmute"), Wpf.Ui.Controls.SymbolRegular.Speaker224, () => _timeline?.UnmuteTrackAt(e.Track, e.Time)));
        TimelineView.DuckClicked += (_, e) => _ = EditVolumeAsync(e.Track, e.Time);
        TimelineView.EffectRangeClicked += (_, id) => OpenEffectRange(id);
        TimelineView.EffectRangeMenuRequested += (_, id) => ShowEffectRangeMenu(id);
        TimelineView.SpeedClicked += (_, t) => ShowSpeedMenu(t);
        TimelineView.RemovedClicked += (_, t) => ShowMenu((Tr("Wieder reinnehmen", "Put back in"), Wpf.Ui.Controls.SymbolRegular.ArrowUndo24, () => _timeline?.RestoreAt(t)));
        InitOverlays();
        InitZoom();
        InitSounds();
        InitStills();
        InitGif();
        InitDiscordSound();
        InitVoice();
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += (_, _) => FlushEdits();

        Player.Volume = VolumeSlider.Value;

        // Ton nur beim Abspielen. Sonst spielt der Player beim Springen/Ziehen kurze Tonfetzen ab.
        Player.IsMuted = true;
        if (App.Settings.CorrectVideoColors)
        {
            Player.Effect = VideoLevelsEffect.TryCreate();
        }

        SetTracksCollapsed(App.Settings.TracksCollapsed, animate: false);
        Loaded += (_, _) =>
        {
            WatchMonitor(true);
            if (_started)
            {
                return;
            }

            // Erstes Bild anzeigen, ohne abzuspielen.
            _started = true;
            if (PlayableCopies.IsNeededFor(_clip.Path) || App.PlayableCopies.Exists(_clip))
            {
                _ = OpenCopyAsync(null);
            }
            else
            {
                OpenPlayer(_clip.Path);
                _ = OpenWatchdogAsync();
            }
        };
    }

    private bool _started;
    private readonly DispatcherTimer _saveTimer;
    private bool _editsDirty;

    // ---------- Spuren ein-/ausklappen ----------

    private bool _tracksCollapsed;

    private void CollapseTracks_Click(object sender, RoutedEventArgs e) => ToggleTracks(true);

    private void ExpandTracks_Click(object sender, RoutedEventArgs e) => ToggleTracks(false);

    private void ToggleTracks(bool collapsed)
    {
        SetTracksCollapsed(collapsed, animate: true);
        App.Settings.TracksCollapsed = collapsed;
        try
        {
            App.SaveSettings();
        }
        catch (Exception ex)
        {
            Log.Error("Einstellungen konnten nicht gespeichert werden", ex);
        }
    }

    /// <summary>
    /// Eingeklappt: Spur-Köpfe links schieben sich weg, die Spur-Zeilen der Zeitleiste verschwinden
    /// (nur der Filmstreifen bleibt), rechts gleiten kleine An/Aus-Knöpfe pro Spur rein.
    /// </summary>
    private void SetTracksCollapsed(bool collapsed, bool animate)
    {
        _tracksCollapsed = collapsed;
        if (collapsed)
        {
            CloseDiscordSound(); // der grüne Bereich ist nicht mehr zu sehen
        }

        var seconds = animate && SystemParameters.ClientAreaAnimation ? 0.28 : 0;
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut };

        void Animate(System.Windows.Media.Animation.IAnimatable target, DependencyProperty property, double to, double? from = null, Action? done = null)
        {
            var animation = new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromSeconds(seconds)) { EasingFunction = ease };
            if (from is { } f)
            {
                animation.From = f;
            }

            if (done != null)
            {
                animation.Completed += (_, _) => done();
            }

            target.BeginAnimation(property, animation);
        }

        Animate(TrackHeaderPanel, WidthProperty, collapsed ? 0 : 290);
        Animate(TrackHeaderPanel, OpacityProperty, collapsed ? 0 : 1);
        Animate(CompactTracks, WidthProperty, collapsed ? 270 : 0);
        Animate(CompactTracks, OpacityProperty, collapsed ? 1 : 0);
        Animate(CompactTracksShift, System.Windows.Media.TranslateTransform.XProperty, collapsed ? 0 : -40);
        CompactTracks.IsHitTestVisible = collapsed;

        // Höhe der Zeitleiste: eingeklappt nur Filmstreifen + Zeitachse.
        var stripOnly = TimelineControl.LanesTop - 4;
        var current = TimelineHost.ActualHeight > 0 ? TimelineHost.ActualHeight : (collapsed ? TimelineView.Height : stripOnly);
        // Die Spur-Köpfe links müssen genauso flach werden, sonst bleibt die Zeile so hoch wie vorher
        // und das Video bekommt keinen Platz dazu.
        var headerCurrent = TrackHeaderPanel.ActualHeight > 0 ? TrackHeaderPanel.ActualHeight : current;
        if (collapsed)
        {
            Animate(TimelineHost, MaxHeightProperty, stripOnly, current);
            Animate(TrackHeaderPanel, MaxHeightProperty, stripOnly, headerCurrent);
        }
        else
        {
            var full = double.IsNaN(TimelineView.Height) ? current : TimelineView.Height;
            Animate(TrackHeaderPanel, MaxHeightProperty, full, headerCurrent);
            Animate(TimelineHost, MaxHeightProperty, full, current, () =>
            {
                if (!_tracksCollapsed)
                {
                    // Animation lösen, damit später nachgeladene Spuren wieder Platz bekommen.
                    foreach (var element in new FrameworkElement[] { TimelineHost, TrackHeaderPanel })
                    {
                        element.BeginAnimation(MaxHeightProperty, null);
                        element.MaxHeight = double.PositiveInfinity;
                    }
                }
            });
        }
    }

    // ---------- Bildschirmwechsel ----------
    // Der Windows-Player kommt nicht damit klar, wenn das Fenster auf einen anderen Bildschirm
    // (andere Auflösung/Skalierung/Grafikausgang) gezogen wird: Bild bleibt hängen oder ruckelt.
    // Deshalb wird er dann an derselben Stelle neu geöffnet.

    private Window? _watchedWindow;
    private IntPtr _monitor;
    private DispatcherTimer? _monitorTimer;
    private bool _reopening;
    private bool _reopenPlay;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    private IntPtr CurrentMonitor() =>
        _watchedWindow == null ? IntPtr.Zero : MonitorFromWindow(new System.Windows.Interop.WindowInteropHelper(_watchedWindow).Handle, 2);

    private void WatchMonitor(bool on)
    {
        if (_watchedWindow != null)
        {
            _watchedWindow.LocationChanged -= Window_Moved;
            _watchedWindow.SizeChanged -= Window_Moved;
            _watchedWindow.DpiChanged -= Window_Moved;
            _watchedWindow = null;
        }

        _monitorTimer?.Stop();
        if (!on || Window.GetWindow(this) is not { } window)
        {
            return;
        }

        _watchedWindow = window;
        _monitor = CurrentMonitor();
        window.LocationChanged += Window_Moved;
        window.SizeChanged += Window_Moved;
        window.DpiChanged += Window_Moved;
    }

    private void Window_Moved(object? sender, EventArgs e)
    {
        // Erst prüfen, wenn das Fenster nicht mehr bewegt wird.
        if (_monitorTimer == null)
        {
            _monitorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _monitorTimer.Tick += (_, _) =>
            {
                _monitorTimer.Stop();
                var monitor = CurrentMonitor();
                if (monitor != IntPtr.Zero && _monitor != IntPtr.Zero && monitor != _monitor)
                {
                    ReopenPlayer();
                }

                _monitor = monitor;
            };
        }

        _monitorTimer.Stop();
        _monitorTimer.Start();
    }

    /// <summary>Datei, die der Player gerade zeigt: der Clip selbst oder seine Kopie (<see cref="PlayableCopies"/>).</summary>
    private string _playPath = "";

    private bool _copying;
    private bool _copyTried;

    /// <summary>Datei öffnen und das erste Bild anzeigen, ohne abzuspielen.</summary>
    private void OpenPlayer(string path)
    {
        _playPath = path;
        Player.Source = new Uri(path);
        Player.Play();
        Player.Pause();
    }

    /// <summary>
    /// Der Windows-Player kann das Format nicht: Kopie als MP4 erstellen und die abspielen.
    /// Geht das auch nicht, kommt die Meldung mit <paramref name="playerError"/>.
    /// </summary>
    private async Task OpenCopyAsync(string? playerError)
    {
        _copying = _copyTried = true;
        LoadingText.Text = Tr("Video wird vorbereitet …", "Preparing video …");
        LoadingText.Visibility = Visibility.Visible;
        try
        {
            string? copy = null;
            if (App.LocateFfmpeg() is { } ffmpeg)
            {
                await LoadInfoAsync(ffmpeg);
                var progress = new Progress<double>(f =>
                {
                    if (_copying)
                    {
                        LoadingText.Text = Tr($"Video wird vorbereitet … {f * 100:0} %", $"Preparing video … {f * 100:0}%");
                    }
                });
                copy = await App.PlayableCopies.GetOrCreateAsync(
                    ffmpeg.Ffmpeg, _clip, _info, ((IProgress<double>)progress).Report, _loadCts.Token);
            }

            _copying = false;
            if (_closed || _clipReleased)
            {
                return;
            }

            LoadingText.Text = Tr("Lädt …", "Loading …");
            if (copy == null)
            {
                ShowPlayerError(playerError ?? Tr("Das Video konnte nicht umgewandelt werden.", "The video couldn't be converted."));
                return;
            }

            OpenPlayer(copy);
            _ = OpenWatchdogAsync();
        }
        catch (OperationCanceledException)
        {
            // Editor zu oder Clip gelöscht
        }
        catch (Exception ex)
        {
            Log.Error($"Vorschau-Kopie für \"{_clip.Path}\" konnte nicht geöffnet werden", ex);
            if (!_closed)
            {
                ShowPlayerError(playerError ?? ex.Message);
            }
        }
        finally
        {
            _copying = false;
        }
    }

    /// <summary>Clip-Infos lesen, falls sie beim Öffnen noch nicht bekannt waren (z.B. über die Pfeile geöffnet).</summary>
    private async Task LoadInfoAsync(FfmpegPaths? ffmpeg)
    {
        if (_info?.Duration > TimeSpan.Zero || ffmpeg?.Ffprobe == null)
        {
            return;
        }

        try
        {
            _info = await new MediaInfoReader(App.ProcessRunner).ReadAsync(ffmpeg.Ffprobe, _clip.Path) ?? _info;
        }
        catch (Exception ex)
        {
            Log.Error($"Clip-Infos für \"{_clip.Path}\" konnten nicht gelesen werden", ex);
        }

        // Bildrate erst jetzt bekannt (Bildnummer, Einzelbild, GIF)
        if (_info is { Fps: > 1 } loaded)
        {
            _fps = loaded.Fps;
        }
    }

    /// <summary>
    /// Der Windows-Player öffnet manche Clips beim ersten Mal nicht (kein Fehler, einfach nichts).
    /// Dann nach ein paar Sekunden einmal neu versuchen.
    /// </summary>
    private async Task OpenWatchdogAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(6));
        if (_closed || _clipReleased || _opened || _openRetried || _playerFailed || _copying)
        {
            return;
        }

        _openRetried = true;
        Log.Error($"Vorschau für \"{_clip.Path}\" ist nach 6 s nicht geöffnet, neuer Versuch");
        Player.Close();
        Player.Source = null;
        OpenPlayer(_playPath);
    }

    private bool _openRetried;
    private bool _opened;
    private bool _playerFailed;

    private void ReopenPlayer()
    {
        if (_closed || _timeline == null || _reopening)
        {
            return;
        }

        _reopenPlay = _playing;
        if (_playing)
        {
            SetPlaying(false);
        }

        _reopening = true;
        LoadingText.Visibility = Visibility.Visible;
        Player.Close();
        Player.Source = null;
        OpenPlayer(_playPath);
    }

    private int _failuresOfFile;
    private bool _recoveryQueued;

    /// <summary>
    /// Der Windows-Player ist mitten im Clip ausgestiegen. Kommt bei manchen MOV vor, wenn man sie nach dem Ende
    /// nochmal abspielt (27.12.2026). An derselben Stelle weitermachen statt nur eine Meldung zu zeigen.
    /// </summary>
    private void RecoverPlayer(string message)
    {
        if (_closed || _clipReleased || _copying || _playerFailed)
        {
            return;
        }

        // Fällt der Player beim Neuöffnen nochmal aus, zählt weiter, was vor dem ersten Mal lief.
        if (!_reopening || _playing)
        {
            _reopenPlay = _playing;
        }

        _reopening = true;
        if (_playing)
        {
            SetPlaying(false);
        }

        LoadingText.Visibility = Visibility.Visible;
        Player.Close();
        Player.Source = null;
        switch (PlayerRecovery.Next(++_failuresOfFile, _copyTried))
        {
            case PlayerRecoveryStep.Reopen:
                OpenPlayer(_playPath);
                _ = ReopenWatchdogAsync(_failuresOfFile);
                break;
            case PlayerRecoveryStep.UseCopy:
                _failuresOfFile = 0;
                _ = OpenCopyAsync(message);
                break;
            default:
                ShowPlayerError(message);
                break;
        }
    }

    /// <summary>Öffnet der Player nach einem Ausfall gar nicht mehr (ohne Fehler), geht es mit dem nächsten Schritt weiter.</summary>
    private async Task ReopenWatchdogAsync(int failure)
    {
        await Task.Delay(TimeSpan.FromSeconds(6));
        if (_reopening && _failuresOfFile == failure)
        {
            RecoverPlayer(Tr("Der Clip ließ sich nicht wieder öffnen.", "The clip couldn't be reopened."));
        }
    }

    private bool _closed;

    /// <summary>Bricht das Auslesen von Ton und Filmstreifen ab, wenn der Clip gelöscht oder ersetzt wird (FFmpeg hält ihn sonst fest).</summary>
    private readonly CancellationTokenSource _loadCts = new();
    private bool _seekDragging;
    private bool _resumeAfterSeek;

    /// <summary>Der Clip, der gerade bearbeitet wird.</summary>
    public string ClipPath => _clip.Path;

    /// <summary>Neuer Pfad, wenn der Clip gerade ersetzt wurde (aus .mkv wird .mp4).</summary>
    public string? ReplacedBy { get; private set; }

    public ClipFile CurrentClip => _clip;

    /// <summary>Länge des Clips, sobald er geladen ist.</summary>
    public TimeSpan? Duration => _timeline?.Duration;

    /// <summary>Der Editor möchte geschlossen werden (Zurück-Knopf, Original ersetzt).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Vollbild an/aus wurde angefordert (das Hauptfenster macht das eigentliche Vollbild).</summary>
    public event EventHandler<bool>? FullscreenRequested;

    public bool IsFullscreen { get; private set; }

    /// <summary>Im Editor wurde der Stern umgeschaltet (für die Kacheln in der Bibliothek).</summary>
    public static event EventHandler<(string Path, bool Favorite)>? FavoriteChanged;

    private bool _isFavorite;

    private void ShowFavorite()
    {
        FavoriteIcon.Filled = _isFavorite;
        FavoriteIcon.Foreground = _isFavorite
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xC8, 0x3D))
            : TryFindResource("TextFillColorPrimaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White;
        FavoriteButton.ToolTip = _isFavorite ? Tr("Favorit entfernen", "Remove favorite") : Tr("Als Favorit markieren", "Mark as favorite");
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        _isFavorite = !_isFavorite;
        try
        {
            App.Db.SetFavorite(_clip.Path, _isFavorite);
        }
        catch (Exception ex)
        {
            Log.Error("Favorit konnte nicht gespeichert werden", ex);
        }

        ShowFavorite();
        FavoriteChanged?.Invoke(this, (_clip.Path, _isFavorite));
    }

    /// <summary>Nächster (+1) oder vorheriger (-1) Clip aus der Bibliothek wurde angefordert.</summary>
    public event EventHandler<int>? NeighborRequested;

    /// <summary>Beim Öffnen hier starten statt am Anfang des Schnitts (z. B. vom blauen Symbol eines anderen Clips).</summary>
    public TimeSpan? StartAt { get; set; }

    /// <summary>Sucht Clips, die während dieses Clips gespeichert wurden (setzt das Hauptfenster).</summary>
    public Func<ClipFile, TimeSpan, IReadOnlyList<SiblingClip>>? SiblingFinder { get; set; }

    /// <summary>Anderen Clip öffnen: Clip und die aktuelle Stelle in diesem Clip.</summary>
    public event EventHandler<(ClipFile Clip, TimeSpan Position)>? SiblingRequested;

    private IReadOnlyList<SiblingClip> _siblings = Array.Empty<SiblingClip>();

    private void TimelineView_SiblingClicked(object? sender, SiblingClip sibling)
    {
        if (_playing)
        {
            SetPlaying(false);
        }

        SiblingRequested?.Invoke(this, (sibling.Clip, Position));
    }

    /// <summary>Pfeil-Knöpfe nur anbieten, wenn es in die Richtung noch einen Clip gibt.</summary>
    public void SetNeighbors(bool hasPrevious, bool hasNext)
    {
        VideoPrevButton.IsEnabled = hasPrevious;
        VideoNextButton.IsEnabled = hasNext;
    }

    private void PrevClip_Click(object sender, RoutedEventArgs e) => NeighborRequested?.Invoke(this, -1);

    private void NextClip_Click(object sender, RoutedEventArgs e) => NeighborRequested?.Invoke(this, 1);

    /// <summary>Wird ausgelöst, wenn sich die gespeicherten Schnitte eines Clips ändern (für die Kacheln).</summary>
    public static event EventHandler<string>? EditsSaved;

    /// <summary>
    /// Aktuelle Stelle. Beim Abspielen mit Tonspuren gibt der Ton den Takt vor: der Windows-Player meldet
    /// nach einem Sprung eine Weile alte Positionen, und den Ton danach zurückzusetzen war hörbar
    /// (Stück doppelt). Ein Bild nachzuziehen fällt dagegen kaum auf.
    /// </summary>
    private TimeSpan Position => !_playing ? _pausedAt : _audio != null ? _audio.Position : Player.Position;

    /// <summary>
    /// Stelle im Pausenzustand. Wird selbst gemerkt, weil der Windows-Player nach dem Setzen der
    /// Position noch eine Weile die alte meldet; sonst ging es nach dem Ziehen an der falschen Stelle weiter.
    /// </summary>
    private TimeSpan _pausedAt;

    /// <summary>Ton kommt aus den einzelnen Spuren (sonst aus dem Windows-Player).</summary>
    private bool UsesTrackAudio => _audio != null;

    private async void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        LoadingText.Visibility = Visibility.Collapsed;
        if (_reopening)
        {
            // Player wurde neu geöffnet (Bildschirmwechsel oder Ausfall): nur die alte Stelle wiederherstellen.
            // Wer inzwischen gesprungen ist oder auf Play gedrückt hat, bleibt dort.
            _reopening = false;
            var at = _audio != null ? Position : _pausedAt;
            Seek(at);
            _pendingSeek = at;
            _ = LoadVideoEndAsync(App.LocateFfmpeg()?.Ffprobe);
            if (_reopenPlay || _playing)
            {
                SetPlaying(true);
            }

            return;
        }

        // Der Windows-Player hat den Clip zweimal geöffnet, während unten noch ffprobe läuft: einmal reicht.
        if (_opened)
        {
            return;
        }

        _opened = true;
        var ffmpeg = App.LocateFfmpeg();
        await LoadInfoAsync(ffmpeg);

        // Inzwischen schon beim nächsten Clip: hier nichts mehr starten (Timer, Ton, Plugins)
        if (_closed || _copying)
        {
            return;
        }

        // Die Länge vom Windows-Player nur zur Not: er rundet auf ganze Sekunden ab, dann fehlte das Ende (siehe ClipLength).
        if (ClipLength.Best(_info?.Duration, Player.NaturalDuration.HasTimeSpan ? Player.NaturalDuration.TimeSpan : null) is not { } duration)
        {
            ShowPlayerError(Tr("Die Länge des Clips konnte nicht ermittelt werden.", "The length of the clip couldn't be determined."));
            return;
        }

        _timeline = new EditTimeline(duration);
        var trackCount = _info?.AudioTracks.Count ?? 0;
        _timeline.InitTracks(trackCount, App.Settings.EnabledTracksFor(trackCount));
        try
        {
            if (App.Db.GetEdit(_clip.Path) is { } saved)
            {
                _timeline.Load(saved);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Schnitte für \"{_clip.Path}\" konnten nicht geladen werden", ex);
        }

        _timeline.Changed += Timeline_Changed;
        TimelineView.Timeline = _timeline;
        InitEffects();
        UpdateVideoFrame();
        SyncOverlays(rebuild: true);
        BuildLayerList();
        ResetZoomUi();
        UpdateTexts();
        // Ab dem Anfang des Schnitts abspielen. Haben die Spuren Ton, startet der Clip erst von selbst, wenn
        // der Ton geladen ist (vorher kurz „Lade Audio“); selbst starten geht trotzdem jederzeit.
        // Sonst direkt: erst abspielen, dann springen, ein Sprung direkt nach dem Öffnen geht beim
        // Windows-Player sonst manchmal verloren. Der Timer springt zur Not nochmal.
        _timer.Start();
        var startAt = StartAt is { } start && start >= TimeSpan.Zero && start < duration ? start : _timeline.In;
        StartAt = null;
        if (ffmpeg != null && trackCount > 0)
        {
            _autoStartPending = true;
            Seek(startAt);
            _pendingSeek = startAt;
            ShowAudioLoading(duration);
        }
        else
        {
            SetPlaying(true);
            Seek(startAt);
        }

        try
        {
            _siblings = SiblingFinder?.Invoke(_clip, duration) ?? Array.Empty<SiblingClip>();
            TimelineView.Siblings = _siblings;
        }
        catch (Exception ex)
        {
            Log.Error("Gleichzeitige Clips konnten nicht gesucht werden", ex);
        }

        _ = LoadVideoEndAsync(ffmpeg?.Ffprobe);
        _ = LoadFilmstripAsync(duration);
        BuildTrackRows();
        _ = LoadTrackAudioThenStartAsync();
    }

    /// <summary>Clip startet von selbst, sobald der Ton der Spuren da ist (außer man hat schon selbst gestartet).</summary>
    private bool _autoStartPending;
    private System.Windows.Threading.DispatcherTimer? _audioLoadingTimer;

    private async Task LoadTrackAudioThenStartAsync()
    {
        await LoadTrackAudioAsync();
        HideAudioLoading();
        if (_autoStartPending && !_closed && IsLoaded && _timeline != null)
        {
            _autoStartPending = false;
            SetPlaying(true);
            Seek(_pausedAt);
        }

        _autoStartPending = false;
    }

    /// <summary>„Lade Audio“-Balken zeigen; erscheint erst nach kurzer Zeit, damit er bei schon geladenen Spuren nicht aufblitzt.</summary>
    private void ShowAudioLoading(TimeSpan duration)
    {
        var count = _timeline?.Tracks.Count ?? 0;
        var shownAt = DateTime.UtcNow.AddMilliseconds(250);
        _audioLoadingTimer?.Stop();
        _audioLoadingTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _audioLoadingTimer.Tick += (_, _) =>
        {
            if (_closed)
            {
                HideAudioLoading();
                return;
            }

            if (DateTime.UtcNow < shownAt)
            {
                return;
            }

            var progress = App.AudioTracks.ProgressOf(_clip, count, duration);
            if (AudioLoadingPill.Visibility != Visibility.Visible)
            {
                AudioLoadingPill.Visibility = Visibility.Visible;
                Views.Motion.FadeIn(AudioLoadingPill, 8, 200);
            }

            // Balken gleitet weich zum neuen Stand (nie rückwärts)
            var target = Math.Max(AudioLoadingScale.ScaleX, progress);
            AudioLoadingScale.BeginAnimation(
                System.Windows.Media.ScaleTransform.ScaleXProperty,
                new System.Windows.Media.Animation.DoubleAnimation(target, TimeSpan.FromMilliseconds(140)));
            AudioLoadingPercent.Text = $"{Math.Round(target * 100):0} %";
        };
        _audioLoadingTimer.Start();
    }

    private void HideAudioLoading()
    {
        _audioLoadingTimer?.Stop();
        _audioLoadingTimer = null;
        if (AudioLoadingPill.Visibility == Visibility.Visible)
        {
            Views.Motion.FadeOut(AudioLoadingPill, 220);
        }
    }

    private void BuildTrackRows()
    {
        if (_timeline == null)
        {
            return;
        }

        var count = _timeline.Tracks.Count;
        _trackRows = Enumerable.Range(0, count)
            .Select(i => new TrackRowViewModel(_timeline, i, App.Settings.TrackName(i, _info?.AudioTracks.ElementAtOrDefault(i)?.Title, count), TrackColorOf(i)))
            .ToList();
        TrackHeaders.ItemsSource = _trackRows;
        CompactTrackList.ItemsSource = _trackRows;
        TimelineView.TrackColors = Enumerable.Range(0, count).Select(i => TrackColorOf(i)).ToList();
        _audioHint = count switch
        {
            0 => Tr("Dieser Clip hat keinen Ton.", "This clip has no audio."),
            1 => Tr("Tonspur", "Audio track"),
            _ => Tr("Tonspuren · Haken = im Export · In einer Spur ziehen zum Stummschalten oder Rausschneiden",
                "Audio tracks · checked = in the export · drag in a track to mute or cut out"),
        };
        TracksHint.Text = _audioHint;
        UpdateTracksHint();
    }

    /// <summary>Spuren als WAV holen, Wellenformen berechnen, Spuren-Vorschau starten.</summary>
    private async Task LoadTrackAudioAsync()
    {
        var ffmpeg = App.LocateFfmpeg();
        if (ffmpeg == null || _timeline == null)
        {
            return;
        }

        try
        {
            var timeline = _timeline;
            // Ohne Tonspuren läuft Stille mit: Sie gibt den Takt für Zeitlupe und Zeitraffer vor, sonst bliebe nur SpeedRatio
            var wavs = timeline.Tracks.Count == 0 ? [] : await App.AudioTracks.GetOrCreateAsync(ffmpeg.Ffmpeg, _clip, timeline.Tracks.Count, _loadCts.Token);
            if (wavs == null || !IsLoaded || _clipReleased)
            {
                return;
            }

            // Genug Spitzen-Werte, damit die Wellenform auch reingezoomt (Strg + Mausrad) noch fein ist.
            var buckets = (int)Math.Clamp(timeline.Duration.TotalSeconds * 400, 4000, 400_000);
            var sample = ClipPath == App.Sample.Path; // seine stummen Spuren haben gemalte Wellenformen
            var peaks = await Task.Run(() => wavs.Select((w, i) => (float[]?)((sample ? Core.Guide.SampleClip.SilentPeaks(i, buckets) : null) ?? Waveform.ReadPeaks(w, buckets))).ToList());
            if (!IsLoaded || _clipReleased)
            {
                return;
            }

            TimelineView.Peaks = peaks;
            var audio = TrackPlayer.TryCreate(wavs, timeline);
            if (audio == null)
            {
                return;
            }

            _audio = audio;
            ApplyPreviewVolume();
            _effects?.Attach(audio);

            // Ab jetzt kommt der Ton aus den Spuren, der Windows-Player bleibt stumm.
            Player.IsMuted = true;
            if (_playing)
            {
                _audio.Play(Player.Position);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Tonspuren-Vorschau für \"{_clip.Path}\" fehlgeschlagen", ex);
        }
    }

    private async Task LoadFilmstripAsync(TimeSpan duration)
    {
        var ffmpeg = App.LocateFfmpeg();
        if (ffmpeg == null)
        {
            return;
        }

        try
        {
            var path = await App.Filmstrips.GetOrCreateAsync(ffmpeg.Ffmpeg, _clip, duration, _loadCts.Token);
            if (path == null || !IsLoaded)
            {
                return;
            }

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            TimelineView.Filmstrip = image;
        }
        catch (OperationCanceledException) when (_loadCts.IsCancellationRequested)
        {
            // Clip wird gerade gelöscht oder ersetzt
        }
        catch (Exception ex)
        {
            Log.Error($"Filmstreifen für \"{_clip.Path}\" konnte nicht angezeigt werden", ex);
        }
    }

    private void Player_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        Log.Error($"Vorschau für \"{_clip.Path}\" kann nicht abgespielt werden", e.ErrorException);
        var message = e.ErrorException?.Message ?? Tr("Unbekannter Fehler", "Unknown error");
        if (_timeline == null && !_copyTried && !_closed && !_clipReleased)
        {
            // Format unbekannt (z.B. AV1): mit einer Kopie versuchen, bevor eine Meldung kommt.
            _opened = false;
            Player.Close();
            Player.Source = null;
            _ = OpenCopyAsync(message);
            return;
        }

        if (_timeline != null)
        {
            // Nicht mitten in der Meldung des Players schließen und neu öffnen. Manchmal meldet er denselben Ausfall zweimal.
            if (!_recoveryQueued)
            {
                _recoveryQueued = true;
                Dispatcher.BeginInvoke(() =>
                {
                    _recoveryQueued = false;
                    RecoverPlayer(message);
                });
            }

            return;
        }

        ShowPlayerError(message);
    }

    private async void ShowPlayerError(string message)
    {
        _playerFailed = true;
        _reopening = false;
        LoadingText.Text = Tr("Vorschau nicht möglich", "Preview not possible");
        var open = await Dialogs.ConfirmAsync(
            Tr("Vorschau nicht möglich", "Preview not possible"),
            Tr($"Der eingebaute Player kann diesen Clip nicht abspielen:\n{message}\n\nIm Standard-Player öffnen?",
                $"The built-in player can't play this clip:\n{message}\n\nOpen it in the default player?"),
            Tr("Öffnen", "Open"));
        if (open)
        {
            ShellFiles.OpenWithDefaultApp(_clip.Path);
        }
    }

    private void Player_MediaEnded(object sender, RoutedEventArgs e)
    {
        // Hier ist nur das Bild zu Ende. Geht der Ton länger, bleibt das letzte Bild stehen und der Ton läuft aus
        // (angehalten wird dann im Timer). Früher war der Clip hier schon vorbei.
        if (_playing && _audio != null)
        {
            _videoEnded = true;
            return;
        }

        StopAtEnd();
    }

    /// <summary>Das Bild ist am Ende, der Ton läuft noch. Gilt bis zum nächsten Sprung oder Start.</summary>
    private bool _videoEnded;

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (_timeline == null)
        {
            return;
        }

        // Beim Ziehen höchstens alle 25 ms wirklich springen, sonst kommt der Player nicht hinterher.
        if (_pendingSeek is { } pending)
        {
            _pendingSeek = null;
            SetPlayerPosition(pending);
        }

        if (_scrubbing)
        {
            return;
        }

        var pos = Position;
        KeepTempoStore(pos.TotalSeconds);
        if (_playing)
        {
            // Entfernte Teile und alles hinter dem Ende überspringen.
            if (PreviewCutsCheck.IsChecked == true)
            {
                var next = _timeline.NextPlayable(pos);
                if (next == null)
                {
                    StopAtEnd();
                    return;
                }

                if (next.Value - pos > TimeSpan.FromMilliseconds(40) && DateTime.UtcNow - _lastSeekAt > TimeSpan.FromMilliseconds(250))
                {
                    Seek(next.Value);
                    pos = next.Value;
                }
            }
            else if (pos >= _timeline.Duration)
            {
                StopAtEnd();
                return;
            }

            if (_audio != null)
            {
                _audio.ApplyTempo = TempoInPreview;
            }

            var tempoVideo = UpdateTempoVideo(pos);
            if (!tempoVideo)
            {
                ApplyVideoSpeed(pos);
            }

            // Bild am Ton ausrichten, wenn sie auseinanderlaufen (der Ton wird nie zurückgesetzt).
            // Nach einem Sprung braucht der Windows-Player etwas, bis seine Position wieder stimmt.
            if (_audio != null && !tempoVideo && !_videoEnded && !_reopening && DateTime.UtcNow - _lastAudioSync > TimeSpan.FromMilliseconds(400)
                && DateTime.UtcNow - _lastSeekAt > TimeSpan.FromMilliseconds(1500))
            {
                SyncVideoToAudio(pos);
                _lastAudioSync = DateTime.UtcNow;
            }
        }
        else
        {
            PrepareTempoVideo();
        }

        TimelineView.Position = pos;
        UpdatePositionText(pos);
        UpdateSeekSlider(pos);
        UpdateOverlayVisibility(pos);
    }

    /// <summary>
    /// Bild sanft an den Ton angleichen: kleine Abweichungen holt das Bild durch etwas schnelleres oder
    /// langsameres Abspielen auf. Gesprungen wird nur bei großer Abweichung, und dann immer seltener.
    /// Früher wurde bei jeder Abweichung gesprungen. Bei Clips mit wenigen Schlüsselbildern dauert so ein
    /// Sprung aber 1–2 s, danach hing das Bild wieder hinterher, und es ruckelte alle paar Sekunden.
    /// </summary>
    private void SyncVideoToAudio(TimeSpan pos)
    {
        var now = DateTime.UtcNow;
        var behind = (pos - Player.Position).TotalMilliseconds; // > 0: Bild hängt hinterher
        var abs = Math.Abs(behind);
        if (abs > 1500)
        {
            if (now >= _nextHardSync)
            {
                SetVideoSpeed(1);
                SetPlayerPosition(pos);
                _lastSeekAt = now;
                _nextHardSync = now + _hardSyncBackoff;
                _hardSyncBackoff = TimeSpan.FromTicks(Math.Min(_hardSyncBackoff.Ticks * 2, TimeSpan.FromSeconds(20).Ticks));
            }

            return;
        }

        if (abs > 120)
        {
            SetVideoSpeed(behind > 0 ? 1.12 : 0.9);
        }
        else if (abs < 40)
        {
            SetVideoSpeed(1);
            _hardSyncBackoff = HardSyncStart;
        }
    }

    private static readonly TimeSpan HardSyncStart = TimeSpan.FromSeconds(3);
    private TimeSpan _hardSyncBackoff = HardSyncStart;
    private DateTime _nextHardSync = DateTime.MinValue;

    // Faktor zum Angleichen ans Ton-Tempo (1 = passt), kommt zum Tempo der Stelle (Zeitlupe/Zeitraffer) dazu.
    private double _syncFactor = 1;

    private void SetVideoSpeed(double ratio)
    {
        _syncFactor = ratio;
        ApplyVideoSpeed(Position);
    }

    /// <summary>Tempo-Stellen werden nur mit "Schnitte in der Vorschau" abgespielt (wie rausgeschnittene Teile).</summary>
    private bool TempoInPreview => PreviewCutsCheck.IsChecked == true;

    /// <summary>Bild-Tempo = Tempo der Stelle × Angleichung an den Ton.</summary>
    private void ApplyVideoSpeed(TimeSpan pos)
    {
        // Zeitlupe und Zeitraffer zeigt sonst TempoVideo: jedes Umstellen kann das Bild sekundenlang anhalten.
        var tempo = _playing && _timeline != null && TempoInPreview && !UsesTempoVideo ? _timeline.SpeedAt(pos) : 1;
        var ratio = Math.Round(tempo * _syncFactor, 3);

        // Jedes Umstellen kostet den Windows-Player einen kleinen Hänger: im Übergang nur in Stufen von
        // ein paar Prozent nachstellen, genau 1 und das Endtempo aber immer genau treffen.
        var current = Player.SpeedRatio;
        var exact = Math.Abs(ratio - 1) < 0.001 || Math.Abs(ratio - tempo) < 0.001;
        if (Math.Abs(current - ratio) > 0.001 && (exact || Math.Abs(current - ratio) / ratio > 0.06))
        {
            Player.SpeedRatio = ratio;
        }
    }

    private void StopAtEnd()
    {
        SetPlaying(false);
        if (_timeline != null)
        {
            Seek(PreviewCutsCheck.IsChecked == true ? _timeline.Out : _timeline.Duration);
        }
    }

    private void SetPlaying(bool playing)
    {
        if (!playing && _playing)
        {
            _audio?.Stop();
            _pausedAt = Position;
            _playing = false;
            StopTempoVideo(hide: false);
        }

        if (playing)
        {
            EndArea();
        }

        var resumeAt = _pausedAt;
        _playing = playing;
        _videoEnded = false;
        if (playing)
        {
            StopDiscordSound();
            StopVoiceListening(); // startet „Anhören“ den Clip selbst, läuft es hier noch nicht
            // Beim Abspielen das Ergebnis zeigen, nicht den Rahmen zum Bearbeiten.
            StopZoomEditing();
        }

        if (playing)
        {
            Player.IsMuted = UsesTrackAudio;
            Player.Play();
            if (_audio != null)
            {
                _audio.ApplyTempo = TempoInPreview;
            }

            _audio?.Play(resumeAt);
            ApplyVideoSpeed(resumeAt);
            // Der Windows-Player braucht nach dem Start oder einem Sprung etwas, bis seine Position
            // wieder läuft. So lange nicht nachziehen, sonst springt der Ton zurück und man hört Stellen doppelt.
            _lastAudioSync = DateTime.UtcNow;
            _lastSeekAt = DateTime.UtcNow;
        }
        else
        {
            Player.Pause();
            SetVideoSpeed(1);
            Player.IsMuted = true;
            if (_audio != null)
            {
                // Bild genau dort anhalten, wo der Ton aufgehört hat.
                SetPlayerPosition(_pausedAt);
            }

            UpdatePositionText(_pausedAt);
        }

        PlayButton.Icon = new SymbolIcon { Symbol = playing ? SymbolRegular.Pause24 : SymbolRegular.Play24, Filled = true };
    }

    private void TogglePlay()
    {
        if (_timeline == null)
        {
            return;
        }

        // Selbst gestartet oder angehalten: nicht mehr von selbst starten, wenn der Ton fertig ist.
        _autoStartPending = false;
        _reopenPlay = false;

        if (!_playing && PreviewCutsCheck.IsChecked == true)
        {
            // Vor dem Anfang oder in einem entfernten Teil: zum nächsten behaltenen Teil springen.
            // Am Ende angekommen: von vorne (ab dem Anfang des Schnitts) starten.
            var next = _timeline.NextPlayable(Position);
            Seek(next ?? _timeline.In);
        }

        SetPlaying(!_playing);
    }

    /// <summary>Springt mit dem Bild, aber nie hinter das letzte (siehe <see cref="ClipLength.PlayerPosition"/>).</summary>
    private void SetPlayerPosition(TimeSpan t) => Player.Position = ClipLength.PlayerPosition(t, _videoEnd, _fps);

    private TimeSpan? _videoEnd;

    /// <summary>
    /// Die Bibliothek merkt sich nicht, wo das Bild aufhört: hier nebenbei nachlesen, ohne das Öffnen aufzuhalten.
    /// Es zählt die Datei, die der Player zeigt (bei WebM die Kopie, <see cref="PlayableCopies"/>).
    /// </summary>
    private async Task LoadVideoEndAsync(string? ffprobe)
    {
        _videoEnd = _playPath == _clip.Path ? _info?.VideoEnd : null;
        if (_videoEnd != null || ffprobe == null)
        {
            return;
        }

        try
        {
            _videoEnd = (await new MediaInfoReader(App.ProcessRunner).ReadAsync(ffprobe, _playPath))?.VideoEnd;
        }
        catch (Exception ex)
        {
            Log.Error($"Ende des Bildes für \"{_clip.Path}\" konnte nicht gelesen werden", ex);
        }
    }

    private void Seek(TimeSpan t)
    {
        if (_timeline == null)
        {
            return;
        }

        t = t < TimeSpan.Zero ? TimeSpan.Zero : t > _timeline.Duration ? _timeline.Duration : t;
        _lastSeekAt = DateTime.UtcNow;
        _pausedAt = t;
        SeekTempoVideo(t);
        _hardSyncBackoff = HardSyncStart;
        _nextHardSync = DateTime.MinValue;
        SetVideoSpeed(1);
        SetPlayerPosition(t);
        if (_videoEnded)
        {
            _videoEnded = false;
            if (_playing)
            {
                Player.Play();
            }
        }

        TimelineView.Position = t;
        UpdatePositionText(t);
        UpdateOverlayVisibility(t);
        if (_playing && _audio != null)
        {
            _audio.Play(t);
            _lastAudioSync = DateTime.UtcNow;
        }
    }

    /// <summary>Springen beim Ziehen auf der Zeitleiste: Anzeige sofort, Player gebremst (siehe Timer).</summary>
    private void ScrubTo(TimeSpan t)
    {
        if (_timeline == null)
        {
            return;
        }

        t = t < TimeSpan.Zero ? TimeSpan.Zero : t > _timeline.Duration ? _timeline.Duration : t;
        _pendingSeek = t;
        _pausedAt = t;
        SeekTempoVideo(t);
        _lastSeekAt = DateTime.UtcNow;
        TimelineView.Position = t;
        UpdatePositionText(t);
        UpdateOverlayVisibility(t);
    }

    private void Step(TimeSpan delta) => Seek(Position + delta);

    /// <summary>Einzelbild vor/zurück. Hält das Video an, damit man genau ein Bild sieht.</summary>
    private void StepFrame(int direction)
    {
        if (_timeline == null)
        {
            return;
        }

        if (_playing)
        {
            SetPlaying(false);
        }

        Seek(FrameStep.Next(Position, _fps, direction, _timeline.Duration));
    }

    private void FrameBack_Click(object sender, RoutedEventArgs e) => StepFrame(-1);

    private void FrameForward_Click(object sender, RoutedEventArgs e) => StepFrame(1);

    private void Timeline_ScrubbingChanged(object? sender, bool scrubbing)
    {
        _scrubbing = scrubbing;
        if (scrubbing)
        {
            _resumeAfterScrub = _playing;
            if (_playing)
            {
                SetPlaying(false);
            }
        }
        else
        {
            // Letzte Position sicher übernehmen, bevor es weitergeht.
            if (_pendingSeek is { } pending)
            {
                _pendingSeek = null;
                SetPlayerPosition(pending);
            }

            if (_resumeAfterScrub)
            {
                SetPlaying(true);
            }
        }
    }

    private void Timeline_Changed(object? sender, EventArgs e)
    {
        foreach (var row in _trackRows)
        {
            row.SyncFromTimeline();
        }

        UpdateTexts();
        SyncOverlays();
        BuildLayerList();
        OnZoomsChanged();
        OnEffectsChanged();
        OnGifTimelineChanged();
        OnDiscordSoundTimelineChanged();
        OnVoiceTimelineChanged();

        // Speichern gebündelt (beim Ziehen kommen viele Änderungen pro Sekunde).
        _editsDirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Noch nicht gespeicherte Änderungen jetzt speichern.</summary>
    private void FlushEdits()
    {
        _saveTimer.Stop();
        if (_editsDirty)
        {
            _editsDirty = false;
            SaveEdits();
        }
    }

    private void SaveEdits()
    {
        if (_timeline == null)
        {
            return;
        }

        try
        {
            App.Db.SaveEdit(_clip.Path, _timeline.IsEdited ? _timeline.ToState() : null);
            EditsSaved?.Invoke(this, _clip.Path);
        }
        catch (Exception ex)
        {
            Log.Error($"Schnitte für \"{_clip.Path}\" konnten nicht gespeichert werden", ex);
        }
    }

    private void UpdateTexts()
    {
        if (_timeline == null)
        {
            return;
        }

        UndoButton.IsEnabled = _timeline.CanUndo;
        var removed = _timeline.Segments.Count(s => s.Removed);
        ResultText.Text = _timeline.IsEdited
            ? Tr($"Ergebnis: {TimeText.Format(_timeline.OutputDuration)} von {TimeText.Format(_timeline.Duration)}",
                $"Result: {TimeText.Format(_timeline.OutputDuration)} of {TimeText.Format(_timeline.Duration)}")
              + (removed > 0 ? Tr($" · {removed} {(removed == 1 ? "Stelle" : "Stellen")} rausgeschnitten",
                  $" · {removed} {(removed == 1 ? "section" : "sections")} cut out") : string.Empty)
            : Tr("Noch nichts geschnitten", "Nothing cut yet");
        UpdatePositionText(Position);
    }

    private void UpdatePositionText(TimeSpan pos)
    {
        if (_timeline != null)
        {
            // Angehalten: Bildnummer dazu, damit man beim Einzelbild-Schritt sieht, dass sich was tut
            var frame = _playing ? string.Empty : Tr($"   Bild {FrameStep.Index(pos, _fps) + 1}", $"   Frame {FrameStep.Index(pos, _fps) + 1}");
            PositionText.Text = $"{TimeText.Format(pos)} / {TimeText.Format(_timeline.Duration)}{frame}";
        }
    }

    /// <summary>Tastenkürzel. Kommt vom Hauptfenster, solange der Editor angezeigt wird.</summary>
    public void HandleKey(KeyEventArgs e)
    {
        if (_areaMode && e.Key == Key.Escape)
        {
            EndArea();
            e.Handled = true;
            return;
        }

        if (HandleVoiceKey(e))
        {
            return;
        }

        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase)
        {
            return;
        }

        if (e.Key == Key.Escape && IsFullscreen)
        {
            SetFullscreen(false);
            e.Handled = true;
            return;
        }

        // Strg+Pfeil: Clip wechseln (Pfeil allein springt im Clip)
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Left or Key.Right)
        {
            NeighborRequested?.Invoke(this, e.Key == Key.Right ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None)
        {
            SetFullscreen(!IsFullscreen);
            e.Handled = true;
            return;
        }

        if (_timeline == null)
        {
            return;
        }

        if (e.Key == Key.Escape && TimelineView.CutMode)
        {
            TimelineView.CutMode = false;
            e.Handled = true;
            return;
        }

        if (HandleZoomKey(e) || HandleOverlayKey(e))
        {
            e.Handled = true;
            return;
        }

        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Space:
            case Key.K:
                TogglePlay();
                break;
            case Key.Left:
                Step(TimeSpan.FromSeconds(shift ? -5 : -1));
                break;
            case Key.Right:
                Step(TimeSpan.FromSeconds(shift ? 5 : 1));
                break;
            case Key.OemComma:
                StepFrame(-1);
                break;
            case Key.OemPeriod:
                StepFrame(1);
                break;
            case Key.Home:
                Seek(_timeline.In);
                break;
            case Key.End:
                Seek(_timeline.Out);
                break;
            case Key.I:
                _timeline.SetIn(Position);
                break;
            case Key.O:
                _timeline.SetOut(Position);
                break;
            case Key.S when !ctrl && !IsFullscreen:
                if (!e.IsRepeat)
                {
                    TimelineView.CutMode = !TimelineView.CutMode;
                }

                break;
            case Key.Delete:
            case Key.Back:
                _timeline.ToggleRemovedAt(Position);
                break;
            case Key.Z when ctrl:
                _timeline.Undo();
                break;
            case Key.C when ctrl && e.IsRepeat:
                break; // gedrückt gehalten: ein Bild reicht
            case Key.C when ctrl && shift:
                StartArea();
                break;
            case Key.C when ctrl:
                _ = _gifOpen && !IsFullscreen && GifPanel.Step == GifStep.Done ? CopyGifAsync() : TakeStillAsync(save: false);
                break;
            case Key.Escape when _stillShown:
                HideStillCard();
                break;
            case Key.Escape when _discordSoundOpen && !IsFullscreen:
                CloseDiscordSound();
                break;
            case Key.Escape when GifBusy:
                _gifCts?.Cancel();
                break;
            case Key.Escape when _gifOpen:
                CloseGif();
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private void Video_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Klick neben ein Objekt: erst Auswahl bzw. Werkzeug-Menü schließen, nicht gleich abspielen.
        if (_penMode)
        {
            return;
        }

        if (_toolsOpen || _selectedOverlay != null)
        {
            CloseTools();
            SelectOverlay(null);
            return;
        }

        if (e.ClickCount == 2)
        {
            // Doppelklick: Vollbild. Der erste Klick hat schon Play/Pause umgeschaltet, das zurücknehmen.
            TogglePlay();
            SetFullscreen(!IsFullscreen);
            return;
        }

        TogglePlay();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => Close();

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!IsFullscreen);

    /// <summary>Vollbild: nur Video + Abspielleiste mit Spul-Leiste, Rest ausgeblendet.</summary>
    public void SetFullscreen(bool on)
    {
        if (IsFullscreen == on)
        {
            return;
        }

        EndArea();
        IsFullscreen = on;
        var editing = on ? Visibility.Collapsed : Visibility.Visible;
        if (on)
        {
            EndPenMode();
            CloseTools();
            SelectOverlay(null);
            TimelineView.CutMode = false;
        }

        OverlayTools.Visibility = Features.Overlays ? editing : Visibility.Collapsed;
        HeaderBar.Visibility = editing;
        TracksArea.Visibility = editing;
        ToolsBar.Visibility = editing;
        BottomBar.Visibility = editing;
        PreviewCutsCheck.Visibility = editing;
        SeekSlider.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        VideoBorder.Margin = on ? new Thickness(0) : new Thickness(16, 4, 16, 8);
        VideoBorder.CornerRadius = new CornerRadius(on ? 0 : 8);
        FullscreenButton.Icon = new SymbolIcon { Symbol = on ? SymbolRegular.FullScreenMinimize24 : SymbolRegular.FullScreenMaximize24 };
        UpdateSeekSlider(Position);
        GifButton.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        UpdateGifVisibility();
        UpdateDiscordSoundVisibility();
        UpdateVoiceVisibility();
        PositionStillCard();
        FullscreenRequested?.Invoke(this, on);
    }

    /// <summary>Haken in der Abspielleiste: kürzerer Text, wenn neben den Knöpfen nicht genug Platz ist (Hinweis zeigt ihn ganz).</summary>
    private void TransportRight_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var free = TransportRight.ActualWidth - TransportButtons.ActualWidth;
        foreach (var text in new[] { Tr("Schnitte in der Vorschau überspringen", "Skip cuts in the preview"), Tr("Schnitte überspringen", "Skip cuts"), "" })
        {
            PreviewCutsCheck.Content = text;
            PreviewCutsCheck.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (PreviewCutsCheck.DesiredSize.Width <= free)
            {
                break;
            }
        }
    }

    private void UpdateSeekSlider(TimeSpan pos)
    {
        if (!IsFullscreen || _seekDragging || _timeline == null)
        {
            return;
        }

        // Schnitte jedes Mal mitgeben: die Leiste ist klein, und so stimmt sie auch nach Änderungen
        SeekSlider.SetCuts(_timeline.Duration, _timeline.In, _timeline.Out, _timeline.Segments);
        SeekSlider.Position = pos;
    }

    // Spul-Leiste im Vollbild: klicken springt dorthin, gedrückt halten und ziehen spult mit.
    private void SeekSlider_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_timeline == null)
        {
            return;
        }

        _seekDragging = true;
        _resumeAfterSeek = _playing;
        SetPlaying(false);
        SeekSlider.CaptureMouse();
        ScrubTo(SeekValueAt(e.GetPosition(SeekSlider).X));
        e.Handled = true;
    }

    private void SeekSlider_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_seekDragging)
        {
            return;
        }

        ScrubTo(SeekValueAt(e.GetPosition(SeekSlider).X));
        e.Handled = true;
    }

    private void SeekSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seekDragging)
        {
            return;
        }

        _seekDragging = false;
        SeekSlider.ReleaseMouseCapture();
        var t = SeekValueAt(e.GetPosition(SeekSlider).X);
        _pendingSeek = null;
        Seek(t);
        if (_resumeAfterSeek)
        {
            SetPlaying(true);
        }

        e.Handled = true;
    }

    private TimeSpan SeekValueAt(double x)
    {
        var width = Math.Max(1, SeekSlider.ActualWidth);
        var fraction = Math.Clamp(x / width, 0, 1);
        var t = TimeSpan.FromSeconds(fraction * (_timeline?.Duration.TotalSeconds ?? 0));
        SeekSlider.Position = t;
        return t;
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        ApplyPreviewVolume();

        // Gilt für alle Clips; gespeichert wird beim Schließen des Editors.
        if (IsLoaded)
        {
            App.Settings.PreviewVolume = e.NewValue;
        }
    }

    private void SetIn_Click(object sender, RoutedEventArgs e) => _timeline?.SetIn(Position);

    private void SetOut_Click(object sender, RoutedEventArgs e) => _timeline?.SetOut(Position);

    private void OnLinksChanged(object? sender, EventArgs e) => ShowLink();

    /// <summary>Link-Symbol neben dem Namen, wenn der Clip online ist.</summary>
    private void ShowLink() =>
        LinkButton.Visibility = SharedLinks.For(_clip.Path) != null ? Visibility.Visible : Visibility.Collapsed;

    private async void Link_Click(object sender, RoutedEventArgs e)
    {
        if (SharedLinks.For(_clip.Path) is not { } link)
        {
            ShowLink(); // gerade abgelaufen
            return;
        }

        LinkButton.Tag = SharedLinks.CopyWithText(link);
        await Task.Delay(TimeSpan.FromSeconds(2));
        LinkButton.Tag = SharedLinks.CopyText;
    }

    private void Cut_Click(object sender, RoutedEventArgs e) => TimelineView.CutMode = !TimelineView.CutMode;

    private void Undo_Click(object sender, RoutedEventArgs e) => _timeline?.Undo();

    private void Reset_Click(object sender, RoutedEventArgs e) => _timeline?.Reset();

    private void Export_Click(object sender, RoutedEventArgs e) => OpenExport(saveMode: false);

    /// <summary>Menü nach dem Aufziehen eines Bereichs in einer Spur.</summary>
    private void ShowRangeMenu(int track, TimeSpan start, TimeSpan end)
    {
        if (track < 0)
        {
            return;
        }

        var name = track < _trackRows.Count ? _trackRows[track].Name : Tr($"Spur {track + 1}", $"Track {track + 1}");
        var length = TimeText.Format(end - start);
        ShowMenu(
            (Tr($"Lautstärke in \"{name}\" ändern …", $"Change volume in \"{name}\" …"), Wpf.Ui.Controls.SymbolRegular.Speaker224, () => _ = NewVolumeAsync(track, name, start, end)),
            App.Settings.VstPlugins
                ? (Tr($"Plugin nur hier in \"{name}\" …", $"Plugin only here in \"{name}\" …"), Wpf.Ui.Controls.SymbolRegular.PlugConnected24, () => NewEffectRange(track, start, end))
                : default,
            (Tr($"Aus dem ganzen Clip rausschneiden ({length})", $"Cut out of the whole clip ({length})"), Wpf.Ui.Controls.SymbolRegular.Cut24, () => _timeline?.RemoveRange(start, end)),
            SpeedMenuItem(start, end),
            DiscordSoundMenuItem(track, start, end),
            (Tr("Ab hier abspielen", "Play from here"), Wpf.Ui.Controls.SymbolRegular.Play24, () =>
            {
                Seek(start);
                SetPlaying(true);
            }));
    }

    /// <summary>Neue Stelle mit geänderter Lautstärke: Fenster mit dB und Übergängen.</summary>
    private async Task NewVolumeAsync(int track, string name, TimeSpan start, TimeSpan end)
    {
        var (choice, db, fadeIn, fadeOut) = await VolumeDialog.ShowAsync(Tr($"Lautstärke ändern – {name} ({TimeText.Format(end - start)})",
            $"Change volume – {name} ({TimeText.Format(end - start)})"), null);
        if (choice == VolumeChoice.Apply)
        {
            _timeline?.DuckTrackRange(track, start, end, db, fadeIn, fadeOut);
        }
        else if (choice == VolumeChoice.Mute)
        {
            _timeline?.MuteTrackRange(track, start, end);
        }
    }

    /// <summary>Stumme Stelle im Lautstärke-Fenster bearbeiten (Haken „Ganz stumm“ ist gesetzt).</summary>
    private async Task EditMutedAsync(int track, TimeSpan time)
    {
        if (_timeline is not { } timeline || track < 0 || track >= timeline.Tracks.Count
            || timeline.MutedRangeIndexAt(track, time) is not (var index and >= 0))
        {
            return;
        }

        var range = timeline.Tracks[track].Muted[index];
        var name = track < _trackRows.Count ? _trackRows[track].Name : Tr($"Spur {track + 1}", $"Track {track + 1}");
        var (choice, db, fadeIn, fadeOut) = await VolumeDialog.ShowAsync(Tr($"Lautstärke ändern – {name}", $"Change volume – {name}"), null, muted: true);
        if (choice == VolumeChoice.Apply)
        {
            // Statt stumm: leiser/lauter mit Übergängen
            _timeline?.UnmuteTrackAt(track, time);
            _timeline?.DuckTrackRange(track, range.Start, range.End, db, fadeIn, fadeOut);
        }
        else if (choice == VolumeChoice.Reset)
        {
            _timeline?.UnmuteTrackAt(track, time);
        }
    }

    /// <summary>Klick auf eine Stelle mit geänderter Lautstärke: Werte ändern oder wieder normal.</summary>
    private async Task EditVolumeAsync(int track, TimeSpan time)
    {
        if (_timeline?.DuckAt(track, time) is not { } duck)
        {
            return;
        }

        var name = track < _trackRows.Count ? _trackRows[track].Name : Tr($"Spur {track + 1}", $"Track {track + 1}");
        var (choice, db, fadeIn, fadeOut) = await VolumeDialog.ShowAsync(Tr($"Lautstärke ändern – {name}", $"Change volume – {name}"), duck);
        if (choice == VolumeChoice.Apply)
        {
            _timeline?.SetDuckAt(track, time, db, fadeIn, fadeOut);
        }
        else if (choice == VolumeChoice.Reset)
        {
            _timeline?.RemoveDuckAt(track, time);
        }
        else if (choice == VolumeChoice.Mute)
        {
            _timeline?.RemoveDuckAt(track, time);
            _timeline?.MuteTrackRange(track, duck.Range.Start, duck.Range.End);
        }
    }

    private static System.Windows.Media.Color TrackColorOf(int index) =>
        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(App.Settings.TrackColor(index));

    private System.Windows.Controls.ContextMenu? _openMenu;

    /// <summary>Menü an der Maus über der Zeitleiste.</summary>
    private void ShowMenu(params (string Text, Wpf.Ui.Controls.SymbolRegular Icon, Action Action)[] items) =>
        BuildMenu(TimelineView, items).IsOpen = true;

    /// <summary>Menü an der Maus über <paramref name="target"/>, noch zu. Das GIF-Symbol wird zum Schriftzug wie auf dem Knopf.</summary>
    private System.Windows.Controls.ContextMenu BuildMenu(UIElement target, params (string Text, Wpf.Ui.Controls.SymbolRegular Icon, Action Action)[] items)
    {
        var menu = new System.Windows.Controls.ContextMenu
        {
            PlacementTarget = target,
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
        };
        var gif = items.Any(i => i.Icon == Wpf.Ui.Controls.SymbolRegular.Gif24);
        foreach (var (text, icon, action) in items)
        {
            if (text == null)
            {
                continue; // ausgeblendeter Eintrag
            }

            FrameworkElement symbol = icon == Wpf.Ui.Controls.SymbolRegular.Gif24
                ? new System.Windows.Controls.ContentControl { Style = (Style)FindResource("GifBadge") }
                : new Wpf.Ui.Controls.SymbolIcon { Symbol = icon, FontSize = 16 };
            if (gif)
            {
                symbol.Width = 27; // so breit wie der Schriftzug, damit die Texte untereinander stehen
            }

            var item = new System.Windows.Controls.MenuItem { Header = text, Icon = symbol };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        // Nur das zuletzt geöffnete Menü darf die Auswahl wegnehmen (ein altes schließt sich evtl. später).
        _openMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openMenu, menu))
            {
                _openMenu = null;
                TimelineView.ClearSelection();
            }
        };
        return menu;
    }

    // Vor dem Klicken/Ziehen am Regler einen Rückgängig-Schritt merken.
    private void TrackVolume_MouseDown(object sender, MouseButtonEventArgs e) =>
        _timeline?.BeginTrackVolumeChange();

    private async void TrackName_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Nicht in der Tour: Der Name gilt für alle Clips
        if (e.ClickCount != 2 || ClipPath == App.Sample.Path || (sender as FrameworkElement)?.DataContext is not TrackRowViewModel row)
        {
            return;
        }

        e.Handled = true;
        var name = await Dialogs.PromptAsync(
            Tr("Spur umbenennen", "Rename track"),
            Tr($"Name für Spur {row.Index + 1} (gilt für alle Clips):", $"Name for track {row.Index + 1} (applies to all clips):"),
            row.Name,
            Tr("Speichern", "Save"));
        if (name == null)
        {
            return;
        }

        name = name.Trim();
        if (name.Length == 0)
        {
            App.Settings.TrackNames.Remove(row.Index);
        }
        else
        {
            App.Settings.TrackNames[row.Index] = name;
        }

        App.SaveSettings();
        row.Name = App.Settings.TrackName(row.Index, _info?.AudioTracks.ElementAtOrDefault(row.Index)?.Title, _trackRows.Count);
    }

    /// <summary>Clip löschen: nachfragen, Datei freigeben, in den Papierkorb, zurück zur Bibliothek.</summary>
    private async void DeleteClip_Click(object sender, RoutedEventArgs e)
    {
        SetPlaying(false);
        var ok = await Dialogs.ConfirmAsync(
            Tr("Clip löschen?", "Delete clip?"),
            Tr($"\"{ClipTitle.Text}\" wird in den Papierkorb verschoben. Von dort kannst du ihn wiederherstellen.",
                $"\"{ClipTitle.Text}\" will be moved to the Recycle Bin. You can restore it from there."),
            Tr("Löschen", "Delete"));
        if (!ok || _closed)
        {
            Focus();
            return;
        }

        // Gelöschter Clip: keine Schnitte mehr nachspeichern.
        _saveTimer.Stop();
        _editsDirty = false;

        // Player und Tonspuren lassen die Datei los, sonst kann Windows sie nicht verschieben.
        StopSnapshots();
        _timer.Stop();
        StopTempoVideo(hide: true);
        DropTempoStore();
        _audioLoadingTimer?.Stop();
        _audio?.Dispose();
        _audio = null;
        Player.Stop();
        Player.Close();
        Player.Source = null;

        IsEnabled = false;
        try
        {
            await ShellFiles.MoveToRecycleBinWithRetryAsync(_clip.Path);
            App.Db.RemovePath(_clip.Path);
        }
        catch (ShellFiles.RecycleCanceledException)
        {
            // Windows hätte endgültig gelöscht und das wurde abgelehnt: zurück zur Bibliothek, der Clip ist noch da.
            Close();
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"\"{_clip.Path}\" konnte nicht gelöscht werden", ex);
            await Dialogs.ErrorAsync(ex.Message);
            Close();
            return;
        }

        // Währenddessen schon zurück zur Bibliothek gegangen
        if (_closed)
        {
            return;
        }

        // Das Hauptfenster öffnet den nächsten Clip (oder die Bibliothek, wenn es keinen mehr gibt).
        if (ClipDeleted != null)
        {
            ClipDeleted.Invoke(this, _clip.Path);
        }
        else
        {
            Close();
        }
    }

    /// <summary>Der Clip wurde im Editor gelöscht (Pfad der gelöschten Datei).</summary>
    public event EventHandler<string>? ClipDeleted;

    private void Save_Click(object sender, RoutedEventArgs e) => OpenExport(saveMode: true);

    private async void QuickSave_Click(object sender, RoutedEventArgs e)
    {
        if (_timeline == null)
        {
            return;
        }

        if (!_timeline.IsEdited)
        {
            await Dialogs.ErrorAsync(Tr("Der Clip ist noch nicht geschnitten, es gibt nichts zu speichern.",
                "The clip hasn't been cut yet, there's nothing to save."));
            return;
        }

        OpenExport(saveMode: true, quickReplace: true);
    }

    private void OpenExport(bool saveMode, bool quickReplace = false)
    {
        if (_timeline == null)
        {
            return;
        }

        SetPlaying(false);
        FlushEdits();
        var dialog = new ExportWindow(_clip, _info, _timeline, ExportWay.Local, this, saveMode, quickReplace)
        {
            Owner = Window.GetWindow(this),
        };
        dialog.ShowDialog();
        if (dialog.OriginalReplaced)
        {
            ReplacedBy = dialog.ReplacedBy;
            Close();
        }
        else
        {
            Focus();
        }
    }

    /// <summary>
    /// Gibt die Datei frei (zum Ersetzen des Originals). Danach ist der Editor nicht mehr nutzbar;
    /// er wird nach dem Export-Dialog geschlossen.
    /// </summary>
    public void ReleaseClip()
    {
        CaptureEffectStates();
        FlushEdits();
        DisposeEffects();
        WatchMonitor(false);
        StopSnapshots();
        _timer.Stop();
        StopTempoVideo(hide: true);
        DropTempoStore();
        _timeline!.Changed -= Timeline_Changed;
        _audio?.Dispose();
        _audio = null;
        Player.Stop();
        Player.Close();
        Player.Source = null;
    }

    /// <summary>Kacheln aktualisieren, nachdem sich gespeicherte Schnitte geändert haben.</summary>
    public static void NotifyEditsChanged(string path) => EditsSaved?.Invoke(null, path);

    /// <summary>Editor beenden: Wiedergabe stoppen, Datei freigeben, Hauptfenster zeigt wieder die Bibliothek.</summary>
    public void Close()
    {
        if (_closed)
        {
            return;
        }

        // Vorschau-Lautstärke merken (für den nächsten Clip und Neustart).
        try
        {
            App.SaveSettings();
        }
        catch (Exception ex)
        {
            Log.Error("Einstellungen konnten nicht gespeichert werden", ex);
        }

        CaptureEffectStates();
        FlushEdits();
        DisposeEffects();
        _closed = true;
        _clipReleased = true;
        if (_copying)
        {
            _loadCts.Cancel();
        }

        _zoomTrackCts?.Cancel();
        _stillTimer.Stop();
        _stillCts?.Cancel();
        _gifCts?.Cancel();
        ForgetDiscordSound();
        EndVoice();
        WatchMonitor(false);
        SetFullscreen(false);
        if (_timeline != null)
        {
            _timeline.Changed -= Timeline_Changed;
        }

        _timer.Stop();
        StopTempoVideo(hide: true);
        DropTempoStore();
        _audioLoadingTimer?.Stop();
        // Ton im Hintergrund beenden: das Anhalten der Soundkarte dauert kurz und ließ den Wechsel zur Bibliothek ruckeln.
        var audio = _audio;
        _audio = null;
        if (audio != null)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    audio.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Error("Ton-Vorschau konnte nicht beendet werden", ex);
                }
            });
        }

        Player.Stop();
        Player.Close();
        Player.Source = null;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
