using System.Windows;
using Wc = System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClipManager.Core.Library;
using ClipManager.Core.Media;
using ClipManager.Core.Obs;
using ClipManager.Core.Storage;
using ClipManager.Core.Updates;
using ClipManager.Editor;
using ClipManager.Views;
using Wpf.Ui.Controls;

namespace ClipManager;

public partial class MainWindow : FluentWindow
{
    private readonly LibraryView _library = new();
    private readonly SettingsView _settings = new();
    private ReleaseInfo? _pendingUpdate;
    private bool _installing;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {AppUpdater.CurrentVersionText}";
        _library.SettingsRequested += (_, _) => ShowSettings();
        _library.RecordingRequested += (_, _) =>
        {
            _settings.SelectRecording();
            ShowSettings();
            Dispatcher.BeginInvoke(_settings.StartRecording, System.Windows.Threading.DispatcherPriority.Background);
        };
        _settings.MarkAllSeenRequested += (_, _) => _library.MarkAllSeen();
        FirstLoad = App.Settings.WelcomePending == true ? Task.CompletedTask : ShowLibrary();
        ApplySavedBounds();
        ApplyTheme();
        if (App.Settings.WelcomePending == true)
        {
            ShowWelcome();
        }

        Loaded += async (_, _) =>
        {
            await ShowWhatsNewAsync();
            ShowUpdate(await AppUpdater.CheckAsync());
            WatchKombi();
        };
        _kombiTimer.Tick += async (_, _) => await KombiTickAsync();
        AppUpdater.BetaStatusChanged += (_, _) => Dispatcher.BeginInvoke(new Action(WatchKombi));
        Loaded += (_, _) => RefreshDisk();
        _diskTimer.Tick += (_, _) => RefreshDisk();
        _diskTimer.Start();
        Loaded += (_, _) => RefreshGameAudio();
        _gameAudioTimer.Tick += (_, _) => RefreshGameAudio();
        _gameAudioTimer.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        try
        {
            // Clippy ist nie ein Vollbild-Spiel: Taskleiste darf maximiert hochkommen
            NativeScreen.MarkNeverFullscreen(hwnd);
        }
        catch (Exception ex)
        {
            Core.Log.Error("NonRudeHWND", ex);
        }

        System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        StateChanged += (_, _) => QueueMaximizedPadding();
        SizeChanged += (_, _) => QueueMaximizedPadding();
        LocationChanged += (_, _) => QueueMaximizedPadding();
    }

    /// <summary>
    /// Maximiert: an der Kante einer automatisch ausgeblendeten Taskleiste 2 Pixel frei lassen,
    /// damit sie beim Drüberfahren mit der Maus wieder hochkommt.
    /// </summary>
    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        try
        {
            if (msg == NativeScreen.WmGetMinMaxInfo)
            {
                NativeScreen.FitMaximized(hwnd, lParam);
            }
            else if (msg == NativeScreen.WmWindowPosChanging && NativeScreen.IsZoomed(hwnd))
            {
                NativeScreen.KeepTaskbarReachable(lParam);
            }
        }
        catch (Exception ex)
        {
            Core.Log.Error("Fenstergröße für die Taskleiste konnte nicht angepasst werden", ex);
        }

        return IntPtr.Zero;
    }

    private bool _paddingQueued;
    private Wpf.Ui.Controls.ClientAreaBorder? _clientArea;

    private void QueueMaximizedPadding()
    {
        if (_paddingQueued)
        {
            return;
        }

        _paddingQueued = true;
        // Nach WPF-UI, das beim Maximieren rundum den ganzen Rahmen als Abstand setzt
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _paddingQueued = false;
            FixMaximizedPadding();
        }), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// WPF-UI rückt den Inhalt maximiert rundum um den Rahmen ein (der ragt über den Bildschirm). An der Kante mit
    /// den 2 freien Pixeln ragt nichts raus, dort wäre sonst ein leerer Streifen. Deshalb Abstand = echter Überhang.
    /// </summary>
    private void FixMaximizedPadding()
    {
        if (WindowState != WindowState.Maximized)
        {
            return;
        }

        _clientArea ??= FindChild<Wpf.Ui.Controls.ClientAreaBorder>(this, 4);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (_clientArea == null || hwnd == IntPtr.Zero || NativeScreen.OverhangOf(hwnd) is not { } over)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var padding = new Thickness(over.Left / dpi.DpiScaleX, over.Top / dpi.DpiScaleY, over.Right / dpi.DpiScaleX, over.Bottom / dpi.DpiScaleY);
        if (_clientArea.Padding != padding)
        {
            _clientArea.SetCurrentValue(System.Windows.Controls.Border.PaddingProperty, padding);
        }
    }

    private static T? FindChild<T>(DependencyObject parent, int depth) where T : DependencyObject
    {
        if (depth < 0)
        {
            return null;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
            {
                return found;
            }

            if (FindChild<T>(child, depth - 1) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }

    // ---------- Game-Audio (was OBS gerade erfasst) ----------

    private readonly DispatcherTimer _gameAudioTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private static readonly string GameAudioFile = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager", GameAudioStatus.FileName);
    private static readonly Brush GameAudioOn = new SolidColorBrush(Color.FromRgb(0x3F, 0xC4, 0x6A));
    private static readonly Brush RecordingOn = new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0x4D));
    private static readonly Brush GameAudioOff = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));
    private GameAudioStatus? _gameAudio;
    private Core.Recording.RecordingStatus? _recording;

    /// <summary>Kleine Anzeige oben: grüner Punkt + Programm, grau = nimmt nichts auf. Ohne OBS-Skript unsichtbar.</summary>
    private void RefreshGameAudio()
    {
        if (Recording.OwnRecorder.IsOn)
        {
            var recording = Recording.OwnRecorder.Status();
            ShowRecording(recording);
            _library.ShowRecording(recording);
            return;
        }

        _library.ShowRecording(null);
        _recording = null;
        GameAudioWhat.Visibility = Visibility.Collapsed;
        var status = GameAudioStatus.Read(GameAudioFile, DateTimeOffset.UtcNow);
        if (status == _gameAudio)
        {
            return;
        }

        _gameAudio = status;
        if (status.State == GameAudioState.Unknown)
        {
            GameAudioPanel.Visibility = Visibility.Collapsed;
            return;
        }

        GameAudioPanel.Visibility = Visibility.Visible;
        GameAudioText.Text = status.Text;
        GameAudioPanel.ToolTip = status.Tooltip;
        GameAudioDot.Fill = status.IsClippy ? WarnBrush
            : status.State == GameAudioState.Capturing ? GameAudioOn
            : GameAudioOff;
        if (status.IsClippy)
        {
            GameAudioText.Foreground = WarnBrush;
        }
        else
        {
            GameAudioText.SetResourceReference(Wc.TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        }
    }

    /// <summary>Nimmt Clippy selbst auf: roter Punkt = läuft, grau = wartet, orange = etwas stimmt nicht.</summary>
    private void ShowRecording(Core.Recording.RecordingStatus status)
    {
        if (status == _recording)
        {
            return;
        }

        (_recording, _gameAudio) = (status, null);
        var problem = status.State == "failed" || status.NoPicture;
        GameAudioPanel.Visibility = Visibility.Visible;
        var capturing = status.State == "capturing";
        GameAudioText.Text = capturing ? Tr("Nimmt auf:", "Recording:") : status.Headline;
        GameAudioWhat.Visibility = capturing ? Visibility.Visible : Visibility.Collapsed;
        GameAudioName.Text = status.What;
        GameAudioIcon.Content = status.Game.Length > 0 ? GameIcons.Get(status.Game) : null;
        GameAudioDesktop.Visibility = status.Game.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        GameAudioPanel.ToolTip = status.Error.Length > 0 ? status.Error : Tr("Clippy nimmt selbst auf. Einstellen kannst du das unter Einstellungen → Aufnahme.",
            "Clippy is recording by itself. You can adjust this under Settings → Recording.");
        GameAudioDot.Fill = problem ? WarnBrush : status.State is "capturing" or "ending" ? RecordingOn : GameAudioOff;
        if (problem)
        {
            GameAudioText.Foreground = WarnBrush;
        }
        else
        {
            GameAudioText.SetResourceReference(Wc.TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        }
    }

    // ---------- Speicherplatz ----------

    private readonly DispatcherTimer _diskTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly HashSet<string> _diskWarned = new(StringComparer.OrdinalIgnoreCase);
    private bool _diskRefreshing;

    /// <summary>Freien Speicher oben anzeigen und ggf. einmal warnen. Auch nach Löschen/Einstellungen aufrufen.</summary>
    public async void RefreshDisk(bool warn = true)
    {
        if (_diskRefreshing)
        {
            return;
        }

        _diskRefreshing = true;
        try
        {
            var folders = App.Settings.ClipFolders.ToList();
            // Laufwerke abzufragen kann bei Netzlaufwerken dauern, deshalb nicht im UI-Thread.
            var usages = await Task.Run(() => DiskUsage.ForFolders(folders));
            DiskPanel.Children.Clear();
            foreach (var usage in usages)
            {
                var full = App.Settings.ShouldWarn(usage);
                DiskPanel.Children.Add(DiskItem(usage, full));
                if (!full)
                {
                    _diskWarned.Remove(usage.Drive);
                }
                else if (warn && _diskWarned.Add(usage.Drive))
                {
                    await Dialogs.ConfirmAsync(
                        Tr("Festplatte fast voll", "Drive almost full"),
                        Tr($"Laufwerk {usage.Label} ist zu {usage.UsedPercent:0} % belegt, nur noch {DiskUsage.FormatBytes(usage.FreeBytes)} frei.\n\n" +
                        "Lösch am besten ein paar alte Clips, sonst kann OBS bald keine neuen mehr speichern.\n" +
                        "Die Warnung kannst du in den Einstellungen unter „Allgemein“ ändern oder ausschalten.",
                            $"Drive {usage.Label} is {usage.UsedPercent:0}% full, only {DiskUsage.FormatBytes(usage.FreeBytes)} left.\n\nIt's best to delete a " +
                            "few old clips, otherwise OBS soon can't save new ones.\nYou can change or turn off this warning in Settings under “General”."),
                        "OK");
                }
            }
        }
        catch (Exception ex)
        {
            Core.Log.Error("Speicherplatz konnte nicht gelesen werden", ex);
        }
        finally
        {
            _diskRefreshing = false;
        }
    }

    private static readonly Brush WarnBrush = new SolidColorBrush(Color.FromRgb(0xE8, 0x4A, 0x5F));

    private FrameworkElement DiskItem(DiskUsage usage, bool warn)
    {
        const double barWidth = 56;
        var fill = new Wc.Border { Width = Math.Max(2, barWidth * Math.Clamp(usage.UsedPercent, 0, 100) / 100), CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        var track = new Wc.Border { Width = barWidth, Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)), Child = fill, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var icon = new SymbolIcon { Symbol = SymbolRegular.HardDrive20, FontSize = 15, Margin = new Thickness(0, 0, 6, 0) };
        var text = new Wc.TextBlock { Text = Tr($"{usage.Label} {DiskUsage.FormatBytes(usage.FreeBytes)} frei",
            $"{usage.Label} {DiskUsage.FormatBytes(usage.FreeBytes)} free"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        if (warn)
        {
            fill.Background = WarnBrush;
            icon.Foreground = WarnBrush;
            text.Foreground = WarnBrush;
        }
        else
        {
            fill.SetResourceReference(Wc.Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            text.SetResourceReference(Wc.TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            icon.SetResourceReference(Wc.Control.ForegroundProperty, "TextFillColorSecondaryBrush");
        }

        var panel = new Wc.StackPanel { Orientation = Wc.Orientation.Horizontal };
        panel.Children.Add(icon);
        panel.Children.Add(text);
        panel.Children.Add(track);
        var item = new Wc.Border
        {
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(2, 0, 0, 0),
            CornerRadius = new CornerRadius(6),
            Background = System.Windows.Media.Brushes.Transparent,
            Child = panel,
            ToolTip = Tr($"Laufwerk {usage.Label}: {usage.UsedPercent:0} % belegt, {DiskUsage.FormatBytes(usage.FreeBytes)} von {DiskUsage.FormatBytes(usage.TotalBytes)} frei",
                $"Drive {usage.Label}: {usage.UsedPercent:0}% full, {DiskUsage.FormatBytes(usage.FreeBytes)} of " +
                $"{DiskUsage.FormatBytes(usage.TotalBytes)} free") +
                (warn ? Tr(" – fast voll!", " – almost full!") : ""),
        };
        return item;
    }

    /// <summary>Fenster so groß und dort öffnen, wo es beim letzten Beenden war.</summary>
    private void ApplySavedBounds()
    {
        var saved = App.Settings.Window?.FitInto(
            SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight, MinWidth, MinHeight);
        if (saved == null)
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = saved.Left;
        Top = saved.Top;
        Width = saved.Width;
        Height = saved.Height;
        if (saved.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void SaveBounds()
    {
        try
        {
            var maximized = WindowState == WindowState.Maximized;
            // RestoreBounds = normale Größe, auch wenn das Fenster gerade maximiert ist.
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (r.IsEmpty || r.Width <= 0 || r.Height <= 0)
            {
                return;
            }

            App.Settings.Window = new Core.Settings.WindowBounds
            {
                Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height, Maximized = maximized,
            };
            App.SaveSettings();
        }
        catch (Exception ex)
        {
            Core.Log.Error("Fenstergröße konnte nicht gespeichert werden", ex);
        }
    }

    /// <summary>
    /// Nach einem Update einmal "Was ist neu" zeigen – mit allen Versionen seit dem letzten Start
    /// (auch übersprungene). Lokale Builds (0.0.0) zeigen nichts.
    /// </summary>
    private async Task ShowWhatsNewAsync()
    {
        try
        {
            var current = AppUpdater.CurrentVersion;
            if (current.Major == 0 && current.Minor == 0)
            {
                return;
            }

            var last = UpdateChecker.ParseVersion(App.Settings.LastRunVersion);
            if (last != null && !UpdateChecker.IsNewer(current, last))
            {
                return;
            }

            // Zuerst merken, damit der Dialog nicht bei jedem Start kommt
            App.Settings.LastRunVersion = current.ToString(3);
            App.SaveSettings();
            if (App.Settings.WelcomePending == true)
            {
                return; // Ganz neu hier: Da ist alles neu
            }

            var releases = await AppUpdater.GetReleasesAsync();
            var entries = Changelog.Between(releases, last, current, App.Settings.BetaUpdates);
            if (entries.Count > 0)
            {
                await Dialogs.ShowChangelogAsync(Tr($"Was ist neu in Clippy {AppUpdater.CurrentVersionText}",
                    $"What's new in Clippy {AppUpdater.CurrentVersionText}"), entries);
            }
        }
        catch (Exception ex)
        {
            Core.Log.Error("Changelog konnte nicht angezeigt werden", ex);
        }
    }

    // ---------- Kombi-Beta abwarten ----------

    // Solange GitHub eine bestellte Kombi baut: jede Minute nachsehen, ob sie fertig ist (höchstens 60 Minuten).
    private readonly DispatcherTimer _kombiTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private DateTime _kombiWatchSince;
    private bool _kombiTicking;

    private void WatchKombi()
    {
        if (AppUpdater.KombiBuilding && !_kombiTimer.IsEnabled)
        {
            _kombiWatchSince = DateTime.Now;
            _kombiTimer.Start();
        }
        else if (!AppUpdater.KombiBuilding)
        {
            _kombiTimer.Stop();
        }
    }

    private async Task KombiTickAsync()
    {
        if (_kombiTicking || _installing)
        {
            return;
        }

        _kombiTicking = true;
        try
        {
            if (DateTime.Now - _kombiWatchSince > TimeSpan.FromMinutes(60) || await AppUpdater.KombiFailedAsync())
            {
                _kombiTimer.Stop();
                return;
            }

            var release = await AppUpdater.CheckAsync();
            if (release != null)
            {
                _kombiTimer.Stop();
                ShowUpdate(release);
            }
        }
        catch (Exception ex)
        {
            Core.Log.Error("Kombi-Beta abfragen", ex);
        }
        finally
        {
            _kombiTicking = false;
        }
    }

    /// <summary>Zeigt den Update-Knopf an (oder versteckt ihn bei null).</summary>
    public void ShowUpdate(ReleaseInfo? release)
    {
        _pendingUpdate = release;
        UpdateButton.Visibility = release == null ? Visibility.Collapsed : Visibility.Visible;
        if (release != null && !_installing)
        {
            UpdateButton.Content = Tr($"Update auf {BetaChoice.Display(release)}", $"Update to {BetaChoice.Display(release)}");
        }
    }

    /// <summary>Fragt nach und installiert das Update. Das Programm startet danach neu.</summary>
    /// <param name="chosenVersion">Version selbst ausgewählt (Einstellungen → „Andere Version …“), kann auch älter sein.</param>
    public async Task InstallUpdateAsync(ReleaseInfo release, bool chosenVersion = false)
    {
        if (_installing)
        {
            return;
        }

        if (!AppUpdater.CanInstall(release))
        {
            await Dialogs.ErrorAsync(
                Tr("Das Programm liegt in einem geschützten Ordner (z.B. \"Programme\") und kann sich dort nicht selbst aktualisieren. " +
                "Installier Clippy am besten mit Clippy-Setup.exe von der GitHub-Seite, dann klappt der Update-Knopf auch dort.",
                    "The program is in a protected folder (e.g. \"Program Files\") and can't update itself there. It's best to install Clippy with " +
                    "Clippy-Setup.exe from the GitHub page, then the update button works there too."));
            return;
        }

        // Unter "Programme" installiert: Der Installer braucht Adminrechte, Windows fragt einmal nach.
        var adminHint = AppUpdater.UsesInstaller(release) && !AppUpdater.CanWriteAppDirectory()
            ? Tr(" Windows fragt dabei einmal nach Adminrechten.", " Windows will ask for admin rights once.")
            : "";
        var older = !UpdateChecker.IsNewer(release.Version, AppUpdater.CurrentVersion);
        var name = BetaChoice.Display(release);
        var ok = chosenVersion && older
            ? await Dialogs.ConfirmAsync(
                Tr($"Version {name} installieren?", $"Install version {name}?"),
                Tr($"Clippy wechselt auf Version {name} und startet kurz neu.{adminHint} " +
                "Deine Clips, Favoriten, Schnitte und Einstellungen bleiben. Was es in der älteren Version noch nicht gab, fehlt dort, " +
                "kommt aber mit dem nächsten Update zurück. Der Update-Knopf bietet dir danach wieder die neueste Version an.",
                    $"Clippy switches to version {name} and restarts briefly.{adminHint} Your clips, favorites, cuts and settings stay. Whatever didn't " +
                    "exist yet in the older version is missing there, but comes back with the next update. The update button then offers you the latest " +
                    "version again."),
                Tr("Installieren", "Install"))
            : await Dialogs.ConfirmAsync(
                Tr("Update installieren?", "Install update?"),
                Tr($"Version {name} wird heruntergeladen. Danach startet Clippy kurz neu.{adminHint}",
                    $"Version {name} will be downloaded. Then Clippy restarts briefly.{adminHint}"),
                Tr("Installieren", "Install"));
        if (!ok)
        {
            return;
        }

        _installing = true;
        UpdateButton.Visibility = Visibility.Visible;
        UpdateButton.IsEnabled = false;
        var progress = new Progress<double>(p => UpdateButton.Content = Tr($"Lade … {p:P0}", $"Loading … {p:P0}"));
        try
        {
            await AppUpdater.PrepareAsync(release, progress);
            if (older)
            {
                // Ältere Versionen lassen unbekannte Einstellungen beim Speichern weg: vorher sichern
                App.SaveSettings();
                App.SettingsStore.BackupForVersionChange();
            }

            UpdateButton.Content = Tr("Starte neu …", "Restarting …");
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _installing = false;
            UpdateButton.IsEnabled = true;
            ShowUpdate(release);
            await Dialogs.ErrorAsync(Tr($"Das Update konnte nicht installiert werden:\n{ex.Message}",
                $"The update couldn't be installed:\n{ex.Message}"));
        }
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate != null)
        {
            await InstallUpdateAsync(_pendingUpdate);
        }
    }

    private void LibraryNav_Click(object sender, RoutedEventArgs e) => ShowLibrary();

    private void SettingsNav_Click(object sender, RoutedEventArgs e) => ShowSettings();

    private EditorView? _editor;

    /// <summary>
    /// Vollbild läuft in einem eigenen randlosen Fenster, das beim Verlassen geschlossen wird.
    /// Grund: OBS („Spielaufnahme: Beliebige Vollbildanwendung“) hängt sich an jedes bildschirmgroße Fenster
    /// und lässt es erst los, wenn das Fenster zu ist. Lief das Vollbild im Hauptfenster, nahm OBS danach
    /// weiter Clippy statt des Spiels auf (auch minimiert), und der Spielton fehlte.
    /// </summary>
    private Window? _fullscreenWindow;

    /// <summary>Fenster in echten Bildschirm-Pixeln über den ganzen Monitor legen, auf dem <paramref name="reference"/> ist.</summary>
    private static void FillMonitor(Window window, Window reference)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        var refHwnd = new System.Windows.Interop.WindowInteropHelper(reference).Handle;
        var monitor = refHwnd == IntPtr.Zero ? IntPtr.Zero : NativeScreen.MonitorFromWindow(refHwnd, NativeScreen.MonitorDefaultToNearest);
        var info = new NativeScreen.MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeScreen.MonitorInfo>() };
        if (hwnd == IntPtr.Zero || monitor == IntPtr.Zero || !NativeScreen.GetMonitorInfo(monitor, ref info))
        {
            window.WindowState = WindowState.Maximized;
            return;
        }

        // Bei automatisch ausgeblendeter Taskleiste unten (oder an einer anderen Kante) 2 Pixel frei lassen,
        // sonst kommt sie im Vollbild beim Drüberfahren nicht hoch.
        var r = Core.Screen.TaskbarGap.Fit(NativeScreen.ToPixel(info.Monitor), NativeScreen.ToPixel(info.Monitor), NativeScreen.AutoHideEdges(info.Monitor));
        NativeScreen.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height,
            NativeScreen.SwpNoZOrder | NativeScreen.SwpFrameChanged | NativeScreen.SwpNoOwnerZOrder);
    }


    /// <summary>Öffnet den Editor für einen Clip direkt im Hauptfenster (statt der Bibliothek).</summary>
    public void OpenEditor(ClipFile clip, MediaInfo? info)
    {
        if (_editor != null && string.Equals(_editor.ClipPath, clip.Path, StringComparison.OrdinalIgnoreCase))
        {
            PageHost.Content = _editor;
            UpdateChrome();
            return;
        }

        // Gerade ersetzt und die Bibliothek hat ihn noch nicht neu eingelesen: Länge und Tonspuren vom alten Clip passen nicht mehr.
        var current = ClipFile.Reread(clip);
        if (current != clip)
        {
            (clip, info) = (current, null);
        }

        CloseEditor();
        _library.StopPreviews();
        _library.MarkSeen(clip.Path);
        var editor = new EditorView(clip, info);
        editor.CloseRequested += (_, _) =>
        {
            if (ReferenceEquals(_editor, editor))
            {
                _library.FocusClip(editor.ReplacedBy ?? editor.ClipPath);
                _editor = null;
                ShowLibrary();
            }
        };
        editor.FullscreenRequested += (_, on) => SetFullscreen(on);
        editor.NeighborRequested += (_, dir) => OpenNeighbor(editor, dir);
        editor.ClipDeleted += (_, path) => OpenAfterDelete(editor, path);
        if (clip.Path != App.Sample.Path)
        {
            // In der Tour nicht: Sonst käme man vom Beispiel aus in einen echten Clip
            editor.SiblingFinder = _library.SiblingsOf;
        }

        editor.SiblingRequested += (_, req) => OpenSibling(editor, req.Clip, req.Position);
        editor.SetNeighbors(_library.Neighbor(clip.Path, -1) != null, _library.Neighbor(clip.Path, 1) != null);
        _editor = editor;
        PageHost.Content = editor;
        UpdateChrome();
    }

    /// <summary>
    /// Blaues Symbol angeklickt: den anderen Clip öffnen, an derselben Spielstelle wie gerade im aktuellen Clip.
    /// Vollbild bleibt an.
    /// </summary>
    private void OpenSibling(EditorView from, ClipFile other, TimeSpan position)
    {
        if (!ReferenceEquals(_editor, from) || from.Duration is not { } duration || _library.DurationOf(other.Path) is not { } otherDuration)
        {
            return;
        }

        var start = Core.Library.ClipOverlap.SamePlaceIn(from.CurrentClip, duration, position, other, otherDuration);
        var fullscreen = from.IsFullscreen;
        OpenEditor(other, null);
        if (_editor != null)
        {
            _editor.StartAt = start;
        }

        if (fullscreen)
        {
            _editor?.SetFullscreen(true);
        }
    }

    /// <summary>Nächsten/vorherigen Clip der Bibliothek im Editor öffnen (Vollbild bleibt an).</summary>
    private void OpenNeighbor(EditorView from, int direction)
    {
        if (!ReferenceEquals(_editor, from) || _library.Neighbor(from.ClipPath, direction) is not { } next)
        {
            return;
        }

        var fullscreen = from.IsFullscreen;
        OpenEditor(next, null);
        if (fullscreen)
        {
            _editor?.SetFullscreen(true);
        }
    }

    /// <summary>
    /// Nach dem Löschen im Editor gleich den nächsten Clip öffnen (wie Pfeil nach rechts),
    /// beim letzten Clip den davor, und nur wenn keiner mehr da ist zurück zur Bibliothek.
    /// </summary>
    private async void OpenAfterDelete(EditorView from, string deletedPath)
    {
        if (!ReferenceEquals(_editor, from))
        {
            return;
        }

        var next = _library.Neighbor(deletedPath, 1) ?? _library.Neighbor(deletedPath, -1);
        var fullscreen = from.IsFullscreen;
        if (next == null)
        {
            await ShowLibrary();
            return;
        }

        // Erst die Bibliothek neu einlesen, damit Vor/Zurück im nächsten Clip den gelöschten nicht mehr kennt.
        await _library.RefreshAsync();
        if (!ReferenceEquals(_editor, from))
        {
            return;
        }

        OpenEditor(next, null);
        if (fullscreen)
        {
            _editor?.SetFullscreen(true);
        }
    }

    private void CloseEditor()
    {
        var editor = _editor;
        _editor = null;
        editor?.Close();
    }

    /// <summary>Vollbild für den Editor: der Editor wandert in ein eigenes randloses Fenster über den ganzen Bildschirm.</summary>
    private void SetFullscreen(bool on)
    {
        if (!on)
        {
            CloseFullscreenWindow();
            return;
        }

        if (_editor == null)
        {
            return;
        }

        var window = _fullscreenWindow ??= CreateFullscreenWindow();
        // Beim Clip-Wechsel im Vollbild kommt der neue Editor erst ins Hauptfenster, dann hierher.
        if (!ReferenceEquals(window.Content, _editor))
        {
            if (ReferenceEquals(PageHost.Content, _editor))
            {
                PageHost.Content = null;
            }

            window.Content = _editor;
        }

        if (!window.IsVisible)
        {
            window.Show();
            FillMonitor(window, this);
        }

        window.Activate();
        UpdateChrome();
    }

    private Window CreateFullscreenWindow()
    {
        var window = new Window
        {
            Title = Title,
            Icon = Icon,
            Owner = this,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Background = System.Windows.Media.Brushes.Black,
            FontFamily = FontFamily,
            FontSize = FontSize,
            UseLayoutRounding = UseLayoutRounding,
            // Erst dort, wo das Hauptfenster ist (damit es auf dem richtigen Bildschirm landet), dann bildschirmfüllend.
            Left = WindowState == WindowState.Normal ? Left : RestoreBounds.Left,
            Top = WindowState == WindowState.Normal ? Top : RestoreBounds.Top,
            Width = Math.Max(200, ActualWidth),
            Height = Math.Max(200, ActualHeight),
        };
        window.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F1)
            {
                ShowGuide(); // beendet das Vollbild
                e.Handled = true;
            }
            else if (window.Content is EditorView editor)
            {
                editor.HandleKey(e);
            }
        };
        // Per Alt+F4 o. ä. zugemacht: wie Esc behandeln.
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_fullscreenWindow, window))
            {
                return;
            }

            ReturnEditorFrom(window);
            _editor?.SetFullscreen(false);
        };
        return window;
    }

    private void CloseFullscreenWindow()
    {
        if (_fullscreenWindow is not { } window)
        {
            return;
        }

        ReturnEditorFrom(window);
        window.Close();
        Activate();
    }

    /// <summary>Editor aus dem Vollbild-Fenster zurück ins Hauptfenster holen.</summary>
    private void ReturnEditorFrom(Window window)
    {
        _fullscreenWindow = null;
        var content = window.Content;
        window.Content = null;
        if (content is EditorView editor && ReferenceEquals(editor, _editor) && PageHost.Content == null)
        {
            PageHost.Content = editor;
        }

        UpdateChrome();
    }

    /// <summary>
    /// Eigenes Design anwenden (oder wieder das normale). Mit Farbverlauf ohne Mica, sonst würde der
    /// durchscheinende Windows-Hintergrund die Farben verfälschen.
    /// </summary>
    public void ApplyTheme(bool updateAccent = true)
    {
        if (updateAccent)
        {
            App.ApplyAccent();
        }

        UpdateThemeBrushes();
        var theme = App.Settings.Theme;
        if (theme.Enabled)
        {
            WindowBackdropType = WindowBackdropType.None;
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x14, 0x14, 0x18));
            ThemeLayer.Fill = Views.ThemeBrush.Create(theme);
            ThemeLayer.Opacity = theme.ValidStrength();
            ThemeLayer.Visibility = Visibility.Visible;
        }
        else
        {
            ThemeLayer.Visibility = Visibility.Collapsed;
            ClearValue(BackgroundProperty);
            WindowBackdropType = WindowBackdropType.Mica;
        }
    }

    /// <summary>
    /// Pinsel, die zum Design passen sollen (z.B. Pfeile im Video): mit eigenem Design dessen Farbverlauf,
    /// sonst die Akzentfarbe von Windows.
    /// </summary>
    private static void UpdateThemeBrushes()
    {
        var theme = App.Settings.Theme;
        var resources = System.Windows.Application.Current.Resources;
        if (theme.Enabled)
        {
            resources["VideoNavBrush"] = Views.ThemeBrush.Create(theme);
        }
        else
        {
            resources["VideoNavBrush"] = System.Windows.Application.Current.TryFindResource("AccentFillColorDefaultBrush")
                ?? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x60, 0x5C, 0xFF));
        }
    }

    /// <summary>
    /// Im Editor keine Navigation (mehr Platz fürs Video). In der Bibliothek hat die Glas-Leiste eigene Knöpfe
    /// und das Logo; Game-Audio, Speicher und Update wandern dort ins Dock unten. In den Einstellungen die Leiste oben.
    /// </summary>
    private void UpdateChrome()
    {
        var inEditor = _editor != null && ReferenceEquals(PageHost.Content, _editor);
        var inLibrary = ReferenceEquals(PageHost.Content, _library);
        var inSettings = ReferenceEquals(PageHost.Content, _settings);
        var inWelcome = PageHost.Content is Welcome.WelcomeView;
        NavBar.Visibility = inSettings ? Visibility.Visible : Visibility.Collapsed;
        TitleLogo.Visibility = inEditor ? Visibility.Visible : Visibility.Collapsed;
        PlaceStatus(inLibrary ? _library.StatusHost : NavStatusHost);
        var fullscreen = _editor?.IsFullscreen == true && inEditor;
        PageHost.Margin = fullscreen || inEditor || inWelcome ? new Thickness(0) : inSettings ? new Thickness(16, 0, 16, 16) : new Thickness(16, 4, 16, 16);

        // Wechsel zwischen Bibliothek, Editor und Einstellungen: neue Seite weich einblenden
        var kind = inEditor ? 1 : inLibrary ? 2 : inSettings ? 3 : inWelcome ? 4 : 0;
        if (kind != _pageKind)
        {
            var first = _pageKind == 0;
            _pageKind = kind;
            _tour?.Cover();
            if (!first && !fullscreen && kind != 0)
            {
                Motion.FadeIn(PageHost, 10, 220, cache: true);
            }
        }
    }

    /// <summary>Welche Seite zuletzt zu sehen war (1 Editor, 2 Bibliothek, 3 Einstellungen, 4 Einrichtung), für das Einblenden.</summary>
    private int _pageKind;

    /// <summary>Hängt die Status-Anzeigen (Game-Audio, Speicher, Update, Version) in <paramref name="host"/> um.</summary>
    private void PlaceStatus(Wc.ContentControl host)
    {
        if (ReferenceEquals(host.Content, StatusPanel))
        {
            return;
        }

        if (StatusPanel.Parent is Wc.ContentControl old)
        {
            old.Content = null;
        }

        host.Content = StatusPanel;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleGuideKey(e))
        {
            return;
        }

        if (_editor != null && ReferenceEquals(PageHost.Content, _editor))
        {
            _editor.HandleKey(e);
        }
        else if (ReferenceEquals(PageHost.Content, _library))
        {
            _library.HandleKey(e);
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        SaveBounds();
        Recording.OwnRecorder.Flush(); // Gerade noch an einem Regler gezogen
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CloseFullscreenWindow();
        CloseEditor();
        base.OnClosed(e);
    }

    /// <summary>Erstes Einlesen der Clips (der Startbildschirm wartet darauf).</summary>
    public Task FirstLoad { get; }

    private Task ShowLibrary()
    {
        // Aus dem Editor zurück: auf der Seite mit diesem Clip landen, er leuchtet kurz auf.
        if (_editor != null)
        {
            _library.FocusClip(_editor.ClipPath);
        }

        CloseFullscreenWindow();
        CloseEditor();
        PageHost.Content = _library;
        UpdateChrome();
        if (IsLoaded)
        {
            RefreshDisk();
        }

        return _library.ShowAgainAsync();
    }

    private void ShowSettings()
    {
        CloseFullscreenWindow();
        CloseEditor();
        var wasShown = ReferenceEquals(PageHost.Content, _settings);
        PageHost.Content = _settings;
        UpdateChrome();
        _settings.Refresh();
        if (!wasShown)
        {
            _settings.AnimateIn();
        }
    }
}
