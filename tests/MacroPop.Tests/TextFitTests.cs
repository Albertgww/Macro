using MacroPop.Core.Layout;

namespace MacroPop.Tests;

public class TextFitTests
{
    [Fact]
    public void Auto_LargeWindow_FullLayoutSlightlyBigger()
    {
        var f = TextFit.Compute(1860, 980, "auto");
        Assert.False(f.Compact);
        Assert.Equal(TextFit.MaxAutoScale, f.Scale);
    }

    [Fact]
    public void Auto_DesignSize_IsExactlyOne()
    {
        var f = TextFit.Compute(TextFit.FullWidth, TextFit.FullHeight, "auto");
        Assert.False(f.Compact);
        Assert.Equal(1.0, f.Scale);
    }

    [Fact]
    public void Auto_SmallWindow_SwitchesToCompactInsteadOfShrinkingText()
    {
        var f = TextFit.Compute(920, 590, "auto");
        Assert.True(f.Compact);
        Assert.Equal(1.0, f.Scale); // compact layout fits at full text size
    }

    [Fact]
    public void Auto_TinyWindow_NeverBelowReadableFloor_AndScrolls()
    {
        var f = TextFit.Compute(600, 380, "auto");
        Assert.True(f.Compact);
        Assert.Equal(TextFit.MinAutoScale, f.Scale);
        Assert.Equal(TextFit.CompactMinWidth, f.LayoutWidth);   // bigger than the window → scrollbars
        Assert.Equal(TextFit.CompactMinHeight, f.LayoutHeight);
    }

    [Fact]
    public void Fixed_Size_IsKept_AndPicksLayoutFromRoomLeft()
    {
        var big = TextFit.Compute(1860, 980, "130%");
        Assert.Equal(1.3, big.Scale);
        Assert.False(big.Compact);                      // 1860/1.3 and 980/1.3 still fit the full layout

        var small = TextFit.Compute(1000, 650, "130%");
        Assert.Equal(1.3, small.Scale);
        Assert.True(small.Compact);
    }

    [Theory]
    [InlineData("auto", null)]
    [InlineData("115%", 1.15)]
    [InlineData("1.3", 1.3)]
    [InlineData("90", 0.9)]
    [InlineData("nonsense", null)]
    [InlineData("900%", null)]
    public void ParseFixed_Works(string input, double? expected) =>
        Assert.Equal(expected, TextFit.ParseFixed(input));
}
