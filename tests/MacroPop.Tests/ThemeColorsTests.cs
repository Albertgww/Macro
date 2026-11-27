using MacroPop.Core.Models;
using Xunit;

namespace MacroPop.Tests;

public class ThemeColorsTests
{
    [Theory]
    [InlineData("#a6f28c", "#A6F28C")]
    [InlineData("A6F28C", "#A6F28C")]
    [InlineData("  #fff ", "#FFFFFF")]
    [InlineData("0a0", "#00AA00")]
    public void TryNormalize_AcceptsCommonForms(string input, string expected)
    {
        Assert.True(ThemeColors.TryNormalize(input, out var hex));
        Assert.Equal(expected, hex);
    }

    [Theory]
    [InlineData("")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    [InlineData("red")]
    [InlineData(null)]
    public void TryNormalize_RejectsNonColors(string? input) =>
        Assert.False(ThemeColors.TryNormalize(input, out _));

    [Fact]
    public void TryParse_SplitsChannels()
    {
        Assert.True(ThemeColors.TryParse("#102030", out var r, out var g, out var b));
        Assert.Equal((16, 32, 48), (r, g, b));
    }

    [Fact]
    public void Normalize_DropsUnknownSlotsAndBadValues()
    {
        var config = new AppConfig();
        config.Settings.General.Colors = new()
        {
            ["Accent"] = "ff0000",
            ["Nope"] = "#00FF00",
            ["Text"] = "not a color",
        };
        config.Normalize();
        Assert.Equal(new Dictionary<string, string> { ["Accent"] = "#FF0000" }, config.Settings.General.Colors);
    }

    [Fact]
    public void FreshSettings_HaveNoCustomColors() => Assert.Empty(new AppSettings().General.Colors);
}
