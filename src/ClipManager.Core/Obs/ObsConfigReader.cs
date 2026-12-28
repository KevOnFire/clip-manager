using System.Globalization;
using System.Text.Json.Nodes;

namespace ClipManager.Core.Obs;

/// <summary>
/// Liest die Clippy-Einrichtung zurück aus den OBS-Dateien (Profil, Encoder, Szenensammlung),
/// damit die Einstellungen zeigen, was in OBS wirklich eingestellt ist.
/// </summary>
public static class ObsConfigReader
{
    /// <summary>
    /// Ordner des Clippy-Profils: erst der Ordner „Clippy“, sonst ein Profil, das in basic.ini „Name=Clippy“ hat
    /// (OBS kann den Ordner beim Umbenennen/Doppeln anders nennen). null = keins da.
    /// </summary>
    public static string? FindProfileFolder(string root)
    {
        var direct = ObsConfigWriter.ProfileFolder(root);
        if (File.Exists(Path.Combine(direct, "basic.ini")))
        {
            return direct;
        }

        var profiles = Path.Combine(root, "basic", "profiles");
        if (!Directory.Exists(profiles))
        {
            return null;
        }

        foreach (var dir in Directory.EnumerateDirectories(profiles))
        {
            var ini = Path.Combine(dir, "basic.ini");
            if (File.Exists(ini) && string.Equals(IniFile.Load(ini).Get("General", "Name"), ObsSetupPlan.ProfileName, StringComparison.OrdinalIgnoreCase))
            {
                return dir;
            }
        }

        return null;
    }

    /// <summary>Ein Profil oder eine Szenensammlung in OBS: Ordner/Datei und Anzeigename.</summary>
    public sealed record Entry(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>Alle Profile (Ordner unter basic\profiles mit basic.ini), Name aus [General] Name.</summary>
    public static IReadOnlyList<Entry> ListProfiles(string root)
    {
        var dir = Path.Combine(root, "basic", "profiles");
        if (!Directory.Exists(dir))
        {
            return Array.Empty<Entry>();
        }

        return Directory.EnumerateDirectories(dir)
            .Where(d => File.Exists(Path.Combine(d, "basic.ini")))
            .Select(d => new Entry(Path.GetFileName(d), IniFile.Load(Path.Combine(d, "basic.ini")).Get("General", "Name") is { Length: > 0 } n ? n : Path.GetFileName(d)))
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Alle Szenensammlungen (basic\scenes\*.json), Name aus „name“.</summary>
    public static IReadOnlyList<Entry> ListSceneCollections(string root)
    {
        var dir = Path.Combine(root, "basic", "scenes");
        if (!Directory.Exists(dir))
        {
            return Array.Empty<Entry>();
        }

        var list = new List<Entry>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            string name;
            try
            {
                name = (string?)JsonNode.Parse(File.ReadAllText(file))?["name"] ?? Path.GetFileNameWithoutExtension(file);
            }
            catch (Exception)
            {
                continue; // keine Szenensammlung
            }

            list.Add(new Entry(Path.GetFileNameWithoutExtension(file), name));
        }

        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Was OBS gerade benutzt (user.ini bzw. global.ini, [Basic]): Profil-Ordner und Szenen-Datei.</summary>
    public static (string? ProfileDir, string? SceneCollectionFile) CurrentSelection(string root)
    {
        foreach (var file in new[] { "user.ini", "global.ini" }.Select(f => Path.Combine(root, f)).Where(File.Exists))
        {
            var ini = IniFile.Load(file);
            var profile = ini.Get("Basic", "ProfileDir") ?? ini.Get("Basic", "Profile");
            var scenes = ini.Get("Basic", "SceneCollectionFile") ?? ini.Get("Basic", "SceneCollection");
            if (profile is not null || scenes is not null)
            {
                // Ab OBS 31.1 steht die Szenensammlung mit Endung drin („Zocken.json“), vorher ohne
                return (profile, scenes?.EndsWith(".json", StringComparison.OrdinalIgnoreCase) == true ? scenes[..^5] : scenes);
            }
        }

        return (null, null);
    }

    /// <summary>
    /// Eigenes Profil + eigene Szenensammlung einlesen (Kev: hat schon alles in OBS). Ergebnis merkt sich beide,
    /// damit Übersicht, Start-Schalter und Clip-Ton danach auf genau diese wirken. Null = Profil nicht da.
    /// </summary>
    public static ObsSetupOptions? Import(string root, string profileDir, string sceneCollectionFile, ObsSetupOptions? saved = null)
    {
        var start = (saved ?? new ObsSetupOptions()) with
        {
            ProfileDir = profileDir,
            SceneCollectionFile = sceneCollectionFile,
            MonitorId = null, MonitorName = null, MicrophoneId = null, MicrophoneName = null,
            Discord = false, MediaApps = Array.Empty<ObsApp>(), ClipSound = null, ScriptsFolder = null,
        };
        return Read(root, start);
    }

    /// <summary>Mit welcher Hauptversion OBS zuletzt lief, 0 = unbekannt.</summary>
    public static int MajorVersion(string root)
    {
        var file = Path.Combine(root, "global.ini");
        return File.Exists(file) && uint.TryParse(IniFile.Load(file).Get("General", "LastVersion"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version)
            ? (int)(version >> 24) : 0;
    }

    /// <summary>
    /// Tasten zum Speichern des Replaypuffers, null = nie eingestellt. Bis OBS 32 stehen sie unter „ReplayBuffer“. OBS 33 übernimmt sie einmal
    /// nach „OBSBasic.SaveReplayBuffer“ und schaut danach nur noch dort, der alte Eintrag bleibt liegen.
    /// </summary>
    public static JsonArray? ClipHotkeys(IniFile ini, int obsMajorVersion)
    {
        JsonArray? Bindings(string entry, string name) => ini.GetText("Hotkeys", entry) is { Length: > 0 } json && JsonNode.Parse(json) is JsonObject all ? all[name] as JsonArray : null;
        JsonArray? Old() => Bindings("ReplayBuffer", "ReplayBuffer.Save");
        JsonArray? New() => Bindings("OBSBasic.SaveReplayBuffer", "bindings");
        return obsMajorVersion >= 33 ? New() ?? Old() : Old() ?? New();
    }

    /// <summary>
    /// Einrichtung aus den OBS-Dateien: das in <paramref name="saved"/> gemerkte Profil (sonst „Clippy“).
    /// Felder, die OBS nicht kennt (Namen, Start-Optionen), kommen aus <paramref name="saved"/>.
    /// </summary>
    public static ObsSetupOptions? Read(string root, ObsSetupOptions? saved = null)
    {
        var imported = saved?.IsImported == true;
        var profile = imported
            ? saved!.ProfileDir is { } dir && File.Exists(Path.Combine(root, "basic", "profiles", dir, "basic.ini")) ? Path.Combine(root, "basic", "profiles", dir) : null
            : FindProfileFolder(root);
        if (profile is null)
        {
            return null;
        }

        var o = saved ?? new ObsSetupOptions();
        try
        {
            var ini = IniFile.Load(Path.Combine(profile, "basic.ini"));
            int Int(string section, string key, int fallback) =>
                int.TryParse(ini.Get(section, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

            var simple = !string.Equals(ini.Get("Output", "Mode"), "Advanced", StringComparison.OrdinalIgnoreCase) && imported;
            var encoderId = (simple ? ini.Get("SimpleOutput", "RecEncoder") : ini.Get("AdvOut", "RecEncoder")) ?? "";
            var encoder = encoderId.Contains("nvenc", StringComparison.OrdinalIgnoreCase) ? ObsEncoderKind.Nvidia
                : encoderId.Contains("amf", StringComparison.OrdinalIgnoreCase) || encoderId.Contains("amd", StringComparison.OrdinalIgnoreCase) ? ObsEncoderKind.Amd
                : encoderId.Length > 0 ? ObsEncoderKind.Cpu : o.Encoder;

            var baseW = Int("Video", "BaseCX", o.BaseWidth);
            var baseH = Int("Video", "BaseCY", o.BaseHeight);
            var outH = Int("Video", "OutputCY", 0);
            var folder = simple ? ini.GetText("SimpleOutput", "FilePath") : ini.GetText("AdvOut", "RecFilePath");
            var fps = ini.Get("Video", "FPSType") switch
            {
                "1" => Int("Video", "FPSInt", o.Fps),
                "2" when Int("Video", "FPSDen", 0) > 0 => (int)Math.Round(Int("Video", "FPSNum", 0) / (double)Int("Video", "FPSDen", 1)),
                _ => int.TryParse((ini.Get("Video", "FPSCommon") ?? "").Split(' ')[0], NumberStyles.Number, CultureInfo.InvariantCulture, out var f) ? f : o.Fps,
            };

            o = o with
            {
                Encoder = encoder,
                ClipSeconds = Int(simple ? "SimpleOutput" : "AdvOut", "RecRBTime", o.ClipSeconds),
                Fps = fps,
                ClipFolder = string.IsNullOrWhiteSpace(folder) ? o.ClipFolder : folder.Replace('/', '\\'),
                BaseWidth = baseW,
                BaseHeight = baseH,
                OutputHeight = outH > 0 && outH < baseH ? outH : 0,
                ProfileName = imported ? ini.Get("General", "Name") ?? Path.GetFileName(profile) : o.ProfileName,
            };

            if (imported)
            {
                // Spuren wie in OBS: aufgenommene Spuren (RecTracks) mit ihren Namen
                var mask = simple ? 1 : Int("AdvOut", "RecTracks", 1);
                var tracks = Enumerable.Range(1, 6)
                    .Where(n => (mask & (1 << (n - 1))) != 0)
                    .Select(n => new ObsTrack(n, ini.Get("AdvOut", $"Track{n}Name") is { Length: > 0 } name ? name : Tr($"Spur {n}", $"Track {n}"),
                        n == 1 ? ObsAudioKind.Mix : ObsAudioKind.Game))
                    .ToList();
                o = o with { ImportedTracks = tracks };
            }

            var hotkeys = ClipHotkeys(ini, MajorVersion(root));
            if (hotkeys?.FirstOrDefault() is JsonObject binding)
            {
                var key = (string?)binding["key"] ?? "";
                o = o with
                {
                    Hotkey = key,
                    HotkeyCtrl = (bool?)binding["control"] ?? false,
                    HotkeyShift = (bool?)binding["shift"] ?? false,
                    HotkeyAlt = (bool?)binding["alt"] ?? false,
                    HotkeyLabel = key == saved?.Hotkey ? saved.HotkeyLabel : null,
                };
            }
            else if (hotkeys is not null || imported)
            {
                o = o with { Hotkey = "", HotkeyLabel = null };
            }

            var encoderFile = Path.Combine(profile, simple ? "streamEncoder.json" : "recordEncoder.json");
            if (!simple && File.Exists(encoderFile) && JsonNode.Parse(File.ReadAllText(encoderFile)) is JsonObject enc)
            {
                var rate = ((string?)enc["rate_control"] ?? "CBR").ToUpperInvariant();
                int? Num(string k) => enc[k] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
                if (rate is "CQP" or "CRF" or "CQVBR")
                {
                    var level = Num("cqp") ?? Num("crf") ?? Num("cq");
                    o = o with { QualityText = level is null ? rate : $"{rate} {level}" };
                }
                else if (Num("bitrate") is int bitrate)
                {
                    var preset = ObsSetupPlan.Presets.MinBy(p => Math.Abs(p.Bitrate - bitrate))!;
                    o = o with
                    {
                        Quality = preset.Quality,
                        Bitrate = bitrate,
                        QualityText = imported && preset.Bitrate != bitrate ? $"{rate} {bitrate / 1000.0:0.#} Mbit/s" : null,
                    };
                }
            }
            else if (simple)
            {
                o = o with { QualityText = Tr("Einfacher Modus", "Simple mode") };
            }
        }
        catch (Exception)
        {
            // Kaputte Datei: so weit wie gelesen
        }

        try
        {
            var sceneFile = ObsConfigWriter.SceneCollectionPath(root, o.SceneCollectionFile);
            if (File.Exists(sceneFile) && JsonNode.Parse(File.ReadAllText(sceneFile)) is JsonObject scenes)
            {
                o = ReadScenes(scenes, o);
                if (imported)
                {
                    o = o with { SceneCollectionName = (string?)scenes["name"] ?? o.SceneCollectionFile };
                }
            }
        }
        catch (Exception)
        {
            // egal, dann eben ohne Quellen
        }

        return o;
    }

    /// <summary>Quellen und Skript-Einstellungen aus der Szenensammlung.</summary>
    public static ObsSetupOptions ReadScenes(JsonObject scenes, ObsSetupOptions o)
    {
        var sources = (scenes["sources"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        // Globale Audiogeräte (Einstellungen → Audio: Mikrofon/AUX) stehen außerhalb der Quellen-Liste
        sources.AddRange(new[] { "AuxAudioDevice1", "AuxAudioDevice2", "AuxAudioDevice3", "AuxAudioDevice4" }
            .Select(k => scenes[k]).OfType<JsonObject>());
        string? monitor = null, mic = null;
        var discord = false;
        var media = new List<ObsApp>();
        foreach (var s in sources)
        {
            var settings = s["settings"] as JsonObject;
            switch ((string?)s["id"])
            {
                case "monitor_capture":
                    monitor ??= (string?)settings?["monitor_id"];
                    break;
                case "wasapi_input_capture":
                    mic ??= (string?)settings?["device_id"] ?? "default";
                    break;
                case "wasapi_process_output_capture":
                    var parts = ((string?)settings?["window"] ?? "").Split(':').Select(p => p.Replace("#3A", ":")).ToArray();
                    if (parts.Length >= 3)
                    {
                        var exe = parts[2];
                        if (string.Equals(exe, "Discord.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            discord = true;
                        }
                        else
                        {
                            media.Add(new ObsApp(parts[0], exe, parts[1]));
                        }
                    }

                    break;
            }
        }

        o = o with
        {
            MonitorId = monitor,
            MonitorName = monitor is null ? null : monitor == o.MonitorId ? o.MonitorName : null,
            MicrophoneId = mic,
            MicrophoneName = mic is null ? null : mic == o.MicrophoneId ? o.MicrophoneName : null,
            Discord = discord,
            MediaApps = media,
        };

        var scripts = (scenes["modules"]?["scripts-tool"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        var clipTon = scripts.FirstOrDefault(s => ((string?)s["path"])?.EndsWith("clip-ton.lua", StringComparison.OrdinalIgnoreCase) == true);
        if (clipTon?["settings"] is JsonObject ton)
        {
            if (ton["auto_replay"] is JsonValue auto && auto.TryGetValue<bool>(out var autoReplay))
            {
                o = o with { StartReplayBuffer = autoReplay };
            }

            if ((string?)ton["sound"] is { Length: > 0 } sound)
            {
                o = o with { ClipSound = sound.Replace('/', '\\') };
            }
        }

        return o with { ScriptsFolder = clipTon is null ? null : Path.GetDirectoryName(((string?)clipTon["path"])!.Replace('/', Path.DirectorySeparatorChar)) };
    }
}
