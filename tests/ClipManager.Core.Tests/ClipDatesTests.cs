using ClipManager.Core.Library;

namespace ClipManager.Core.Tests;

public class ClipDatesTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0);

    [Theory]
    [InlineData("Replay 2026-11-29 21-36-09", 2026, 11, 29, 21, 36, 9)]          // OBS
    [InlineData("R.E.P.O._2026-01-29_20-50-58", 2026, 1, 29, 20, 50, 58)]        // SteelSeries
    [InlineData("R.E.P.O._2025-10-30_21-14-35", 2025, 10, 30, 21, 14, 35)]
    [InlineData("Bread-&-Fred__2023-12-17__21-56-03", 2023, 12, 17, 21, 56, 3)] // SteelSeries mit doppeltem _
    [InlineData("Call-of-Duty-Black-Ops-Cold-War__2024-07-17__21-05-11", 2024, 7, 17, 21, 5, 11)]
    [InlineData("Valorant 2026.01.29 - 20.50.58.03.DVR", 2026, 1, 29, 20, 50, 58)] // NVIDIA
    [InlineData("Replay_2026.01.29-20.50.58", 2026, 1, 29, 20, 50, 58)]           // AMD
    [InlineData("Replay_2026.01.29-20.50", 2026, 1, 29, 20, 50, 0)]               // AMD ohne Sekunden
    [InlineData("Fortnite 20260129_205058", 2026, 1, 29, 20, 50, 58)]             // am Stück
    [InlineData("Clip_2026-11-29_21-36-09 (Kopie)", 2026, 11, 29, 21, 36, 9)]
    [InlineData("Minecraft 2026-11-29T21:36:09", 2026, 11, 29, 21, 36, 9)]
    [InlineData("Valorant 2026-12-11 20-15-03", 2026, 12, 11, 20, 15, 3)]          // OBS, nach Spiel benannt (spiel-erfassung.lua)
    [InlineData("Counter-Strike 2 2026-12-11 20-15-03", 2026, 12, 11, 20, 15, 3)]
    [InlineData("Helldivers 2 2026-12-11 20-15-03 (2)", 2026, 12, 11, 20, 15, 3)]
    public void LiestDatumAusNamen(string name, int y, int mo, int d, int h, int mi, int s) =>
        Assert.Equal(new DateTime(y, mo, d, h, mi, s), ClipDates.FromName(name, Now));

    [Theory]
    [InlineData("mein clip")]
    [InlineData("Replay 2026-13-40 99-00-00")]
    [InlineData("Replay 2026-02-30 10-00-00")]
    [InlineData("Replay 2030-01-01 10-00-00")] // in der Zukunft
    [InlineData("Clip 12345678901234567")]
    [InlineData("Video 1920-1080 60")]
    public void OhneGueltigesDatumNull(string name) =>
        Assert.Null(ClipDates.FromName(name, Now));

    [Fact]
    public void OhneDatumImNamenGiltAenderungszeit()
    {
        var modified = new DateTime(2026, 7, 6, 19, 9, 0, DateTimeKind.Utc);
        Assert.Equal(modified.ToLocalTime(), new ClipFile(@"C:\Clips\mein clip.mp4", @"C:\Clips", 1, modified).RecordedLocal);

        var steel = new ClipFile(@"C:\Clips\R.E.P.O._2025-12-16_19-21-13.mp4", @"C:\Clips", 1, modified);
        Assert.Equal(new DateTime(2025, 12, 16, 19, 21, 13), steel.RecordedLocal);
    }

    [Fact]
    public void SortiertNachDatumImNamenStattAenderungszeit()
    {
        // SteelSeries setzt bei allen Clips dieselbe Änderungszeit, der Name entscheidet.
        var same = new DateTime(2026, 7, 6, 19, 9, 0, DateTimeKind.Utc);
        var alt = new ClipFile(@"C:\C\R.E.P.O._2025-10-30_21-14-35.mp4", @"C:\C", 1, same);
        var neu = new ClipFile(@"C:\C\R.E.P.O._2026-01-29_20-50-58.mp4", @"C:\C", 1, same);
        var mitte = new ClipFile(@"C:\C\R.E.P.O._2025-12-16_19-21-13.mp4", @"C:\C", 1, same.AddMinutes(5));

        var sorted = new[] { alt, mitte, neu }.OrderByDescending(c => c.RecordedLocal).ToList();
        Assert.Equal(new[] { neu, mitte, alt }, sorted);
    }
}
