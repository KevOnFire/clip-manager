namespace ClipManager.Core.Obs;

/// <summary>Qualitätsstufe im Einrichtungs-Assistenten.</summary>
public enum ObsQuality
{
    /// <summary>Kleine Dateien.</summary>
    Small,
    /// <summary>Kevs bewährte Einstellung (VBR 10/12 Mbit, P5, Hohe Qualität, zwei Durchgänge).</summary>
    Medium,
    /// <summary>Viel Bitrate für 1440p und schnelle Spiele.</summary>
    High,
}

/// <summary>Womit OBS die Clips kodiert.</summary>
public enum ObsEncoderKind
{
    Nvidia,
    Amd,
    Cpu,
}

/// <summary>Art einer Tonquelle, die der Assistent in OBS anlegt.</summary>
public enum ObsAudioKind
{
    /// <summary>Spur 1: alles zusammen (keine eigene Quelle).</summary>
    Mix,
    /// <summary>Spielaufnahme „Beliebige Vollbildanwendung“ + „Audio erfassen“.</summary>
    Game,
    /// <summary>Mikrofon.</summary>
    Microphone,
    /// <summary>Anwendungs-Audioaufnahme Discord.</summary>
    Discord,
    /// <summary>Anwendungs-Audioaufnahme für Spotify und Browser (alle auf einer Spur).</summary>
    Media,
}

/// <summary>Ein Programm, dessen Ton per Anwendungs-Audioaufnahme auf eine Spur kommt.</summary>
public sealed record ObsApp(string Name, string Exe, string WindowClass = "Chrome_WidgetWin_1");

/// <summary>Eine Tonspur im OBS-Setup: Nummer 1..6, Name (auch in Clippy), was drauf landet.</summary>
public sealed record ObsTrack(int Number, string Name, ObsAudioKind Kind);

/// <summary>Bitraten einer Qualitätsstufe (kbit/s).</summary>
public sealed record ObsQualityPreset(ObsQuality Quality, string Label, string Description, int Bitrate, int MaxBitrate)
{
    /// <summary>Ungefähre Größe pro Minute Clip in MB (nur Video, gerundet).</summary>
    public int MegabytesPerMinute => (int)Math.Round(Bitrate * 60 / 8.0 / 1000);
}

/// <summary>Alles, was der Assistent abgefragt hat.</summary>
public sealed record ObsSetupOptions
{
    public ObsQuality Quality { get; init; } = ObsQuality.Medium;

    /// <summary>Tatsächliche Bitrate in OBS (kbit/s), 0 = die der Stufe. Nur für die Übersicht.</summary>
    public int Bitrate { get; init; }
    public ObsEncoderKind Encoder { get; init; } = ObsEncoderKind.Nvidia;

    /// <summary>Hauptversion von OBS (z.B. 31). Bestimmt den Namen des NVENC-Encoders.</summary>
    public int ObsMajorVersion { get; init; } = 31;

    /// <summary>Länge des Replaypuffers in Sekunden.</summary>
    public int ClipSeconds { get; init; } = 60;

    public int Fps { get; init; } = 60;

    /// <summary>Ordner, in dem OBS die Clips speichert (und den Clippy anzeigt).</summary>
    public string ClipFolder { get; init; } = "";

    /// <summary>Mikrofon: OBS-Geräte-ID (WASAPI-ID oder „default“), null = kein Mikro.</summary>
    public string? MicrophoneId { get; init; } = "default";

    /// <summary>Anzeigename des Mikrofons (nur für die Übersicht).</summary>
    public string? MicrophoneName { get; init; }
    public bool Discord { get; init; } = true;

    /// <summary>Programme für die Spur „Spotify &amp; Browser“ (leer = keine solche Spur).</summary>
    public IReadOnlyList<ObsApp> MediaApps { get; init; } = new[] { ObsSetupPlan.Spotify };

    /// <summary>Taste zum Clippen als OBS-Name, z.B. „OBS_KEY_F9“ oder „OBS_KEY_MOUSE4“, leer = keine.</summary>
    public string Hotkey { get; init; } = "OBS_KEY_F9";
    public bool HotkeyCtrl { get; init; }
    public bool HotkeyShift { get; init; }
    public bool HotkeyAlt { get; init; }

    /// <summary>Anzeigename der Taste, wie sie auf der Tastatur steht (z.B. „Ü“), null = aus dem OBS-Namen.</summary>
    public string? HotkeyLabel { get; init; }

    /// <summary>Ordner mit clip-ton.lua, spiel-erfassung.lua und toene/ (null = keine Skripte).</summary>
    public string? ScriptsFolder { get; init; }

    /// <summary>Ton beim Clippen (WAV), null = Standard des Skripts.</summary>
    public string? ClipSound { get; init; }

    /// <summary>Monitor für die Bildschirmaufnahme (OBS-Geräte-ID), null = keine Bildschirmaufnahme.</summary>
    public string? MonitorId { get; init; }
    public string? MonitorName { get; init; }

    /// <summary>Auflösung des Monitors = Arbeitsfläche in OBS. 0 = OBS entscheidet (Hauptmonitor).</summary>
    public int BaseWidth { get; init; }
    public int BaseHeight { get; init; }

    /// <summary>Höhe der Aufnahme (z.B. 1080), 0 = wie der Monitor.</summary>
    public int OutputHeight { get; init; }

    public bool AutostartWithWindows { get; init; } = true;
    public bool StartInTray { get; init; } = true;

    /// <summary>OBS als Administrator starten (über eine Windows-Aufgabe, dadurch ohne Nachfrage).</summary>
    public bool RunAsAdmin { get; init; }

    /// <summary>Replaypuffer beim Start von OBS gleich einschalten.</summary>
    public bool StartReplayBuffer { get; init; } = true;

    /// <summary>Ordner des OBS-Profils (unter basic\profiles), null = Clippys eigenes Profil „Clippy“.</summary>
    public string? ProfileDir { get; init; }

    /// <summary>Datei der Szenensammlung ohne .json (unter basic\scenes), null = Clippys eigene „Clippy“.</summary>
    public string? SceneCollectionFile { get; init; }

    /// <summary>Anzeigenamen von Profil und Szenensammlung (nur bei eingelesenen).</summary>
    public string? ProfileName { get; init; }
    public string? SceneCollectionName { get; init; }

    /// <summary>Eingelesen statt von Clippy angelegt: Spuren wie in OBS (sonst aus den Quellen berechnet).</summary>
    public IReadOnlyList<ObsTrack>? ImportedTracks { get; init; }

    /// <summary>Qualität wie in OBS (z.B. „CQP 20“), wenn es keine Clippy-Stufe ist.</summary>
    public string? QualityText { get; init; }

    /// <summary>Eigenes (eingelesenes) Profil statt Clippys?</summary>
    public bool IsImported => ProfileDir is not null || SceneCollectionFile is not null;
}

/// <summary>Feste Regeln des Assistenten: Spuren, Qualitätsstufen, Encoder.</summary>
public static class ObsSetupPlan
{
    public const string ProfileName = "Clippy";
    public const string SceneCollectionName = "Clippy";
    public const string SceneName = "Clippy";

    /// <summary>Dateiname wie „Replay 2026-12-10 15-41-07“: Clippy liest daraus die Uhrzeit (gleichzeitige Clips).</summary>
    public const string FilenameFormat = "%CCYY-%MM-%DD %hh-%mm-%ss";
    public const string ReplayPrefix = "Replay";

    public static IReadOnlyList<ObsQualityPreset> Presets { get; } = new[]
    {
        new ObsQualityPreset(ObsQuality.Small, Tr("Spart Platz", "Saves space"), Tr("Reicht für die meisten Clips", "Enough for most clips"), 6000, 8000),
        new ObsQualityPreset(ObsQuality.Medium, Tr("Mittel", "Medium"), Tr("Empfohlen, gute Qualität", "Recommended, good quality"), 10000, 12000),
        new ObsQualityPreset(ObsQuality.High, Tr("Hoch", "High"), Tr("Für 1440p und schnelle Spiele", "For 1440p and fast games"), 20000, 25000),
    };

    public static ObsQualityPreset PresetFor(ObsQuality quality) => Presets.First(p => p.Quality == quality);

    public static ObsApp Spotify { get; } = new("Spotify", "Spotify.exe");

    /// <summary>Bekannte Browser (exe → Name und Fensterklasse). Unbekannte bekommen den exe-Namen.</summary>
    public static IReadOnlyList<ObsApp> KnownBrowsers { get; } = new[]
    {
        new ObsApp("Chrome", "chrome.exe"),
        new ObsApp("Edge", "msedge.exe"),
        new ObsApp("Firefox", "firefox.exe", "MozillaWindowClass"),
        new ObsApp("Opera", "opera.exe"),
        new ObsApp("Brave", "brave.exe"),
        new ObsApp("Vivaldi", "vivaldi.exe"),
        new ObsApp("Zen", "zen.exe", "MozillaWindowClass"),
        new ObsApp("LibreWolf", "librewolf.exe", "MozillaWindowClass"),
        new ObsApp("Arc", "Arc.exe"),
    };

    /// <summary>
    /// Browser, die nie mit aufgenommen werden (Kev: Edge ignorieren, ist eh auf jedem PC). Den Internet Explorer meldet Windows oft noch,
    /// obwohl er nicht mehr startet.
    /// </summary>
    public static bool IsIgnoredBrowser(ObsApp app) => app.Exe.ToLowerInvariant() is "msedge.exe" or "iexplore.exe";

    /// <summary>Browser zu einer exe (Pfad oder Name). Unbekannte heißen wie die exe.</summary>
    public static ObsApp BrowserFor(string exePathOrName)
    {
        // Auch unter Linux (Tests) an \ trennen: die Pfade kommen aus der Windows-Registry.
        var trimmed = exePathOrName.Trim().Trim('"');
        var exe = trimmed[(trimmed.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
        return KnownBrowsers.FirstOrDefault(b => string.Equals(b.Exe, exe, StringComparison.OrdinalIgnoreCase))
            ?? new ObsApp(exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe, exe);
    }

    /// <summary>Name der Spur für Spotify/Browser: „Spotify &amp; Browser“, „Spotify“ oder „Browser“.</summary>
    public static string MediaTrackName(IReadOnlyList<ObsApp> apps)
    {
        var spotify = apps.Any(a => string.Equals(a.Exe, Spotify.Exe, StringComparison.OrdinalIgnoreCase));
        var browser = apps.Any(a => !string.Equals(a.Exe, Spotify.Exe, StringComparison.OrdinalIgnoreCase));
        return spotify && browser ? "Spotify & Browser" : spotify ? "Spotify" : "Browser";
    }

    /// <summary>
    /// Spuren der Reihe nach: 1 alles, 2 Spiel, dann Mikro, Discord, Spotify &amp; Browser – nur die gewählten,
    /// ohne Lücken (so hat ein Nutzer ohne Spotify keine leere Spur).
    /// </summary>
    public static IReadOnlyList<ObsTrack> Tracks(ObsSetupOptions options)
    {
        var list = new List<ObsTrack>
        {
            new(1, Tr("Alles", "Everything"), ObsAudioKind.Mix),
            new(2, Tr("Spiel", "Game"), ObsAudioKind.Game),
        };

        if (!string.IsNullOrWhiteSpace(options.MicrophoneId))
        {
            list.Add(new(list.Count + 1, Tr("Mikro", "Mic"), ObsAudioKind.Microphone));
        }

        if (options.Discord)
        {
            list.Add(new(list.Count + 1, "Discord", ObsAudioKind.Discord));
        }

        if (options.MediaApps.Count > 0)
        {
            list.Add(new(list.Count + 1, MediaTrackName(options.MediaApps), ObsAudioKind.Media));
        }

        return list;
    }

    /// <summary>Bitmaske der aufgenommenen Spuren (Spur 1 = Bit 0).</summary>
    public static int TrackMask(IEnumerable<ObsTrack> tracks) => tracks.Aggregate(0, (m, t) => m | (1 << (t.Number - 1)));

    /// <summary>OBS-ID des Encoders. NVENC heißt seit OBS 31 anders (der alte Name geht nur noch als Ausweg).</summary>
    public static string EncoderId(ObsEncoderKind kind, int obsMajorVersion) => kind switch
    {
        ObsEncoderKind.Nvidia => obsMajorVersion >= 31 ? "obs_nvenc_h264_tex" : "jim_nvenc",
        ObsEncoderKind.Amd => "h264_texture_amf",
        _ => "obs_x264",
    };

    /// <summary>Aufnahme-Größe: Monitor auf die gewünschte Höhe verkleinert (gerade Zahlen), nie größer als der Monitor.</summary>
    public static (int Width, int Height) OutputSize(int baseWidth, int baseHeight, int outputHeight)
    {
        if (baseWidth <= 0 || baseHeight <= 0 || outputHeight <= 0 || outputHeight >= baseHeight)
        {
            return (baseWidth, baseHeight);
        }

        var width = (int)Math.Round(baseWidth * (double)outputHeight / baseHeight / 2) * 2;
        return (width, outputHeight - outputHeight % 2);
    }

    /// <summary>Wahl der Aufnahme-Auflösung: wie Monitor, dann übliche Höhen unter der Monitorhöhe.</summary>
    public static IReadOnlyList<int> OutputHeights(int baseHeight) =>
        new[] { 0 }.Concat(new[] { 1440, 1080, 900, 720 }.Where(h => baseHeight <= 0 || h < baseHeight)).ToList();

    /// <summary>OBS-Startargumente.</summary>
    public static string StartArguments(bool startReplayBuffer, bool tray) =>
        string.Join(" ", new[] { startReplayBuffer ? "--startreplaybuffer" : null, tray ? "--minimize-to-tray" : null }.Where(a => a is not null));

    /// <summary>Zusammenfassung für die Einstellungen (Bezeichnung, Wert): alles, was man im Assistenten wählen kann.</summary>
    public static IReadOnlyList<(string Label, string Value)> Summary(ObsSetupOptions o)
    {
        static string OnOff(bool on) => on ? Tr("an", "on") : Tr("aus", "off");
        var preset = PresetFor(o.Quality);
        var bitrate = o.Bitrate > 0 ? o.Bitrate : preset.Bitrate;
        var encoder = o.Encoder switch
        {
            ObsEncoderKind.Nvidia => "NVIDIA (NVENC)",
            ObsEncoderKind.Amd => "AMD (AMF)",
            _ => Tr("Prozessor (x264)", "Processor (x264)"),
        };
        var (w, h) = OutputSize(o.BaseWidth, o.BaseHeight, o.OutputHeight);
        var resolution = o.BaseWidth > 0
            ? (o.OutputHeight > 0 && h < o.BaseHeight ? $"{w}×{h} ({h}p)" : Tr($"{w}×{h} (wie der Monitor)", $"{w}×{h} (same as monitor)"))
            : Tr("wie der Hauptmonitor", "same as the main monitor");
        var mic = o.MicrophoneId is null ? Tr("keins", "none")
            : o.MicrophoneName ?? (o.MicrophoneId == "default" ? Tr("Windows-Standard-Mikrofon", "Windows default microphone") : Tr("eigenes Gerät", "own device"));
        var media = o.MediaApps.Count == 0 ? OnOff(false) : OnOff(true) + " (" + string.Join(", ", o.MediaApps.Select(a => a.Name)) + ")";
        var key = string.IsNullOrWhiteSpace(o.Hotkey) ? Tr("keine", "none")
            : ObsHotkeys.Describe(o.HotkeyLabel ?? ObsHotkeys.LabelOf(o.Hotkey), o.HotkeyCtrl, o.HotkeyShift, o.HotkeyAlt);
        var sound = string.IsNullOrWhiteSpace(o.ClipSound) ? Tr("Standard", "default")
            : System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(o.ClipSound.Replace('\\', '/').Split('/').Last()), @"^\d+\s+", "");
        var list = new List<(string, string)>();
        if (o.IsImported)
        {
            list.Add((Tr("Profil", "Profile"), o.ProfileName ?? o.ProfileDir ?? "–"));
            list.Add((Tr("Szenensammlung", "Scene collection"), o.SceneCollectionName ?? o.SceneCollectionFile ?? "–"));
        }

        list.AddRange(new List<(string, string)>
        {
            (Tr("Qualität", "Quality"), o.QualityText ?? $"{preset.Label} ({bitrate / 1000.0:0.#} Mbit/s)"),
            (Tr("Kodierer", "Encoder"), encoder),
            ("Monitor", o.MonitorId is null ? Tr("keiner (nur Spielaufnahme)", "none (game capture only)") : o.MonitorName ?? Tr("gewählt", "selected")),
            (Tr("Monitor-Auflösung", "Monitor resolution"), o.BaseWidth > 0 ? $"{o.BaseWidth}×{o.BaseHeight}" : Tr("automatisch", "automatic")),
            (Tr("Aufnahme-Auflösung", "Recording resolution"), resolution),
            (Tr("Bilder pro Sekunde", "Frames per second"), $"{o.Fps} FPS"),
            (Tr("Clip-Länge", "Clip length"), o.ClipSeconds < 120 ? Tr($"{o.ClipSeconds} Sekunden", $"{o.ClipSeconds} seconds") : Tr($"{o.ClipSeconds / 60.0:0.#} Minuten",
                $"{o.ClipSeconds / 60.0:0.#} minutes")),
            (Tr("Clip-Ordner", "Clip folder"), string.IsNullOrWhiteSpace(o.ClipFolder) ? "–" : o.ClipFolder),
            (Tr("Mikrofon", "Microphone"), mic),
            ("Discord", OnOff(o.Discord)),
            (o.IsImported ? Tr("Programm-Ton", "Program audio") : "Spotify & Browser", media),
            (Tr("Spuren", "Tracks"), string.Join(" · ", (o.ImportedTracks ?? Tracks(o)).Select(t => $"{t.Number} {t.Name}"))),
            (Tr("Clip-Taste", "Clip hotkey"), key),
            (Tr("Clip-Ton", "Clip sound"), sound),
            (Tr("Mit Windows starten", "Start with Windows"), OnOff(o.AutostartWithWindows)),
            (Tr("Im Tray starten", "Start in tray"), OnOff(o.StartInTray)),
            (Tr("Als Admin starten", "Start as admin"), OnOff(o.RunAsAdmin)),
            (Tr("Replaypuffer automatisch", "Replay buffer automatically"), OnOff(o.StartReplayBuffer)),
        });
        return list;
    }

    /// <summary>Speicher für den Replaypuffer (MB): Höchstbitrate × Länge + 25 % Luft.</summary>
    public static int ReplayBufferMegabytes(ObsSetupOptions options)
    {
        var preset = PresetFor(options.Quality);
        var mb = preset.MaxBitrate / 8.0 / 1000 * options.ClipSeconds * 1.25 + 64;
        return Math.Clamp((int)Math.Ceiling(mb), 512, 8192);
    }

    /// <summary>
    /// Überträgt das Setup in Clippys Einstellungen: Spur-Namen wie in OBS, Spur 1 (alles) aus und
    /// die Einzelspuren an, Clip-Ordner hinzufügen. Gibt true zurück, wenn der Ordner neu ist.
    /// </summary>
    public static bool ApplyToClippy(Settings.AppSettings settings, IReadOnlyList<ObsTrack> tracks, string? clipFolder)
    {
        settings.TrackNames = tracks.ToDictionary(t => t.Number - 1, t => t.Name);
        settings.TrackEnabledByDefault = tracks.ToDictionary(t => t.Number - 1, t => t.Kind != ObsAudioKind.Mix);
        return !string.IsNullOrWhiteSpace(clipFolder) && settings.AddClipFolder(clipFolder);
    }
}
