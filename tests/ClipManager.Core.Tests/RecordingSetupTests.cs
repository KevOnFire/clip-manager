using System.Text.Json.Nodes;
using ClipManager.Core.Obs;
using ClipManager.Core.Recording;
using ClipManager.Core.Settings;

namespace ClipManager.Core.Tests;

public class RecordingSetupTests
{
    private static readonly (int, int) Monitor = (2560, 1440);
    private static readonly ObsApp[] Apps = [ObsSetupPlan.Spotify, ObsSetupPlan.BrowserFor("chrome.exe")];

    private static string[] Tracks(RecordingConfig config) => [.. config.Audio.Tracks.Select(t => t.Name)];

    private static RecordingSource Source(RecordingConfig config, string name) => config.Sources.Single(s => s.Name == name);

    [Fact]
    public void First_EverySourceHasItsOwnTrack()
    {
        var config = new RecordingSetup { Folder = @"D:\Clips", OutputHeight = 1080, Seconds = 30 }.Apply(null, Monitor, Apps);
        Assert.Equal(["Alles", "Spiel", "Mikro", "Discord", "Spotify & Browser"], Tracks(config));
        Assert.Equal([0b11, 0b101, 0b1001, 0b10001, 0b10001], config.Sources.Select(s => s.Mixers));
        Assert.Equal(["", "", "Discord.exe", "Spotify.exe", "chrome.exe"], config.Sources.Select(s => s.Program));
        Assert.Equal(config.Sources.Count, config.Sources.Select(s => s.Key).Distinct().Count());
        Assert.Equal((1920, 1080, 0, 60), (config.Video.OutputWidth, config.Video.OutputHeight, config.Video.BaseHeight, config.Video.FpsNum));
        Assert.Equal((30, @"D:\Clips", "OBS_KEY_F9"), (config.Clip.Seconds, config.Clip.Folder, config.Hotkeys.Clip!.Key));
        Assert.Equal(RecordingPicture.Monitor, config.Video.Source);
    }

    [Theory]
    [InlineData(false, false, false, "Alles,Spiel")]
    [InlineData(true, false, false, "Alles,Spiel,Mikro")]
    [InlineData(false, true, false, "Alles,Spiel,Discord")]
    [InlineData(false, false, true, "Alles,Spiel,Spotify & Browser")]
    [InlineData(false, true, true, "Alles,Spiel,Discord,Spotify & Browser")]
    public void First_NoGaps(bool mic, bool discord, bool media, string tracks)
    {
        var config = new RecordingSetup { Microphone = mic ? "default" : null, Discord = discord, Media = media }.Apply(null, Monitor, Apps);
        Assert.Equal(tracks.Split(','), Tracks(config));
        Assert.All(config.Audio.Tracks.Select((_, i) => i), i => Assert.Contains(config.Sources, s => s.IsOn(i)));
        Assert.All(config.Sources, s => Assert.True(s.IsOn(0)));
    }

    [Fact]
    public void First_NoMediaAppsOnThisPc_NoEmptyTrack() =>
        Assert.Equal(["Alles", "Spiel", "Mikro", "Discord"], Tracks(new RecordingSetup().Apply(null, Monitor, [])));

    [Theory]
    [InlineData(ObsQuality.Small)]
    [InlineData(ObsQuality.Medium)]
    [InlineData(ObsQuality.High)]
    public void Quality_StaysKnownUntilTheGraphicsCardIsFound(ObsQuality quality)
    {
        // Welcher Kodierer es wird, steht erst fest, wenn die Aufnahme läuft. Bis dahin ist die Kennung leer
        var config = new RecordingSetup { Quality = quality }.Apply(null, Monitor, Apps);
        Assert.Equal("", config.Encoder.Id);
        Assert.Equal(quality, RecordingPresets.QualityOf(config.Encoder));
        Assert.Equal(ObsSetupPlan.PresetFor(quality).Bitrate, ObsValue.Number(config.Encoder.Settings["bitrate"]));
    }

    [Theory]
    [InlineData("default", true, true)]
    [InlineData(null, false, true)]
    [InlineData("{0.0.1}.mikro", true, false)]
    public void Again_WithoutChanges_ChangesNothing(string? mic, bool discord, bool media)
    {
        var config = new RecordingSetup { Microphone = mic, Discord = discord, Media = media, OutputHeight = 720, Quality = ObsQuality.High, Fps = (30, 1) }.Apply(null, Monitor, Apps);
        Assert.Equal(config.Serialize(), RecordingSetup.From(config, 1440, Apps).Apply(config, Monitor, Apps).Serialize());
    }

    /// <summary>So kommt es bei jemandem mit eigenem OBS an: andere Namen, Filter, das Spiel nicht auf Spur 1, eigene Werte beim Kodierer.</summary>
    private static RecordingConfig FromObs() => new()
    {
        Video = { Source = RecordingPicture.GameOrMonitor, BaseWidth = 2560, BaseHeight = 1440, OutputWidth = 2560, OutputHeight = 1440, FpsNum = 120 },
        Encoder = new RecordingEncoder { Id = "obs_nvenc_h264_tex", Settings = new JsonObject { ["rate_control"] = "CQP", ["cqp"] = 20 } },
        Audio = { Tracks = [new() { Name = "Mix", Bitrate = 320 }, new() { Name = "Game Audio" }, new() { Name = "Mic" }, new() { Name = "Discord" }, new() { Name = "Musik" }] },
        Sources =
        [
            new() { Key = "q1", Name = "Game Audio", Mixers = 0b10 },
            new()
            {
                Key = "q2", Name = "Mic", ObsId = RecordingSourceKind.Microphone, Settings = new JsonObject { ["device_id"] = "rode" }, Mixers = 0b101, Volume = 0.5, Sync = 40,
                Filters = [new RecordingFilter { Name = "Limiter", Id = "limiter_filter" }],
            },
            new() { Key = "q3", Name = "Discord", ObsId = RecordingSourceKind.Program, Settings = RecordingPresets.Program(new ObsApp("Discord", "DiscordPTB.exe")), Mixers = 0b1001 },
            new() { Key = "q4", Name = "Spotify", ObsId = RecordingSourceKind.Program, Settings = RecordingPresets.Program(ObsSetupPlan.Spotify), Mixers = 0b10001 },
        ],
        NotGames = ["blender.exe"],
        OnlyWithGame = true,
    };

    [Fact]
    public void Again_KeepsWhatCameFromObs()
    {
        var before = FromObs();
        var setup = RecordingSetup.From(before, 1440, Apps);
        Assert.Null(setup.Quality);
        Assert.Equal((0, "rode", true, true), (setup.OutputHeight, setup.Microphone, setup.Discord, setup.Media));
        Assert.Equal(before.Serialize(), setup.Apply(before, Monitor, Apps).Serialize());
    }

    [Fact]
    public void Again_OtherMicrophone_KeepsItsFilters()
    {
        var before = FromObs();
        var config = (RecordingSetup.From(before, 1440, Apps) with { Microphone = "neu" }).Apply(before, Monitor, Apps);
        var mic = Source(config, "Mic");
        Assert.Equal(("neu", 0.5, 40, 1), (ObsValue.Text(mic.Settings["device_id"]), mic.Volume, mic.Sync, mic.Filters.Count));
        Assert.Equal("rode", ObsValue.Text(Source(before, "Mic").Settings["device_id"])); // das alte bleibt unberührt, falls man abbricht
        Assert.Equal(Tracks(before), Tracks(config));
    }

    [Fact]
    public void Again_WithoutDiscord_TrackGoesAndTheRestMovesUp()
    {
        var before = FromObs();
        var config = (RecordingSetup.From(before, 1440, Apps) with { Discord = false }).Apply(before, Monitor, Apps);
        Assert.Equal(["Mix", "Game Audio", "Mic", "Musik"], Tracks(config));
        Assert.Equal([0b10, 0b101, 0b1001], config.Sources.Select(s => s.Mixers));
    }

    [Fact]
    public void Again_TrackWithSomethingElseOnIt_Stays()
    {
        var before = FromObs();
        before.Sources.Add(new RecordingSource { Key = "q5", Name = "TeamSpeak", ObsId = RecordingSourceKind.Program, Settings = RecordingPresets.Program(new ObsApp("TeamSpeak", "ts3client_win64.exe")), Mixers = 0b1001 });
        var config = (RecordingSetup.From(before, 1440, Apps) with { Discord = false }).Apply(before, Monitor, Apps);
        Assert.Equal(5, config.Audio.Tracks.Count);
        Assert.True(Source(config, "TeamSpeak").IsOn(3));
    }

    [Fact]
    public void Again_MediaBack_GetsANewTrackAtTheEnd()
    {
        var before = FromObs();
        var without = (RecordingSetup.From(before, 1440, Apps) with { Media = false, Microphone = null }).Apply(before, Monitor, Apps);
        Assert.Equal(["Mix", "Game Audio", "Discord"], Tracks(without));
        var config = (RecordingSetup.From(without, 1440, Apps) with { Media = true }).Apply(without, Monitor, Apps);
        Assert.Equal(["Mix", "Game Audio", "Discord", "Spotify & Browser"], Tracks(config));
        Assert.Equal((0b1001, 320), (Source(config, "Spotify").Mixers, config.Audio.Tracks[3].Bitrate));
    }

    [Fact]
    public void Again_BrowserClippyDoesNotKnow_GoesAndComesBackOnlyOnce()
    {
        ObsApp[] apps = [ObsSetupPlan.Spotify, ObsSetupPlan.BrowserFor("waterfox.exe")];
        var before = new RecordingSetup().Apply(null, Monitor, apps);
        Assert.Equal(["Spotify", "waterfox"], RecordingSetup.MediaSources(before, apps).Select(s => s.Name));
        var without = (RecordingSetup.From(before, 1440, apps) with { Media = false }).Apply(before, Monitor, apps);
        Assert.Equal(["Alles", "Spiel", "Mikro", "Discord"], Tracks(without));
        Assert.False(RecordingSetup.From(without, 1440, apps).Media);
        var again = (RecordingSetup.From(without, 1440, apps) with { Media = true }).Apply(without, Monitor, apps);
        Assert.Equal(before.Sources.Select(s => (s.Name, s.Mixers)), again.Sources.Select(s => (s.Name, s.Mixers)));
    }

    /// <summary>Im Editor hängen an/aus und Farbe an der Nummer der Spur, sie müssen mit aufrücken.</summary>
    [Fact]
    public void Again_TracksGo_EditorSettingsMoveUpToo()
    {
        var before = new RecordingSetup().Apply(null, Monitor, Apps);
        var settings = new AppSettings { TrackEnabledByDefault = { [2] = false, [4] = false }, TrackColors = { [4] = "#112233" } };
        (RecordingSetup.From(before, 1440, Apps) with { Microphone = null, Discord = false }).Apply(before, Monitor, Apps, settings.RemoveTrack);
        Assert.Equal([(2, false)], settings.TrackEnabledByDefault.Select(t => (t.Key, t.Value)));
        Assert.Equal("#112233", settings.TrackColor(2));
    }

    [Fact]
    public void Again_AllTracksFull_NewSourceOnlyInTheMix()
    {
        var before = FromObs();
        before.Sources.RemoveAll(s => s.Name == "Mic");
        before.Audio.Tracks.Add(new RecordingTrack { Name = "Noch eine" });
        var config = (RecordingSetup.From(before, 1440, Apps) with { Microphone = "default" }).Apply(before, Monitor, Apps);
        Assert.Equal(RecordingConfig.MaxTracks, config.Audio.Tracks.Count);
        Assert.Equal(1, Source(config, "Mikro").Mixers);
    }

    [Fact]
    public void Again_GameSoundMissing_ComesBack()
    {
        var before = FromObs();
        before.Sources.RemoveAll(s => s.ObsId == RecordingSourceKind.Game);
        var config = RecordingSetup.From(before, 1440, Apps).Apply(before, Monitor, Apps);
        Assert.Equal("Spiel", config.Audio.Tracks[5].Name);
        Assert.Equal(0b100001, Source(config, "Spiel").Mixers);
    }

    [Fact]
    public void Again_OtherSize_FollowsTheMonitor()
    {
        var before = FromObs();
        var config = (RecordingSetup.From(before, 1440, Apps) with { OutputHeight = 1080, Quality = ObsQuality.High }).Apply(before, Monitor, Apps);
        Assert.Equal((0, 0, 1920, 1080), (config.Video.BaseWidth, config.Video.BaseHeight, config.Video.OutputWidth, config.Video.OutputHeight));
        Assert.Equal("obs_nvenc_h264_tex", config.Encoder.Id);
        Assert.Equal(ObsQuality.High, RecordingPresets.QualityOf(config.Encoder));

        // Zurück auf „wie der Monitor“, auch auf einem anderen
        var back = (RecordingSetup.From(config, 1440, Apps) with { OutputHeight = 0, MonitorId = "zwei" }).Apply(config, (1920, 1080), Apps);
        Assert.Equal((0, 0, "zwei"), (back.Video.OutputWidth, back.Video.OutputHeight, back.Video.MonitorId));
    }
}
