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

    /// <summary>Einrichtung aus den OBS-Dateien. Felder, die OBS nicht kennt (Namen, Start-Optionen), kommen aus <paramref name="saved"/>.</summary>
    public static ObsSetupOptions? Read(string root, ObsSetupOptions? saved = null)
    {
        var profile = FindProfileFolder(root);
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

            var encoderId = ini.Get("AdvOut", "RecEncoder") ?? "";
            var encoder = encoderId.Contains("nvenc", StringComparison.OrdinalIgnoreCase) ? ObsEncoderKind.Nvidia
                : encoderId.Contains("amf", StringComparison.OrdinalIgnoreCase) ? ObsEncoderKind.Amd
                : encoderId.Length > 0 ? ObsEncoderKind.Cpu : o.Encoder;

            var baseW = Int("Video", "BaseCX", o.BaseWidth);
            var baseH = Int("Video", "BaseCY", o.BaseHeight);
            var outH = Int("Video", "OutputCY", 0);
            var folder = ini.Get("AdvOut", "RecFilePath");

            o = o with
            {
                Encoder = encoder,
                ClipSeconds = Int("AdvOut", "RecRBTime", o.ClipSeconds),
                Fps = Int("Video", "FPSCommon", o.Fps),
                ClipFolder = string.IsNullOrWhiteSpace(folder) ? o.ClipFolder : folder.Replace('/', '\\'),
                BaseWidth = baseW,
                BaseHeight = baseH,
                OutputHeight = outH > 0 && outH < baseH ? outH : 0,
            };

            if (ini.Get("Hotkeys", "OBSBasic.SaveReplayBuffer") is { Length: > 0 } hotkeyJson
                && (JsonNode.Parse(hotkeyJson)?["bindings"] as JsonArray)?.FirstOrDefault() is JsonObject binding)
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
            else if (ini.Get("Hotkeys", "OBSBasic.SaveReplayBuffer") is not null)
            {
                o = o with { Hotkey = "", HotkeyLabel = null };
            }

            var encoderFile = Path.Combine(profile, "recordEncoder.json");
            if (File.Exists(encoderFile) && JsonNode.Parse(File.ReadAllText(encoderFile)) is JsonObject enc
                && enc["bitrate"]?.GetValue<int>() is int bitrate)
            {
                o = o with { Quality = ObsSetupPlan.Presets.MinBy(p => Math.Abs(p.Bitrate - bitrate))!.Quality, Bitrate = bitrate };
            }
        }
        catch (Exception)
        {
            // Kaputte Datei: so weit wie gelesen
        }

        try
        {
            var sceneFile = ObsConfigWriter.SceneCollectionFile(root);
            if (File.Exists(sceneFile) && JsonNode.Parse(File.ReadAllText(sceneFile)) is JsonObject scenes)
            {
                o = ReadScenes(scenes, o);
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
