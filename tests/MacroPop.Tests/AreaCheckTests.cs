using MacroPop.Core.Models;
using Xunit;

namespace MacroPop.Tests;

public class AreaCheckTests
{
    private static int[] Fill(int w, int h, Func<int, int, int> color)
    {
        var px = new int[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                px[y * w + x] = color(x, y);
        return px;
    }

    // Left half red, right half blue.
    private static int Split(int x, int y, int w) => x < w / 2 ? 0xFF0000 : 0x0000FF;

    [Fact]
    public void SameAreaMatches_DifferentAreaDoesNot()
    {
        var picked = Fill(100, 40, (x, y) => Split(x, y, 100));
        var area = AreaSpec.From(picked, 100, 40, 100, 40);
        Assert.True(area.IsValid);
        var check = new RuleCheck { Area = area, Tolerance = 10 };

        Assert.True(check.MatchesArea(picked, 100, 40));
        Assert.False(check.MatchesArea(Fill(100, 40, (_, _) => 0x00FF00), 100, 40));

        check.Not = true;
        Assert.False(check.MatchesArea(picked, 100, 40));
    }

    [Fact]
    public void SameAreaAtAnotherScreenSizeStillMatches()
    {
        var picked = Fill(120, 60, (x, y) => Split(x, y, 120));
        var area = AreaSpec.From(picked, 120, 60, 120, 60);
        var smaller = Fill(80, 40, (x, y) => Split(x, y, 80));
        Assert.True(new RuleCheck { Area = area, Tolerance = 10 }.MatchesArea(smaller, 80, 40));
    }

    [Fact]
    public void MatchPercentAllowsSmallChanges()
    {
        var picked = Fill(48, 48, (_, _) => 0x202020);
        var area = AreaSpec.From(picked, 48, 48, 48, 48, matchPercent: 90);
        // A small corner (1 of 24×24 cells is 2×2 px; 4×4 px = 4 cells) changed.
        var now = Fill(48, 48, (x, y) => x < 4 && y < 4 ? 0xFFFFFF : 0x202020);
        var check = new RuleCheck { Area = area, Tolerance = 10 };
        Assert.True(check.MatchesArea(now, 48, 48));
        area.MatchPercent = 100;
        Assert.False(check.MatchesArea(now, 48, 48));
    }

    [Fact]
    public void RuleCloneCopiesTheArea()
    {
        var r = new MacroRule { Area = AreaSpec.From(new int[4], 2, 2, 2, 2) };
        var c = r.Clone();
        Assert.NotSame(r.Area, c.Area);
        Assert.Equal(r.Area!.Data, c.Area!.Data);
        Assert.NotNull(r.FirstCheck().Area);
    }
}
