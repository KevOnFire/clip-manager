using ClipManager.Core.Updates;

namespace ClipManager.Core.Tests;

public class ChangelogTests
{
    private static ReleaseInfo R(int minor, string notes, bool beta = false) =>
        new(new Version(0, minor, 0), $"v0.{minor}.0{(beta ? "-beta" : "")}", "https://x/z.zip", notes, 1, beta);

    private static readonly ReleaseInfo[] Releases =
    {
        R(96, "Merge pull request #40 from KevOnFire/pfeile\n\nPfeile im Video"),
        R(98, "Merge pull request #41 from KevOnFire/x\n\nSpuren links"),
        R(99, "- Beta-Zeug", beta: true),
        R(100, "- **Neu:** Bildlaufleiste\n- Kacheln"),
    };

    [Fact]
    public void Between_ZeigtUebersprungeneVersionen_OhneBeta()
    {
        var entries = Changelog.Between(Releases, new Version(0, 96, 0), new Version(0, 100, 0), includeBeta: false);
        Assert.Equal(new[] { 100, 98 }, entries.Select(e => e.Version.Minor));
        Assert.Equal(new[] { "• Neu: Bildlaufleiste", "• Kacheln" }, entries[0].Lines);
        Assert.Equal(new[] { "Spuren links" }, entries[1].Lines);
    }

    [Fact]
    public void Between_MitBeta_UndOhneVorherigeVersionNurDieJetzige()
    {
        Assert.Equal(new[] { 100, 99, 98 }, Changelog.Between(Releases, new Version(0, 96, 0), new Version(0, 100, 0), includeBeta: true).Select(e => e.Version.Minor));
        Assert.Equal(new[] { 98 }, Changelog.Between(Releases, null, new Version(0, 98, 0), includeBeta: false).Select(e => e.Version.Minor));

        // Installierte Version ist selbst eine Beta: die wird immer gezeigt
        Assert.Equal(new[] { 99 }, Changelog.Between(Releases, new Version(0, 98, 0), new Version(0, 99, 0), includeBeta: false).Select(e => e.Version.Minor));
    }

    [Fact]
    public void CleanNotes_EntferntMergeZeileUndSignatur()
    {
        var lines = Changelog.CleanNotes("Merge pull request #1 from a/b\r\n\r\n## Neu\r\n* Eins\r\n\r\n🤖 Generated with Claude Code\r\nhttps://claude.ai/code/x");
        Assert.Equal(new[] { "Neu", "• Eins" }, lines);
        Assert.Empty(Changelog.CleanNotes(null));
    }

    [Fact]
    public void Newest_BetaNurWennGewuenscht()
    {
        var list = new[] { R(100, "a"), R(101, "b", beta: true) };
        Assert.Equal(100, UpdateChecker.Newest(list, includeBeta: false)!.Version.Minor);
        Assert.Equal(101, UpdateChecker.Newest(list, includeBeta: true)!.Version.Minor);
    }

    [Fact]
    public void ParseReleases_LiestListeMitBetaUndDatum()
    {
        const string json = """
        [
          { "tag_name": "v0.101.0-beta", "prerelease": true, "published_at": "2026-11-28T18:00:00Z", "body": "b",
            "assets": [ { "name": "ClipManager-win-x64.zip", "browser_download_url": "https://x/b.zip", "size": 2 } ] },
          { "tag_name": "v0.100.0", "prerelease": false, "body": "a",
            "assets": [ { "name": "ClipManager-win-x64.zip", "browser_download_url": "https://x/a.zip", "size": 1 } ] },
          "kaputt"
        ]
        """;
        var releases = UpdateChecker.ParseReleases(json);
        Assert.Equal(2, releases.Count);
        Assert.True(releases[0].IsBeta);
        Assert.Equal(new Version(0, 101, 0, 0), releases[0].Version);
        Assert.Equal(2026, releases[0].PublishedAt!.Value.Year);
        Assert.False(releases[1].IsBeta);
        Assert.Empty(UpdateChecker.ParseReleases("{}"));
    }
}
