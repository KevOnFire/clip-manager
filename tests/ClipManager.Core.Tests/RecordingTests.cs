using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using System.Text;
using ClipManager.Core.Obs;
using ClipManager.Core.Recording;

namespace ClipManager.Core.Tests;

public class RecordingTests
{
    [Fact]
    public void Config_SurvivesSaving()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "neu", RecordingConfig.FileName);
        var config = new RecordingSetup { Picture = RecordingPicture.Game, Folder = @"F:\Clips" }.Apply(null, (1920, 1080), [ObsSetupPlan.Spotify]);
        config.NotGames.Add("blender.exe");
        config.Sources[1].Filters.Add(new RecordingFilter { Name = "Limiter", Id = "limiter_filter", Settings = new JsonObject { ["threshold"] = -6.0 } });
        config.Save(path);

        var again = RecordingConfig.Load(path)!;
        Assert.Equal(config.Serialize(), again.Serialize());
        Assert.Equal(["Alles", "Spiel", "Mikro", "Discord", "Spotify"], again.Audio.Tracks.Select(t => t.Name));
        Assert.Equal(-6.0, (double)again.Sources[1].Filters[0].Settings["threshold"]!);
        Assert.False(File.Exists(path + ".neu"));

        // Genau diese Namen liest das Aufnahme-Programm
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("game", (string?)json["video"]!["source"]);
        Assert.Equal("", (string?)json["sources"]![0]!["obsId"]);
        Assert.Equal("OBS_KEY_F9", (string?)json["hotkeys"]!["clip"]!["key"]);
        Assert.True((bool)json["pauseWhenObsRuns"]!);
    }

    [Fact]
    public void Config_BrokenFile_IsNull()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "a.json");
        File.WriteAllText(path, "{ kaputt");
        Assert.Null(RecordingConfig.Load(path));
        Assert.Null(RecordingConfig.Load(path + "x"));
    }

    [Fact]
    public void RemoveTrack_MovesTheOthersUp()
    {
        var config = new RecordingConfig { Audio = { Tracks = [new(), new(), new(), new()] }, Sources = [new() { Mixers = 0b1101 }, new() { Mixers = 0b0010 }] };
        config.RemoveTrack(1);
        Assert.Equal([0b111, 0], config.Sources.Select(s => s.Mixers));
        Assert.Equal(3, config.Audio.Tracks.Count);
    }

    [Fact]
    public void Source_TracksAndDecibel()
    {
        var source = new RecordingSource { Mixers = 0b101 };
        source.SetTrack(1, true);
        source.SetTrack(0, false);
        Assert.Equal(0b110, source.Mixers);
        source.Decibel = -6;
        Assert.Equal(0.501, source.Volume, 3);
        source.Decibel = -100;
        Assert.Equal(0, source.Volume);
        Assert.Equal(double.NegativeInfinity, source.Decibel);
    }

    [Theory]
    [InlineData("obs_nvenc_h264_tex")]
    [InlineData("h264_texture_amf")]
    [InlineData("obs_x264")]
    [InlineData("obs_qsv11_v2")]
    [InlineData("obs_nvenc_hevc_tex")]
    public void Quality_IsRecognisedAgain(string encoder)
    {
        foreach (var preset in ObsSetupPlan.Presets)
        {
            // Einmal durch die Datei, dort stehen die Zahlen anders im Speicher
            var config = new RecordingConfig { Encoder = RecordingPresets.Encoder(preset.Quality, encoder) }.Copy();
            Assert.Equal(preset.Quality, RecordingPresets.QualityOf(config.Encoder));
            config.Encoder.Settings["bitrate"] = 12345;
            Assert.Null(RecordingPresets.QualityOf(config.Encoder));
        }
    }

    [Theory]
    [InlineData("""{ "rate_control": "CQP", "cqp": 20 }""", "CQP 20")]
    [InlineData("""{ "rate_control": "VBR", "bitrate": 10000 }""", "VBR 10 Mbit/s")]
    [InlineData("""{ "rate_control": "CRF", "crf": 18 }""", "CRF 18")]
    [InlineData("""{ "rate_control": "cbr", "bitrate": 2500 }""", "CBR 2,5 Mbit/s")]
    [InlineData("{}", "Standard")]
    public void Encoder_InWords(string settings, string expected) =>
        Assert.Equal(expected, RecordingPresets.Describe(new RecordingEncoder { Settings = (JsonObject)JsonNode.Parse(settings)! }));

    [Fact]
    public void Window_KeepsColons()
    {
        var window = new ObsWindow("Spiel: Teil 2 #1", "Klasse", "spiel.exe");
        Assert.Equal("Spiel#3A Teil 2 #221:Klasse:spiel.exe", window.ToString());
        Assert.Equal(window, ObsWindow.Parse(window.ToString()));
        Assert.Equal("", ObsWindow.Parse("kaputt").Exe);
    }

    [Theory]
    [InlineData(@"F:\\OBS Clips", @"F:\OBS Clips")]
    [InlineData(@"\\\\nas\\clips", @"\\nas\clips")]
    [InlineData(@"C:/Clips", "C:/Clips")]
    [InlineData(@"a\nb", "a\nb")]
    [InlineData(@"C:\Kev", @"C:\Kev")]
    public void Ini_UnescapesLikeObs(string raw, string expected) =>
        Assert.Equal(expected, IniFile.Parse($"[A]\nB={raw}").GetText("A", "B"));

    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public void Status_Capturing()
    {
        var status = RecordingStatus.Parse("state=capturing\nexe=valorant.exe\nrecorder=capturing\ngame=Valorant\nencoder=NVIDIA NVENC\nsince=1799999970\nlength=60\ntime=1799999999", Now);

        Assert.Equal("Nimmt auf: Valorant", status.Headline);
        Assert.Equal(0.5, status.Fill(Now));
        Assert.True(status.CanSave);
        Assert.Equal("NVIDIA NVENC", status.Encoder);
        Assert.False((status with { Saving = true }).CanSave);
        Assert.False((status with { Saving = true, State = "ending" }).CanSave);
    }

    [Theory]
    [InlineData("recorder=capturing\ngame=X\ntime=1799999000")] // Lebenszeichen zu alt
    [InlineData("recorder=closed\ntime=1800000000")]
    [InlineData("state=capturing\ntime=1800000000")]            // das ist das OBS-Skript
    [InlineData("")]
    public void Status_NotRunning(string text)
    {
        var status = RecordingStatus.Parse(text, Now);
        Assert.False(status.IsRunning);
        Assert.False(status.CanSave);
        Assert.Equal(0, status.Fill(Now));
    }

    [Fact]
    public async Task Link_AsksGetsLevelsAndReconnects()
    {
        var name = "clippy-test-" + Guid.NewGuid().ToString("N");
        await using var link = new RecorderLink(name);
        var levels = new TaskCompletionSource<IReadOnlyDictionary<string, double[]>>(TaskCreationOptions.RunContinuationsAsynchronously);
        link.Levels += l => levels.TrySetResult(l);
        await link.ShowLevelsAsync(true); // noch niemand da, wird beim Verbinden nachgeholt
        link.Start();

        using (var server = NewServer(name))
        {
            await server.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(10));
            using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
            Assert.Equal("""{"on":true,"cmd":"levels"}""", await reader.ReadLineAsync());
            await server.WriteAsync("""{"levels":{"q1":[-3.5,-4,-10,-11]}}"""u8.ToArray().Append((byte)'\n').ToArray());
            Assert.Equal(-3.5, (await levels.Task.WaitAsync(TimeSpan.FromSeconds(5)))["q1"][0]);

            var asking = link.AskAsync("page", new JsonObject { ["id"] = "limiter_filter" });
            var request = JsonNode.Parse((await reader.ReadLineAsync())!)!;
            Assert.Equal("page", (string?)request["cmd"]);
            await server.WriteAsync(Encoding.UTF8.GetBytes($"{{\"n\":{(int)request["n"]!},\"ok\":true,\"data\":{{\"x\":1}}}}\n"));
            Assert.Equal(1, (int)(await asking)!["data"]!["x"]!);

            // Aufnahme startet neu, während noch eine Frage offen ist: sofort null statt ewig warten
            asking = link.AskAsync("state");
            await reader.ReadLineAsync();
            server.Disconnect();
            Assert.Null(await asking.WaitAsync(TimeSpan.FromSeconds(5)));
        }

        using var second = NewServer(name);
        await second.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(10));
        using var again = new StreamReader(second, Encoding.UTF8, false, 1024, leaveOpen: true);
        Assert.Contains("levels", await again.ReadLineAsync());
    }

    [Fact]
    public async Task Link_WithoutRecorder_AnswersNull()
    {
        await using var link = new RecorderLink("clippy-test-" + Guid.NewGuid().ToString("N"));
        link.Start();
        Assert.Null(await link.AskAsync("state"));
        Assert.False(link.IsConnected);
    }

    [Fact]
    public async Task Link_IgnoresPipeOfSomeoneElse()
    {
        if (!OperatingSystem.IsWindows() || !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
        {
            return; // Eine Pipe mit fremdem Besitzer darf nur ein Administrator anlegen
        }

        var name = "clippy-test-" + Guid.NewGuid().ToString("N");
        await using var server = NewServer(name, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        await using var link = new RecorderLink(name);
        var connected = false;
        link.Connected += on => connected |= on;
        link.Start();
        await server.WaitForConnectionAsync(new CancellationTokenSource(5000).Token);
        await Task.Delay(500);
        Assert.False(connected || link.IsConnected);
    }

    /// <summary>Wie die Aufnahme: gehört dem Benutzer selbst. Als Administrator gehörte sie sonst der ganzen Gruppe.</summary>
    internal static NamedPipeServerStream NewServer(string name, IdentityReference? owner = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }

        using var identity = WindowsIdentity.GetCurrent();
        var rights = new PipeSecurity();
        rights.SetOwner(owner ?? identity.User!);
        rights.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, rights);
    }
}
