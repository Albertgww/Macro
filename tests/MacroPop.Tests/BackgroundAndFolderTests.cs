using MacroPop.Core.Layout;
using MacroPop.Core.Models;
using Xunit;

namespace MacroPop.Tests;

public class BackgroundAndFolderTests
{
    private const double Portrait = 460.0 / 740.0;

    [Fact]
    public void Crop_WideImage_FillsHeightAndCentersByDefault()
    {
        var c = BackgroundFit.Crop(1600, 900, Portrait, 1, 0.5, 0.5);
        Assert.Equal(900, c.Height, 3);
        Assert.Equal(900 * Portrait, c.Width, 3);
        Assert.Equal((1600 - c.Width) / 2, c.X, 3);
        Assert.Equal(0, c.Y, 3);
    }

    [Fact]
    public void Crop_TallImage_FillsWidth()
    {
        var c = BackgroundFit.Crop(400, 2000, Portrait, 1, 0.5, 0.5);
        Assert.Equal(400, c.Width, 3);
        Assert.Equal(400 / Portrait, c.Height, 3);
    }

    [Fact]
    public void Crop_ZoomAndPosition_PickTheCorner()
    {
        var c = BackgroundFit.Crop(1600, 900, Portrait, 2, 1, 1);
        Assert.Equal(450, c.Height, 3);
        Assert.Equal(1600, c.X + c.Width, 3); // right edge
        Assert.Equal(900, c.Y + c.Height, 3); // bottom edge
    }

    [Fact]
    public void Crop_ClampsBadValues()
    {
        var c = BackgroundFit.Crop(1000, 1000, Portrait, 99, -5, 7);
        Assert.Equal(0, c.X, 3);
        Assert.Equal(1000, c.Y + c.Height, 3);
        Assert.Equal(1000 / 4.0, c.Height, 3);
    }

    [Fact]
    public void Normalize_GlobalHasNoNameOrAppsOfItsOwn()
    {
        var config = new AppConfig();
        config.Normalize();
        var g = config.GlobalProfile;
        g.Name = "somegame";
        g.Processes.Add("somegame");
        g.TitleContains = "x";
        config.Normalize();
        Assert.Equal("Global", g.Name);
        Assert.Empty(g.Processes);
        Assert.Null(g.TitleContains);
    }
}
