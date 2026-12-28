using System.Xml.Linq;
using ClipManager.Core.Obs;
using ClipManager.Core.Recording;
using ClipManager.Core.Settings;
using ClipManager.Core.Toast;

namespace ClipManager.Core.Tests;

public sealed class RecorderAdminTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("clippy-admin").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Make(string name, string? stamp, bool exe = true)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, name)).FullName;
        if (stamp is not null)
        {
            File.WriteAllText(Path.Combine(folder, RecorderAdmin.StampFile), stamp);
        }

        if (exe)
        {
            File.WriteAllText(Path.Combine(folder, RecorderAdmin.ExeName), "");
        }

        return folder;
    }

    [Fact]
    public void Copy_CountsOnlyWithSameStamp()
    {
        var app = Make("app", "ABC\r\n");
        Assert.True(RecorderAdmin.IsReady(app, Make("gleich", "ABC\n")));
        Assert.False(RecorderAdmin.IsReady(app, Make("alt", "ABD")));
        Assert.False(RecorderAdmin.IsReady(app, Make("ohne exe", "ABC", exe: false)));
        Assert.False(RecorderAdmin.IsReady(app, Make("halb kopiert", null)));
        Assert.False(RecorderAdmin.IsReady(app, Path.Combine(_folder, "fehlt")));
    }

    [Fact]
    public void Copy_WithoutAnyStampNeverCounts() =>
        Assert.False(RecorderAdmin.IsReady(Make("selbst gebaut", null), Make("auch ohne", null)));

    [Theory]
    [InlineData("build=5", "build=6", true, true)]
    [InlineData("build=5", "build=5", true, true)]
    [InlineData("build=5", "build=4", true, false)]
    [InlineData("build=5", "build=6", false, false)]
    [InlineData(null, "build=6", true, false)]
    [InlineData("build=5", "quatsch", true, false)]
    public void Copy_RenewsItselfOnlyToProvenNewerVersion(string? old, string fresh, bool proven, bool expected)
    {
        var (app, copy) = (Make("app", "B"), Make("kopie", "A"));
        File.WriteAllText(Path.Combine(app, RecorderAdmin.ListFile), fresh + "\n");
        if (old is not null)
        {
            File.WriteAllText(Path.Combine(copy, RecorderAdmin.ListFile), old + "\n");
        }

        if (proven)
        {
            File.WriteAllText(Path.Combine(app, RecorderAdmin.ProofFile), "{}");
        }

        Assert.Equal(expected, RecorderAdmin.CanRenew(app, copy));
    }

    [Fact]
    public void Task_IsPerUserAndRecognised()
    {
        var name = RecorderAdmin.TaskName("S-1-5-21-1");
        Assert.Equal(@"Clippy\Aufnahme S-1-5-21-1", name);
        Assert.True(RecorderAdmin.IsTaskFile(name.Split('\\')[1]));
        Assert.False(RecorderAdmin.IsTaskFile("OBS Studio"));
    }

    [Fact]
    public void Task_StartsOnlyOnDemand()
    {
        var doc = XDocument.Parse(ObsTask.Xml(@"C:\Program Files\Clippy Aufnahme\ClippyRekorder.exe", "", @"C:\Program Files\Clippy Aufnahme", "S-1-5-21-1", false, "Test & mehr", 5));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.Equal("false", doc.Descendants(ns + "LogonTrigger").Single().Element(ns + "Enabled")!.Value);
        Assert.Equal("Test & mehr", doc.Descendants(ns + "Description").Single().Value);
        Assert.Equal("5", doc.Descendants(ns + "Priority").Single().Value);
        Assert.Equal("HighestAvailable", doc.Descendants(ns + "RunLevel").Single().Value);
    }

    [Fact]
    public void Config_KeepsAdminSwitch()
    {
        Assert.False(ToastConfig.Parse("aufnahme=1").RecordingAdmin);
        var config = ToastConfig.Parse("aufnahme=1\naufnahmeadmin=1");
        Assert.True(config.RecordingAdmin);
        Assert.True(ToastConfig.Parse(config.Serialize()).RecordingAdmin);
    }

    [Theory]
    [InlineData("recorder=capturing\ngame=Valorant\nadmin=1\ntime=100", "Nimmt auf: Valorant", "Valorant", true)]
    [InlineData("recorder=capturing\ntime=100", "Nimmt auf: Desktop", "Desktop", false)]
    public void Status_SaysWhatIsRecorded(string text, string headline, string what, bool admin)
    {
        var status = RecordingStatus.Parse(text, DateTimeOffset.FromUnixTimeSeconds(101));
        Assert.Equal((headline, what, admin), (status.Headline, status.What, status.IsAdmin));
    }
}

public sealed class RemoveTrackTests
{
    [Fact]
    public void RemoveTrack_MovesTheOthersUpWithNameColorAndSwitch()
    {
        var settings = new AppSettings
        {
            TrackNames = new() { [0] = "Alles", [1] = "Spiel", [2] = "Mikro", [3] = "Discord" },
            TrackColors = new() { [2] = "#112233" },
            TrackEnabledByDefault = new() { [0] = false, [1] = true, [3] = false },
        };
        var before = Enumerable.Range(0, 4).Select(settings.TrackColor).ToList();

        settings.RemoveTrack(1, 4);

        Assert.Equal(new() { [0] = "Alles", [1] = "Mikro", [2] = "Discord" }, settings.TrackNames);
        Assert.Equal(new() { [0] = false, [2] = false }, settings.TrackEnabledByDefault);
        Assert.Equal([before[0], before[2], before[3]], Enumerable.Range(0, 3).Select(settings.TrackColor));
    }

    [Fact]
    public void RemoveTrack_LastOneLeavesTheRestAlone()
    {
        var settings = new AppSettings { TrackNames = new() { [0] = "Alles", [1] = "Spiel" }, TrackColors = [], TrackEnabledByDefault = [] };
        settings.RemoveTrack(1, 2);
        Assert.Equal(new() { [0] = "Alles" }, settings.TrackNames);
        Assert.Empty(settings.TrackColors);
    }
}
