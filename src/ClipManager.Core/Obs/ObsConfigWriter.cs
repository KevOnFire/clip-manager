using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClipManager.Core.Obs;

/// <summary>Was der Assistent geschrieben hat.</summary>
public sealed record ObsSetupResult(
    string ProfileFolder,
    string SceneCollectionFile,
    IReadOnlyList<string> UserConfigFiles,
    IReadOnlyList<ObsTrack> Tracks,
    string? BackupFolder);

/// <summary>
/// Schreibt ein fertiges OBS-Setup als Dateien: Profil „Clippy“ (basic.ini + recordEncoder.json),
/// Szenensammlung „Clippy“ (Spielaufnahme, Mikro, Discord, Spotify/Browser, Skripte) und stellt OBS darauf um.
/// OBS muss dabei geschlossen sein, sonst überschreibt es die Dateien beim Beenden wieder.
/// Andere Profile und Szenensammlungen bleiben unangetastet; was ersetzt wird, kommt vorher in eine Sicherung.
/// </summary>
public static class ObsConfigWriter
{
    /// <summary>Standardordner der OBS-Einstellungen: %AppData%\obs-studio.</summary>
    public static string DefaultConfigRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio");

    public static string ProfileFolder(string root) => Path.Combine(root, "basic", "profiles", ObsSetupPlan.ProfileName);

    public static string SceneCollectionFile(string root) => Path.Combine(root, "basic", "scenes", ObsSetupPlan.SceneCollectionName + ".json");

    /// <summary>
    /// Dateien mit den Programm-Einstellungen (welches Profil, Tray …). Seit OBS 31 user.ini, davor global.ini.
    /// Es werden alle vorhandenen genommen; gibt es keine, die passende für die Version.
    /// </summary>
    public static IReadOnlyList<string> UserConfigFiles(string root, int obsMajorVersion)
    {
        var files = new[] { "user.ini", "global.ini" }
            .Select(f => Path.Combine(root, f))
            .Where(File.Exists)
            .ToList();
        if (files.Count == 0)
        {
            files.Add(Path.Combine(root, obsMajorVersion >= 31 ? "user.ini" : "global.ini"));
        }

        return files;
    }

    /// <summary>Gibt es schon ein Clippy-Profil (Assistent lief schon mal)?</summary>
    public static bool HasClippyProfile(string root) => ObsConfigReader.FindProfileFolder(root) is not null;

    public static ObsSetupResult Write(string root, ObsSetupOptions options, string? backupRoot, DateTime now)
    {
        var tracks = ObsSetupPlan.Tracks(options);
        var profileDir = ProfileFolder(root);
        var sceneFile = SceneCollectionFile(root);
        var userFiles = UserConfigFiles(root, options.ObsMajorVersion);

        var backup = Backup(backupRoot, now, profileDir, sceneFile, userFiles);

        // Profil: vorhandene basic.ini weiterverwenden (z.B. Stream-Einstellungen), nur unsere Werte setzen.
        Directory.CreateDirectory(profileDir);
        var basicPath = Path.Combine(profileDir, "basic.ini");
        var basic = IniFile.Load(basicPath);
        ApplyProfile(basic, options, tracks);
        basic.Save(basicPath);
        WriteJson(Path.Combine(profileDir, "recordEncoder.json"), EncoderSettings(options));

        Directory.CreateDirectory(Path.GetDirectoryName(sceneFile)!);
        WriteJson(sceneFile, SceneCollection(options, tracks));

        foreach (var file in userFiles)
        {
            var ini = IniFile.Load(file);
            ApplyUserConfig(ini);
            ini.Save(file);
        }

        return new ObsSetupResult(profileDir, sceneFile, userFiles, tracks, backup);
    }

    /// <summary>
    /// Ändert eine Einstellung eines Skripts in der Szenensammlung „Clippy“ (z.B. Clip-Ton, auto_replay).
    /// Gibt false zurück, wenn es die Sammlung oder das Skript nicht gibt. OBS muss zu sein.
    /// </summary>
    public static bool SetScriptSetting(string root, string scriptFile, string key, JsonNode? value,
        string? sceneCollectionFile = null, string? scriptsFolder = null)
    {
        var path = SceneCollectionPath(root, sceneCollectionFile);
        if (!File.Exists(path))
        {
            return false;
        }

        var json = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        if (json is null)
        {
            return false;
        }

        var scripts = json["modules"]?["scripts-tool"] as JsonArray;
        var entry = scripts?.OfType<JsonObject>().FirstOrDefault(s =>
            ((string?)s["path"])?.Replace('\\', '/').EndsWith("/" + scriptFile, StringComparison.OrdinalIgnoreCase) == true);
        if (entry is null)
        {
            // Eigene Szenensammlung ohne das Clippy-Skript: eintragen, wenn wir wissen, wo es liegt
            if (string.IsNullOrWhiteSpace(scriptsFolder))
            {
                return false;
            }

            if (json["modules"] is not JsonObject modules)
            {
                modules = new JsonObject();
                json["modules"] = modules;
            }

            if (modules["scripts-tool"] is not JsonArray list)
            {
                list = new JsonArray();
                modules["scripts-tool"] = list;
            }

            entry = new JsonObject { ["path"] = scriptsFolder.Replace('\\', '/').TrimEnd('/') + "/" + scriptFile, ["settings"] = new JsonObject() };
            list.Add(entry);
            KeepOriginal(path);
        }

        if (entry["settings"] is not JsonObject settings)
        {
            settings = new JsonObject();
            entry["settings"] = settings;
        }

        settings[key] = value;
        WriteJson(path, json);
        return true;
    }

    /// <summary>Ist ein Skript in der Szenensammlung eingetragen, und zwar das aus Clippys Ordner?</summary>
    public static ObsScriptState GetScriptState(string root, string scriptFile, string scriptsFolder, string? sceneCollectionFile)
    {
        var path = SceneCollectionPath(root, sceneCollectionFile);
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject json)
            {
                return ObsScriptState.NoCollection;
            }

            var entries = ScriptEntries(json, scriptFile);
            return entries.Count == 0 ? ObsScriptState.Missing
                : entries.Exists(s => SamePath((string?)s["path"], ScriptPath(scriptsFolder, scriptFile))) ? ObsScriptState.Ready
                : ObsScriptState.OtherCopy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return ObsScriptState.NoCollection;
        }
    }

    /// <summary>
    /// Skript aus Clippys Ordner in die Szenensammlung eintragen. Steht dort schon eine andere Kopie davon (von Hand
    /// eingebunden), zeigt der Eintrag danach auf Clippys Fassung und behält seine Einstellungen. Nur bei geschlossenem OBS.
    /// </summary>
    public static bool EnsureScript(string root, string scriptFile, string scriptsFolder, string? sceneCollectionFile)
    {
        var path = SceneCollectionPath(root, sceneCollectionFile);
        if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject json)
        {
            return false;
        }

        var target = ScriptPath(scriptsFolder, scriptFile);
        var entries = ScriptEntries(json, scriptFile);
        if (entries.Exists(s => SamePath((string?)s["path"], target)))
        {
            return true;
        }

        if (entries.Count > 0)
        {
            entries[0]["path"] = target;
        }
        else
        {
            if (json["modules"] is not JsonObject modules)
            {
                json["modules"] = modules = new JsonObject();
            }

            if (modules["scripts-tool"] is not JsonArray list)
            {
                modules["scripts-tool"] = list = new JsonArray();
            }

            list.Add(new JsonObject { ["path"] = target, ["settings"] = new JsonObject() });
        }

        KeepOriginal(path);
        WriteJson(path, json);
        return true;
    }

    private static string ScriptPath(string scriptsFolder, string scriptFile) =>
        scriptsFolder.Replace('\\', '/').TrimEnd('/') + "/" + scriptFile;

    private static bool SamePath(string? a, string b) => string.Equals(a?.Replace('\\', '/'), b, StringComparison.OrdinalIgnoreCase);

    private static List<JsonObject> ScriptEntries(JsonObject json, string scriptFile) =>
        ((json["modules"] as JsonObject)?["scripts-tool"] as JsonArray)?.OfType<JsonObject>()
        .Where(s => ((string?)s["path"])?.Replace('\\', '/').EndsWith("/" + scriptFile, StringComparison.OrdinalIgnoreCase) == true)
        .ToList() ?? [];

    /// <summary>Pfad einer Szenensammlung (null = Clippys eigene).</summary>
    public static string SceneCollectionPath(string root, string? sceneCollectionFile) =>
        sceneCollectionFile is null ? SceneCollectionFile(root) : Path.Combine(root, "basic", "scenes", sceneCollectionFile + ".json");

    /// <summary>Bevor Clippy eine fremde Datei zum ersten Mal ändert: Kopie „….vor-clippy“ daneben.</summary>
    private static void KeepOriginal(string path)
    {
        var copy = path + ".vor-clippy";
        if (!File.Exists(copy))
        {
            File.Copy(path, copy);
        }
    }

    /// <summary>Tray-Einstellung in OBS: beim Start nur als Symbol unten rechts, Minimieren geht in den Tray.</summary>
    public static void SetTray(string root, int obsMajorVersion, bool toTray)
    {
        foreach (var file in UserConfigFiles(root, obsMajorVersion))
        {
            var ini = IniFile.Load(file);
            ini.Set("BasicWindow", "SysTrayEnabled", true);
            ini.Set("BasicWindow", "SysTrayWhenStarted", toTray);
            ini.Set("BasicWindow", "SysTrayMinimizeToTray", toTray);
            ini.Save(file);
        }
    }

    /// <summary>Steht OBS gerade auf „im Tray starten“?</summary>
    public static bool IsTrayEnabled(string root, int obsMajorVersion) =>
        UserConfigFiles(root, obsMajorVersion)
            .Where(File.Exists)
            .Select(f => IniFile.Load(f).Get("BasicWindow", "SysTrayWhenStarted"))
            .Any(v => string.Equals(v, "true", StringComparison.OrdinalIgnoreCase));

    public static void ApplyProfile(IniFile ini, ObsSetupOptions options, IReadOnlyList<ObsTrack> tracks)
    {
        ini.Set("General", "Name", ObsSetupPlan.ProfileName);

        if (options.BaseWidth > 0 && options.BaseHeight > 0)
        {
            var (ow, oh) = ObsSetupPlan.OutputSize(options.BaseWidth, options.BaseHeight, options.OutputHeight);
            ini.Set("Video", "BaseCX", options.BaseWidth);
            ini.Set("Video", "BaseCY", options.BaseHeight);
            ini.Set("Video", "OutputCX", ow);
            ini.Set("Video", "OutputCY", oh);
        }

        ini.Set("Video", "FPSType", 0);
        ini.Set("Video", "FPSCommon", options.Fps.ToString(CultureInfo.InvariantCulture));

        ini.Set("Output", "Mode", "Advanced");
        ini.Set("Output", "FilenameFormatting", ObsSetupPlan.FilenameFormat);
        ini.Set("SimpleOutput", "RecRBPrefix", ObsSetupPlan.ReplayPrefix);

        ini.Set("AdvOut", "RecType", "Standard");
        if (!string.IsNullOrWhiteSpace(options.ClipFolder))
        {
            ini.Set("AdvOut", "RecFilePath", options.ClipFolder.Replace('\\', '/'));
        }

        ini.Set("AdvOut", "RecFormat2", "hybrid_mp4");
        ini.Set("AdvOut", "RecEncoder", ObsSetupPlan.EncoderId(options.Encoder, options.ObsMajorVersion));
        ini.Set("AdvOut", "RecUseRescale", false);
        ini.Set("AdvOut", "RecTracks", ObsSetupPlan.TrackMask(tracks));
        ini.Set("AdvOut", "RecRB", true);
        ini.Set("AdvOut", "RecRBTime", Math.Clamp(options.ClipSeconds, 5, 21600));
        ini.Set("AdvOut", "RecRBSize", ObsSetupPlan.ReplayBufferMegabytes(options));
        for (var i = 1; i <= 6; i++)
        {
            var track = tracks.FirstOrDefault(t => t.Number == i);
            ini.Set("AdvOut", $"Track{i}Name", track?.Name ?? "");
        }

        if (!string.IsNullOrWhiteSpace(options.Hotkey))
        {
            // Der zweite Eintrag gilt bis OBS 32, der erste ab OBS 33 (siehe ObsConfigReader.ClipHotkeys)
            ini.Set("Hotkeys", "OBSBasic.SaveReplayBuffer", HotkeyJson(options, "bindings"));
            ini.Set("Hotkeys", "ReplayBuffer", HotkeyJson(options, "ReplayBuffer.Save"));
        }
    }

    public static void ApplyUserConfig(IniFile ini)
    {
        ini.Set("Basic", "Profile", ObsSetupPlan.ProfileName);
        ini.Set("Basic", "ProfileDir", ObsSetupPlan.ProfileName);
        ini.Set("Basic", "SceneCollection", ObsSetupPlan.SceneCollectionName);
        ini.Set("Basic", "SceneCollectionFile", ObsSetupPlan.SceneCollectionName);
    }

    public static string HotkeyJson(ObsSetupOptions options, string name = "bindings")
    {
        var binding = new JsonObject();
        if (options.HotkeyShift) binding["shift"] = true;
        if (options.HotkeyCtrl) binding["control"] = true;
        if (options.HotkeyAlt) binding["alt"] = true;
        binding["key"] = options.Hotkey;
        return new JsonObject { [name] = new JsonArray(binding) }.ToJsonString();
    }

    /// <summary>Encoder-Werte (recordEncoder.json). Für NVENC genau Kevs Einstellung, Bitrate je nach Stufe.</summary>
    public static JsonObject EncoderSettings(ObsSetupOptions options)
    {
        var preset = ObsSetupPlan.PresetFor(options.Quality);
        var json = new JsonObject
        {
            ["rate_control"] = "VBR",
            ["bitrate"] = preset.Bitrate,
            ["keyint_sec"] = 1,
            ["profile"] = "high",
        };

        switch (options.Encoder)
        {
            case ObsEncoderKind.Nvidia:
                json["max_bitrate"] = preset.MaxBitrate;
                json["preset"] = "p5";
                json["preset2"] = "p5";          // Name vor OBS 31
                json["tune"] = "hq";
                json["multipass"] = "qres";
                json["lookahead"] = true;
                json["adaptive_quantization"] = true;
                json["psycho_aq"] = true;        // Name vor OBS 31
                json["bf"] = 2;
                break;
            case ObsEncoderKind.Amd:
                json["preset"] = "quality";
                json["bf"] = 2;
                break;
            default:
                json["preset"] = "veryfast";
                break;
        }

        return json;
    }

    public static JsonObject SceneCollection(ObsSetupOptions options, IReadOnlyList<ObsTrack> tracks)
    {
        var sources = new JsonArray();
        var items = new JsonArray();
        var itemId = 0;

        void Add(string name, string id, JsonObject settings, ObsAudioKind kind)
        {
            var track = tracks.FirstOrDefault(t => t.Kind == kind);
            var mixers = kind == ObsAudioKind.Mix ? 0 : 1 | (track is null ? 0 : 1 << (track.Number - 1));
            var uuid = Guid.NewGuid().ToString();
            sources.Add(Source(name, uuid, id, settings, mixers));
            items.Add(Item(name, uuid, ++itemId));
        }

        // Unten der ganze Monitor (falls ein Spiel nicht erfasst wird), darüber die Spielaufnahme.
        if (!string.IsNullOrWhiteSpace(options.MonitorId))
        {
            Add(Tr("Bildschirm", "Screen"), "monitor_capture", new JsonObject
            {
                ["monitor_id"] = options.MonitorId,
                ["capture_cursor"] = true,
            }, ObsAudioKind.Mix);
        }

        Add(Tr("Spielaufnahme", "Game capture"), "game_capture", new JsonObject
        {
            ["capture_mode"] = "any_fullscreen",
            ["capture_audio"] = true,
            ["capture_cursor"] = true,
        }, ObsAudioKind.Game);

        if (!string.IsNullOrWhiteSpace(options.MicrophoneId))
        {
            Add(Tr("Mikrofon", "Microphone"), "wasapi_input_capture", new JsonObject { ["device_id"] = options.MicrophoneId }, ObsAudioKind.Microphone);
        }

        if (options.Discord)
        {
            Add("Discord", "wasapi_process_output_capture", AppCapture("Discord", "Discord.exe"), ObsAudioKind.Discord);
        }

        // Spotify und Browser: je eine Anwendungs-Audioaufnahme, alle auf derselben Spur.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Tr("Bildschirm", "Screen"), Tr("Spielaufnahme", "Game capture"), Tr("Mikrofon", "Microphone"), "Discord", ObsSetupPlan.SceneName };
        foreach (var app in options.MediaApps.DistinctBy(a => a.Exe, StringComparer.OrdinalIgnoreCase))
        {
            var name = app.Name;
            for (var n = 2; !names.Add(name); n++)
            {
                name = $"{app.Name} {n}";
            }

            Add(name, "wasapi_process_output_capture", AppCapture(app.Name, app.Exe, app.WindowClass), ObsAudioKind.Media);
        }

        var scene = Source(ObsSetupPlan.SceneName, Guid.NewGuid().ToString(), "scene", new JsonObject
        {
            ["id_counter"] = itemId,
            ["custom_size"] = false,
            ["items"] = items,
        }, 0);
        sources.Insert(0, scene);

        var modules = new JsonObject();
        if (!string.IsNullOrWhiteSpace(options.ScriptsFolder))
        {
            var folder = options.ScriptsFolder.Replace('\\', '/').TrimEnd('/');
            var clipTon = new JsonObject { ["volume"] = 100, ["auto_replay"] = options.StartReplayBuffer };
            if (!string.IsNullOrWhiteSpace(options.ClipSound))
            {
                clipTon["sound"] = options.ClipSound.Replace('\\', '/');
            }

            modules["scripts-tool"] = new JsonArray(
                new JsonObject { ["path"] = folder + "/clip-ton.lua", ["settings"] = clipTon },
                new JsonObject { ["path"] = folder + "/spiel-erfassung.lua", ["settings"] = new JsonObject() });
        }

        return new JsonObject
        {
            ["name"] = ObsSetupPlan.SceneCollectionName,
            ["current_scene"] = ObsSetupPlan.SceneName,
            ["current_program_scene"] = ObsSetupPlan.SceneName,
            ["scene_order"] = new JsonArray(new JsonObject { ["name"] = ObsSetupPlan.SceneName }),
            ["sources"] = sources,
            ["groups"] = new JsonArray(),
            ["transitions"] = new JsonArray(),
            ["current_transition"] = "Fade",
            ["transition_duration"] = 300,
            ["quick_transitions"] = new JsonArray(),
            ["saved_projectors"] = new JsonArray(),
            ["preview_locked"] = false,
            ["scaling_enabled"] = false,
            ["modules"] = modules,
        };
    }

    /// <summary>
    /// Anwendungs-Audioaufnahme, die das Programm an der exe erkennt (Priorität 2 = „Ausführbare Datei“),
    /// damit ein wechselnder Fenstertitel (Spotify zeigt das Lied) nichts ausmacht. „:“ wird wie bei OBS als „#3A“ geschrieben.
    /// </summary>
    private static JsonObject AppCapture(string title, string exe, string windowClass = "Chrome_WidgetWin_1") => new()
    {
        ["window"] = $"{Encode(title)}:{Encode(windowClass)}:{Encode(exe)}",
        ["priority"] = 2,
    };

    private static string Encode(string s) => s.Replace(":", "#3A");

    private static JsonObject Source(string name, string uuid, string id, JsonObject settings, int mixers) => new()
    {
        ["name"] = name,
        ["uuid"] = uuid,
        ["id"] = id,
        ["versioned_id"] = id,
        ["settings"] = settings,
        ["mixers"] = mixers,
        ["sync"] = 0,
        ["flags"] = 0,
        ["volume"] = 1.0,
        ["balance"] = 0.5,
        ["enabled"] = true,
        ["muted"] = false,
        ["push-to-mute"] = false,
        ["push-to-talk"] = false,
        ["monitoring_type"] = 0,
        ["private_settings"] = new JsonObject(),
        ["hotkeys"] = new JsonObject(),
        ["filters"] = new JsonArray(),
    };

    private static JsonObject Item(string name, string uuid, int id) => new()
    {
        ["name"] = name,
        ["source_uuid"] = uuid,
        ["visible"] = true,
        ["locked"] = false,
        ["rot"] = 0.0,
        ["pos"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
        ["scale"] = new JsonObject { ["x"] = 1.0, ["y"] = 1.0 },
        ["align"] = 5,
        ["bounds_type"] = 0,
        ["bounds_align"] = 0,
        ["bounds"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
        ["crop_left"] = 0,
        ["crop_top"] = 0,
        ["crop_right"] = 0,
        ["crop_bottom"] = 0,
        ["id"] = id,
        ["group_item_backup"] = false,
        ["scale_filter"] = "disable",
        ["blend_method"] = "default",
        ["blend_type"] = "normal",
        ["private_settings"] = new JsonObject(),
    };

    private static void WriteJson(string path, JsonNode node)
    {
        var tmp = path + ".clippy-tmp";
        File.WriteAllText(tmp, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    /// <summary>Kopiert alles, was gleich ersetzt wird, nach backupRoot\JJJJMMTT-hhmmss. Null = nichts zu sichern.</summary>
    private static string? Backup(string? backupRoot, DateTime now, string profileDir, string sceneFile, IEnumerable<string> userFiles)
    {
        if (string.IsNullOrWhiteSpace(backupRoot))
        {
            return null;
        }

        var target = Path.Combine(backupRoot, now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        var any = false;

        if (Directory.Exists(profileDir))
        {
            var dest = Path.Combine(target, "profil");
            Directory.CreateDirectory(dest);
            foreach (var file in Directory.GetFiles(profileDir))
            {
                File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), true);
            }

            any = true;
        }

        foreach (var file in userFiles.Append(sceneFile).Where(File.Exists))
        {
            Directory.CreateDirectory(target);
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            any = true;
        }

        return any ? target : null;
    }
}
