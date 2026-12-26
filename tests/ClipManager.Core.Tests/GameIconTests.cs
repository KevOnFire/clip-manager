using System.Net;
using System.Text;
using ClipManager.Core.Library;

namespace ClipManager.Core.Tests;

public class GameIconTests
{
    /// <summary>Kleinster JPEG-Kopf, der Breite und Höhe trägt (APP0 davor wie bei echten Bildern).</summary>
    private static byte[] Jpeg(int width, int height) =>
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 1, 1,
        0xFF, 0xC0, 0, 11, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 1, 0x11, 0,
    ];

    private static void Write(string root, string relative, byte[] bytes)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    [Fact]
    public void InstalledApps_ReadsAllLibraries()
    {
        using var steam = new TempDir();
        using var second = new TempDir();
        var escaped = second.Path.Replace("\\", "\\\\");
        Write(steam.Path, "steamapps/libraryfolders.vdf", Encoding.UTF8.GetBytes($"\"libraryfolders\" {{ \"1\" {{ \"path\"\t\t\"{escaped}\" }} }}"));
        Write(steam.Path, "steamapps/appmanifest_730.acf", Encoding.UTF8.GetBytes("\"AppState\"\n{\n\t\"appid\"\t\t\"730\"\n\t\"name\"\t\t\"Counter-Strike 2\"\n}"));
        Write(second.Path, "steamapps/appmanifest_553850.acf", Encoding.UTF8.GetBytes("\"AppState\" { \"appid\" \"553850\" \"name\" \"HELLDIVERS™ 2\" }"));
        Write(second.Path, "steamapps/appmanifest_1.acf", Encoding.UTF8.GetBytes("kaputt"));

        var apps = SteamIcons.InstalledApps(steam.Path);

        Assert.Equal("730", apps["counterstrike2"]);
        Assert.Equal("553850", apps[ClipGames.Key("Helldivers 2")]);
        Assert.Equal(2, apps.Count);
    }

    [Fact]
    public void InstalledApps_WithoutSteam_IsEmpty()
    {
        using var dir = new TempDir();
        Assert.Empty(SteamIcons.InstalledApps(Path.Combine(dir.Path, "fehlt")));
    }

    [Fact]
    public void FromCache_FindsOldAndNewLayout_NotTheCover()
    {
        using var steam = new TempDir();
        var icon = Jpeg(32, 32);
        Write(steam.Path, "appcache/librarycache/10_icon.jpg", icon);
        Write(steam.Path, "appcache/librarycache/20/library_600x900.jpg", Jpeg(600, 900));
        Write(steam.Path, $"appcache/librarycache/20/{new string('a', 40)}.jpg", Jpeg(460, 215));
        Write(steam.Path, $"appcache/librarycache/20/{new string('b', 40)}.jpg", icon);
        Write(steam.Path, "appcache/librarycache/30/header.jpg", Jpeg(460, 215));

        Assert.Equal(icon, SteamIcons.FromCache(steam.Path, "10"));
        Assert.Equal(icon, SteamIcons.FromCache(steam.Path, "20"));
        Assert.Null(SteamIcons.FromCache(steam.Path, "30"));
        Assert.Null(SteamIcons.FromCache(steam.Path, "40"));
    }

    [Theory]
    [InlineData("CatMailCo", "https://shared.fastly.steamstatic.com/a.jpg")]
    [InlineData("Geometry Dash", "https://shared.fastly.steamstatic.com/b.jpg")]
    [InlineData("Minecraft", null)] // nur „Minecraft Dungeons“: lieber keins als ein falsches
    [InlineData("Boese", null)]
    public void PickIcon_OnlyExactNameFromSteam(string game, string? expected)
    {
        const string json = """
            [{"appid":"1","name":"Cat Mail Co.","icon":"https://shared.fastly.steamstatic.com/a.jpg"},
             {"appid":"2","name":"Neon Geometry Dash","icon":"https://shared.fastly.steamstatic.com/x.jpg"},
             {"appid":"3","name":"Geometry Dash","icon":"https://shared.fastly.steamstatic.com/b.jpg"},
             {"appid":"4","name":"Minecraft Dungeons","icon":"https://shared.fastly.steamstatic.com/c.jpg"},
             {"appid":"5","name":"Boese","icon":"https://steamstatic.com.example.org/c.jpg"},
             {"appid":"6","name":"Boese","icon":null}]
            """;
        Assert.Equal(expected, SteamIcons.PickIcon(json, game)?.AbsoluteUri);
    }

    private sealed class FakeSteam(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(answer(request.RequestUri!.AbsoluteUri));
        }
    }

    [Fact]
    public async Task Search_UsesOtherNameWhenShortNameIsUnknown()
    {
        var icon = Jpeg(32, 32);
        var steam = new FakeSteam(url =>
            url.EndsWith("i.jpg", StringComparison.Ordinal) ? new HttpResponseMessage { Content = new ByteArrayContent(icon) }
            : new HttpResponseMessage
            {
                Content = new StringContent(url.Contains("BATTLEGROUNDS")
                    ? """[{"appid":"578080","name":"PUBG: BATTLEGROUNDS","icon":"https://cdn.steamstatic.com/i.jpg"}]""" : "[]"),
            });

        Assert.Equal(icon, await SteamIcons.SearchAsync(new HttpClient(steam), "PUBG"));
        Assert.Equal(3, steam.Asked.Count);
    }

    [Fact]
    public async Task Search_UnknownGameIsNull_ErrorThrows()
    {
        Assert.Null(await SteamIcons.SearchAsync(new HttpClient(new FakeSteam(_ => new HttpResponseMessage { Content = new StringContent("[]") })), "Valorant"));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            SteamIcons.SearchAsync(new HttpClient(new FakeSteam(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests))), "Valorant"));
    }

    [Fact]
    public void Store_CustomWins_ForgetSearchesAgain()
    {
        using var dir = new TempDir();
        var store = new GameIconStore(Path.Combine(dir.Path, "icons"));
        store.Forget("con");
        Assert.Null(store.Find("con"));

        store.MarkMissing("con");
        Assert.True(store.IsMissing("con", DateTime.UtcNow));
        Assert.False(store.IsMissing("con", DateTime.UtcNow + GameIconStore.RetryAfter + TimeSpan.FromDays(1)));

        store.SaveFound("con", [1]);
        Assert.False(store.IsMissing("con", DateTime.UtcNow));
        store.SaveCustom("con", [2]);
        Assert.Equal([2], File.ReadAllBytes(store.Find("con")!));

        store.SetLetterOnly("con");
        Assert.True(store.IsLetterOnly("con"));
        Assert.Null(store.Find("con"));
        store.SaveCustom("con", [3]);
        Assert.False(store.IsLetterOnly("con"));
        Assert.Equal([3], File.ReadAllBytes(store.Find("con")!));

        store.SetLetterOnly("con");
        store.Forget("con");
        Assert.False(store.IsLetterOnly("con"));
        Assert.Null(store.Find("con"));
    }

    [Fact]
    public void Store_IconForOneClip_DoesNotTouchTheGame()
    {
        using var dir = new TempDir();
        var store = new GameIconStore(dir.Path);
        store.SaveFound("eden", [1]);

        var key = store.SaveForClip([2]);

        Assert.Equal(key, store.SaveForClip([2]));
        Assert.NotEqual(key, ClipGames.Key(key));
        Assert.Equal([2], File.ReadAllBytes(store.Find(key)!));
        Assert.Equal([1], File.ReadAllBytes(store.Find("eden")!));
    }

    [Fact]
    public void Db_ClipIcon_MovesWithTheFileAndGoesWithIt()
    {
        using var dir = new TempDir();
        var db = new LibraryDb(Path.Combine(dir.Path, "library.db"));
        db.SetClipIcon("/R/a.mp4", "clip-1");
        db.SetClipIcon("/R/a.mp4", "clip-2");
        db.SetClipIcon("/R/b.mp4", "clip-3");
        db.SetClipIcon("/R/c.mp4", "clip-4");

        db.MovePath("/R/a.mp4", "/R/x.mp4");
        db.SetClipIcon("/R/b.mp4", null);
        db.RemovePath("/R/c.mp4");

        var icons = db.GetClipIcons();
        Assert.Single(icons);
        Assert.Equal("clip-2", icons["/R/X.mp4"]);
    }
}
