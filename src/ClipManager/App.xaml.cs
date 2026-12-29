using System.IO;
using System.Windows;
using System.Windows.Threading;
using ClipManager.Core;
using ClipManager.Core.Guide;
using ClipManager.Core.Library;
using ClipManager.Core.Media;
using ClipManager.Core.Recording;
using ClipManager.Core.Settings;
using ClipManager.Core.Splash;

namespace ClipManager;

public partial class App : Application
{
    /// <summary>Clippy startet sich selbst neu: dahinter steht die Nummer des alten Prozesses, auf den gewartet wird.</summary>
    private const string RestartArgument = "--neustart";

    public App()
    {
        // Vor allem anderen: Stile, Listen und Fenster holen sich ihre Texte nur einmal
        Translation.Use(SettingsStore.ReadLanguage(SettingsPath));
    }

    public static SettingsStore SettingsStore { get; private set; } = null!;

    public static LibraryDb Db { get; private set; } = null!;

    public static ThumbnailCache Thumbnails { get; private set; } = null!;

    public static FilmstripCache Filmstrips { get; private set; } = null!;

    public static AudioTrackCache AudioTracks { get; private set; } = null!;

    /// <summary>Kopien fürs Abspielen, wenn der Windows-Player das Format nicht kann (WebM).</summary>
    public static PlayableCopies PlayableCopies { get; private set; } = null!;

    /// <summary>Hier landen Exporte, bis man sie speichert (Reinziehen/Kopieren braucht keine zweite Datei).</summary>
    public static string ExportTempFolder => Path.Combine(Path.GetTempPath(), "ClipManager", "Export");

    public static IProcessRunner ProcessRunner { get; } = new ProcessRunner();

    public static AppSettings Settings { get; private set; } = null!;

    /// <summary>Standard-Ort des Zwischenspeichers: %LocalAppData%\ClipManager.</summary>
    public static string DefaultCacheRoot { get; private set; } = "";

    /// <summary>Aktueller Ort des Zwischenspeichers (Tonspuren in "audio", Bilder in "thumbs").</summary>
    public static string CacheRoot
    {
        get
        {
            var custom = Settings.CacheFolder;
            // Eigener Ordner auf einem Laufwerk, das gerade fehlt (z.B. USB-Platte): Standard nehmen.
            if (!string.IsNullOrWhiteSpace(custom) && Path.GetPathRoot(custom) is { Length: > 0 } drive && !Directory.Exists(drive))
            {
                return DefaultCacheRoot;
            }

            return Core.Storage.CacheFolder.Resolve(custom, DefaultCacheRoot);
        }
    }

    /// <summary>Zwischenspeicher (neu) an <see cref="CacheRoot"/> einrichten, z.B. nach dem Ändern des Ordners.</summary>
    public static void ApplyCacheRoot()
    {
        var root = CacheRoot;
        Thumbnails = new ThumbnailCache(Path.Combine(root, Core.Storage.CacheFolder.ThumbsFolder), ProcessRunner);
        Filmstrips = new FilmstripCache(Path.Combine(root, Core.Storage.CacheFolder.ThumbsFolder), ProcessRunner);
        AudioTracks = new AudioTrackCache(Path.Combine(root, Core.Storage.CacheFolder.AudioFolder), ProcessRunner)
        {
            MaxBytes = Settings.AudioCacheMaxBytes(),
        };
        PlayableCopies = new PlayableCopies(AudioTracks.Directory);
    }

    /// <summary>
    /// Ordner, in dem die ClipManager.exe liegt. Bewusst über den Prozesspfad und nicht über
    /// AppContext.BaseDirectory, das bei Single-File-Programmen auf einen Entpack-Ordner zeigen kann.
    /// </summary>
    public static string AppDirectory =>
        Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } dir ? dir : AppContext.BaseDirectory;

    /// <summary>
    /// True, wenn das Programm aus einem Temp-Ordner läuft, z.B. weil es direkt aus der ZIP-Datei
    /// gestartet wurde, ohne sie zu entpacken. Dann fehlt der ffmpeg-Ordner daneben.
    /// </summary>
    public static bool RunsFromTempFolder =>
        AppDirectory.StartsWith(Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Standard-Exportordner, falls in den Einstellungen keiner gewählt ist. Gibt es den deutschen schon, bleibt es dabei, sonst
    /// tauchten alte Exporte nach dem Umstellen der Sprache in der Bibliothek auf.
    /// </summary>
    public static string DefaultExportFolder
    {
        get
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            var german = Path.Combine(videos, "Clip Manager Exporte");
            return !Translation.English || Directory.Exists(german) ? german : Path.Combine(videos, "Clippy Exports");
        }
    }

    public static string ExportFolder =>
        string.IsNullOrWhiteSpace(Settings.ExportFolder) ? DefaultExportFolder : Settings.ExportFolder;

    public static string LogFolder => Path.GetDirectoryName(Log.FilePath) ?? AppDirectory;

    /// <summary>Leichte KI fürs Verfolgen (kommt mit dem Programm).</summary>
    public static string VitModelPath => Path.Combine(AppDirectory, "Ki", "vittrack.onnx");

    /// <summary>Hier landet SAM 2, wenn man es einschaltet (fester Ort, nicht im verschiebbaren Zwischenspeicher).</summary>
    public static string Sam2Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipManager", "ki", "sam2");

    private static Task<FfmpegStatus>? _ffmpegStatus;

    /// <summary>FFmpeg- und GPU-Prüfung, nur einmal pro Programmstart (der GPU-Test dauert ein paar Sekunden).</summary>
    public static Task<FfmpegStatus> GetFfmpegStatusAsync() =>
        _ffmpegStatus ??= new FfmpegProbe(ProcessRunner).CheckAsync(LocateFfmpeg());

    /// <summary>Akzentfarbe von Windows als #RRGGBB.</summary>
    public static string WindowsAccent()
    {
        try
        {
            var c = Wpf.Ui.Appearance.ApplicationAccentColorManager.GetColorizationColor();
            return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        catch (Exception ex)
        {
            Log.Error("Windows-Akzentfarbe konnte nicht gelesen werden", ex);
            return "#3DA5FF";
        }
    }

    /// <summary>Beispiel-Clip, an dem die Tour üben lässt.</summary>
    public static SampleClip Sample { get; private set; } = null!;

    public static void SaveSettings() => SettingsStore.Save(Settings);

    /// <summary>Zuletzt gesetzte Akzent-Farben (gleich = nichts zu tun, z.B. beim Ziehen am Richtungs-Regler).</summary>
    private static string? _accentSignature;

    /// <summary>
    /// Akzentfarbe anwenden: passend zum eigenen Farbverlauf (Knöpfe, Schalter, Rahmen bekommen denselben Verlauf),
    /// eine gewählte Farbe oder die von Windows.
    /// WPF-UI legt seine Pinsel (Knöpfe, Haken, Schalter, Regler …) nur einmal an und färbt sie beim Wechsel nicht um.
    /// Deshalb werden alle Pinsel mit Akzentfarbe hier selbst neu gesetzt; die Oberfläche holt sie sich sofort neu.
    /// </summary>
    public static void ApplyAccent(bool force = false)
    {
        var palette = AccentColors.PaletteOf(AccentColors.Stops(Settings, WindowsAccent()));
        var signature = palette.Signature;
        if (!force && signature == _accentSignature)
        {
            return;
        }

        _accentSignature = signature;
        try
        {
            // Farb-Schlüssel von WPF-UI (und Schrift auf Akzent) mit der festen Akzentfarbe
            var shades = palette.Main;
            Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(
                ToColor(shades.System), ToColor(shades.Primary), ToColor(shades.Secondary), ToColor(shades.Tertiary));
        }
        catch (Exception ex)
        {
            Log.Error("Akzentfarbe konnte nicht gesetzt werden", ex);
        }

        // Knöpfe, Schalter, Haken, Regler: eine feste Farbe (Kev, 10.12.: Verlauf auf Knöpfen war zu viel).
        // Nur Ränder (AccentFrameBrush, AccentLineBrush) bekommen bei „passend zum Design“ den Farbverlauf.
        var main = palette.Main;
        var primary = Fill(new[] { main.Primary });
        var secondary = Fill(new[] { main.Secondary });
        var tertiary = Fill(new[] { main.Tertiary });
        var text = Frozen(palette.DarkText ? System.Windows.Media.Color.FromArgb(0xE6, 0, 0, 0) : System.Windows.Media.Colors.White);
        var textSoft = Frozen(palette.DarkText ? System.Windows.Media.Color.FromArgb(0x99, 0, 0, 0) : System.Windows.Media.Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));

        var brushes = new Dictionary<string, System.Windows.Media.Brush>
        {
            // Eigene Teile: Flächen einfarbig, Ränder/Ringe mit Verlauf
            ["AccentFillColorDefaultBrush"] = secondary,
            ["AccentFillColorSecondaryBrush"] = Fill(new[] { main.Secondary }, 0.9),
            ["AccentFillColorTertiaryBrush"] = Fill(new[] { main.Secondary }, 0.8),
            ["SystemAccentBrush"] = secondary,
            ["SystemFillColorAttentionBrush"] = secondary,
            ["AccentSoftBrush"] = Fill(new[] { main.Secondary }, 0x2E / 255.0),
            ["AccentFrameBrush"] = Fill(palette.Secondaries),
            ["AccentLineBrush"] = Fill(palette.Secondaries, 0x66 / 255.0),
            ["TextOnAccentFillColorPrimaryBrush"] = text,
            ["TextOnAccentFillColorSecondaryBrush"] = textSoft,

            // WPF-UI-Steuerelemente
            ["AccentButtonBackground"] = primary,
            ["AccentButtonBackgroundPointerOver"] = secondary,
            ["AccentButtonBackgroundPressed"] = tertiary,
            ["AccentButtonForeground"] = text,
            ["AccentButtonForegroundPointerOver"] = text,
            ["AccentButtonForegroundPressed"] = textSoft,
            ["BadgeBackground"] = primary,
            ["BadgeForeground"] = text,
            ["CheckBoxCheckBackgroundFillChecked"] = primary,
            ["CheckBoxCheckBackgroundFillCheckedPointerOver"] = secondary,
            ["CheckBoxCheckGlyphForeground"] = text,
            ["ComboBoxBorderBrushFocused"] = secondary,
            ["ComboBoxItemPillFillBrush"] = primary,
            ["HyperlinkButtonForeground"] = Fill(new[] { main.Tertiary }),
            ["HyperlinkButtonForegroundPointerOver"] = tertiary,
            ["HyperlinkButtonForegroundPressed"] = secondary,
            ["InfoBarInformationalSeverityIconBackground"] = primary,
            ["ListBoxItemSelectedBackgroundThemeBrush"] = primary,
            ["ListViewItemPillFillBrush"] = primary,
            ["NavigationViewSelectionIndicatorForeground"] = primary,
            ["ProgressBarForeground"] = primary,
            ["ProgressRingForegroundThemeBrush"] = primary,
            ["RadioButtonOuterEllipseCheckedStroke"] = primary,
            ["RadioButtonOuterEllipseCheckedStrokePointerOver"] = secondary,
            ["RatingControlSelectedForeground"] = primary,
            ["SliderThumbBackground"] = primary,
            ["SliderThumbBackgroundPointerOver"] = secondary,
            ["TextControlFocusedBorderBrush"] = primary,
            ["ThumbRateForeground"] = primary,
            ["ToggleButtonBackgroundChecked"] = primary,
            ["ToggleButtonForegroundCheckedPointerOver"] = secondary,
            ["ToggleButtonBackgroundCheckedPressed"] = tertiary,
            ["ToggleSwitchStrokeOn"] = primary,
            ["ToggleSwitchStrokeOnPointerOver"] = secondary,
            ["ToggleSwitchFillOn"] = primary,
            ["ToggleSwitchFillOnPointerOver"] = secondary,
            ["ToggleSwitchKnobFillOn"] = text,
            ["ToggleSwitchKnobFillOnPointerOver"] = text,
            ["ToggleSwitchKnobFillOnPressed"] = text,
            ["TreeViewItemSelectionIndicatorForeground"] = primary,
        };

        // Alles auf einmal austauschen: ein eigenes Wörterbuch zuletzt eingehängt hat Vorrang vor dem Design von WPF-UI.
        // Schlüssel, die WPF-UI direkt in die App-Ressourcen schreibt, werden dort entfernt, damit unsere gelten.
        var resources = Current.Resources;
        foreach (var key in brushes.Keys)
        {
            if (resources.Contains(key))
            {
                resources.Remove(key);
            }
        }

        var dictionary = new ResourceDictionary();
        foreach (var (key, brush) in brushes)
        {
            dictionary[key] = brush;
        }

        if (_accentDictionary != null)
        {
            resources.MergedDictionaries.Remove(_accentDictionary);
        }

        _accentDictionary = dictionary;
        resources.MergedDictionaries.Add(dictionary);
        ToastMini.AccentChanged();
    }

    private static ResourceDictionary? _accentDictionary;

    /// <summary>Eine Farbe = einfarbig, mehrere = Verlauf von links nach rechts (nur für Ränder).</summary>
    private static System.Windows.Media.Brush Fill(IReadOnlyList<string> colors, double opacity = 1)
    {
        System.Windows.Media.Brush brush;
        if (colors.Count <= 1)
        {
            brush = new System.Windows.Media.SolidColorBrush(ToColor(colors.Count == 0 ? "#3DA5FF" : colors[0]));
        }
        else
        {
            var stops = new System.Windows.Media.GradientStopCollection();
            for (var i = 0; i < colors.Count; i++)
            {
                stops.Add(new System.Windows.Media.GradientStop(ToColor(colors[i]), (double)i / (colors.Count - 1)));
            }

            brush = new System.Windows.Media.LinearGradientBrush(stops, new System.Windows.Point(0, 0.5), new System.Windows.Point(1, 0.5));
        }

        brush.Opacity = opacity;
        brush.Freeze();
        return brush;
    }

    private static System.Windows.Media.Color ToColor(string hex) =>
        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);

    private static System.Windows.Media.SolidColorBrush Frozen(System.Windows.Media.Color color)
    {
        var brush = new System.Windows.Media.SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static FfmpegPaths? LocateFfmpeg() =>
        FfmpegLocator.Locate(Settings.FfmpegPath, AppDirectory, Environment.GetEnvironmentVariable("PATH"));

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unbeobachteter Fehler in Hintergrundaufgabe", args.Exception);
            args.SetObserved();
        };

        var localDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipManager");
        Log.FilePath = Path.Combine(localDir, "log.txt");

        // Nur kurz mit Adminrechten gestartet, um etwas einzurichten: kein Fenster, danach gleich wieder zu
        if (Recording.AdminSetup.RunIfAsked(e.Args) is { } done)
        {
            Shutdown(done);
            return;
        }

        WaitForOldProcess(e.Args);

        // Läuft Clippy schon? Dann das offene Fenster nach vorne holen statt ein zweites zu öffnen.
        if (!SingleInstance.TryStart(() => SingleInstance.BringToFront(MainWindow is ClipManager.MainWindow { IsLoaded: true } main ? main : null)))
        {
            Log.Info("Clippy läuft schon, das offene Fenster wird nach vorne geholt");
            Shutdown();
            return;
        }

        Log.Info($"Start, Version {AppUpdater.CurrentVersionText}, Ordner {AppDirectory} (BaseDirectory {AppContext.BaseDirectory})");

        // Einstellungen zuerst (geht schnell): da steht drin, welcher Startbildschirm kommt.
        LoadSettings();
        var splash = ShowSplash();
        _ = StartAsync(splash, localDir);
    }

    private static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager");

    private static string SettingsPath => Path.Combine(DataFolder, "settings.json");

    /// <summary>Zu und gleich wieder auf, z.B. nach dem Ändern der Sprache. Die Aufnahme startet dabei auch neu.</summary>
    public static void Restart()
    {
        if (Environment.ProcessPath is not { } exe)
        {
            return;
        }

        ToastMini.Stop();
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, [RestartArgument, Environment.ProcessId.ToString()])
        {
            UseShellExecute = false,
            WorkingDirectory = AppDirectory,
        });
        Current.Shutdown();
    }

    private static void WaitForOldProcess(string[] args)
    {
        var at = Array.IndexOf(args, RestartArgument);
        if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], out var id))
        {
            return;
        }

        try
        {
            using var old = System.Diagnostics.Process.GetProcessById(id);
            old.WaitForExit(10_000);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Schon zu
        }
    }

    private static void LoadSettings()
    {
        SettingsStore = new SettingsStore(SettingsPath);
        try
        {
            Settings = SettingsStore.Load();
        }
        catch (Exception ex)
        {
            // Wird in StartAsync nochmal versucht, dort mit Meldung.
            Log.Error("Einstellungen konnten nicht gelesen werden", ex);
        }
    }

    private static Splash.SplashHost? ShowSplash()
    {
        try
        {
            var settings = Settings?.Splash ?? new SplashSettings();
            var design = SplashDesigns.Pick(settings, Random.Shared);
            if (settings.IsRandom && Settings != null)
            {
                settings.LastRandom = design.Id;
                try
                {
                    SaveSettings();
                }
                catch (Exception ex)
                {
                    // Dann kommt derselbe vielleicht nochmal, mehr nicht.
                    Log.Error("Letzten Startbildschirm merken", ex);
                }
            }

            return Splash.SplashHost.Start(design.Id, settings.ColorsFor(design).ToList(), AppUpdater.CurrentVersionText);
        }
        catch (Exception ex)
        {
            // Ohne Startbildschirm geht es auch.
            Log.Error("Startbildschirm konnte nicht angezeigt werden", ex);
            return null;
        }
    }

    /// <summary>Lädt alles Nötige, zeigt dabei die Schritte im Startbildschirm und öffnet dann das Hauptfenster.</summary>
    private async Task StartAsync(Splash.SplashHost? splash, string localDir)
    {
        // Kurz warten, damit der Startbildschirm gezeichnet wird, bevor gearbeitet wird.
        async Task Step(string text, double percent)
        {
            splash?.SetStep(text, percent);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        }

        try
        {
            await Step(Tr("Einstellungen laden …", "Loading settings …"), 12);
            Settings ??= SettingsStore.Load();
            if (NewSettings.Decide(Settings))
            {
                SaveSettings();
            }
            if (Settings.NewClipsSince == null)
            {
                // Erster Start mit "NEU"-Markierung: nur Clips ab jetzt gelten als neu.
                Settings.NewClipsSince = DateTime.UtcNow;
                SaveSettings();
            }
            var newUser = Settings.WelcomePending is null && Settings.DecideWelcome();
            if (Settings.DecideRecorder() || newUser)
            {
                SaveSettings();
            }

            (Db, var damagedLibrary) = LibraryDb.OpenOrStartOver(Path.Combine(DataFolder, "library.db"), DateTime.Now);
            Sample = new SampleClip(Path.Combine(AppDirectory, "Assets", "beispiel.mp4"), Path.Combine(localDir, "Beispiel"), Db);
            Sample.Remove(); // falls Clippy mitten in der Tour zuging
            var damagedRecording = RecordingConfig.PutAsideIfDamaged(RecordingConfig.DefaultPath, DateTime.Now);

            await Step(Tr("Zwischenspeicher vorbereiten …", "Preparing cache …"), 25);
            DefaultCacheRoot = localDir;
            ApplyCacheRoot();
            await Task.Run(() => AudioTracks.Cleanup());
            await Task.Run(CleanupExportTemp);
            await Task.Run(SyncObsScripts);
            ToastMini.OnStartup();

            await Step(Tr("FFmpeg suchen …", "Looking for FFmpeg …"), 40);
            var ffmpeg = LocateFfmpeg();
            Log.Info(ffmpeg == null ? "FFmpeg nicht gefunden" : $"FFmpeg: {ffmpeg.Ffmpeg}, ffprobe: {ffmpeg.Ffprobe ?? "fehlt"}");

            // Grafikkarten-Test läuft im Hintergrund weiter; höchstens kurz darauf warten.
            await Step(Tr("Grafikkarte prüfen …", "Checking graphics card …"), 55);
            await Task.WhenAny(GetFfmpegStatusAsync(), Task.Delay(1500));

            await Step(Tr("Clips einlesen …", "Reading clips …"), 75);
            var window = new MainWindow();
            await Task.WhenAny(window.FirstLoad, Task.Delay(5000));

            await Step(Tr("Fertig", "Done"), 100);

            // Animation zu Ende spielen lassen, dann verschwindet sie über dem Hauptfenster.
            if (splash != null)
            {
                await splash.WaitUntilFinishedAsync();
            }

            MainWindow = window;
            window.Show();
            window.Activate();
            splash?.BeginExit();
            await TellDamagedAsync(damagedLibrary, damagedRecording);
        }
        catch (Exception ex)
        {
            Log.Error("Fehler beim Start", ex);
            splash?.Close();
            MessageBox.Show(
                Tr($"Clippy konnte nicht starten:\n\n{ex.Message}", $"Clippy couldn't start:\n\n{ex.Message}"),
                "Clippy",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown();
        }
    }

    /// <summary>Kaputte Dateien nicht verschweigen, sonst sucht man seine Favoriten und weiß nicht, warum sie weg sind.</summary>
    private static async Task TellDamagedAsync(string? library, string? recording)
    {
        if (library is not null)
        {
            await Dialogs.InfoAsync(Tr("Bibliothek war kaputt", "Library was damaged"),
                Tr("Deine Clips sind alle noch da. Favoriten, Schnitte, eigene Namen und Kategorien konnte Clippy aber nicht mehr lesen und fängt damit neu an.\n\n" +
                    $"Die alte Datei ist nicht gelöscht:\n{library}",
                    "All your clips are still there. But Clippy couldn't read your favorites, cuts, custom names and categories anymore and starts over with those.\n\n" +
                    $"The old file wasn't deleted:\n{library}"));
        }

        if (recording is not null)
        {
            await Dialogs.InfoAsync(Tr("Aufnahme-Einstellungen waren kaputt", "Recording settings were damaged"),
                Tr("Bitte richte die Aufnahme unter Einstellungen → Aufnahme neu ein, sonst fehlen dir vielleicht Clips oder Tonspuren.\n\n" +
                    $"Die alte Datei ist nicht gelöscht:\n{recording}",
                    "Please set up recording again under Settings → Recording, otherwise you might be missing clips or audio tracks.\n\n" +
                    $"The old file wasn't deleted:\n{recording}"));
        }
    }

    /// <summary>Alte Zwischen-Exporte wegräumen (älter als 2 Tage, z.B. nur in Discord gezogen).</summary>
    /// <summary>OBS-Skripte aus dem Programmordner an ihren festen Ort kopieren (OBS lädt sie von dort).</summary>
    private static void SyncObsScripts()
    {
        try
        {
            var copied = ClipManager.Core.Obs.ObsScripts.Sync(Path.Combine(AppDirectory, "obs"), ClipManager.Core.Obs.ObsScripts.DefaultTarget);
            if (copied > 0)
            {
                Log.Info($"OBS-Skripte aktualisiert ({copied} Dateien)");
            }
        }
        catch (Exception ex)
        {
            Log.Error("OBS-Skripte kopieren", ex);
        }
    }

    private static void CleanupExportTemp()
    {
        try
        {
            // Auch liegen gebliebene Arbeitsordner (Objekt-Bilder, GIF-Zwischenvideos).
            ClipManager.Core.Storage.ExportTemp.Cleanup(ExportTempFolder, ClipManager.Core.Storage.ExportTemp.MaxAge);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Alte Exporte konnten nicht aufgeräumt werden", ex);
        }
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unbehandelter Fehler", e.Exception);
        MessageBox.Show(
            Tr($"Da ist etwas schiefgelaufen:\n\n{e.Exception.Message}", $"Something went wrong:\n\n{e.Exception.Message}"),
            "Clippy",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
