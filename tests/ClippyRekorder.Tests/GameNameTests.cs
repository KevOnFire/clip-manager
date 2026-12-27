using ClippyRekorder;

namespace ClippyRekorder.Tests;

public class GameNameTests
{
    [Theory]
    // Der Fall von Kev: Eden soll Eden heißen, egal was gerade läuft
    [InlineData("Eden | v0.2.1 | Clang 22.1.4 | Mario Kart 8 Deluxe (64-bit) | 4.0.0", "Eden")]
    [InlineData("Eden | v0.2.1 | Clang 22.1.4", "Eden")]
    [InlineData("Eden v0.2.1 Clang 22.1.4 Mario Kart 8 Deluxe (64-bit) 4.0.0", "Eden")]
    [InlineData("Ryujinx 1.1.1403 - Mario Kart 8 Deluxe v3.0.3 (0100152000022000) (64-bit)", "Ryujinx")]
    [InlineData("Dolphin 5.0-21449 | JIT64 DC | Vulkan | HLE", "Dolphin")]
    [InlineData("Minecraft* 1.21.4 - Einzelspieler", "Minecraft")]
    [InlineData("Satisfactory (64-bit, DX12)", "Satisfactory")]
    [InlineData("Mein Spiel [Debug] version 2.0 beta", "Mein Spiel")]
    [InlineData("Control DX12", "Control")]
    [InlineData("(3) | Hollow Knight", "Hollow Knight")]
    // Gehört zum Namen und bleibt
    [InlineData("Half-Life 2", "Half-Life 2")]
    [InlineData("NieR:Automata™", "NieR Automata")]
    [InlineData("Cyberpunk 2077", "Cyberpunk 2077")]
    [InlineData("Borderlands 3", "Borderlands 3")]
    [InlineData("R.E.P.O.", "R.E.P.O")]
    [InlineData("2.0", "2.0")]
    [InlineData("原神", "原神")]
    public void Title_BecomesShortName(string title, string expected) =>
        Assert.Equal(expected, GameName.Guess(null, title, "spiel"));

    [Theory]
    [InlineData("PCSX2 2.3.1", "Gran Turismo 4", "pcsx2-qt", "PCSX2")]
    [InlineData("Unreal Engine", "Palworld  ", "Palworld-Win64-Shipping", "Palworld")]
    [InlineData("", "Eden | v0.2.1", "eden", "Eden")]
    [InlineData(" ", "", "Hollow_Knight-Win64-Shipping", "Hollow Knight")]
    [InlineData(null, " | ", "game_x64", "game")]
    public void Product_ThenTitle_ThenExe(string? product, string title, string exe, string expected) =>
        Assert.Equal(expected, GameName.Guess(product, title, exe));

    [Fact]
    public void LongGuess_EndsAtWholeWord() =>
        Assert.Equal("Das sehr lange Spiel mit einem Namen der", GameName.Guess(null, "Das sehr lange Spiel mit einem Namen der niemals aufhört", "x"));

    /// <summary>Namen aus Steam und Co. stimmen schon und werden nicht gekürzt.</summary>
    [Fact]
    public void LibraryName_StaysComplete() =>
        Assert.Equal("The Elder Scrolls V Skyrim Special Edition", GameName.Clean("The Elder Scrolls V: Skyrim Special Edition"));
}
