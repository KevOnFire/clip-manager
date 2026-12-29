using ClipManager.Core.Library;

namespace ClipManager.Core.Tests;

public class ClipGamesTests
{
    private static ClipFile Clip(string name) =>
        new($"/R/{name}.mp4", "/R", 1, new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));

    [Theory]
    [InlineData("Valorant 2026-12-11 20-15-03", "Valorant")]
    [InlineData("Counter-Strike 2 2026-12-11 20-15-03", "Counter-Strike 2")]
    [InlineData("Counter-Strike 2 2026-12-11 20-15-03 (2)", "Counter-Strike 2")]
    [InlineData("R.E.P.O._2026-01-29_20-50-58", "R.E.P.O")]
    [InlineData("Lethal Company__2026-01-29__20-50-58", "Lethal Company")]
    [InlineData("Valorant 2026.01.29 - 20.50.58.03.DVR", "Valorant")]
    [InlineData("Minecraft_20260129_205058", "Minecraft")]
    [InlineData("Lethal-Company__2026-01-29__20-50-58", "Lethal Company")]
    [InlineData("Rocket-League®__2026-01-29__20-50-58", "Rocket League")]
    [InlineData("Tom-Clancys-Rainbow-Six-Siege__2026-01-29__20-50-58", "Tom Clancys Rainbow Six Siege")]
    [InlineData("Replay 2026-11-29 21-36-09", null)]
    [InlineData("Replay_2026.01.29-20.50.58", null)]
    [InlineData("Desktop Capture 2026-11-29 21-36-09", null)]
    [InlineData("Desktop 2026.01.29 - 20.50.58.03", null)]
    [InlineData("2026-11-29 21-36-09", null)]
    [InlineData("Valorant highlight", null)]
    [InlineData("1234 2026-11-29 21-36-09", null)]
    public void FromName_ErkenntSpielVorDemDatum(string name, string? game) =>
        Assert.Equal(game, ClipGames.FromName(name));

    [Theory]
    [InlineData("Counter-Strike 2", "counter", true)]
    [InlineData("Counter-Strike 2", "strike 2", true)]
    [InlineData("Counter-Strike 2", "counterstrike", true)]
    [InlineData("R.E.P.O", "repo", true)]
    [InlineData("Valorant", "", true)]
    [InlineData("Valorant", "mine", false)]
    public void Matches_Suche(string game, string search, bool hit) =>
        Assert.Equal(hit, ClipGames.Matches(game, search));

    [Fact]
    public void Key_IgnoriertSchreibweise() =>
        Assert.Equal(ClipGames.Key("R.E.P.O."), ClipGames.Key("r.e.p.o"));

    [Fact]
    public void VonHand_GehtVor_LeerHeisstNichtErkannt()
    {
        var replay = Clip("Replay 2026-11-29 21-36-09");
        var valo = Clip("Valorant 2026-12-11 20-15-03");
        var manual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [replay.Path.ToUpperInvariant()] = "Minecraft",
            [valo.Path] = "",
        };

        Assert.Equal("Minecraft", ClipGames.Of(replay, manual));
        Assert.Null(ClipGames.Of(valo, manual));
        Assert.Equal(ClipGames.UnknownKey, ClipGames.KeyOf(valo, manual));
        Assert.Null(ClipGames.Of(replay, null));
    }

    [Fact]
    public void Group_ZaehltUndFasstSchreibweisenZusammen()
    {
        var clips = new[]
        {
            Clip("Valorant 2026-12-11 20-15-03"),
            Clip("Valorant 2026-12-11 20-16-03"),
            Clip("R.E.P.O._2026-01-29_20-50-58"),
            Clip("R.E.P.O 2026-12-10 20-50-58"),
            Clip("R.E.P.O 2026-12-10 21-50-58"),
            Clip("Replay 2026-11-29 21-36-09"),
            Clip("Desktop Capture 2026-11-29 21-36-09"),
        };

        var (games, unknown) = ClipGames.Group(clips, null);

        Assert.Equal(2, unknown);
        Assert.Equal(new[] { "R.E.P.O", "Valorant" }, games.Select(g => g.Name));
        Assert.Equal(new[] { 3, 2 }, games.Select(g => g.Count));
    }

    [Fact]
    public void Filter_NachSpielUndNichtErkannt()
    {
        var valo = Clip("Valorant 2026-12-11 20-15-03");
        var replay = Clip("Replay 2026-11-29 21-36-09");
        var moved = Clip("Desktop Capture 2026-11-28 21-36-09");
        var all = new[] { valo, replay, moved };
        var manual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [moved.Path] = "VALORANT" };
        var none = new HashSet<string>();
        var durations = new Dictionary<string, TimeSpan>();

        Assert.Equal(new[] { valo, moved }, LibraryQuery.Apply(all, new LibraryFilter(Game: "valorant"), none, durations, games: manual));
        Assert.Equal(new[] { replay }, LibraryQuery.Apply(all, new LibraryFilter(Game: ClipGames.UnknownKey), none, durations, games: manual));
        Assert.Equal(3, LibraryQuery.Apply(all, new LibraryFilter(), none, durations, games: manual).Count);
    }

    private static readonly GameEntry[] Assignable =
        new[] { "ELDEN RING", "Eden", "Dead Cells", "Counter Strike 2", "Garden of Eden", "Eden Crafters" }
            .Select(n => new GameEntry(ClipGames.Key(n), n, 1)).ToArray();

    [Fact]
    public void Find_OhneSuche_AlleNachName() =>
        Assert.Equal(new[] { "Counter Strike 2", "Dead Cells", "Eden", "Eden Crafters", "ELDEN RING", "Garden of Eden" },
            ClipGames.Find(Assignable, " ").Select(g => g.Name));

    [Fact]
    public void Find_GenauerNameZuerst_DannAnfang() =>
        Assert.Equal(new[] { "Eden", "Eden Crafters", "Garden of Eden" }, ClipGames.Find(Assignable, "eden").Select(g => g.Name));

    [Theory]
    [InlineData(" Valorant ", "Valorant")]
    [InlineData("counter-strike 2", null)]
    [InlineData("Counter", "Counter")]
    [InlineData("  ", null)]
    [InlineData("...", null)]
    [InlineData(null, null)]
    public void NewName_NurWennEsDasSpielNochNichtGibt(string? typed, string? name) =>
        Assert.Equal(name, ClipGames.NewName(Assignable, typed));

    [Fact]
    public void Db_MerktZuordnung_UndWandertBeimUmbenennenMit()
    {
        using var dir = new TempDir();
        var db = new LibraryDb(Path.Combine(dir.Path, "library.db"));

        db.SetGame(new[] { "/R/a.mp4", "/R/b.mp4" }, " Valorant ");
        db.SetGame(new[] { "/R/c.mp4" }, "");
        Assert.Equal("Valorant", db.GetGames()["/R/A.MP4"]);
        Assert.Equal("", db.GetGames()["/R/c.mp4"]);

        db.MovePath("/R/a.mp4", "/R/x.mp4");
        db.SetGame(new[] { "/R/b.mp4" }, null);
        db.RemovePath("/R/c.mp4");

        var games = db.GetGames();
        Assert.Single(games);
        Assert.Equal("Valorant", games["/R/x.mp4"]);
    }
}
