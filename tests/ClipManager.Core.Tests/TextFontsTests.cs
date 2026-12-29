using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using ClipManager.Core.Editing;

namespace ClipManager.Core.Tests;

public class TextFontsTests
{
    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    /// <summary>Familienname (Eintrag 1, Windows) aus einer TTF-Datei.</summary>
    private static string FamilyIn(string file)
    {
        var d = File.ReadAllBytes(file);
        int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(at));
        for (var i = 0; i < U16(4); i++)
        {
            var record = 12 + i * 16;
            if (Encoding.ASCII.GetString(d, record, 4) != "name")
            {
                continue;
            }

            var table = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(record + 8));
            for (var n = 0; n < U16(table + 2); n++)
            {
                var entry = table + 6 + n * 12;
                if (U16(entry) == 3 && U16(entry + 6) == 1)
                {
                    return Encoding.BigEndianUnicode.GetString(d, table + U16(table + 4) + U16(entry + 10), U16(entry + 8));
                }
            }
        }

        return "";
    }

    [Fact]
    public void EveryFont_HasItsFile_AndEveryFileIsOffered()
    {
        // Ein Tippfehler im Namen fiele sonst nicht auf: WPF nimmt dann still eine andere Schrift
        var files = Directory.GetFiles(Path.Combine(Repo(), "src", "ClipManager", "Fonts"), "*.ttf").Select(FamilyIn).Order();
        Assert.Equal(TextFonts.All.Select(f => f.Family).Order(), files);
        Assert.Equal(TextFonts.All.Count, TextFonts.All.Select(f => f.Id).Distinct().Count());
        Assert.Equal(TextFonts.All.Count, Directory.GetFiles(Path.Combine(Repo(), "lizenzen", "schriften"), "*.txt").Length);
    }

    [Fact]
    public void Font_IsSavedWithTheClip_AndOldTextsKeepTheStandard()
    {
        var tl = new EditTimeline(TimeSpan.FromSeconds(10));
        tl.AddOverlay(new OverlayItem { Id = "a", Kind = OverlayKind.Text, End = 3, Text = "Hi" });
        Assert.Null(tl.FindOverlay("a")!.Font);
        tl.UpdateOverlay("a", o => o.Font = "bangers");

        var state = JsonSerializer.Deserialize<ClipEditState>(JsonSerializer.Serialize(tl.ToState()))!;
        var again = new EditTimeline(TimeSpan.FromSeconds(10));
        again.Load(state);
        Assert.Equal("bangers", again.FindOverlay("a")!.Font);

        tl.Undo();
        Assert.Null(tl.FindOverlay("a")!.Font);
        Assert.Null(TextFonts.Find(null));
        Assert.Null(TextFonts.Find("gibtsnicht"));
    }

    [Theory]
    [InlineData("datei:abc.ttf", "abc.ttf")]
    [InlineData("datei:abc.OTF", "abc.OTF")]
    [InlineData("datei:", null)]
    [InlineData("datei:../abc.ttf", null)]
    [InlineData("datei:..\\abc.ttf", null)]
    [InlineData("datei:abc.exe", null)]
    [InlineData("bangers", null)]
    [InlineData(null, null)]
    public void CustomFile_OnlyFontFilesInTheFolder(string? id, string? file) => Assert.Equal(file, TextFonts.CustomFile(id));

    [Fact]
    public void Import_CopiesOnce_AndSurvivesDeletingTheOriginal()
    {
        using var dir = new TempDir();
        var source = Path.Combine(dir.Path, "Meine Schrift #1.TTF");
        File.WriteAllText(source, "x");
        var folder = Path.Combine(dir.Path, "kopien");
        var id = TextFonts.Import(source, folder);
        Assert.Equal(id, TextFonts.Import(source, folder));
        File.Delete(source);
        Assert.Single(Directory.GetFiles(folder));
        Assert.True(File.Exists(Path.Combine(folder, TextFonts.CustomFile(id)!)));
    }

    [Theory]
    [InlineData(null, "Clutch!")]
    [InlineData("Text", "Clutch!")]
    [InlineData(" GG ", "GG")]
    [InlineData("Das war knapp", "Das")]
    [InlineData("Donaudampfschiff", "Donaudam…")]
    public void Sample_ShowsOwnText(string? text, string expected) => Assert.Equal(expected, TextFonts.Sample(text));
}
