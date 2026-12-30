namespace ClipManager.Core.Settings;

/// <summary>Alle Einstellungen, die zwischen zwei Programmstarts erhalten bleiben.</summary>
public sealed class AppSettings
{
    /// <summary>Ordner, in denen OBS die Clips speichert.</summary>
    public List<string> ClipFolders { get; set; } = new();

    /// <summary>Fest gewählte Sprache ("de" oder "en"). Null = wie Windows, siehe <see cref="Translation"/>.</summary>
    public string? Language { get; set; }

    /// <summary>Wohin Exporte gespeichert werden. Leer = Standardordner.</summary>
    public string? ExportFolder { get; set; }

    /// <summary>Welche Discord-Stufe der Nutzer hat (Standard beim Export).</summary>
    public DiscordTier Tier { get; set; } = DiscordTier.Free;

    /// <summary>Upload-Limits in MB pro Stufe. Änderbar, falls Discord die Werte anpasst.</summary>
    public Dictionary<DiscordTier, int> TierLimitsMb { get; set; } = DefaultLimits();

    /// <summary>Stand der Einstellungsdatei, für Umstellungen alter Werte (siehe SettingsStore.Migrate).</summary>
    public int Version { get; set; } = CurrentVersion;

    public const int CurrentVersion = 2;

    /// <summary>Eigene Namen für Tonspuren (Index ab 0), z.B. 2 → "Mikro". Gilt für alle Clips.</summary>
    public Dictionary<int, string> TrackNames { get; set; } = new();

    /// <summary>Anzeigename einer Spur: eigener Name, sonst Titel aus der Datei, sonst "Spur N".</summary>
    public string TrackName(int index, string? titleFromFile, int trackCount)
    {
        if (TrackNames.TryGetValue(index, out var own) && !string.IsNullOrWhiteSpace(own))
        {
            return own;
        }

        if (!string.IsNullOrWhiteSpace(titleFromFile) && !titleFromFile.StartsWith("Track", StringComparison.OrdinalIgnoreCase))
        {
            return titleFromFile;
        }

        return index == 0 && trackCount > 1 ? Tr("Spur 1 (Mix)", "Track 1 (mix)") : Tr($"Spur {index + 1}", $"Track {index + 1}");
    }

    /// <summary>Auch Unterordner der Clip-Ordner nach Clips durchsuchen.</summary>
    public bool ScanSubfolders { get; set; } = true;

    /// <summary>Kleine Spiel-Icons auf Kacheln, in der Spiel-Auswahl und an Kategorien (fehlende werden bei Steam gesucht).</summary>
    public bool GameIcons { get; set; } = true;

    /// <summary>
    /// Welche Spuren beim Öffnen eines Clips an sind (Index ab 0). Fehlt eine Spur hier, gilt die
    /// Standardregel: Spur 1 (Mix) aus, wenn es Einzelspuren gibt, sonst alles an.
    /// </summary>
    public Dictionary<int, bool> TrackEnabledByDefault { get; set; } = new();

    /// <summary>Spuren, die bei einem Clip mit trackCount Spuren am Anfang an sind.</summary>
    public IReadOnlyList<int> EnabledTracksFor(int trackCount)
    {
        var rule = Export.ExportPlanner.DefaultAudioTracks(trackCount);
        var result = Enumerable.Range(0, Math.Max(0, trackCount))
            .Where(i => TrackEnabledByDefault.TryGetValue(i, out var on) ? on : rule.Contains(i))
            .ToList();

        // Nie ganz ohne Ton starten (z.B. Clip mit nur einer Spur, die sonst aus wäre).
        return result.Count > 0 ? result : rule;
    }

    /// <summary>Eigene Farben für Tonspuren (Index ab 0) als "#RRGGBB". Fehlt eine, gilt die Standardfarbe.</summary>
    public Dictionary<int, string> TrackColors { get; set; } = new();

    /// <summary>Farben zur Auswahl und als Standard (Spur 1 grau-blau für den Mix, dann bunt).</summary>
    public static readonly IReadOnlyList<string> Palette = new[]
    {
        "#9AA5B8", "#FFB347", "#5AB0FF", "#8C7CFF", "#4CD07D", "#FF6FA8",
        "#3DD6D0", "#F2D04B", "#FF7A59", "#A3E36B", "#E86BFF", "#6B8BFF",
    };

    /// <summary>Standardfarbe einer Spur, wenn keine eigene gesetzt ist.</summary>
    public static string DefaultTrackColor(int index) => Palette[Math.Max(0, index) % Palette.Count];

    /// <summary>Farbe einer Spur: eigene Farbe, sonst Standardfarbe.</summary>
    public string TrackColor(int index) =>
        TrackColors.TryGetValue(index, out var own) && IsHexColor(own) ? own : DefaultTrackColor(index);

    /// <summary>Spur weg: Name, Farbe und an/aus der Spuren dahinter rutschen mit auf.</summary>
    /// <param name="count">So viele Spuren gab es bis eben.</param>
    public void RemoveTrack(int index, int count)
    {
        TrackNames = Without(TrackNames);
        TrackEnabledByDefault = Without(TrackEnabledByDefault);

        // Die Standardfarbe hängt an der Nummer. Damit die Spuren ihre Farbe behalten, steht sie danach fest dabei
        for (var i = index + 1; i < count; i++)
        {
            TrackColors[i] = TrackColor(i);
        }

        TrackColors = Without(TrackColors);

        Dictionary<int, T> Without<T>(Dictionary<int, T> all) =>
            all.Where(e => e.Key != index).ToDictionary(e => e.Key > index ? e.Key - 1 : e.Key, e => e.Value);
    }

    /// <summary>Prüft auf "#RRGGBB".</summary>
    public static bool IsHexColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

    /// <summary>Eigener Pfad zu ffmpeg.exe. Leer = automatisch suchen.</summary>
    public string? FfmpegPath { get; set; }

    /// <summary>Video-Farben in der Vorschau von 16–235 auf 0–255 strecken (sonst wirkt das Bild oft blass).</summary>
    public bool CorrectVideoColors { get; set; } = true;

    /// <summary>
    /// Zuletzt beim Export gewähltes Ziel: "Free", "NitroBasic", "Nitro" oder "Full" (volle Qualität).
    /// Null = noch nie exportiert, dann gilt die Discord-Stufe aus den Einstellungen.
    /// </summary>
    public string? LastExportTarget { get; set; }

    /// <summary>Welcher Eintrag im Export-Fenster vorausgewählt ist: 0–2 = Discord-Stufen, 3 = volle Qualität.</summary>
    public int ExportTargetIndex() =>
        LastExportTarget == "Full" ? 3
        : Enum.TryParse<DiscordTier>(LastExportTarget, out var tier) && Enum.IsDefined(tier) ? (int)tier
        : Enum.IsDefined(Tier) ? (int)Tier : 0;

    /// <summary>Merkt sich das Ziel für den nächsten Export (null = volle Qualität).</summary>
    public void RememberExportTarget(DiscordTier? tier) => LastExportTarget = tier?.ToString() ?? "Full";

    /// <summary>Zuletzt gewählte Einstellungen für GIFs und Standbilder.</summary>
    public SnapshotSettings Snapshots { get; set; } = new();

    /// <summary>Zuletzt gewählte Einstellungen für Sprachaufnahmen im Editor.</summary>
    public VoiceSettings Voice { get; set; } = new();

    /// <summary>Lautstärke der Vorschau im Editor (0–1), gilt für alle Clips.</summary>
    public double PreviewVolume { get; set; } = 0.8;

    /// <summary>Eigenes Design mit Farbverlauf (standardmäßig aus).</summary>
    public ThemeSettings Theme { get; set; } = new();

    /// <summary>Startbildschirm: welcher und in welchen Farben.</summary>
    public SplashSettings Splash { get => _splash; set => _splash = value ?? new(); }

    private SplashSettings _splash = new();

    /// <summary>
    /// Akzentfarbe (Reiter, Ränder, Knöpfe): <see cref="AccentColors.Auto"/> = passend zum Farbverlauf
    /// (ohne Farbverlauf die Windows-Farbe), <see cref="AccentColors.Windows"/> = Windows-Farbe, sonst "#RRGGBB".
    /// </summary>
    public string AccentColor { get; set; } = AccentColors.Auto;

    /// <summary>
    /// Farben zur Auswahl unter „Akzentfarbe“ ("#RRGGBB"). Eigene kommen per Farbkreis dazu, entfernen per Rechtsklick.
    /// Null = Standardauswahl (<see cref="AccentColors.Choices"/>).
    /// </summary>
    public List<string>? AccentChoices { get; set; }

    /// <summary>So viele Akzentfarben passen höchstens in die Auswahl.</summary>
    public const int MaxAccentChoices = 30;

    /// <summary>Die aktuelle Auswahl an Akzentfarben (eigene Liste oder die Standardfarben).</summary>
    public IReadOnlyList<string> AccentChoiceList() =>
        AccentChoices?.Where(IsHexColor).ToList() ?? AccentColors.Choices.ToList();

    /// <summary>Nimmt eine Farbe in die Auswahl auf (hinten, keine doppelten). Bei vollem Platz fällt die älteste raus.</summary>
    public void AddAccentChoice(string hex)
    {
        hex = hex.Trim().ToUpperInvariant();
        if (!IsHexColor(hex))
        {
            return;
        }

        var list = AccentChoiceList().ToList();
        if (!list.Contains(hex, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(hex);
            if (list.Count > MaxAccentChoices)
            {
                list.RemoveRange(0, list.Count - MaxAccentChoices);
            }
        }

        AccentChoices = list;
    }

    /// <summary>
    /// Entfernt eine Farbe aus der Auswahl. War sie gerade die Akzentfarbe, gilt wieder „passend zum Design“.
    /// True, wenn sie dabei war.
    /// </summary>
    public bool RemoveAccentChoice(string hex)
    {
        var list = AccentChoiceList().ToList();
        var removed = list.RemoveAll(c => string.Equals(c, hex.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
        AccentChoices = list;
        if (string.Equals(AccentColor?.Trim(), hex.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            AccentColor = AccentColors.Auto;
        }

        return removed;
    }

    /// <summary>Standardfarben wiederherstellen (eigene Farben weg).</summary>
    public void ResetAccentChoices() => AccentChoices = null;

    /// <summary>Eigener Ordner für den Zwischenspeicher (Tonspuren, Vorschaubilder). Null = %LocalAppData%\ClipManager.</summary>
    public string? CacheFolder { get; set; }

    /// <summary>Höchstens so viele GB Tonspuren zwischenspeichern (1–100).</summary>
    public int AudioCacheMaxGb { get; set; } = 5;

    public long AudioCacheMaxBytes() => Math.Clamp(AudioCacheMaxGb, 1, 100) * 1024L * 1024 * 1024;

    /// <summary>
    /// Verfolgen beim erweiterten Zoom mit SAM 2 statt der leichten KI. Standard aus; die ~190 MB werden erst beim
    /// Einschalten geladen (Kev 13.12.2026).
    /// </summary>
    public bool Sam2Tracking { get; set; }

    /// <summary>VST3-Plugins im Editor (FX-Knöpfe, Plugin-Bereiche). Standard aus, nicht jeder braucht das (Kev 13.12.2026).</summary>
    public bool VstPlugins { get; set; }

    /// <summary>Weitere Ordner mit VST3-Plugins (zusätzlich zu den Standard-Ordnern von Windows).</summary>
    public List<string> VstFolders { get; set; } = new();

    /// <summary>Tonspuren im Editor eingeklappt (nur Filmstreifen + kleine An/Aus-Knöpfe). Gilt für alle Clips.</summary>
    public bool TracksCollapsed { get; set; }

    /// <summary>Unter dem Filmstreifen die Objekt-Reihen statt der Tonspuren zeigen.</summary>
    public bool ShowObjectLanes { get; set; }

    /// <summary>Zuletzt selbst gewählte Farben für Objekte ("#RRGGBB"), neueste zuerst.</summary>
    public List<string> CustomColors { get; set; } = new();

    /// <summary>Eigene Schriften für Text-Objekte (Ids aus <see cref="Editing.TextFonts.CustomId"/>), neueste zuletzt.</summary>
    public List<string> CustomFonts { get; set; } = new();

    /// <summary>Entfernt eine selbst gewählte Farbe. True, wenn sie dabei war.</summary>
    public bool ForgetColor(string color) =>
        CustomColors.RemoveAll(c => string.Equals(c, Editing.OverlayItem.NormalizeColor(color), StringComparison.OrdinalIgnoreCase)) > 0;

    /// <summary>Merkt eine eigene Farbe (höchstens 6, keine doppelten).</summary>
    public void RememberColor(string color)
    {
        color = Editing.OverlayItem.NormalizeColor(color);
        CustomColors.RemoveAll(c => string.Equals(c, color, StringComparison.OrdinalIgnoreCase));
        CustomColors.Insert(0, color);
        if (CustomColors.Count > 6)
        {
            CustomColors.RemoveRange(6, CustomColors.Count - 6);
        }
    }

    /// <summary>Warnen, wenn die Festplatte mit den Clips fast voll ist.</summary>
    public bool DiskWarningEnabled { get; set; } = true;

    /// <summary>Ab wie viel Prozent belegt gewarnt wird (50–99).</summary>
    public int DiskWarningPercent { get; set; } = 95;

    /// <summary>
    /// Clips, die nach diesem Zeitpunkt gespeichert wurden und noch nicht geöffnet sind, gelten als "neu".
    /// Wird beim ersten Start gesetzt, damit nicht alle alten Clips als neu markiert werden.
    /// </summary>
    public DateTime? NewClipsSince { get; set; }

    /// <summary>Neue Einstellungen, auf die man schon gedrückt hat (kein „NEU“-Schild mehr), siehe <see cref="NewSettings"/>. Null = noch nicht entschieden.</summary>
    public List<string>? SeenNewSettings { get; set; }

    /// <summary>Auch Beta-Versionen (Vorabversionen aus offenen PRs) als Update anbieten.</summary>
    public bool BetaUpdates { get; set; }

    /// <summary>
    /// Angehakte Betas (PR-Nummern). Null = nie ausgewählt: dann gibt's wie früher die neueste Beta.
    /// Leer = keine Beta (normale Version). Mehrere = Kombi-Beta, die GitHub für genau diese PRs baut.
    /// </summary>
    public List<int>? BetaSelection { get; set; }

    /// <summary>GitHub-Schlüssel zum Starten von Kombi-Builds, verschlüsselt (Windows-DPAPI, nur dieser Benutzer).</summary>
    public string? GitHubTokenProtected { get; set; }

    /// <summary>Discord-Channels, an die Clips direkt gesendet werden können.</summary>
    public List<Discord.DiscordChannel> DiscordChannels { get; set; } = new();

    /// <summary>Name, der in Discord über den gesendeten Clips steht (leer = „Clippy“).</summary>
    public string? DiscordName { get; set; }

    /// <summary>Zuletzt benutzter Channel (<see cref="Discord.DiscordChannel.Id"/>), beim nächsten Senden vorausgewählt.</summary>
    public string? LastDiscordChannel { get; set; }

    /// <summary>Hochgeladene Clips mit ihrem Link („Deine Links“), neueste zuerst.</summary>
    public List<Share.SharedLink> SharedLinks { get; set; } = new();

    /// <summary>Wie lange ein neuer Link gehen soll (Stunden, 0 = für immer), zuletzt gewählt.</summary>
    public int LinkHours { get; set; } = Share.ClipUploader.DefaultHours;

    /// <summary>Der Hinweis, dass der Clip bei einem fremden Dienst landet, wurde schon bestätigt.</summary>
    public bool LinkNoticeAccepted { get; set; }

    /// <summary>Welche Kombi zuletzt bei GitHub bestellt wurde (<see cref="Updates.BetaChoice.Signature"/>) und wann.</summary>
    public string? KombiRequestSignature { get; set; }

    public DateTimeOffset? KombiRequestedAt { get; set; }

    /// <summary>Version beim letzten Start. Ist die jetzige neuer, zeigt das Programm einmal "Was ist neu".</summary>
    public string? LastRunVersion { get; set; }

    /// <summary>Ist die Platte so voll, dass gewarnt werden soll?</summary>
    public bool ShouldWarn(Storage.DiskUsage usage) =>
        DiskWarningEnabled && usage.UsedPercent >= Math.Clamp(DiskWarningPercent, 50, 99);

    /// <summary>Fenstergröße und -lage vom letzten Mal (null = Standard).</summary>
    public WindowBounds? Window { get; set; }

    /// <summary>Was zuletzt im OBS-Assistenten eingestellt wurde (Anzeige in den Einstellungen, Vorbelegung beim Ändern). Null = noch nie eingerichtet.</summary>
    public Obs.ObsSetupOptions? ObsSetup { get; set; }

    /// <summary>Clippy hat den Autostart von OBS ausgeschaltet, weil es selbst aufnimmt. Beim Zurückschalten kommt er wieder.</summary>
    public bool ObsAutostartOff { get; set; }

    /// <summary>
    /// Kopie dessen, was in der Datei des Mini-Programms zur Aufnahme steht. War zwischendurch eine ältere Clippy-Version da, ist es dort weg,
    /// und ohne diese Kopie würde nach dem Update einfach nicht mehr aufgenommen. null = nie eingeschaltet.
    /// </summary>
    public OwnRecordingMemory? OwnRecording { get; set; }

    /// <summary>Clips macht OBS (true) oder Clippy selbst (false, auch wenn die Aufnahme noch nicht eingerichtet ist). null = noch nicht entschieden.</summary>
    public bool? RecordWithObs { get; set; }

    /// <summary>
    /// Beim ersten Start: Wer neu ist, bekommt „Clippy selbst“. Wer Clippy schon benutzt (Clip-Ordner oder OBS eingerichtet), bleibt bei OBS.
    /// Ergebnis: Es wurde gerade entschieden.
    /// </summary>
    public bool DecideRecorder()
    {
        if (RecordWithObs is not null)
        {
            return false;
        }

        RecordWithObs = OwnRecording is not { On: true } && (OwnRecording is not null || ObsSetup is not null || ClipFolders.Count > 0);
        return true;
    }

    /// <summary>
    /// Einrichtung beim ersten Start: true = steht noch aus (bleibt so, bis man sie abschließt oder überspringt), false = erledigt oder schon
    /// länger dabei. Null = noch nicht entschieden, siehe <see cref="DecideWelcome"/>.
    /// </summary>
    public bool? WelcomePending { get; set; }

    /// <summary>Die Tour bis zum Ende angesehen.</summary>
    public bool TourSeen { get; set; }

    /// <summary>Beim Start: Soll die Einrichtung kommen? Nur für Leute, die Clippy noch nie benutzt haben.</summary>
    public bool DecideWelcome()
    {
        WelcomePending ??= ClipFolders.Count == 0 && ObsSetup is null && OwnRecording is null && LastRunVersion is null;
        return WelcomePending.Value;
    }

    public static Dictionary<DiscordTier, int> DefaultLimits() => new()
    {
        [DiscordTier.Free] = 20,
        [DiscordTier.NitroBasic] = 50,
        [DiscordTier.Nitro] = 500,
    };

    /// <summary>Limit in MB für eine Stufe. Fehlende oder ungültige Werte fallen auf den Standard zurück.</summary>
    public int LimitFor(DiscordTier tier) =>
        TierLimitsMb.TryGetValue(tier, out var mb) && mb > 0 ? mb : DefaultLimits()[tier];

    /// <summary>Fügt einen Clip-Ordner hinzu. Gibt false zurück, wenn er schon drin ist.</summary>
    public bool AddClipFolder(string folder)
    {
        var normalized = NormalizeFolder(folder);
        if (ClipFolders.Any(f => PathsEqual(f, normalized)))
        {
            return false;
        }

        ClipFolders.Add(normalized);
        return true;
    }

    public bool RemoveClipFolder(string folder)
    {
        var normalized = NormalizeFolder(folder);
        return ClipFolders.RemoveAll(f => PathsEqual(f, normalized)) > 0;
    }

    public static string NormalizeFolder(string folder) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    // Windows-Pfade sind nicht case-sensitiv; OBS-Ordner werden oft unterschiedlich geschrieben.
    public static bool PathsEqual(string a, string b) =>
        string.Equals(NormalizeFolder(a), NormalizeFolder(b), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Siehe <see cref="AppSettings.OwnRecording"/>.</summary>
public sealed record OwnRecordingMemory(bool On, string ClipSound, double ClipSoundVolume);
