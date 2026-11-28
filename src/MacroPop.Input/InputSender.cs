using System.Runtime.InteropServices;
using MacroPop.Core.Input;
using MacroPop.Core.Models;
using MacroPop.Core.Playback;
using static MacroPop.Input.NativeMethods;

namespace MacroPop.Input;

/// <summary>
/// <see cref="IInputSink"/> built on the standard SendInput API. Every event is stamped with
/// <see cref="GlobalHooks.InjectedTag"/> so MacroPop's own hooks skip it. Tracks what it holds down so
/// everything can be released on stop, panic, exit or crash.
/// </summary>
public sealed class InputSender : IInputSink
{
    private static readonly int InputSize = Marshal.SizeOf<INPUT>();
    private readonly HashSet<int> _heldKeys = new();
    private readonly HashSet<MouseButton> _heldButtons = new();
    private readonly object _gate = new();
    private readonly Func<int, bool>? _physicalState;

    /// <param name="physicalState">Optional physical key table (from <see cref="GlobalHooks"/>); falls back to GetAsyncKeyState.</param>
    public InputSender(Func<int, bool>? physicalState = null) => _physicalState = physicalState;

    public void KeyDown(int vk)
    {
        SendKey(vk, false);
        lock (_gate) _heldKeys.Add(vk);
    }

    public void KeyUp(int vk)
    {
        SendKey(vk, true);
        lock (_gate) _heldKeys.Remove(vk);
    }

    /// <summary>
    /// Types text. Characters the target's keyboard layout can produce with at most Shift are sent as real
    /// key presses (most compatible: games and apps like Windows 11 Notepad mix up fast Unicode packets).
    /// Everything else (AltGr symbols, emoji, other scripts) falls back to KEYEVENTF_UNICODE.
    /// The engine calls this one character at a time with a short gap.
    /// </summary>
    public void TypeText(string text)
    {
        var layout = ForegroundLayout();
        var inputs = new List<INPUT>(8);
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            switch (ch)
            {
                case '\r': continue;
                case '\n': AddVk(inputs, 0x0D); continue;
                case '\t': AddVk(inputs, 0x09); continue;
            }

            if (!char.IsSurrogate(ch))
            {
                short scan = VkKeyScanEx(ch, layout);
                int vk = scan & 0xFF, shiftState = (scan >> 8) & 0xFF;
                // shiftState bits: 1 Shift, 2 Ctrl, 4 Alt. Only plain or Shift-ed keys are sent as key presses.
                if (scan != -1 && vk != 0xFF && (shiftState & ~1) == 0)
                {
                    bool shift = (shiftState & 1) != 0;
                    if (shift) inputs.Add(Keyboard(KeyNames.LShift, (ushort)MapVirtualKey(KeyNames.LShift, 0), 0));
                    AddVk(inputs, (ushort)vk);
                    if (shift) inputs.Add(Keyboard(KeyNames.LShift, (ushort)MapVirtualKey(KeyNames.LShift, 0), KEYEVENTF_KEYUP));
                    continue;
                }
            }

            // KEYEVENTF_UNICODE sends UTF-16 code units; both halves of a surrogate pair go in one batch.
            inputs.Add(Keyboard(0, ch, KEYEVENTF_UNICODE));
            inputs.Add(Keyboard(0, ch, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP));
        }
        Send(inputs.ToArray());

        static void AddVk(List<INPUT> list, ushort vk)
        {
            list.Add(Keyboard(vk, (ushort)MapVirtualKey(vk, 0), 0));
            list.Add(Keyboard(vk, (ushort)MapVirtualKey(vk, 0), KEYEVENTF_KEYUP));
        }
    }

    /// <summary>Keyboard layout of the app in front, so characters map to the keys that app expects.</summary>
    private static nint ForegroundLayout()
    {
        var tid = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        return GetKeyboardLayout(tid);
    }

    public void MouseDown(MouseButton button)
    {
        SendButton(button, down: true);
        lock (_gate) _heldButtons.Add(button);
    }

    public void MouseUp(MouseButton button)
    {
        SendButton(button, down: false);
        lock (_gate) _heldButtons.Remove(button);
    }

    public void MoveTo(int x, int y)
    {
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN), vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(2, GetSystemMetrics(SM_CXVIRTUALSCREEN)), vh = Math.Max(2, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        int nx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
        int ny = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
        Send(Mouse(nx, ny, 0, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK));
    }

    public void Scroll(int delta, bool horizontal) =>
        Send(Mouse(0, 0, unchecked((uint)delta), horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL));

    public (int W, int H) GetScreenSize() => PrimaryScreenSize();

    /// <summary>Main screen size in physical pixels (the same pixels clicks and GetPixel use).</summary>
    public static (int W, int H) PrimaryScreenSize() => (GetSystemMetrics(SM_CXSCREEN), GetSystemMetrics(SM_CYSCREEN));

    public (int X, int Y) GetCursorPosition() => GetCursorPos(out var p) ? (p.X, p.Y) : (0, 0);

    public (int X, int Y)? GetForegroundWindowOrigin()
    {
        var hwnd = GetForegroundWindow();
        return hwnd != 0 && GetWindowRect(hwnd, out var r) ? (r.Left, r.Top) : null;
    }

    public bool IsKeyDown(int vk) =>
        _physicalState?.Invoke(vk) ?? (GetAsyncKeyState(vk) & 0x8000) != 0;

    public int GetPixel(int x, int y)
    {
        var dc = NativeMethods.GetDC(0);
        try
        {
            uint c = NativeMethods.GetPixel(dc, x, y); // 0x00BBGGRR
            return (int)(((c & 0xFF) << 16) | (c & 0xFF00) | ((c >> 16) & 0xFF));
        }
        finally { ReleaseDC(0, dc); }
    }

    /// <summary>Copy a screen area in one go (GDI BitBlt), as 0xRRGGBB row by row.</summary>
    public int[]? Capture(int x, int y, int w, int h)
    {
        if (w <= 0 || h <= 0 || (long)w * h > 16_000_000) return null;
        nint screen = NativeMethods.GetDC(0), mem = 0, bmp = 0, old = 0;
        try
        {
            mem = NativeMethods.CreateCompatibleDC(screen);
            bmp = NativeMethods.CreateCompatibleBitmap(screen, w, h);
            if (mem == 0 || bmp == 0) return null;
            old = NativeMethods.SelectObject(mem, bmp);
            if (!NativeMethods.BitBlt(mem, 0, 0, w, h, screen, x, y, NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT)) return null;
            NativeMethods.SelectObject(mem, old);
            old = 0;
            var bmi = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = w, biHeight = -h, // negative: rows top to bottom
                biPlanes = 1, biBitCount = 32,
            };
            var px = new int[w * h];
            if (NativeMethods.GetDIBits(mem, bmp, 0, (uint)h, px, ref bmi, 0) == 0) return null;
            for (int i = 0; i < px.Length; i++) px[i] &= 0xFFFFFF; // BGRA in memory = 0x00RRGGBB as an int
            return px;
        }
        finally
        {
            if (old != 0) NativeMethods.SelectObject(mem, old);
            if (bmp != 0) NativeMethods.DeleteObject(bmp);
            if (mem != 0) NativeMethods.DeleteDC(mem);
            ReleaseDC(0, screen);
        }
    }

    public void ReleaseAll()
    {
        int[] keys;
        MouseButton[] buttons;
        lock (_gate)
        {
            keys = _heldKeys.ToArray();
            buttons = _heldButtons.ToArray();
            _heldKeys.Clear();
            _heldButtons.Clear();
        }
        foreach (var vk in keys) { try { SendKey(vk, true); } catch { } }
        foreach (var b in buttons) { try { SendButton(b, false); } catch { } }
    }

    /// <summary>Re-send a swallowed trigger (key or mouse button) as a normal tap. Not tracked as held.</summary>
    public void ReplayTap(int vk)
    {
        if (PlaybackEngine.VkToButton(vk) is { } b)
        {
            SendButton(b, true);
            SendButton(b, false);
        }
        else
        {
            SendKey(vk, false);
            SendKey(vk, true);
        }
    }

    // ---------- helpers ----------

    private static void SendKey(int vk, bool up)
    {
        uint flags = up ? KEYEVENTF_KEYUP : 0;
        if (IsExtended(vk)) flags |= KEYEVENTF_EXTENDEDKEY;
        Send(Keyboard((ushort)vk, (ushort)MapVirtualKey((uint)vk, 0), flags));
    }

    private static void SendButton(MouseButton b, bool down)
    {
        (uint flags, uint data) = b switch
        {
            MouseButton.Left => (down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP, 0u),
            MouseButton.Right => (down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP, 0u),
            MouseButton.Middle => (down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP, 0u),
            MouseButton.X1 => (down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP, XBUTTON1),
            _ => (down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP, XBUTTON2),
        };
        Send(Mouse(0, 0, data, flags));
    }

    private static bool IsExtended(int vk) => vk is
        0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or // PgUp PgDn End Home arrows
        0x2C or 0x2D or 0x2E or                                            // PrintScreen Insert Delete
        0x5B or 0x5C or 0x5D or                                            // Win, Apps
        0x6F or 0x90 or                                                    // NumDivide, NumLock
        KeyNames.RControl or KeyNames.RAlt or
        >= 0xA6 and <= 0xB7;                                               // browser/media/volume keys

    private static INPUT Keyboard(ushort vk, ushort scan, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = GlobalHooks.InjectedTag } },
    };

    private static INPUT Keyboard(ushort vk, char ch, uint flags) => Keyboard(vk, (ushort)ch, flags);

    private static INPUT Mouse(int dx, int dy, uint data, uint flags) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = GlobalHooks.InjectedTag } },
    };

    private static void Send(params INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        SendInput((uint)inputs.Length, inputs, InputSize);
    }
}
