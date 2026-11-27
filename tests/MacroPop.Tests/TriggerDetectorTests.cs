using MacroPop.Core.Models;
using MacroPop.Core.Triggers;

namespace MacroPop.Tests;

public class TriggerDetectorTests
{
    private static TriggerDetector Hold(int openDelay = 150, int hold = 300) =>
        new() { Mode = TriggerMode.Hold, OpenDelayMs = openDelay, HoldThresholdMs = hold };

    [Fact]
    public void QuickTap_PassesThroughAsTap()
    {
        var d = Hold();
        Assert.Equal(TriggerSignal.None, d.OnDown(1000));
        Assert.Equal(TriggerSignal.None, d.Tick(1100));
        Assert.Equal(TriggerSignal.Tap, d.OnUp(1120));
        Assert.False(d.IsHeld);
    }

    [Fact]
    public void Hold_OpensPopupAfterOpenDelay_ThenReleaseResolves()
    {
        var d = Hold();
        d.OnDown(0);
        Assert.Equal(TriggerSignal.None, d.Tick(149));
        Assert.Equal(TriggerSignal.ShowPopup, d.Tick(150));
        Assert.True(d.IsOpen);
        Assert.Equal(TriggerSignal.None, d.Tick(200)); // only once
        Assert.Equal(TriggerSignal.Release, d.OnUp(900));
        Assert.Equal(900, d.LastHoldMs);
        Assert.False(d.IsHeld);
    }

    [Fact]
    public void AutoRepeatDowns_AreIgnoredWhileHeld()
    {
        var d = Hold();
        d.OnDown(0);
        Assert.Equal(TriggerSignal.None, d.OnDown(30));
        Assert.Equal(TriggerSignal.ShowPopup, d.Tick(160));
        Assert.Equal(TriggerSignal.None, d.OnDown(200));
        Assert.True(d.IsOpen);
    }

    [Fact]
    public void ZeroOpenDelay_OpensOnDown()
    {
        var d = Hold(openDelay: 0);
        Assert.Equal(TriggerSignal.ShowPopup, d.OnDown(0));
    }

    [Fact]
    public void Dismissed_ReleaseDoesNothing()
    {
        var d = Hold();
        d.OnDown(0);
        d.Tick(200);
        d.Dismiss();
        Assert.True(d.IsHeld);
        Assert.False(d.IsOpen);
        Assert.Equal(TriggerSignal.None, d.OnUp(500));
        Assert.False(d.IsHeld);
    }

    [Theory]
    [InlineData(TriggerMode.Hold, 200, 300, true, ReleaseOutcome.Select)]
    [InlineData(TriggerMode.Hold, 200, 300, false, ReleaseOutcome.Tap)]     // shown briefly, released early: still a tap
    [InlineData(TriggerMode.Hold, 800, 300, false, ReleaseOutcome.Cancel)]  // real hold, released elsewhere
    [InlineData(TriggerMode.DoubleTap, 100, 300, false, ReleaseOutcome.Cancel)]
    [InlineData(TriggerMode.DoubleTap, 100, 300, true, ReleaseOutcome.Select)]
    public void ResolveRelease(TriggerMode mode, long held, int threshold, bool overItem, ReleaseOutcome expected) =>
        Assert.Equal(expected, TriggerDetector.ResolveRelease(mode, held, threshold, overItem));

    [Fact]
    public void DoubleTap_SingleTapIsReplayedAfterWindow()
    {
        var d = new TriggerDetector { Mode = TriggerMode.DoubleTap, DoubleTapWindowMs = 250 };
        d.OnDown(0);
        Assert.Equal(TriggerSignal.None, d.OnUp(80));
        Assert.Equal(TriggerSignal.None, d.Tick(300));
        Assert.Equal(TriggerSignal.Tap, d.Tick(331));
        Assert.False(d.IsHeld);
    }

    [Fact]
    public void DoubleTap_SecondPressOpensPopup()
    {
        var d = new TriggerDetector { Mode = TriggerMode.DoubleTap, DoubleTapWindowMs = 250 };
        d.OnDown(0);
        d.OnUp(80);
        Assert.Equal(TriggerSignal.ShowPopup, d.OnDown(200));
        Assert.Equal(TriggerSignal.Release, d.OnUp(700));
        Assert.Equal(500, d.LastHoldMs);
    }

    [Fact]
    public void DoubleTap_LongFirstHoldDoesNotOpen()
    {
        var d = new TriggerDetector { Mode = TriggerMode.DoubleTap, DoubleTapWindowMs = 250, OpenDelayMs = 150 };
        d.OnDown(0);
        Assert.Equal(TriggerSignal.None, d.Tick(1000));
        Assert.False(d.IsOpen);
    }

    [Fact]
    public void Configure_ReadsSettings()
    {
        var d = new TriggerDetector();
        d.Configure(new TriggerSettings { Mode = TriggerMode.DoubleTap, HoldThresholdMs = 420, DoubleTapWindowMs = 333 },
                    new PopupSettings { OpenDelayMs = 99 });
        Assert.Equal(TriggerMode.DoubleTap, d.Mode);
        Assert.Equal(420, d.HoldThresholdMs);
        Assert.Equal(333, d.DoubleTapWindowMs);
        Assert.Equal(99, d.OpenDelayMs);
    }
}
