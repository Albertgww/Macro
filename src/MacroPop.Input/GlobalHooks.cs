using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using MacroPop.Core.Input;
using static MacroPop.Input.NativeMethods;

namespace MacroPop.Input;

/// <summary>
/// Low-level keyboard and mouse hooks (WH_KEYBOARD_LL / WH_MOUSE_LL) on a dedicated thread with its own
/// message loop. The callbacks do almost nothing: update the physical key table, ask the (fast, lock-free)
/// <see cref="Filter"/> whether to swallow the event, and queue it. All real work happens off-thread by
/// whoever consumes <see cref="Events"/>.
/// </summary>
public sealed class GlobalHooks : IDisposable
{
    /// <summary>dwExtraInfo stamped on every input MacroPop sends, so the hooks can ignore our own input.</summary>
    public static readonly nint InjectedTag = 0x4D504F50; // "MPOP"

    /// <summary>
    /// Synchronous decision for one event, made on the hook thread. Returns a caller-defined command code
    /// (0 = none) that travels with the queued event; sets <paramref name="swallow"/> to block the input.
    /// </summary>
    public delegate int SwallowFilter(in InputEvent e, out bool swallow);

    private readonly LowLevelProc _keyboardProc;
    private readonly LowLevelProc _mouseProc;
    private readonly bool[] _physicalDown = new bool[256];
    private Thread? _thread;
    private uint _threadId;
    private nint _kbHook, _mouseHook;
    private volatile int _cursorX, _cursorY;

    public GlobalHooks()
    {
        _keyboardProc = KeyboardProc; // keep delegates alive for the hook lifetime
        _mouseProc = MouseProc;
    }

    /// <summary>Consumer side. Never blocks the hook: TryAdd on an unbounded collection.</summary>
    public BlockingCollection<HookedEvent> Events { get; } = new(new ConcurrentQueue<HookedEvent>());

    /// <summary>Runs on the hook thread for every non-MacroPop button/key event. Must be fast and lock-free.</summary>
    public SwallowFilter? Filter { get; set; }

    /// <summary>Mouse moves are only queued when someone needs them (recording, pop-up hover).</summary>
    public volatile bool QueueMouseMoves;

    public bool IsRunning => _thread is not null;
    public (int X, int Y) LastCursor => (_cursorX, _cursorY);

    public bool IsPhysicallyDown(int vk) => vk is > 0 and < 256 && Volatile.Read(ref _physicalDown[vk]);

    // Generic codes (Ctrl/Alt/Shift) too: some remote-desktop and injected input reports those instead of L/R.
    public ModifierState Modifiers => new(
        IsPhysicallyDown(KeyNames.LControl) || IsPhysicallyDown(KeyNames.RControl) || IsPhysicallyDown(KeyNames.Control),
        IsPhysicallyDown(KeyNames.LAlt) || IsPhysicallyDown(KeyNames.RAlt) || IsPhysicallyDown(KeyNames.Alt),
        IsPhysicallyDown(KeyNames.LShift) || IsPhysicallyDown(KeyNames.RShift) || IsPhysicallyDown(KeyNames.Shift),
        IsPhysicallyDown(KeyNames.LWin) || IsPhysicallyDown(KeyNames.RWin));

    public void Start()
    {
        if (_thread is not null) return;
        using var ready = new ManualResetEventSlim();
        Exception? error = null;
        _thread = new Thread(() =>
        {
            try
            {
                _threadId = GetCurrentThreadId();
                var hMod = GetModuleHandle(null);
                _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, hMod, 0);
                _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);
                if (_kbHook == 0 || _mouseHook == 0)
                    error = new InvalidOperationException($"SetWindowsHookEx failed ({Marshal.GetLastWin32Error()}).");
            }
            catch (Exception ex) { error = ex; }
            ready.Set();
            if (error is not null) return;

            while (GetMessage(out var msg, 0, 0, 0) > 0) { /* hooks are called from inside GetMessage */ }

            UnhookWindowsHookEx(_kbHook);
            UnhookWindowsHookEx(_mouseHook);
            _kbHook = _mouseHook = 0;
        })
        {
            IsBackground = true,
            Name = "MacroPop hooks",
            Priority = ThreadPriority.Highest,
        };
        _thread.Start();
        ready.Wait();
        if (error is not null) { _thread = null; throw error; }
    }

    public void Stop()
    {
        if (_thread is null) return;
        PostThreadMessage(_threadId, WM_QUIT, 0, 0);
        _thread.Join(1000);
        _thread = null;
    }

    public void Dispose()
    {
        Stop();
        Events.CompleteAdding();
    }

    private nint KeyboardProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (k.dwExtraInfo != InjectedTag)
            {
                int msg = (int)wParam;
                bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                int vk = (int)(k.vkCode & 0xFF);
                Volatile.Write(ref _physicalDown[vk], down);
                var e = InputEvent.Key(vk, down, Environment.TickCount64);
                if (Dispatch(e)) return 1;
            }
        }
        return CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    private nint MouseProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if (m.dwExtraInfo != InjectedTag)
            {
                long t = Environment.TickCount64;
                int msg = (int)wParam;
                _cursorX = m.pt.X;
                _cursorY = m.pt.Y;
                InputEvent? e = null;
                switch (msg)
                {
                    case WM_MOUSEMOVE:
                        if (QueueMouseMoves) Events.TryAdd(new HookedEvent(InputEvent.Move(m.pt.X, m.pt.Y, t), 0, false));
                        break;
                    case WM_LBUTTONDOWN: e = Button(KeyNames.LButton, true); break;
                    case WM_LBUTTONUP: e = Button(KeyNames.LButton, false); break;
                    case WM_RBUTTONDOWN: e = Button(KeyNames.RButton, true); break;
                    case WM_RBUTTONUP: e = Button(KeyNames.RButton, false); break;
                    case WM_MBUTTONDOWN: e = Button(KeyNames.MButton, true); break;
                    case WM_MBUTTONUP: e = Button(KeyNames.MButton, false); break;
                    case WM_XBUTTONDOWN:
                    case WM_XBUTTONUP:
                        int which = (int)(m.mouseData >> 16);
                        e = Button(which == 2 ? KeyNames.XButton2 : KeyNames.XButton1, msg == WM_XBUTTONDOWN);
                        break;
                    case WM_MOUSEWHEEL:
                    case WM_MOUSEHWHEEL:
                        e = new InputEvent(msg == WM_MOUSEWHEEL ? InputKind.Wheel : InputKind.HWheel, 0,
                            m.pt.X, m.pt.Y, (short)(m.mouseData >> 16), t);
                        break;
                }

                if (e is { } ev)
                {
                    if (ev.IsButton) Volatile.Write(ref _physicalDown[ev.Vk], ev.IsDown);
                    if (Dispatch(ev)) return 1;
                }

                InputEvent Button(int vk, bool down) => InputEvent.Mouse(vk, down, m.pt.X, m.pt.Y, t);
            }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private bool Dispatch(in InputEvent e)
    {
        bool swallow = false;
        int command = 0;
        try { if (Filter is { } f) command = f(e, out swallow); }
        catch { swallow = false; command = 0; /* a filter bug must never break system input */ }
        Events.TryAdd(new HookedEvent(e, command, swallow));
        return swallow;
    }
}

/// <summary>A captured event plus the decision the hook filter made for it.</summary>
public readonly record struct HookedEvent(InputEvent Event, int Command, bool Swallowed);
