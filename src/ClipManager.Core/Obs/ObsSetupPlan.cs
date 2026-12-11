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
        new ObsQualityPreset(ObsQuality.Small, "Spart Platz", "Reicht für die meisten Clips", 6000, 8000),
        new ObsQualityPreset(ObsQuality.Medium, "Mittel", "Empfohlen, gute Qualität", 10000, 12000),
        new ObsQualityPreset(ObsQuality.High, "Hoch", "Für 1440p und schnelle Spiele", 20000, 25000),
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

    /// <summary>Browser, die nie mit aufgenommen werden (Kev: Edge ignorieren, ist eh auf jedem PC).</summary>
    public static bool IsIgnoredBrowser(ObsApp app) => string.Equals(app.Exe, "msedge.exe", StringComparison.OrdinalIgnoreCase);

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
            new(1, "Alles", ObsAudioKind.Mix),
            new(2, "Spiel", ObsAudioKind.Game),
        };

        if (!string.IsNullOrWhiteSpace(options.MicrophoneId))
        {
            list.Add(new(list.Count + 1, "Mikro", ObsAudioKind.Microphone));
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
        static string OnOff(bool on) => on ? "an" : "aus";
        var preset = PresetFor(o.Quality);
        var bitrate = o.Bitrate > 0 ? o.Bitrate : preset.Bitrate;
        var encoder = o.Encoder switch
        {
            ObsEncoderKind.Nvidia => "NVIDIA (NVENC)",
            ObsEncoderKind.Amd => "AMD (AMF)",
            _ => "Prozessor (x264)",
        };
        var (w, h) = OutputSize(o.BaseWidth, o.BaseHeight, o.OutputHeight);
        var resolution = o.BaseWidth > 0
            ? (o.OutputHeight > 0 && h < o.BaseHeight ? $"{w}×{h} ({h}p)" : $"{w}×{h} (wie der Monitor)")
            : "wie der Hauptmonitor";
        var mic = o.MicrophoneId is null ? "keins"
            : o.MicrophoneName ?? (o.MicrophoneId == "default" ? "Windows-Standard-Mikrofon" : "eigenes Gerät");
        var media = o.MediaApps.Count == 0 ? "aus" : "an (" + string.Join(", ", o.MediaApps.Select(a => a.Name)) + ")";
        var key = string.IsNullOrWhiteSpace(o.Hotkey) ? "keine"
            : ObsHotkeys.Describe(o.HotkeyLabel ?? ObsHotkeys.LabelOf(o.Hotkey), o.HotkeyCtrl, o.HotkeyShift, o.HotkeyAlt);
        var sound = string.IsNullOrWhiteSpace(o.ClipSound) ? "Standard"
            : System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(o.ClipSound.Replace('\\', '/').Split('/').Last()), @"^\d+\s+", "");
        var list = new List<(string, string)>();
        if (o.IsImported)
        {
            list.Add(("Profil", o.ProfileName ?? o.ProfileDir ?? "–"));
            list.Add(("Szenensammlung", o.SceneCollectionName ?? o.SceneCollectionFile ?? "–"));
        }

        list.AddRange(new List<(string, string)>
        {
            ("Qualität", o.QualityText ?? $"{preset.Label} ({bitrate / 1000.0:0.#} Mbit/s)"),
            ("Kodierer", encoder),
            ("Monitor", o.MonitorId is null ? "keiner (nur Spielaufnahme)" : o.MonitorName ?? "gewählt"),
            ("Monitor-Auflösung", o.BaseWidth > 0 ? $"{o.BaseWidth}×{o.BaseHeight}" : "automatisch"),
            ("Aufnahme-Auflösung", resolution),
            ("Bilder pro Sekunde", $"{o.Fps} FPS"),
            ("Clip-Länge", o.ClipSeconds < 120 ? $"{o.ClipSeconds} Sekunden" : $"{o.ClipSeconds / 60.0:0.#} Minuten"),
            ("Clip-Ordner", string.IsNullOrWhiteSpace(o.ClipFolder) ? "–" : o.ClipFolder),
            ("Mikrofon", mic),
            ("Discord", OnOff(o.Discord)),
            (o.IsImported ? "Programm-Ton" : "Spotify & Browser", media),
            ("Spuren", string.Join(" · ", (o.ImportedTracks ?? Tracks(o)).Select(t => $"{t.Number} {t.Name}"))),
            ("Clip-Taste", key),
            ("Clip-Ton", sound),
            ("Mit Windows starten", OnOff(o.AutostartWithWindows)),
            ("Im Tray starten", OnOff(o.StartInTray)),
            ("Als Admin starten", OnOff(o.RunAsAdmin)),
            ("Replaypuffer automatisch", OnOff(o.StartReplayBuffer)),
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
