using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using MacroPop.Core.Context;
using static MacroPop.Input.NativeMethods;

namespace MacroPop.Input;

/// <summary>Reads the foreground window's process name and title.</summary>
public static class ForegroundWindow
{
    private static readonly ConcurrentDictionary<uint, string> ProcessNames = new();

    /// <summary>
    /// The app in front, or <see cref="WindowContext.Empty"/> when the window in front is not a taskbar app:
    /// a tray icon's menu or flyout, the taskbar itself, the desktop, a tool window. Only apps with a taskbar
    /// button count, so an app that only sits in the tray never picks a folder.
    /// </summary>
    public static WindowContext Get()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0 || !IsTaskbarApp(hwnd)) return WindowContext.Empty;

        var sb = new StringBuilder(512);
        GetWindowText(hwnd, sb, sb.Capacity);
        GetWindowThreadProcessId(hwnd, out var pid);
        return new WindowContext(ProcessName(pid), sb.ToString());
    }

    /// <summary>
    /// True when the window (or the top window that owns it, for dialogs) has a taskbar button: visible, not cloaked,
    /// not a tool window unless it asks for a taskbar button, and not the desktop or the taskbar.
    /// </summary>
    public static bool IsTaskbarApp(nint hwnd)
    {
        var root = GetAncestor(hwnd, GA_ROOTOWNER);
        if (root == 0) root = hwnd;
        if (!IsWindowVisible(root)) return false;
        if (DwmGetWindowAttribute(root, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        long ex = GetWindowLongPtr(root, GWL_EXSTYLE);
        if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0) return false;
        var cls = new StringBuilder(64);
        GetClassName(root, cls, cls.Capacity);
        return cls.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland");
    }

    public static uint CurrentProcessIdOfForeground()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid;
    }

    private static string ProcessName(uint pid)
    {
        if (pid == 0) return "";
        if (ProcessNames.TryGetValue(pid, out var cached)) return cached;
        string name;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            name = p.ProcessName;
        }
        catch { name = ""; }
        if (ProcessNames.Count > 512) ProcessNames.Clear(); // pids get reused; keep the cache small
        ProcessNames[pid] = name;
        return name;
    }
}
