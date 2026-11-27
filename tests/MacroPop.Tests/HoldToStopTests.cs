using MacroPop.Core.Triggers;
using Xunit;

namespace MacroPop.Tests;

public class HoldToStopTests
{
    [Fact]
    public void HoldingSixSeconds_StopsAll_ThenReleaseDoesNothing()
    {
        var d = new TriggerDetector { OpenDelayMs = 150 };
        d.OnDown(0);
        Assert.Equal(TriggerSignal.ShowPopup, d.Tick(200));
        Assert.Equal(TriggerSignal.None, d.Tick(5999));
        Assert.Equal(TriggerSignal.StopAll, d.Tick(6000));
        Assert.Equal(TriggerSignal.None, d.Tick(7000)); // only once
        Assert.True(d.IsHeld);
        Assert.Equal(TriggerSignal.None, d.OnUp(8000));
        Assert.False(d.IsHeld);
    }

    [Fact]
    public void HoldingSixSeconds_AfterPopupWasDismissed_StillStopsAll()
    {
        var d = new TriggerDetector { OpenDelayMs = 0 };
        Assert.Equal(TriggerSignal.ShowPopup, d.OnDown(0));
        d.Dismiss();
        Assert.Equal(TriggerSignal.StopAll, d.Tick(6000));
    }

    [Fact]
    public void ShortHold_ReleasesNormally()
    {
        var d = new TriggerDetector { OpenDelayMs = 0 };
        d.OnDown(0);
        Assert.Equal(TriggerSignal.Release, d.OnUp(2000));
    }
}
