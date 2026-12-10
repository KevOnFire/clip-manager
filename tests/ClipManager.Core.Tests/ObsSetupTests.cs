using System.Text.Json.Nodes;
using ClipManager.Core.Obs;
using ClipManager.Core.Settings;

namespace ClipManager.Core.Tests;

public class ObsSetupTests
{
    private static ObsSetupOptions Kev => new()
    {
        Quality = ObsQuality.Medium,
        Encoder = ObsEncoderKind.Nvidia,
        ObsMajorVersion = 31,
        ClipSeconds = 60,
        ClipFolder = @"F:\OBS Clips",
        MicrophoneId = "{0.0.1.00000000}.{abc}",
        Discord = true,
        MediaApps = new[] { ObsSetupPlan.Spotify, ObsSetupPlan.BrowserFor(@"C:\Program Files\Google\Chrome\Application\chrome.exe"), ObsSetupPlan.BrowserFor("firefox.exe") },
        Hotkey = "OBS_KEY_F9",
        ScriptsFolder = @"C:\Users\kev\AppData\Roaming\ClipManager\obs",
        ClipSound = @"C:\Users\kev\AppData\Roaming\ClipManager\obs\toene\0 Clippy.wav",
    };

    [Fact]
    public void Ini_KeepsUnknownEntriesAndReplacesValues()
    {
        var ini = IniFile.Parse("\uFEFF[General]\r\nName=Alt\r\n\r\n[Stream1]\r\nKey=geheim\r\n");
        ini.Set("General", "Name", "Clippy");
        ini.Set("AdvOut", "RecRB", true);

        Assert.Equal("Clippy", ini.Get("general", "name"));
        Assert.Equal("geheim", ini.Get("Stream1", "Key"));
        Assert.Equal("[General]\r\nName=Clippy\r\n\r\n[Stream1]\r\nKey=geheim\r\n\r\n[AdvOut]\r\nRecRB=true\r\n", ini.ToString());
    }

    [Fact]
    public void Ini_ValueMayContainEqualsAndJson()
    {
        var ini = IniFile.Parse("[Hotkeys]\nOBSBasic.SaveReplayBuffer={\"bindings\":[{\"key\":\"OBS_KEY_F9\"}]}\n");
        Assert.Equal("{\"bindings\":[{\"key\":\"OBS_KEY_F9\"}]}", ini.Get("Hotkeys", "OBSBasic.SaveReplayBuffer"));
    }

    [Fact]
    public void Tracks_AreNumberedWithoutGaps()
    {
        var all = ObsSetupPlan.Tracks(Kev);
        Assert.Equal(new[] { "Alles", "Spiel", "Mikro", "Discord", "Spotify & Browser" }, all.Select(t => t.Name));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, all.Select(t => t.Number));
        Assert.Equal(0b11111, ObsSetupPlan.TrackMask(all));

        var noDiscord = ObsSetupPlan.Tracks(Kev with { Discord = false, MicrophoneId = null });
        Assert.Equal(new[] { "Alles", "Spiel", "Spotify & Browser" }, noDiscord.Select(t => t.Name));
        Assert.Equal(3, noDiscord[^1].Number);
    }

    [Fact]
    public void Encoder_NvencNameDependsOnObsVersion()
    {
        Assert.Equal("obs_nvenc_h264_tex", ObsSetupPlan.EncoderId(ObsEncoderKind.Nvidia, 31));
        Assert.Equal("jim_nvenc", ObsSetupPlan.EncoderId(ObsEncoderKind.Nvidia, 30));
        Assert.Equal("h264_texture_amf", ObsSetupPlan.EncoderId(ObsEncoderKind.Amd, 31));
        Assert.Equal("obs_x264", ObsSetupPlan.EncoderId(ObsEncoderKind.Cpu, 31));
    }

    [Fact]
    public void MediumQuality_IsKevsNvencSetup()
    {
        var json = ObsConfigWriter.EncoderSettings(Kev);
        Assert.Equal("VBR", (string?)json["rate_control"]);
        Assert.Equal(10000, (int?)json["bitrate"]);
        Assert.Equal(12000, (int?)json["max_bitrate"]);
        Assert.Equal(1, (int?)json["keyint_sec"]);
        Assert.Equal("p5", (string?)json["preset"]);
        Assert.Equal("hq", (string?)json["tune"]);
        Assert.Equal("qres", (string?)json["multipass"]);
        Assert.Equal("high", (string?)json["profile"]);
        Assert.True((bool?)json["lookahead"]);
        Assert.True((bool?)json["adaptive_quantization"]);
        Assert.Equal(2, (int?)json["bf"]);
    }

    [Fact]
    public void ReplayBuffer_HasEnoughMemory()
    {
        Assert.Equal(512, ObsSetupPlan.ReplayBufferMegabytes(Kev));
        var big = ObsSetupPlan.ReplayBufferMegabytes(Kev with { Quality = ObsQuality.High, ClipSeconds = 300 });
        Assert.True(big >= 25000 / 8.0 / 1000 * 300, $"{big} MB");
    }

    [Theory]
    [InlineData("F9", "OBS_KEY_F9", "F9")]
    [InlineData("F13", "OBS_KEY_F13", "F13")]
    [InlineData("Pause", "OBS_KEY_PAUSE", "Pause")]
    [InlineData("NumPad5", "OBS_KEY_NUM5", "Num 5")]
    [InlineData("Next", "OBS_KEY_PAGEDOWN", "Bild ab")]
    [InlineData("D7", "OBS_KEY_7", "7")]
    [InlineData("K", "OBS_KEY_K", "K")]
    [InlineData("XButton1", "OBS_KEY_MOUSE4", "Maustaste 4 (zurück)")]
    public void Hotkey_UsesObsNames(string wpf, string obs, string label)
    {
        var key = ObsHotkeys.FromWpf(wpf);
        Assert.NotNull(key);
        Assert.Equal(obs, key!.ObsName);
        Assert.Equal(label, key.Label);
        Assert.Equal(label, ObsHotkeys.LabelOf(obs));
    }

    [Theory]
    [InlineData("LeftCtrl")]
    [InlineData("Escape")]
    [InlineData("LWin")]
    [InlineData("")]
    public void Hotkey_RejectsModifiersAndSpecialKeys(string wpf) => Assert.Null(ObsHotkeys.FromWpf(wpf));

    [Fact]
    public void Hotkey_DescribeCombination() =>
        Assert.Equal("Strg + Shift + F9", ObsHotkeys.Describe("F9", true, true, false));

    [Fact]
    public void MediaTrack_NameAndBrowsers()
    {
        Assert.Equal("Spotify", ObsSetupPlan.MediaTrackName(new[] { ObsSetupPlan.Spotify }));
        Assert.Equal("Browser", ObsSetupPlan.MediaTrackName(new[] { ObsSetupPlan.BrowserFor("msedge.exe") }));
        Assert.Equal("Firefox", ObsSetupPlan.BrowserFor("\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\"").Name);
        Assert.Equal("MozillaWindowClass", ObsSetupPlan.BrowserFor("FIREFOX.EXE").WindowClass);
        Assert.Equal("thorium", ObsSetupPlan.BrowserFor("thorium.exe").Name);
    }

    [Fact]
    public void Hotkey_WithModifiers()
    {
        var json = JsonNode.Parse(ObsConfigWriter.HotkeyJson(Kev with { Hotkey = "OBS_KEY_F10", HotkeyCtrl = true }))!;
        var binding = json["bindings"]![0]!;
        Assert.True((bool?)binding["control"]);
        Assert.Null(binding["shift"]);
        Assert.Equal("OBS_KEY_F10", (string?)binding["key"]);
    }

    [Fact]
    public void Write_CreatesProfileScenesAndSwitchesObs()
    {
        using var dir = new TempDir();
        var root = Path.Combine(dir.Path, "obs-studio");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "user.ini"), "[General]\r\nLanguage=de-DE\r\n\r\n[Basic]\r\nProfile=Unbenannt\r\nProfileDir=Unbenannt\r\n");

        var result = ObsConfigWriter.Write(root, Kev, Path.Combine(dir.Path, "backup"), new DateTime(2026, 12, 10, 15, 0, 0));

        var basic = IniFile.Load(Path.Combine(result.ProfileFolder, "basic.ini"));
        Assert.Equal("Clippy", basic.Get("General", "Name"));
        Assert.Equal("Advanced", basic.Get("Output", "Mode"));
        Assert.Equal("%CCYY-%MM-%DD %hh-%mm-%ss", basic.Get("Output", "FilenameFormatting"));
        Assert.Equal("Replay", basic.Get("SimpleOutput", "RecRBPrefix"));
        Assert.Equal("hybrid_mp4", basic.Get("AdvOut", "RecFormat2"));
        Assert.Equal("F:/OBS Clips", basic.Get("AdvOut", "RecFilePath"));
        Assert.Equal("obs_nvenc_h264_tex", basic.Get("AdvOut", "RecEncoder"));
        Assert.Equal("31", basic.Get("AdvOut", "RecTracks"));
        Assert.Equal("true", basic.Get("AdvOut", "RecRB"));
        Assert.Equal("60", basic.Get("AdvOut", "RecRBTime"));
        Assert.Equal("Mikro", basic.Get("AdvOut", "Track3Name"));
        Assert.Equal("60", basic.Get("Video", "FPSCommon"));
        Assert.Contains("OBS_KEY_F9", basic.Get("Hotkeys", "OBSBasic.SaveReplayBuffer"));

        var encoder = JsonNode.Parse(File.ReadAllText(Path.Combine(result.ProfileFolder, "recordEncoder.json")))!;
        Assert.Equal(10000, (int?)encoder["bitrate"]);

        var user = IniFile.Load(Path.Combine(root, "user.ini"));
        Assert.Equal("Clippy", user.Get("Basic", "Profile"));
        Assert.Equal("Clippy", user.Get("Basic", "SceneCollectionFile"));
        Assert.Equal("de-DE", user.Get("General", "Language"));
        Assert.False(File.Exists(Path.Combine(root, "global.ini")));

        // Sicherung der alten user.ini
        Assert.NotNull(result.BackupFolder);
        Assert.Contains("Unbenannt", File.ReadAllText(Path.Combine(result.BackupFolder!, "user.ini")));
    }

    [Fact]
    public void SceneCollection_RoutesSourcesToTracksAndLoadsScripts()
    {
        var tracks = ObsSetupPlan.Tracks(Kev);
        var scene = ObsConfigWriter.SceneCollection(Kev, tracks);

        var sources = scene["sources"]!.AsArray();
        JsonNode Find(string name) => sources.First(s => (string?)s!["name"] == name)!;

        var game = Find("Spielaufnahme");
        Assert.Equal("game_capture", (string?)game["id"]);
        Assert.Equal("any_fullscreen", (string?)game["settings"]!["capture_mode"]);
        Assert.True((bool?)game["settings"]!["capture_audio"]);
        Assert.Equal(0b11, (int?)game["mixers"]);             // Spur 1 + 2

        Assert.Equal(0b101, (int?)Find("Mikrofon")["mixers"]);  // Spur 1 + 3
        Assert.Equal("{0.0.1.00000000}.{abc}", (string?)Find("Mikrofon")["settings"]!["device_id"]);
        Assert.Equal(0b1001, (int?)Find("Discord")["mixers"]);
        Assert.Equal("Discord:Chrome_WidgetWin_1:Discord.exe", (string?)Find("Discord")["settings"]!["window"]);
        Assert.Equal(2, (int?)Find("Discord")["settings"]!["priority"]);
        Assert.Equal(0b10001, (int?)Find("Spotify")["mixers"]);
        Assert.Equal(0b10001, (int?)Find("Chrome")["mixers"]);
        Assert.Equal("Firefox:MozillaWindowClass:firefox.exe", (string?)Find("Firefox")["settings"]!["window"]);

        // Kein Desktop-Audio (sonst alles doppelt)
        Assert.Null(scene["DesktopAudioDevice1"]);

        var sceneSource = Find("Clippy");
        var items = sceneSource["settings"]!["items"]!.AsArray();
        Assert.Equal(6, items.Count);
        Assert.All(items, i => Assert.True((bool?)i!["visible"]));
        Assert.Equal((string?)game["uuid"], (string?)items[0]!["source_uuid"]);

        var scripts = scene["modules"]!["scripts-tool"]!.AsArray();
        Assert.Equal("C:/Users/kev/AppData/Roaming/ClipManager/obs/clip-ton.lua", (string?)scripts[0]!["path"]);
        Assert.True((bool?)scripts[0]!["settings"]!["auto_replay"]);
        Assert.EndsWith("toene/0 Clippy.wav", (string?)scripts[0]!["settings"]!["sound"]);
        Assert.EndsWith("spiel-erfassung.lua", (string?)scripts[1]!["path"]);
    }

    [Fact]
    public void Tray_WritesUserConfig()
    {
        using var dir = new TempDir();
        ObsConfigWriter.SetTray(dir.Path, 30, true);
        Assert.True(File.Exists(Path.Combine(dir.Path, "global.ini")));
        Assert.True(ObsConfigWriter.IsTrayEnabled(dir.Path, 30));
        ObsConfigWriter.SetTray(dir.Path, 30, false);
        Assert.False(ObsConfigWriter.IsTrayEnabled(dir.Path, 30));
    }

    [Fact]
    public void ApplyToClippy_SetsTrackNamesAndFolder()
    {
        var settings = new AppSettings();
        var tracks = ObsSetupPlan.Tracks(Kev with { MediaApps = Array.Empty<ObsApp>() });
        Assert.True(ObsSetupPlan.ApplyToClippy(settings, tracks, Path.GetTempPath()));
        Assert.Equal("Discord", settings.TrackNames[3]);
        Assert.False(settings.TrackNames.ContainsKey(4));
        Assert.Equal(new[] { 1, 2, 3 }, settings.EnabledTracksFor(4));
    }

    [Fact]
    public void Scripts_SyncCopiesOnlyChanges()
    {
        using var dir = new TempDir();
        var src = Path.Combine(dir.Path, "src");
        var dst = Path.Combine(dir.Path, "dst");
        Directory.CreateDirectory(Path.Combine(src, "toene"));
        File.WriteAllText(Path.Combine(src, "clip-ton.lua"), "a");
        File.WriteAllText(Path.Combine(src, "toene", ObsScripts.ClipSoundFile), "wav");

        Assert.Equal(2, ObsScripts.Sync(src, dst));
        Assert.Equal(0, ObsScripts.Sync(src, dst));
        File.WriteAllText(Path.Combine(src, "clip-ton.lua"), "b");
        Assert.Equal(1, ObsScripts.Sync(src, dst));
        Assert.True(File.Exists(ObsScripts.ClipSound(dst)));
    }
}
