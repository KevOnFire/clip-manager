using ClipManager.Core.Media;

namespace ClipManager.Core.Tests;

public class FrameFitTests
{
    [Theory]
    [InlineData(1920, 1080, 516, 290)]
    [InlineData(2560, 1440, 516, 290)]
    [InlineData(3440, 1440, 516, 216)] // Ultrawide
    [InlineData(1440, 1080, 507, 380)] // 4:3
    [InlineData(1080, 1920, 214, 380)] // Hochformat
    [InlineData(0, 0, 516, 290)] // unbekannt
    public void Inside_KeepsTheRatioOfTheVideo(double w, double h, double width, double height) =>
        Assert.Equal((width, height), FrameFit.Inside(w, h, 516, 380));
}
