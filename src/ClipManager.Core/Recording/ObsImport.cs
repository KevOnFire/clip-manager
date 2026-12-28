using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClipManager.Core.Obs;

namespace ClipManager.Core.Recording;

/// <summary>Was beim Übernehmen herauskam.</summary>
/// <param name="Notes">Was nicht oder anders mitkommt, in ganzen Sätzen für den Nutzer.</param>
public sealed record ObsImportResult(RecordingConfig Config, IReadOnlyList<string> Notes)
{
    public string ProfileName { get; init; } = "";
    public string ScenesName { get; init; } = "";

    /// <summary>Ton aus dem Skript <c>clip-ton.lua</c>, null = Skript nicht eingerichtet.</summary>
    public string? ClipSound { get; init; }
    public int ClipSoundVolume { get; init; } = 100;

    /// <summary>Spuren (ab 0), die in OBS keinen eigenen Namen haben.</summary>
    public IReadOnlyList<int> UnnamedTracks { get; init; } = [];
}

/// <summary>
/// Liest Profil und Szenensammlung aus OBS und macht daraus dieselben Einstellungen für Clippys eigene Aufnahme: Encoder, Bild, Tonquellen mit
/// Filtern, Spuren, Taste, Ordner. OBS selbst wird dabei nie verändert.
/// </summary>
public static class ObsImport
{
    /// <summary>OBS begrenzt den Puffer ohne feste Bitrate auf diesen Wert, wenn nichts eingestellt ist.</summary>
    private const int DefaultBufferMegabytes = 512;

    private const int ForceMono = 1 << 1;
    private const int MonitorOnly = 1;

    /// <summary>Tonfilter, die Clippys Aufnahme mitbringt. Alles andere in der Liste sind Bildfilter oder Zusatz-Plugins.</summary>
    private static readonly HashSet<string> AudioFilters = new(StringComparer.Ordinal)
    {
        "gain_filter", "basic_eq_filter", "noise_suppress_filter", "noise_suppress_filter_v2", "noise_gate_filter", "compressor_filter",
        "limiter_filter", "expander_filter", "upward_compressor_filter", "invert_polarity_filter", "vst_filter", "nvidia_audiofx_filter",
    };

    /// <summary>Bildfilter von OBS, bei einer Tonquelle nicht der Rede wert.</summary>
    private static readonly HashSet<string> VideoFilters = new(StringComparer.Ordinal)
    {
        "color_filter", "color_filter_v2", "crop_filter", "sharpness_filter", "sharpness_filter_v2", "scale_filter", "scroll_filter", "mask_filter",
        "mask_filter_v2", "clut_filter", "color_key_filter", "color_key_filter_v2", "chroma_key_filter", "chroma_key_filter_v2", "luma_key_filter",
        "luma_key_filter_v2", "gpu_delay", "async_delay_filter", "hdr_tonemap_filter", "nv_greenscreen_filter", "nv_background_blur_filter", "nv_blur_filter",
    };

    /// <summary>Quellen mit Ton, die eine Szene brauchen oder anderswo hingehören.</summary>
    private static readonly HashSet<string> OtherSound = new(StringComparer.Ordinal)
    {
        "ffmpeg_source", "browser_source", "dshow_input", "vlc_source", "ndi_source", "asio_input_capture",
    };

    /// <summary>null = Profil gibt es nicht oder ist nicht lesbar.</summary>
    /// <param name="root">Ordner der OBS-Einstellungen (<c>%AppData%\obs-studio</c>).</param>
    /// <param name="scenesFile">Dateiname der Szenensammlung ohne „.json“.</param>
    /// <param name="nvidia">Hat dieser PC eine NVIDIA-Karte? OBS nimmt sie im einfachen Modus dann von selbst, ohne es aufzuschreiben.</param>
    public static ObsImportResult? Read(string root, string profileDir, string scenesFile, bool nvidia = false)
    {
        var profile = Path.Combine(root, "basic", "profiles", profileDir);
        var basic = Path.Combine(profile, "basic.ini");
        if (!File.Exists(basic))
        {
            return null;
        }

        var scenesPath = ObsConfigWriter.SceneCollectionPath(root, scenesFile);
        return Convert(IniFile.Load(basic), LoadJson(Path.Combine(profile, "recordEncoder.json")), LoadJson(Path.Combine(profile, "streamEncoder.json")),
            LoadJson(scenesPath), profileDir, scenesFile, nvidia, ObsConfigReader.MajorVersion(root));
    }

    private static JsonObject? LoadJson(string path)
    {
        try
        {
            return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static ObsImportResult Convert(IniFile ini, JsonObject? recordEncoder, JsonObject? streamEncoder, JsonObject? scenes, string profileDir = "", string scenesFile = "",
        bool nvidia = false, int obsVersion = 0)
    {
        var notes = new List<string>();
        var config = new RecordingConfig();
        var simple = !Text(ini, "Output", "Mode", "Simple").Equals("Advanced", StringComparison.OrdinalIgnoreCase);
        ReadVideo(ini, config.Video);
        ReadOutput(ini, simple, config, recordEncoder, streamEncoder, nvidia, notes);
        config.Audio.SampleRate = Number(ini, "Audio", "SampleRate", 48000);
        config.Audio.Speakers = Text(ini, "Audio", "ChannelSetup", "Stereo");
        config.Hotkeys.Clip = ReadHotkey(ini, obsVersion);

        var tracks = ReadTracks(ini, simple, config);
        ReadScenes(scenes, config, tracks, notes);

        var name = Text(ini, "General", "Name", profileDir);
        var scenesName = Value(scenes?["name"], scenesFile);
        config.FromObs = new RecordingFromObs
        {
            Profile = name, Scenes = scenesName,
            Encoder = new RecordingEncoder { Id = config.Encoder.Id, Settings = (JsonObject)config.Encoder.Settings.DeepClone() },
        };
        var sound = ReadClipSound(scenes);
        return new ObsImportResult(config, notes)
        {
            ProfileName = name, ScenesName = scenesName, ClipSound = sound?.Path, ClipSoundVolume = sound?.Volume ?? 100,
            UnnamedTracks = [.. tracks.Where(t => TrackName(ini, t.Key) is null).Select(t => t.Value)],
        };
    }

    // ---------- Profil ----------

    private static void ReadVideo(IniFile ini, RecordingVideo video)
    {
        video.BaseWidth = Number(ini, "Video", "BaseCX", 0);
        video.BaseHeight = Number(ini, "Video", "BaseCY", 0);
        video.OutputWidth = Number(ini, "Video", "OutputCX", 0);
        video.OutputHeight = Number(ini, "Video", "OutputCY", 0);
        (video.FpsNum, video.FpsDen) = Number(ini, "Video", "FPSType", 0) switch
        {
            1 => (Number(ini, "Video", "FPSInt", 30), 1),
            2 => (Number(ini, "Video", "FPSNum", 30), Math.Max(1, Number(ini, "Video", "FPSDen", 1))),
            _ => Text(ini, "Video", "FPSCommon", "30") switch
            {
                "10" => (10, 1), "20" => (20, 1), "24 NTSC" => (24000, 1001), "25 PAL" => (25, 1), "29.97" => (30000, 1001),
                "48" => (48, 1), "50 PAL" => (50, 1), "59.94" => (60000, 1001), "60" => (60, 1), _ => (30, 1),
            },
        };
        video.Scale = Text(ini, "Video", "ScaleType", "bicubic");
        video.Format = Text(ini, "Video", "ColorFormat", "NV12");
        video.Space = Text(ini, "Video", "ColorSpace", "709");
        video.Range = Text(ini, "Video", "ColorRange", "Partial");
        video.SdrWhite = Number(ini, "Video", "SdrWhiteLevel", 300);
        video.HdrPeak = Number(ini, "Video", "HdrNominalPeakLevel", 1000);
    }

    private static void ReadOutput(IniFile ini, bool simple, RecordingConfig config, JsonObject? recordEncoder, JsonObject? streamEncoder, bool nvidia, List<string> notes)
    {
        var section = simple ? "SimpleOutput" : "AdvOut";
        config.Clip.Seconds = Math.Clamp(Number(ini, section, "RecRBTime", 20), 5, 3600);
        config.Clip.Folder = Text(ini, section, simple ? "FilePath" : "RecFilePath", "").Replace('/', '\\');
        if (config.Clip.Folder.Length == 0)
        {
            // Nie umgestellt: Dann steht er nicht in der Datei, und OBS nimmt den Videos-Ordner
            config.Clip.Folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (config.Clip.Folder.Length == 0)
            {
                notes.Add(Tr("In OBS ist kein Ordner für die Clips eingestellt. Such dir unter „Clip“ einen aus.",
                    "OBS has no folder set for clips. Pick one under “Clip”."));
            }
        }

        config.Clip.Extension = Text(ini, section, "RecFormat2", "hybrid_mp4") switch
        {
            "mkv" => "mkv",
            "mov" or "fragmented_mov" or "hybrid_mov" => "mov",
            _ => "mp4",
        };
        if (simple)
        {
            config.Encoder = SimpleEncoder(ini, config.Video, nvidia);
            config.Audio.Encoder = Text(ini, section, "RecAudioEncoder", "aac") == "opus" ? "ffmpeg_opus" : "";
        }
        else
        {
            var id = Text(ini, section, "RecEncoder", "none");
            var fromStream = id.Equals("none", StringComparison.OrdinalIgnoreCase);
            if (IsCustomOutput(ini))
            {
                notes.Add(Tr("In OBS nimmst du über „Benutzerdefinierte Ausgabe (FFmpeg)“ auf. Das gibt es hier nicht, Clippy nimmt dafür deine Encoder-Einstellungen aus dem Bereich Streaming.",
                    "In OBS you record with “Custom Output (FFmpeg)”. That doesn't exist here, so Clippy uses your encoder settings from the Streaming " +
                    "section instead."));
                fromStream = true;
            }

            config.Encoder = NewNames(fromStream ? Text(ini, section, "Encoder", "obs_x264") : id, (fromStream ? streamEncoder : recordEncoder) ?? []);
            ReadRescale(ini, fromStream ? "Rescale" : "RecRescale", config.Video);
            var audio = Text(ini, section, "RecAudioEncoder", "");
            config.Audio.Encoder = audio is "" or "none" or "ffmpeg_aac" or "CoreAudio_AAC" or "libfdk_aac" ? "" : audio;
        }

        if (config.Clip.Extension != "mkv" && config.Audio.Encoder.StartsWith("ffmpeg_pcm", StringComparison.Ordinal))
        {
            config.Audio.Encoder = "";
            notes.Add(Tr("Unkomprimierter Ton (PCM) geht in MP4-Clips nicht überall, Clippy nimmt dafür AAC.",
                "Uncompressed audio (PCM) doesn't work everywhere in MP4 clips, so Clippy uses AAC instead."));
        }

        // Bei fester Bitrate rechnet OBS selbst aus, wie viel Speicher es braucht. Sonst gilt die eingestellte Grenze
        config.Clip.MaxMegabytes = HasFixedRate(config.Encoder.Settings) ? 0 : Number(ini, section, "RecRBSize", DefaultBufferMegabytes);
    }

    /// <summary>„Benutzerdefinierte Ausgabe (FFmpeg)“ im erweiterten Modus.</summary>
    private static bool IsCustomOutput(IniFile ini) => Text(ini, "AdvOut", "RecType", "Standard") != "Standard";

    private static bool HasFixedRate(JsonObject encoder) =>
        Value(encoder["rate_control"], "CBR").ToUpperInvariant() is "CBR" or "VBR" or "ABR";

    /// <summary>Eigene Größe nur für die Aufnahme („Ausgabe umskalieren“).</summary>
    private static void ReadRescale(IniFile ini, string prefix, RecordingVideo video)
    {
        var on = Number(ini, "AdvOut", prefix + "Filter", 0) != 0
            || Text(ini, "AdvOut", prefix == "Rescale" ? "UseRescale" : "RecUseRescale", "false") == "true";
        var size = Text(ini, "AdvOut", prefix + "Res", "").Split('x');
        if (on && size.Length == 2 && int.TryParse(size[0], out var w) && int.TryParse(size[1], out var h) && w >= 32 && h >= 32)
        {
            (video.OutputWidth, video.OutputHeight) = (w, h);
        }
    }

    /// <summary>Der einfache Modus hat keine eigene Encoder-Datei, OBS rechnet die Werte aus der Qualität aus. Hier genauso.</summary>
    private static RecordingEncoder SimpleEncoder(IniFile ini, RecordingVideo video, bool nvidia)
    {
        var quality = Text(ini, "SimpleOutput", "RecQuality", "Stream");
        var stream = quality is "Stream" or "Lossless";
        var name = Text(ini, "SimpleOutput", stream ? "StreamEncoder" : "RecEncoder", nvidia ? "nvenc" : "x264");
        var id = name switch
        {
            "qsv" => "obs_qsv11_v2", "qsv_av1" => "obs_qsv11_av1", "amd" => "h264_texture_amf", "amd_hevc" => "h265_texture_amf", "amd_av1" => "av1_texture_amf",
            "nvenc" => "obs_nvenc_h264_tex", "nvenc_hevc" => "obs_nvenc_hevc_tex", "nvenc_av1" => "obs_nvenc_av1_tex", _ => "obs_x264",
        };
        var settings = new JsonObject();
        if (stream)
        {
            settings["rate_control"] = "CBR";
            settings["bitrate"] = Number(ini, "SimpleOutput", "VBitrate", 6000);
            if (id.Contains("nvenc"))
            {
                settings["preset"] = Text(ini, "SimpleOutput", "NVENCPreset2", "p5");
            }
            else if (id == "obs_x264")
            {
                settings["preset"] = Text(ini, "SimpleOutput", "Preset", "veryfast");
            }

            return new RecordingEncoder { Id = id, Settings = settings };
        }

        // Kleinere Bilder brauchen bei gleichem Eindruck einen besseren Wert (SimpleOutput::CalcCRF in OBS)
        var lowCpu = name == "x264_lowcpu";
        var level = (quality == "HQ" ? 16 : 23) - (lowCpu ? 2 : 0);
        var diagonal = Math.Sqrt((double)video.OutputWidth * video.OutputWidth + (double)video.OutputHeight * video.OutputHeight);
        level -= (int)((1 - Math.Min(2000, diagonal) / 2000) * 10);
        if (id == "obs_x264")
        {
            (settings["rate_control"], settings["crf"], settings["preset"]) = ("CRF", level, lowCpu ? "ultrafast" : "veryfast");
        }
        else if (id == "obs_qsv11_v2")
        {
            (settings["rate_control"], settings["icq_quality"]) = ("ICQ", level);
        }
        else
        {
            (settings["rate_control"], settings["cqp"]) = ("CQP", level);
            if (id.Contains("amf"))
            {
                settings["preset"] = "quality";
            }
        }

        settings["profile"] = id is "obs_nvenc_hevc_tex" or "obs_nvenc_av1_tex" ? "main" : "high";
        return new RecordingEncoder { Id = id, Settings = settings };
    }

    /// <summary>Vor OBS 31 hießen der NVIDIA-Encoder und zwei seiner Werte anders. Übersetzt, so wie OBS es selbst auch macht.</summary>
    private static RecordingEncoder NewNames(string id, JsonObject settings)
    {
        settings = (JsonObject)settings.DeepClone();
        var now = id switch
        {
            "jim_nvenc" or "ffmpeg_nvenc" => "obs_nvenc_h264_tex",
            "jim_hevc_nvenc" or "ffmpeg_hevc_nvenc" => "obs_nvenc_hevc_tex",
            "jim_av1_nvenc" => "obs_nvenc_av1_tex",
            "obs_qsv11" => "obs_qsv11_v2",
            "amd_amf_h264" => "h264_texture_amf",
            _ => id,
        };
        if (now != id && now.Contains("nvenc"))
        {
            settings["preset"] = Value(settings["preset2"], "p5");
            settings["adaptive_quantization"] = ObsValue.Flag(settings["psycho_aq"]) ?? true;
            settings.Remove("preset2");
            settings.Remove("psycho_aq");
        }

        return new RecordingEncoder { Id = now, Settings = settings };
    }

    private static RecordingHotkey? ReadHotkey(IniFile ini, int obsVersion)
    {
        try
        {
            if (ObsConfigReader.ClipHotkeys(ini, obsVersion)?.OfType<JsonObject>().FirstOrDefault() is { } binding && Value(binding["key"], "") is { Length: > 0 } key)
            {
                return new RecordingHotkey
                {
                    Key = key, Ctrl = Flag(binding["control"]), Shift = Flag(binding["shift"]), Alt = Flag(binding["alt"]), Win = Flag(binding["command"]),
                };
            }
        }
        catch (JsonException)
        {
            // Kaputter Eintrag: dann eben ohne Taste
        }

        return null;
    }

    /// <summary>
    /// Spuren wie im Clip von OBS: nur die angehakten, der Reihe nach. Ergebnis: OBS-Spur (0 bis 5) zu unserer Spur.
    /// </summary>
    private static Dictionary<int, int> ReadTracks(IniFile ini, bool simple, RecordingConfig config)
    {
        var asStream = simple && Text(ini, "SimpleOutput", "RecQuality", "Stream") == "Stream";
        var mask = asStream ? 1 : Number(ini, simple ? "SimpleOutput" : "AdvOut", !simple && IsCustomOutput(ini) ? "FFAudioMixes" : "RecTracks", 1);
        if ((mask & 0x3F) == 0)
        {
            mask = 1;
        }

        var map = new Dictionary<int, int>();
        for (var i = 0; i < RecordingConfig.MaxTracks; i++)
        {
            if ((mask >> i & 1) == 0)
            {
                continue;
            }

            map[i] = config.Audio.Tracks.Count;
            config.Audio.Tracks.Add(new RecordingTrack
            {
                Name = TrackName(ini, i) ?? (i == 0 ? Tr("Alles", "Everything") : Tr($"Spur {i + 1}", $"Track {i + 1}")),

                // Im einfachen Modus gilt die eingestellte Bitrate nur für „Wie Stream“, sonst nimmt OBS immer 192
                Bitrate = asStream ? Number(ini, "SimpleOutput", "ABitrate", 160) : simple ? 192 : Number(ini, "AdvOut", $"Track{i + 1}Bitrate", 160),
            });
        }

        return map;
    }

    private static string? TrackName(IniFile ini, int track) => ini.GetText("AdvOut", $"Track{track + 1}Name")?.Trim() is { Length: > 0 } name ? name : null;

    // ---------- Szene ----------

    private static void ReadScenes(JsonObject? scenes, RecordingConfig config, Dictionary<int, int> tracks, List<string> notes)
    {
        if (scenes is null)
        {
            notes.Add(Tr("Die Szenensammlung ließ sich nicht lesen, deshalb fehlen Tonquellen und Filter.",
                "The scene collection couldn't be read, so audio sources and filters are missing."));
            return;
        }

        var all = ((scenes["sources"] as JsonArray)?.OfType<JsonObject>() ?? []).Concat((scenes["groups"] as JsonArray)?.OfType<JsonObject>() ?? [])
            .GroupBy(s => Value(s["name"], "")).ToDictionary(g => g.Key, g => g.First());
        var current = Value(scenes["current_program_scene"], Value(scenes["current_scene"], ""));
        var visible = new List<JsonObject>();
        var hidden = new List<string>();
        Collect(current, all, visible, hidden, []);

        // Hier ausgeblendet, in einer eingebetteten Szene aber zu hören
        hidden = [.. hidden.Distinct().Where(name => visible.All(s => Value(s["name"], "") != name))];
        ReadPicture(visible, config.Video, notes);

        // Der Reihe nach wie im Mixer von OBS: erst die festen Geräte, dann die Quellen der Szene
        var fixedDevices = new[] { "DesktopAudioDevice1", "DesktopAudioDevice2", "AuxAudioDevice1", "AuxAudioDevice2", "AuxAudioDevice3", "AuxAudioDevice4" }
            .Select(k => scenes[k]).OfType<JsonObject>();
        // Je Spiel eine eigene Spielaufnahme haben viele, aber nur bei manchen ist „Audio erfassen“ an
        var games = visible.Where(s => Id(s) == "game_capture").ToList();
        var game = games.Find(CapturesSound) ?? games.FirstOrDefault();
        foreach (var source in fixedDevices.Concat(visible))
        {
            var id = Id(source);
            var name = Value(source["name"], Tr("Ton", "Audio"));
            switch (id)
            {
                case RecordingSourceKind.Microphone or RecordingSourceKind.Speakers or RecordingSourceKind.Program:
                    Add(config, source, id, tracks, notes);
                    break;
                case "game_capture" when source == game && CapturesSound(source):
                    Add(config, source, RecordingSourceKind.Game, tracks, notes);
                    break;
                case "game_capture" when source != game:
                    notes.Add(Tr($"„{name}“: Clippy nimmt immer genau ein Spiel auf, eine zweite Spielaufnahme braucht es nicht.",
                        $"“{name}”: Clippy always records exactly one game, so a second game capture isn't needed."));
                    break;
                case "window_capture" when CapturesSound(source):
                    notes.Add(Tr($"„{name}“ (Fensteraufnahme) kommt nicht mit. Den Ton eines Programms kannst du als eigene Tonquelle hinzufügen.",
                        $"“{name}” (window capture) isn't carried over. You can add a program's audio as its own audio source."));
                    break;
                default:
                    if (OtherSound.Contains(id))
                    {
                        notes.Add(Tr($"„{name}“ kommt nicht mit: Medien, Browser und Kameras gehören in eine Szene, die gibt es hier nicht.",
                            $"“{name}” isn't carried over: media, browsers and cameras belong in a scene, which doesn't exist here."));
                    }

                    break;
            }
        }

        if (hidden.Count > 0)
        {
            notes.Add(Tr($"In OBS ausgeblendet und deshalb nicht dabei: {string.Join(", ", hidden.Select(h => $"„{h}“"))}.",
                $"Hidden in OBS and therefore not included: {string.Join(", ", hidden.Select(h => $"“{h}”"))}."));
        }

        if (config.Sources.All(s => s.ObsId != RecordingSourceKind.Game) && config.Video.Source != RecordingPicture.Monitor
            && config.Sources.All(s => s.ObsId != RecordingSourceKind.Speakers))
        {
            notes.Add(Tr("In OBS wird der Ton des Spiels nicht aufgenommen, das bleibt so. Du kannst ihn unter „Tonquelle hinzufügen“ dazunehmen.",
                "OBS doesn't record the game's audio, and it stays that way. You can add it under “Add audio source”."));
        }
    }

    /// <summary>Sichtbare Quellen der Szene, auch aus Gruppen und eingebetteten Szenen. Unsichtbare liefern in OBS keinen Ton.</summary>
    private static void Collect(string scene, Dictionary<string, JsonObject> all, List<JsonObject> visible, List<string> hidden, HashSet<string> seen)
    {
        if (!seen.Add(scene) || !all.TryGetValue(scene, out var source))
        {
            return;
        }

        // OBS speichert die unterste Quelle zuerst. Oben liegende zählen beim Bild mehr
        foreach (var item in ((Child(source["settings"], "items") as JsonArray)?.OfType<JsonObject>() ?? []).Reverse())
        {
            if (Flag(item["group_item_backup"]) || !all.TryGetValue(Value(item["name"], ""), out var child))
            {
                continue;
            }

            var name = Value(item["name"], "");
            if (ObsValue.Flag(item["visible"]) == false)
            {
                if (Id(child) is "scene" or "group")
                {
                    // Mit der Gruppe ist auch alles darin stumm
                    var inside = new List<JsonObject>();
                    Collect(name, all, inside, hidden, [.. seen]);
                    hidden.AddRange(inside.Where(HasSound).Select(s => Value(s["name"], "")));
                }
                else if (HasSound(child))
                {
                    hidden.Add(name);
                }
            }
            else if (Id(child) is "scene" or "group")
            {
                Collect(name, all, visible, hidden, seen);
            }
            else if (!visible.Contains(child))
            {
                visible.Add(child);
            }
        }
    }

    private static bool HasSound(JsonObject source) => Id(source) is RecordingSourceKind.Microphone or RecordingSourceKind.Speakers or RecordingSourceKind.Program
        || CapturesSound(source);

    private static bool CapturesSound(JsonObject source) => Id(source) is "game_capture" or "window_capture" && Flag(Child(source["settings"], "capture_audio"));

    private static void ReadPicture(List<JsonObject> visible, RecordingVideo video, List<string> notes)
    {
        var game = visible.FirstOrDefault(s => Id(s) == "game_capture");
        var monitor = visible.FirstOrDefault(s => Id(s) == "monitor_capture");
        video.Source = game is null ? monitor is null ? RecordingPicture.Game : RecordingPicture.Monitor
            : monitor is null ? RecordingPicture.Game : RecordingPicture.GameOrMonitor;
        if (game?["settings"] is JsonObject gameSettings)
        {
            // Welches Fenster, sucht Clippy selbst aus. „Beliebige Vollbildanwendung“ hatte sich auch mal Clippy geschnappt
            video.GameSettings = Without(gameSettings, "capture_mode", "window", "priority", "capture_audio", "hotkeys");
        }

        if (monitor?["settings"] is JsonObject monitorSettings)
        {
            video.MonitorId = Value(monitorSettings["monitor_id"], "");
            video.MonitorSettings = Without(monitorSettings, "monitor_id", "monitor", "capture_audio");
        }

        if (game is null && monitor is null)
        {
            notes.Add(Tr("In deiner Szene ist weder eine Spiel- noch eine Bildschirmaufnahme, Clippy nimmt das Spiel auf.",
                "Your scene has neither a game nor a display capture, so Clippy records the game."));
        }

        var overlays = visible.Where(s => Id(s) is "image_source" or "text_gdiplus" or "text_gdiplus_v2" or "text_gdiplus_v3" or "color_source" or "color_source_v3" or "slideshow" or "slideshow_v2")
            .Select(s => Tr($"„{Value(s["name"], "")}“", $"“{Value(s["name"], "")}”")).ToList();
        if (overlays.Count > 0)
        {
            notes.Add(Tr($"Bilder und Texte über dem Spiel kommen nicht mit: {string.Join(", ", overlays)}. Die gehen später im Editor.",
                $"Images and text over the game aren't carried over: {string.Join(", ", overlays)}. You can add those later in the editor."));
        }
    }

    private static JsonObject Without(JsonObject settings, params string[] names)
    {
        var copy = (JsonObject)settings.DeepClone();
        foreach (var name in names)
        {
            copy.Remove(name);
        }

        return copy;
    }

    private static void Add(RecordingConfig config, JsonObject source, string obsId, Dictionary<int, int> tracks, List<string> notes)
    {
        var name = Value(source["name"], Tr("Ton", "Audio"));
        var mixers = Integer(source["mixers"], 0x3F);
        var settings = obsId == RecordingSourceKind.Game ? [] : (JsonObject?)(source["settings"] as JsonObject)?.DeepClone() ?? [];
        var strip = new RecordingSource
        {
            Key = config.NewKey(), Name = config.FreeName(name), ObsId = obsId, Settings = settings,
            Volume = Math.Clamp(Real(source["volume"], 1), 0, 20), Muted = Flag(source["muted"]),
            Mixers = tracks.Where(t => (mixers >> t.Key & 1) != 0).Aggregate(0, (bits, t) => bits | 1 << t.Value),
            Sync = (int)Math.Clamp(Real(source["sync"], 0) / 1_000_000, -20000, 20000), // OBS zählt in Nanosekunden
            Balance = Math.Clamp(Real(source["balance"], 0.5), 0, 1), Mono = (Integer(source["flags"], 0) & ForceMono) != 0,
        };
        if (Integer(source["monitoring_type"], 0) == MonitorOnly)
        {
            strip.Muted = true;
            notes.Add(Tr($"„{name}“ steht in OBS auf „Nur Monitoring“ und kommt dort nicht in den Clip. Hier ist die Quelle deshalb stumm.",
                $"“{name}” is set to “Monitor Only” in OBS and doesn't end up in the clip there. That's why the source is muted here."));
        }

        if (Flag(source["push-to-talk"]) || Flag(source["push-to-mute"]))
        {
            notes.Add(Tr($"„{name}“: Die Sprechtaste aus OBS gibt es hier nicht, die Quelle nimmt immer auf.",
                $"“{name}”: Push-to-talk from OBS doesn't exist here, the source always records."));
        }

        foreach (var filter in (source["filters"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var plain = Value(filter["id"], "");
            var id = Value(filter["versioned_id"], plain);
            var filterName = Value(filter["name"], plain);
            if (AudioFilters.Contains(plain) || AudioFilters.Contains(id))
            {
                strip.Filters.Add(new RecordingFilter
                {
                    Name = filterName, Id = id, Enabled = ObsValue.Flag(filter["enabled"]) ?? true,
                    Settings = (JsonObject?)(filter["settings"] as JsonObject)?.DeepClone() ?? [],
                });
            }
            else if (!VideoFilters.Contains(plain))
            {
                notes.Add(Tr($"Filter „{filterName}“ auf „{name}“ kommt aus einem OBS-Zusatz und geht hier nicht.",
                    $"Filter “{filterName}” on “{name}” comes from an OBS add-on and doesn't work here."));
            }
        }

        config.Sources.Add(strip);
    }

    private static (string Path, int Volume)? ReadClipSound(JsonObject? scenes)
    {
        var script = (Child(scenes?["modules"], "scripts-tool") as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(s => Value(s["path"], "").EndsWith("clip-ton.lua", StringComparison.OrdinalIgnoreCase));
        if (script is null)
        {
            return null;
        }

        var settings = script["settings"] as JsonObject;
        var folder = Value(script["path"], "").Replace('\\', '/');
        var sound = Value(settings?["sound"], folder[..^"clip-ton.lua".Length] + "toene/" + ObsScripts.ClipSoundFile);
        return (sound.Replace('/', '\\'), Math.Clamp(Integer(settings?["volume"], 100), 0, 100));
    }

    // ---------- Werte lesen ----------

    private static string Id(JsonObject source) => Value(source["id"], "");

    private static string Text(IniFile ini, string section, string key, string otherwise) => ini.GetText(section, key) is { Length: > 0 } text ? text.Trim() : otherwise;

    private static int Number(IniFile ini, string section, string key, int otherwise) =>
        int.TryParse(ini.Get(section, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : otherwise;

    /// <summary>In fremden Dateien steht manchmal etwas anderes als erwartet, zum Beispiel eine Liste statt eines Objekts.</summary>
    private static JsonNode? Child(JsonNode? node, string name) => (node as JsonObject)?[name];

    private static string Value(JsonNode? node, string otherwise) => ObsValue.Text(node) is { Length: > 0 } text ? text : otherwise;

    private static bool Flag(JsonNode? node) => ObsValue.Flag(node) ?? false;

    private static double Real(JsonNode? node, double otherwise) => ObsValue.Number(node) ?? otherwise;

    private static int Integer(JsonNode? node, int otherwise) => (int)Math.Clamp(Real(node, otherwise), int.MinValue, int.MaxValue);
}
