using ClipManager.Core.Feedback;

namespace ClipManager.Core.Tests;

public class FeedbackLogTests
{
    private static string Clean(string log, params string[] clips) => FeedbackLog.Clean(log, ["Kevin", "KEVS-PC"], clips);

    [Theory]
    [InlineData("\"F:\\OBS Clips\\Mein Clip.mp4\" konnte nicht gelöscht werden: IOException", "\"<Pfad .mp4>\" konnte nicht gelöscht werden: IOException")]
    [InlineData("Clip-Infos für \"\\\\NAS\\Clips\\Tom's Ass.mkv\" kaputt", "Clip-Infos für \"<Pfad .mkv>\" kaputt")]
    [InlineData("F:\\OBS Clips\\Tom's Ass.mp4: No such file", "<Pfad .mp4>: No such file")]
    [InlineData("Error opening input file F:/OBS Clips/a b.mp4.", "Error opening input file <Pfad .mp4>")]
    [InlineData("The process cannot access the file 'C:\\Users\\Kevin\\x.json' because", "The process cannot access the file '<Pfad .json>")]
    [InlineData("Ordner C:\\Programme\\Clippy", "Ordner <Pfad>")]
    [InlineData("Start, Ordner C:\\Clippy (BaseDirectory C:\\Users\\Kevin\\Clippy)", "Start, Ordner <Pfad>")]
    [InlineData("FFmpeg: C:\\a b\\ffmpeg.exe, ffprobe: C:\\a b\\ffprobe.exe", "FFmpeg: <Pfad .exe>: <Pfad .exe>")]
    [InlineData("Export Versuch 1: 1080p60, Encoder h264_nvenc", "Export Versuch 1: 1080p60, Encoder h264_nvenc")]
    public void Clean_RemovesPaths(string line, string expected) => Assert.Equal(expected, Clean(line));

    [Fact]
    public void Clean_KeepsStackTraceFromBuildMachine()
    {
        const string line = @"   at ClipManager.App.Start() in D:\a\clip-manager\clip-manager\src\ClipManager\App.xaml.cs:line 299";
        Assert.Equal(line.Trim(), Clean(line));
    }

    [Fact]
    public void Clean_RemovesNames()
    {
        var text = Clean("Hallo kevin auf Kevs-PC, Kevinator bleibt. Datei Clip 12.mp4 und clip 1.mp4, Los", "Clip 1", "Clip 12", "Los");
        Assert.Equal("Hallo <Name> auf <Name>, Kevinator bleibt. Datei <Clip>.mp4 und <Clip>.mp4, Los", text);
    }

    [Theory]
    [InlineData("https://discord.com/api/webhooks/1/abc_DEF-1")]
    [InlineData("github_pat_11ABC_def")]
    [InlineData("ghp_abcdef123")]
    public void Clean_RemovesSecrets(string secret) => Assert.Equal("vorher <geheim> nachher", Clean($"vorher {secret} nachher"));

    [Fact]
    public void Clean_KeepsOnlyWholeLinesFromTheEnd()
    {
        var log = string.Join("\r\n", Enumerable.Range(0, 5000).Select(i => $"Zeile {i} mit etwas Text dahinter"));
        var text = Clean(log);
        Assert.True(text.Length <= FeedbackLog.MaxLength);
        Assert.StartsWith("Zeile ", text);
        Assert.EndsWith("Zeile 4999 mit etwas Text dahinter", text);
    }

    [Fact]
    public void Read_MissingOrEmptyFile_IsNull()
    {
        Assert.Null(FeedbackLog.Read(null, [], []));
        Assert.Null(FeedbackLog.Read(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".txt"), [], []));
        var file = Path.GetTempFileName();
        try
        {
            Assert.Null(FeedbackLog.Read(file, [], []));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
