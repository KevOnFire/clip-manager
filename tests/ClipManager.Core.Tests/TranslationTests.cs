using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ClipManager.Core.Library;
using ClipManager.Core.Settings;
using ClipManager.Core.Toast;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ClipManager.Core.Tests;

/// <summary>Stellt die Sprache um. Die gilt überall, deshalb läuft das hier nicht neben den anderen Tests.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class EnglishCollection
{
    public const string Name = "Englisch";
}

[Collection(EnglishCollection.Name)]
public sealed class EnglishTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    public EnglishTests() => Translation.Use("en");

    public void Dispose() => Translation.Use("de");

    [Fact]
    public void Tr_TakesEnglishText() => Assert.Equal("Sound", Translation.Tr("Ton", "Sound"));

    [Fact]
    public void Numbers_AreWrittenInEnglish() => Assert.Equal("1.5", 1.5.ToString("0.0", Translation.Culture));

    [Fact]
    public void Dates_AreShownInEnglish()
    {
        Assert.Equal("Thu, November 12, 2026", DateJump.DayText(new DateOnly(2026, 11, 12), withYear: true));
        Assert.Equal("Thu, November 12", DateJump.DayText(new DateOnly(2026, 11, 12), withYear: false));
        Assert.Equal("May 2026", DateJump.MonthText(new DateOnly(2026, 5, 1)));
    }

    [Theory]
    [InlineData("11/12", true, 11, 12)]
    [InlineData("11/12", false, 12, 11)]
    [InlineData("11/25", false, 11, 25)] // Monat 25 gibt es nicht
    [InlineData("25/11", true, 11, 25)]
    [InlineData("11/12/2026", true, 11, 12)]
    [InlineData("11.12.", true, 12, 11)] // mit Punkten ist es immer die deutsche Schreibweise
    public void Slash_FollowsWindows(string text, bool monthFirst, int month, int day) =>
        Assert.Equal(new DateOnly(2026, month, day), DateJump.Parse(text, Today, monthFirst)?.From);

    [Fact]
    public void Changelog_ShowsEnglishPart() =>
        Assert.Equal(["• New: English"], Updates.Changelog.CleanNotes("- Neu: Englisch\r\n\r\n### English\r\n- New: English"));

    [Fact]
    public void PopUp_GetsEnglishDefaultText()
    {
        Assert.Equal("Clip saved", ToastConfig.DefaultText);
        Assert.Equal("Clip saved", new ToastConfig().Text);
    }
}

public sealed class TranslationTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    [Theory]
    [InlineData(null, true, false)]
    [InlineData(null, false, true)]
    [InlineData("", false, true)]
    [InlineData("quatsch", true, false)]
    [InlineData("de", false, false)]
    [InlineData("en", true, true)]
    [InlineData(" EN ", true, true)]
    public void Language_FollowsWindowsUnlessChosen(string? choice, bool windowsIsGerman, bool english) =>
        Assert.Equal(english, Translation.IsEnglish(choice, () => windowsIsGerman));

    [Fact]
    public void ReadLanguage_WorksWithoutAndWithBrokenFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"clippy-sprache-{Guid.NewGuid():N}.json");
        Assert.Null(SettingsStore.ReadLanguage(path));
        try
        {
            File.WriteAllText(path, "{ kaputt");
            Assert.Null(SettingsStore.ReadLanguage(path));
            new SettingsStore(path).Save(new AppSettings { Language = "en" });
            Assert.Equal("en", SettingsStore.ReadLanguage(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("nov 12", 2026, 11, 12)]
    [InlineData("November 12th, 2025", 2025, 11, 12)]
    [InlineData("12 dec", 2026, 12, 12)]
    [InlineData("3rd may", 2026, 5, 3)]
    [InlineData("yesterday", 2026, 12, 27)]
    [InlineData("today", 2026, 12, 28)]
    [InlineData("saturday", 2026, 12, 26)]
    [InlineData("samstag", 2026, 12, 26)]
    public void Dates_CanBeTypedInBothLanguages(string text, int year, int month, int day) =>
        Assert.Equal(new DateOnly(year, month, day), DateJump.Parse(text, Today)?.From);

    [Fact]
    public void Changelog_HidesEnglishPartInGerman()
    {
        Assert.Equal(["• Neu: Englisch"], Updates.Changelog.CleanNotes("- Neu: Englisch\n\n### English\n- New: English"));
        Assert.Equal(["• Neu: Englisch"], Updates.Changelog.CleanNotes("- Neu: Englisch"));
    }

    // ---------- Vergessene Texte finden ----------

    /// <summary>In XAML gehört jeder Text in <c>{l:Tr 'Deutsch', 'English'}</c>, außer er heißt in beiden Sprachen gleich.</summary>
    [Fact]
    public void Xaml_HasNoGermanOnlyTexts()
    {
        var same = new HashSet<string>
        {
            "+ Plugin", "1. OBS", "2.  Webhooks", "3. Clip", "5 GB", "AMD (AMF)", "Box", "Changelog", "Clip", "Clippy", "Credits",
            "Credits to Yippie for the Logo and the Name", "Deutsch", "Discord", "Drag & Drop", "Editor", "English", "Enter", "Export", "FFmpeg", "FX",
            "Feedback", "GIF", "GitHub", "JPG", "Monitor", "NVIDIA (NVENC)", "Name A–Z", "Nitro", "Nitro (MB)", "Nitro Basic", "Nitro Basic (MB)",
            "OBS Studio", "PNG", "Text", "Updates", "Zoom", "github.com/KevOnFire/clip-manager",
        };
        var shown = new HashSet<string> { "Text", "Content", "Header", "ToolTip", "Title", "Hint", "More", "PlaceholderText", "AutomationProperties.Name", "OnContent", "OffContent" };
        var found = new List<string>();
        foreach (var file in Files("ClipManager", "*.xaml"))
        {
            var xaml = System.Xml.Linq.XDocument.Load(file, System.Xml.Linq.LoadOptions.SetLineInfo);
            foreach (var element in xaml.Descendants())
            {
                var texts = element.Attributes().Where(a => shown.Contains(a.Name.LocalName)).Select(a => a.Value)
                    .Concat(element.Nodes().OfType<System.Xml.Linq.XText>().Select(t => t.Value.Trim()))
                    .Concat(element.Name.LocalName == "Setter" && shown.Contains(element.Attribute("Property")?.Value ?? "") ? [element.Attribute("Value")?.Value ?? ""] : []);
                found.AddRange(texts
                    .Where(t => !t.StartsWith('{') && Regex.IsMatch(t, @"\p{L}{2}") && !same.Contains(t))
                    .Select(t => $"{Path.GetFileName(file)}:{((System.Xml.IXmlLineInfo)element).LineNumber} {t}"));
            }
        }

        Assert.True(found.Count == 0, "Nur auf Deutsch, bitte {l:Tr '…', '…'} nehmen:\n" + string.Join("\n", found));
    }

    /// <summary>In C# gehört jeder sichtbare Text in <c>Tr("Deutsch", "English")</c>. Protokoll und Kommentare bleiben Deutsch.</summary>
    [Fact]
    public void Code_HasNoGermanOnlyTexts()
    {
        // Sieht man nie: Name einer Knopf-Gruppe und eine Meldung fürs Protokoll
        var hidden = new HashSet<string> { "EinrichtenQualität", "Icon aus Windows lesen" };
        var found = new List<string>();
        foreach (var file in Files("ClipManager", "*.cs").Concat(Files("ClipManager.Core", "*.cs")).Concat(Files("ClippyMini", "*.cs")))
        {
            foreach (var token in CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot().DescendantTokens())
            {
                if (!(token.IsKind(SyntaxKind.StringLiteralToken) || token.IsKind(SyntaxKind.InterpolatedStringTextToken))
                    || hidden.Contains(token.ValueText) || !LooksGerman(token.ValueText) || token.Parent!.Ancestors().Any(IsFine))
                {
                    continue;
                }

                found.Add($"{Path.GetFileName(file)}:{token.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {token.ValueText}");
            }
        }

        Assert.True(found.Count == 0, "Nur auf Deutsch, bitte Tr(\"…\", \"…\") nehmen:\n" + string.Join("\n", found));
    }

    private static bool LooksGerman(string text) => text.Length > 1 && !text.Contains("http://schemas.") && Regex.IsMatch(text,
        @"[äöüßÄÖÜ„]|\b(der|die|das|und|oder|nicht|nichts|kein|keine|ist|sind|wird|mit|von|zu|auf|aus|für|beim|noch|nur|ein|eine|Datei|Ordner|Spur|Spuren|Bild|Bilder|Fenster|Sekunden|Minuten|Stelle)\b.*\s|\s.*\b(der|die|das|und|oder|nicht|kein|keine|ist|sind|wird|mit|von|zu|auf|aus|beim|noch|nur|ein|eine|Datei|Ordner|Spur|Spuren|Bild|Bilder|Fenster|Sekunden|Minuten|Stelle)\b");

    private static bool IsFine(SyntaxNode node) => node switch
    {
        AttributeSyntax => true,
        InvocationExpressionSyntax call => Regex.IsMatch(call.Expression.ToString(), @"^Tr$|(^|\.)Log\.\w+$|(^|\.)Begins$"),
        ConditionalAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "log" } } => true,
        // Beide Sprachen getrennt: „GermanMonths“ neben „EnglishMonths“
        VariableDeclaratorSyntax field => field.Identifier.ValueText.StartsWith("German", StringComparison.Ordinal),
        _ => false,
    };

    private static IEnumerable<string> Files(string project, string pattern, [CallerFilePath] string here = "") =>
        Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", project), pattern, SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]"));
}
