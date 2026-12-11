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

    [Theory]
    [InlineData("Oem1", "OBS_KEY_SEMICOLON", "Ü")]
    [InlineData("OemSemicolon", "OBS_KEY_SEMICOLON", "Ü")]
    [InlineData("Oem3", "OBS_KEY_ASCIITILDE", "Ö")]
    [InlineData("Oem7", "OBS_KEY_APOSTROPHE", "Ä")]
    [InlineData("OemPlus", "OBS_KEY_PLUS", "+")]
    [InlineData("Oem102", "OBS_KEY_BACKSLASH_RT102", "<")]
    [InlineData("Snapshot", "OBS_KEY_PRINT", "Druck")]
    public void Hotkey_GermanSpecialKeys(string wpf, string obs, string label)
    {
        var key = ObsHotkeys.FromWpf(wpf)!;
        Assert.Equal(obs, key.ObsName);
        Assert.Equal(label, key.Label);
    }

    [Fact]
    public void Monitor_SetsCanvasAndAddsScreenBelowGame()
    {
        var options = Kev with { MonitorId = @"\\?\DISPLAY#AUS27AF#5&1", MonitorName = "Monitor 1", BaseWidth = 2560, BaseHeight = 1440, OutputHeight = 1080 };
        var ini = new IniFile();
        ObsConfigWriter.ApplyProfile(ini, options, ObsSetupPlan.Tracks(options));
        Assert.Equal("2560", ini.Get("Video", "BaseCX"));
        Assert.Equal("1440", ini.Get("Video", "BaseCY"));
        Assert.Equal("1920", ini.Get("Video", "OutputCX"));
        Assert.Equal("1080", ini.Get("Video", "OutputCY"));

        var scene = ObsConfigWriter.SceneCollection(options, ObsSetupPlan.Tracks(options));
        var items = scene["sources"]!.AsArray().First(s => (string?)s!["id"] == "scene")!["settings"]!["items"]!.AsArray();
        Assert.Equal("Bildschirm", (string?)items[0]!["name"]);   // erstes = ganz unten
        Assert.Equal("Spielaufnahme", (string?)items[1]!["name"]);
        var screen = scene["sources"]!.AsArray().First(s => (string?)s!["name"] == "Bildschirm")!;
        Assert.Equal("monitor_capture", (string?)screen["id"]);
        Assert.Equal(0, (int?)screen["mixers"]);
        Assert.Equal(options.MonitorId, (string?)screen["settings"]!["monitor_id"]);
    }

    [Theory]
    [InlineData(2560, 1440, 1080, 1920, 1080)]
    [InlineData(3440, 1440, 1080, 2580, 1080)]
    [InlineData(1920, 1080, 0, 1920, 1080)]
    [InlineData(1920, 1080, 1440, 1920, 1080)]
    public void OutputSize_KeepsAspect(int bw, int bh, int oh, int ew, int eh) =>
        Assert.Equal((ew, eh), ObsSetupPlan.OutputSize(bw, bh, oh));

    [Fact]
    public void OutputHeights_OnlySmallerThanMonitor() =>
        Assert.Equal(new[] { 0, 900, 720 }, ObsSetupPlan.OutputHeights(1080));

    [Fact]
    public void StartArguments_FollowOptions()
    {
        Assert.Equal("--startreplaybuffer --minimize-to-tray", ObsSetupPlan.StartArguments(true, true));
        Assert.Equal("", ObsSetupPlan.StartArguments(false, false));
    }

    [Fact]
    public void ReplayBufferOff_GoesIntoScript()
    {
        var scene = ObsConfigWriter.SceneCollection(Kev with { StartReplayBuffer = false }, ObsSetupPlan.Tracks(Kev));
        Assert.False((bool?)scene["modules"]!["scripts-tool"]![0]!["settings"]!["auto_replay"]);
    }

    [Fact]
    public void SetScriptSetting_ChangesClipSound()
    {
        using var dir = new TempDir();
        ObsConfigWriter.Write(dir.Path, Kev, null, DateTime.Now);
        Assert.True(ObsConfigWriter.SetScriptSetting(dir.Path, "clip-ton.lua", "sound", "C:/x/neu.wav"));
        var scene = JsonNode.Parse(File.ReadAllText(ObsConfigWriter.SceneCollectionFile(dir.Path)))!;
        Assert.Equal("C:/x/neu.wav", (string?)scene["modules"]!["scripts-tool"]![0]!["settings"]!["sound"]);
        Assert.False(ObsConfigWriter.SetScriptSetting(dir.Path, "gibtsnicht.lua", "x", 1));
    }

    [Fact]
    public void Edge_IsIgnored()
    {
        Assert.True(ObsSetupPlan.IsIgnoredBrowser(ObsSetupPlan.BrowserFor(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe")));
        Assert.False(ObsSetupPlan.IsIgnoredBrowser(ObsSetupPlan.BrowserFor("chrome.exe")));
    }

    [Fact]
    public void Summary_ShowsEverything()
    {
        var o = Kev with { HotkeyLabel = "Ü", HotkeyCtrl = true, Hotkey = "OBS_KEY_SEMICOLON", RunAsAdmin = true, MonitorId = "m1", MonitorName = "Monitor 1", BaseWidth = 2560, BaseHeight = 1440 };
        var summary = ObsSetupPlan.Summary(o).ToDictionary(x => x.Label, x => x.Value);
        Assert.Equal("Strg + Ü", summary["Clip-Taste"]);
        Assert.Contains("Mittel", summary["Qualität"]);
        Assert.Equal("2560×1440 (wie der Monitor)", summary["Aufnahme-Auflösung"]);
        Assert.Equal("60 FPS", summary["Bilder pro Sekunde"]);
        Assert.Equal("Monitor 1", summary["Monitor"]);
        Assert.Equal("an", summary["Als Admin starten"]);
        Assert.Equal("an", summary["Replaypuffer automatisch"]);
        Assert.Equal("an (Spotify, Chrome, Firefox)", summary["Spotify & Browser"]);
        Assert.Equal("Clippy", summary["Clip-Ton"]);
        Assert.Equal("eigenes Gerät", summary["Mikrofon"]);
        Assert.Contains("5 Spotify & Browser", summary["Spuren"]);
        Assert.Equal(18, summary.Count);
    }

    [Fact]
    public void Reader_GetsBackWhatWasWritten()
    {
        using var dir = new TempDir();
        var written = Kev with
        {
            Quality = ObsQuality.High, Hotkey = "OBS_KEY_SEMICOLON", HotkeyCtrl = true, ClipSeconds = 90, Fps = 30,
            MonitorId = @"\\?\DISPLAY#GSM5B7F#1", BaseWidth = 2560, BaseHeight = 1440, OutputHeight = 1080,
            StartReplayBuffer = false, Discord = false,
        };
        ObsConfigWriter.Write(dir.Path, written, null, DateTime.Now);

        // Gespeichert war nur der Anzeigename der Taste; alles andere kommt aus den OBS-Dateien
        var read = ObsConfigReader.Read(dir.Path, new ObsSetupOptions { Hotkey = "OBS_KEY_SEMICOLON", HotkeyLabel = "Ü", MicrophoneId = written.MicrophoneId, MicrophoneName = "Headset" })!;
        Assert.Equal(ObsQuality.High, read.Quality);
        Assert.Equal(ObsEncoderKind.Nvidia, read.Encoder);
        Assert.Equal(90, read.ClipSeconds);
        Assert.Equal(30, read.Fps);
        Assert.Equal(@"F:\OBS Clips", read.ClipFolder);
        Assert.Equal((2560, 1440, 1080), (read.BaseWidth, read.BaseHeight, read.OutputHeight));
        Assert.Equal(written.MonitorId, read.MonitorId);
        Assert.Equal("Headset", read.MicrophoneName);
        Assert.False(read.Discord);
        Assert.Equal(new[] { "Spotify.exe", "chrome.exe", "firefox.exe" }, read.MediaApps.Select(a => a.Exe));
        Assert.Equal("MozillaWindowClass", read.MediaApps[2].WindowClass);
        Assert.Equal("Strg + Ü", ObsSetupPlan.Summary(read).First(x => x.Label == "Clip-Taste").Value);
        Assert.False(read.StartReplayBuffer);
        Assert.EndsWith("0 Clippy.wav", read.ClipSound);
    }

    private static string KevsOwnObs(string root)
    {
        // Kevs eigenes Profil „Kev“ (Ordner „Kev_Profil“) im erweiterten Modus mit CQP und eigene Szenensammlung „Zocken“
        var profile = Path.Combine(root, "basic", "profiles", "Kev_Profil");
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "basic.ini"),
            "[General]\r\nName=Kev\r\n\r\n[Output]\r\nMode=Advanced\r\n\r\n[AdvOut]\r\nRecEncoder=obs_nvenc_h264_tex\r\nRecFilePath=F:/OBS Clips\r\n"
            + "RecTracks=31\r\nRecRBTime=120\r\nTrack1Name=Alles\r\nTrack2Name=Game\r\nTrack3Name=Mic\r\nTrack4Name=Discord\r\nTrack5Name=Spotify\r\n\r\n"
            + "[Video]\r\nBaseCX=2560\r\nBaseCY=1440\r\nOutputCX=2560\r\nOutputCY=1440\r\nFPSType=1\r\nFPSInt=60\r\n\r\n"
            + "[Hotkeys]\r\nOBSBasic.SaveReplayBuffer={\"bindings\":[{\"control\":true,\"key\":\"OBS_KEY_SEMICOLON\"}]}\r\n");
        File.WriteAllText(Path.Combine(profile, "recordEncoder.json"), "{\"rate_control\":\"CQP\",\"cqp\":20,\"preset2\":\"p5\"}");

        var scenes = Path.Combine(root, "basic", "scenes");
        Directory.CreateDirectory(scenes);
        File.WriteAllText(Path.Combine(scenes, "Zocken.json"), """
            {"name":"Zocken","sources":[
              {"id":"game_capture","name":"Spiel","settings":{"capture_mode":"any_fullscreen","capture_audio":true}},
              {"id":"wasapi_process_output_capture","name":"Discord","settings":{"window":"Discord:Chrome_WidgetWin_1:Discord.exe"}},
              {"id":"wasapi_process_output_capture","name":"Spotify","settings":{"window":"Spotify Premium:Chrome_WidgetWin_1:Spotify.exe"}}],
             "AuxAudioDevice1":{"id":"wasapi_input_capture","name":"Mic/Aux","settings":{"device_id":"default"}}}
            """);
        File.WriteAllText(Path.Combine(root, "user.ini"), "[Basic]\r\nProfile=Kev\r\nProfileDir=Kev_Profil\r\nSceneCollection=Zocken\r\nSceneCollectionFile=Zocken\r\n");
        return root;
    }

    [Fact]
    public void Import_ReadsOwnProfileAndScenes()
    {
        using var dir = new TempDir();
        var root = KevsOwnObs(dir.Path);

        Assert.Equal(("Kev_Profil", "Zocken"), ObsConfigReader.CurrentSelection(root));
        Assert.Equal("Kev", Assert.Single(ObsConfigReader.ListProfiles(root)).Name);
        Assert.Equal("Zocken", Assert.Single(ObsConfigReader.ListSceneCollections(root)).Id);

        var o = ObsConfigReader.Import(root, "Kev_Profil", "Zocken")!;
        Assert.True(o.IsImported);
        Assert.Equal("CQP 20", o.QualityText);
        Assert.Equal(ObsEncoderKind.Nvidia, o.Encoder);
        Assert.Equal(120, o.ClipSeconds);
        Assert.Equal(60, o.Fps);
        Assert.Equal(@"F:\OBS Clips", o.ClipFolder);
        Assert.Equal("default", o.MicrophoneId);
        Assert.True(o.Discord);
        Assert.Equal("Spotify.exe", Assert.Single(o.MediaApps).Exe);
        Assert.Equal(new[] { "Alles", "Game", "Mic", "Discord", "Spotify" }, o.ImportedTracks!.Select(t => t.Name));

        var summary = ObsSetupPlan.Summary(o).ToDictionary(x => x.Label, x => x.Value);
        Assert.Equal("Kev", summary["Profil"]);
        Assert.Equal("Zocken", summary["Szenensammlung"]);
        Assert.Equal("CQP 20", summary["Qualität"]);
        Assert.Equal("Strg + Ü", summary["Clip-Taste"]);
        Assert.Equal("1 Alles · 2 Game · 3 Mic · 4 Discord · 5 Spotify", summary["Spuren"]);

        // Gemerkt und neu gelesen: bleibt beim eigenen Profil
        var again = ObsConfigReader.Read(root, o)!;
        Assert.Equal("Zocken", again.SceneCollectionName);

        // Spur-Namen in Clippy: Spur 1 (alles) aus, Rest an
        var settings = new AppSettings();
        ObsSetupPlan.ApplyToClippy(settings, o.ImportedTracks!, o.ClipFolder);
        Assert.Equal("Mic", settings.TrackNames[2]);
        Assert.False(settings.TrackEnabledByDefault[0]);
        Assert.True(settings.TrackEnabledByDefault[4]);
    }

    [Fact]
    public void ScriptSetting_AddsClipTonToOwnScenesWithBackup()
    {
        using var dir = new TempDir();
        var root = KevsOwnObs(dir.Path);
        Assert.False(ObsConfigWriter.SetScriptSetting(root, "clip-ton.lua", "auto_replay", false, "Zocken"));
        Assert.True(ObsConfigWriter.SetScriptSetting(root, "clip-ton.lua", "auto_replay", false, "Zocken", @"C:\Users\kev\AppData\Roaming\ClipManager\obs"));

        var file = Path.Combine(root, "basic", "scenes", "Zocken.json");
        Assert.True(File.Exists(file + ".vor-clippy"));
        var o = ObsConfigReader.Import(root, "Kev_Profil", "Zocken")!;
        Assert.False(o.StartReplayBuffer);
        Assert.Equal("Spotify.exe", Assert.Single(o.MediaApps).Exe);
    }

    [Fact]
    public void Reader_FindsRenamedProfileFolder()
    {
        using var dir = new TempDir();
        var other = Path.Combine(dir.Path, "basic", "profiles", "Clippy_2");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "basic.ini"), "[General]\r\nName=Clippy\r\n");
        Assert.Equal(other, ObsConfigReader.FindProfileFolder(dir.Path));
        Assert.Null(ObsConfigReader.FindProfileFolder(Path.Combine(dir.Path, "fehlt")));
    }

    [Fact]
    public void Options_SurviveSettingsJson()
    {
        var settings = new AppSettings { ObsSetup = Kev with { HotkeyLabel = "Ü", RunAsAdmin = true } };
        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.Equal("Ü", back.ObsSetup!.HotkeyLabel);
        Assert.True(back.ObsSetup.RunAsAdmin);
        Assert.Equal(3, back.ObsSetup.MediaApps.Count);
        Assert.Equal("MozillaWindowClass", back.ObsSetup.MediaApps[2].WindowClass);
    }

    [Fact]
    public void Task_XmlRunsElevatedWithWorkingDirectory()
    {
        var xml = ObsTask.Xml(@"C:\Program Files\obs-studio\bin\64bit\obs64.exe", "--startreplaybuffer", @"C:\Program Files\obs-studio\bin\64bit", @"PC\Kev & Co", true);
        var doc = System.Xml.Linq.XDocument.Parse(xml);
        System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.Equal("HighestAvailable", doc.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal("true", doc.Descendants(ns + "LogonTrigger").Single().Element(ns + "Enabled")!.Value);
        Assert.Equal(@"PC\Kev & Co", doc.Descendants(ns + "UserId").First().Value);
        Assert.EndsWith("64bit", doc.Descendants(ns + "WorkingDirectory").Single().Value);
    }
}
