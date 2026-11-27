using MacroPop.Core.Models;
using Xunit;

namespace MacroPop.Tests;

public class DefaultSettingsTests
{
    [Fact]
    public void FreshSettings_RecordMouseMovement()
    {
        // A new install keeps mouse movement in recordings; "ignore mouse movement" starts off.
        Assert.False(new AppSettings().Recording.IgnoreMouseMovement);
    }

    [Fact]
    public void FreshSettings_PopupWideEnoughForRowChips()
    {
        Assert.True(new AppSettings().Popup.Width >= 380);
    }
}
