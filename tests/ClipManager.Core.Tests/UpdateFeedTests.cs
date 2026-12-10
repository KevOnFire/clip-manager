using System.Net;
using ClipManager.Core.Updates;

namespace ClipManager.Core.Tests;

public class UpdateFeedTests
{
    private const string Feed = """
        <?xml version="1.0" encoding="UTF-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom" xml:lang="en-US">
          <id>tag:github.com,2008:https://github.com/KevOnFire/clip-manager/releases</id>
          <title>Release notes from clip-manager</title>
          <entry>
            <id>tag:github.com,2008:Repository/1/v0.113.0</id>
            <updated>2026-11-30T15:26:13Z</updated>
            <link rel="alternate" type="text/html" href="https://github.com/KevOnFire/clip-manager/releases/tag/v0.113.0"/>
            <title>Clippy 0.113.0</title>
            <content type="html">&lt;ul&gt;
        &lt;li&gt;Blaues Symbol zeigt &amp;quot;gleichzeitige&amp;quot; Clips&lt;/li&gt;
        &lt;li&gt;Vollbild &lt;strong&gt;richtig&lt;/strong&gt;&lt;/li&gt;
        &lt;/ul&gt;</content>
          </entry>
          <entry>
            <id>tag:github.com,2008:Repository/1/v0.114.0-beta</id>
            <updated>2026-11-30T16:56:21Z</updated>
            <link rel="alternate" type="text/html" href="https://github.com/KevOnFire/clip-manager/releases/tag/v0.114.0-beta"/>
            <title>Clippy 0.114.0 Beta (PR #49)</title>
            <content type="html">&lt;p&gt;Vollbild stört OBS nicht mehr&lt;/p&gt;</content>
          </entry>
        </feed>
        """;

    [Fact]
    public void ParseFeed_ReadsVersionsBetaAndDownload()
    {
        var releases = UpdateChecker.ParseFeed(Feed);

        Assert.Equal(2, releases.Count);
        Assert.Equal(new Version(0, 114, 0, 0), releases[0].Version);
        Assert.True(releases[0].IsBeta);
        Assert.Equal("https://github.com/KevOnFire/clip-manager/releases/download/v0.114.0-beta/ClipManager-win-x64.zip", releases[0].DownloadUrl);
        Assert.Equal("https://github.com/KevOnFire/clip-manager/releases/download/v0.114.0-beta/Clippy-Setup.exe", releases[0].SetupUrl);
        Assert.False(releases[1].IsBeta);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 15, 26, 13, TimeSpan.Zero), releases[1].PublishedAt);
    }

    [Fact]
    public void ParseFeed_NotesBecomeChangelogLines()
    {
        var release = UpdateChecker.ParseFeed(Feed)[1];

        Assert.Equal("- Blaues Symbol zeigt \"gleichzeitige\" Clips\n- Vollbild richtig", release.Notes);
    }

    [Fact]
    public void ParseFeed_BrokenXml_IsEmpty()
    {
        Assert.Empty(UpdateChecker.ParseFeed("<feed"));
    }

    [Fact]
    public async Task ApiBlocked_FallsBackToFeed()
    {
        var checker = new UpdateChecker(new HttpClient(new FakeHandler(url =>
            url.Contains("api.github.com") ? new HttpResponseMessage(HttpStatusCode.Forbidden) : Ok(Feed))));

        var latest = await checker.GetLatestAsync(includeBeta: true);
        var stable = await checker.GetLatestAsync(includeBeta: false);

        Assert.Equal(new Version(0, 114, 0, 0), latest?.Version);
        Assert.Equal(new Version(0, 113, 0, 0), stable?.Version);
        Assert.Null(checker.LastError);
    }

    [Fact]
    public async Task EverythingBlocked_TellsWhy()
    {
        var checker = new UpdateChecker(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))));

        Assert.Null(await checker.GetLatestAsync(includeBeta: true));
        Assert.Contains("zu viele", checker.LastError);
    }

    [Fact]
    public async Task Offline_TellsWhy()
    {
        var checker = new UpdateChecker(new HttpClient(new FakeHandler(_ => throw new HttpRequestException("weg"))));

        Assert.Empty(await checker.GetReleasesAsync());
        Assert.Contains("online", checker.LastError);
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private sealed class FakeHandler(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request.RequestUri!.ToString()));
    }
}
