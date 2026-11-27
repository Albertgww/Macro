using MacroPop.Core.Models;

namespace MacroPop.Core.Triggers;

public enum TriggerSignal
{
    None,
    /// <summary>Show the pop-up now.</summary>
    ShowPopup,
    /// <summary>The trigger was released while the pop-up was open; resolve with <see cref="TriggerDetector.ResolveRelease"/>.</summary>
    Release,
    /// <summary>A quick tap: replay the original trigger input unchanged.</summary>
    Tap,
    /// <summary>The trigger has been held for <see cref="TriggerDetector.StopAllHoldMs"/>: stop every macro.</summary>
    StopAll,
}

public enum ReleaseOutcome { Select, Tap, Cancel }

/// <summary>
/// Pure tap-vs-hold / double-tap state machine. Time is passed in (ms, monotonic) so it is fully testable.
/// The hook always swallows the trigger's down/up; this class decides what that input meant.
///
/// Hold mode:      down → (OpenDelay elapses) ShowPopup → up → Release.   Up before OpenDelay → Tap.
/// DoubleTap mode: tap, then a second down within DoubleTapWindow → ShowPopup → up → Release.
///                 No second press in time → Tap (the first tap is replayed).
/// </summary>
public sealed class TriggerDetector
{
    // Spent: held long enough to stop all macros; waiting for the release, which does nothing.
    private enum State { Idle, Pressed, Open, Dismissed, Spent, WaitingSecondTap }

    private State _state = State.Idle;
    private long _pressTime;
    private long _releaseTime;

    public TriggerMode Mode { get; set; } = TriggerMode.Hold;
    public int OpenDelayMs { get; set; } = 150;
    public int HoldThresholdMs { get; set; } = 300;
    public int DoubleTapWindowMs { get; set; } = 250;
    /// <summary>Holding the trigger this long stops all macros (like the panic key); the release then does nothing.</summary>
    public const int StopAllHoldMs = 6000;

    public bool IsHeld => _state is State.Pressed or State.Open or State.Dismissed or State.Spent;
    public bool IsOpen => _state == State.Open;
    /// <summary>How long the trigger was held, valid right after <see cref="TriggerSignal.Release"/>.</summary>
    public long LastHoldMs { get; private set; }

    public void Configure(TriggerSettings t, PopupSettings p)
    {
        Mode = t.Mode;
        HoldThresholdMs = Math.Max(0, t.HoldThresholdMs);
        DoubleTapWindowMs = Math.Max(50, t.DoubleTapWindowMs);
        OpenDelayMs = Math.Max(0, p.OpenDelayMs);
    }

    public void Reset() => _state = State.Idle;

    public TriggerSignal OnDown(long now)
    {
        switch (_state)
        {
            case State.Idle:
                _state = State.Pressed;
                _pressTime = now;
                // Hold mode with zero delay opens immediately.
                return Mode == TriggerMode.Hold && OpenDelayMs == 0 ? Open() : TriggerSignal.None;

            case State.WaitingSecondTap:
                _pressTime = now;
                return Open();

            default:
                return TriggerSignal.None; // key auto-repeat while held
        }
    }

    public TriggerSignal OnUp(long now)
    {
        switch (_state)
        {
            case State.Pressed when Mode == TriggerMode.Hold:
                _state = State.Idle;
                return TriggerSignal.Tap;

            case State.Pressed: // DoubleTap: first tap done, wait for the second
                _state = State.WaitingSecondTap;
                _releaseTime = now;
                return TriggerSignal.None;

            case State.Open:
                _state = State.Idle;
                LastHoldMs = now - _pressTime;
                return TriggerSignal.Release;

            case State.Dismissed or State.Spent:
                _state = State.Idle;
                return TriggerSignal.None;

            default:
                return TriggerSignal.None;
        }
    }

    /// <summary>Call regularly (every ~10 ms) to advance time-based transitions.</summary>
    public TriggerSignal Tick(long now)
    {
        switch (_state)
        {
            case State.Pressed when Mode == TriggerMode.Hold && now - _pressTime >= OpenDelayMs:
                return Open();

            case State.Open or State.Dismissed when now - _pressTime >= StopAllHoldMs:
                _state = State.Spent;
                return TriggerSignal.StopAll;

            case State.WaitingSecondTap when now - _releaseTime > DoubleTapWindowMs:
                _state = State.Idle;
                return TriggerSignal.Tap;

            default:
                return TriggerSignal.None;
        }
    }

    /// <summary>The pop-up was dismissed while the trigger is still down (Esc, number key, auto-fade).</summary>
    /// The eventual release is then swallowed and does nothing.
    public void Dismiss()
    {
        if (_state == State.Open) _state = State.Dismissed;
    }

    private TriggerSignal Open()
    {
        _state = State.Open;
        return TriggerSignal.ShowPopup;
    }

    /// <summary>
    /// What a release means. Over an item → run it. In Hold mode a short press that did not land on
    /// an item is still a tap (passed through). Anything else cancels.
    /// </summary>
    public static ReleaseOutcome ResolveRelease(TriggerMode mode, long heldMs, int holdThresholdMs, bool overItem)
    {
        if (overItem) return ReleaseOutcome.Select;
        if (mode == TriggerMode.Hold && heldMs < holdThresholdMs) return ReleaseOutcome.Tap;
        return ReleaseOutcome.Cancel;
    }
}
