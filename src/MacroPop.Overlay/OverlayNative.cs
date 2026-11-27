using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using MacroPop.Core.Menu;

namespace MacroPop.Overlay;

internal static class OverlayNative
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 0x8, WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private static readonly nint HWND_TOPMOST = -1;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hWnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    public static void MakeOverlay(Window w, bool clickThrough)
    {
        var hwnd = new WindowInteropHelper(w).EnsureHandle();
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
        ex = clickThrough ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetWindowLong(hwnd, GWL_EXSTYLE, ex);
    }

    public static void MoveTo(Window w, int x, int y)
    {
        var hwnd = new WindowInteropHelper(w).EnsureHandle();
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static (int X, int Y) Cursor() => GetCursorPos(out var p) ? (p.X, p.Y) : (0, 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO { public int cbSize; public int flags; public nint hCursor; public POINT pt; }
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO ci);
    [DllImport("user32.dll")] private static extern bool GetClipCursor(out RECT r);
    private const int CURSOR_SHOWING = 1;

    /// <summary>False when an app (usually a game) has hidden the mouse cursor.</summary>
    public static bool CursorVisible()
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        return !GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) != 0;
    }

    /// <summary>
    /// True when the cursor looks locked by a game: hidden, or confined to a tiny area with ClipCursor.
    /// Games that re-center the cursor every frame are caught later from movement (see <see cref="PopupWindow"/>).
    /// </summary>
    public static bool CursorLooksLocked()
    {
        if (!CursorVisible()) return true;
        return GetClipCursor(out var r) && (r.Right - r.Left <= 8 || r.Bottom - r.Top <= 8);
    }

    /// <summary>Work area (physical pixels) and DPI scale of the monitor containing the point.</summary>
    public static (ScreenRect WorkArea, double Scale) MonitorAt(int x, int y)
    {
        var mon = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(mon, ref mi);
        double scale = 1.0;
        try { if (GetDpiForMonitor(mon, 0, out var dx, out _) == 0 && dx > 0) scale = dx / 96.0; } catch { }
        var r = mi.rcWork;
        return (new ScreenRect(r.Left, r.Top, r.Right, r.Bottom), scale);
    }
}
