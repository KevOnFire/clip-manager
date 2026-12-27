using ClipManager.Core.Library;

namespace ClipManager.Core.Tests;

public class DateJumpTests
{
    // Sonntag
    private static readonly DateOnly Today = new(2026, 12, 27);

    private static SortedDictionary<DateOnly, int> Days(params (int M, int D, int Count)[] days)
    {
        var result = new SortedDictionary<DateOnly, int>();
        foreach (var (m, d, count) in days)
        {
            result[new DateOnly(2026, m, d)] = count;
        }

        return result;
    }

    [Theory]
    [InlineData("12.11.", "2026-11-12")]
    [InlineData("12.11", "2026-11-12")]
    [InlineData(" 12/11 ", "2026-11-12")]
    [InlineData("12.11.25", "2025-11-12")]
    [InlineData("12.11.2025", "2025-11-12")]
    [InlineData("12. 11. 2025", "2025-11-12")]
    [InlineData("2026-11-12", "2026-11-12")]
    [InlineData("12. nov", "2026-11-12")]
    [InlineData("12 November 2025", "2025-11-12")]
    [InlineData("3. märz", "2026-03-03")]
    [InlineData("27.12.", "2026-12-27")]
    [InlineData("31.12.", "2025-12-31")] // liegt noch vor uns, also letztes Jahr
    [InlineData("29.2.", "2024-02-29")]
    [InlineData("heute", "2026-12-27")]
    [InlineData("Gestern", "2026-12-26")]
    [InlineData("vorgestern", "2026-12-25")]
    [InlineData("sonntag", "2026-12-27")]
    [InlineData("samstag", "2026-12-26")]
    [InlineData("mon", "2026-12-21")]
    public void Parse_Day(string text, string expected)
    {
        var day = DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(new DateRequest(day, day), DateJump.Parse(text, Today));
    }

    [Theory]
    [InlineData("november", 2026, 11)]
    [InlineData("Nov 2025", 2025, 11)]
    [InlineData("11.2025", 2025, 11)]
    [InlineData("2025-11", 2025, 11)]
    public void Parse_Month(string text, int year, int month) =>
        Assert.Equal(new DateRequest(new DateOnly(year, month, 1), new DateOnly(year, month, 30)), DateJump.Parse(text, Today));

    [Fact]
    public void Parse_MonthStillAhead_IsLastYear() =>
        Assert.Equal(new DateOnly(2025, 12, 1), DateJump.Parse("dezember", new DateOnly(2026, 3, 5))!.From);

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("31.2.")]
    [InlineData("12.13.")]
    [InlineData("0.5.")]
    [InlineData("12")]
    [InlineData("1080")]
    [InlineData("valorant")]
    [InlineData("monster")]
    [InlineData("mo")]
    [InlineData("0000-01-01")]
    [InlineData("counter-strike 2")]
    public void Parse_NoDate(string? text) => Assert.Null(DateJump.Parse(text, Today));

    [Fact]
    public void Find_ExactNearestAndMonth()
    {
        var days = Days((11, 9, 4), (11, 12, 3), (11, 16, 2), (12, 20, 5));

        Assert.Equal(new DateTarget(new(2026, 11, 12), 3, true), DateJump.Find(DateJump.Parse("12.11.", Today)!, days));
        Assert.Equal(new DateTarget(new(2026, 11, 16), 2, false), DateJump.Find(DateJump.Parse("14.11.", Today)!, days)); // Gleichstand: der neuere
        Assert.Equal(new DateTarget(new(2026, 11, 16), 9, true), DateJump.Find(DateJump.Parse("november", Today)!, days));
        Assert.Equal(new DateTarget(new(2026, 11, 9), 9, true), DateJump.Find(DateJump.Parse("november", Today)!, days, oldestFirst: true));
        Assert.Null(DateJump.Find(DateJump.Parse("heute", Today)!, Days()));
    }

    [Fact]
    public void CountDays_UsesDateFromName()
    {
        ClipFile Clip(string name) => new($"/clips/{name}.mp4", "/clips", 1, new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        var days = DateJump.CountDays(new[] { Clip("Valorant 2026-11-12 20-15-03"), Clip("Replay 2026-11-12 23-59-59"), Clip("ohne") });

        Assert.Equal(new[] { new DateOnly(2026, 11, 12), new DateOnly(2026, 12, 1) }, days.Keys);
        Assert.Equal(2, days[new DateOnly(2026, 11, 12)]);
    }

    [Fact]
    public void MonthGrid_StartsOnMonday()
    {
        var grid = DateJump.MonthGrid(new DateOnly(2026, 12, 9), Days((12, 24, 3)), Today, new DateOnly(2026, 12, 24));

        Assert.Equal(1 + 31, grid.Count); // 1.12.2026 = Dienstag
        Assert.False(grid[0].IsVisible);
        Assert.Equal("1", grid[1].Text);
        Assert.Equal(new CalendarDay(new DateOnly(2026, 12, 24), 3, false, true), grid[24]);
        Assert.True(grid[27].IsToday);
        Assert.Equal(6, DateJump.MonthGrid(new DateOnly(2026, 11, 1), Days(), Today, null).Count(c => !c.IsVisible)); // Sonntag
    }

    [Fact]
    public void Texts()
    {
        Assert.Equal("Do, 12. November 2026", DateJump.Title(DateJump.Parse("12.11.", Today)!));
        Assert.Equal("November 2026", DateJump.Title(DateJump.Parse("november", Today)!));
        Assert.Equal("1 Clip", DateJump.Hint(new DateTarget(Today, 1, true), Today));
        Assert.Equal("Keine Clips. Am nächsten dran: Mi, 31. Dezember 2025 (2)", DateJump.Hint(new DateTarget(new(2025, 12, 31), 2, false), Today));
    }
}
