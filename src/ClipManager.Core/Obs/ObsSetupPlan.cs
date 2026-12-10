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
    /// <summary>Anwendungs-Audioaufnahme Spotify.</summary>
    Spotify,
}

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
    public bool Discord { get; init; } = true;
    public bool Spotify { get; init; } = true;

    /// <summary>Taste zum Clippen, z.B. „F9“ (OBS-Name wird daraus gebaut), leer = keine.</summary>
    public string Hotkey { get; init; } = "F9";
    public bool HotkeyCtrl { get; init; }
    public bool HotkeyShift { get; init; }
    public bool HotkeyAlt { get; init; }

    /// <summary>Ordner mit clip-ton.lua, spiel-erfassung.lua und toene/ (null = keine Skripte).</summary>
    public string? ScriptsFolder { get; init; }

    /// <summary>Ton beim Clippen (WAV), null = Standard des Skripts.</summary>
    public string? ClipSound { get; init; }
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

    /// <summary>
    /// Spuren der Reihe nach: 1 alles, 2 Spiel, dann Mikro, Discord, Spotify – nur die gewählten,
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

        if (options.Spotify)
        {
            list.Add(new(list.Count + 1, "Spotify", ObsAudioKind.Spotify));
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

    /// <summary>Speicher für den Replaypuffer (MB): Höchstbitrate × Länge + 25 % Luft.</summary>
    public static int ReplayBufferMegabytes(ObsSetupOptions options)
    {
        var preset = PresetFor(options.Quality);
        var mb = preset.MaxBitrate / 8.0 / 1000 * options.ClipSeconds * 1.25 + 64;
        return Math.Clamp((int)Math.Ceiling(mb), 512, 8192);
    }

    /// <summary>OBS-Tastenname für eine Taste wie „F9“, „Pause“ oder „5“.</summary>
    public static string ObsKeyName(string key)
    {
        var k = key.Trim().ToUpperInvariant();
        return k switch
        {
            "PAUSE" => "OBS_KEY_PAUSE",
            "EINFG" or "INSERT" => "OBS_KEY_INSERT",
            "POS1" or "HOME" => "OBS_KEY_HOME",
            "ENDE" or "END" => "OBS_KEY_END",
            "BILD AUF" or "PAGEUP" => "OBS_KEY_PAGEUP",
            "BILD AB" or "PAGEDOWN" => "OBS_KEY_PAGEDOWN",
            "ROLLEN" or "SCROLLLOCK" => "OBS_KEY_SCROLLLOCK",
            _ when k.StartsWith("NUM ", StringComparison.Ordinal) && k.Length == 5 && char.IsDigit(k[4]) => $"OBS_KEY_NUM{k[4]}",
            _ => $"OBS_KEY_{k}",
        };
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

    /// <summary>Tasten zur Auswahl im Assistenten.</summary>
    public static IReadOnlyList<string> HotkeyChoices { get; } =
        Enumerable.Range(1, 12).Select(i => $"F{i}")
            .Concat(new[] { "Pause", "Einfg", "Pos1", "Ende", "Bild auf", "Bild ab", "Rollen" })
            .Concat(Enumerable.Range(0, 10).Select(i => $"Num {i}"))
            .ToList();
}
