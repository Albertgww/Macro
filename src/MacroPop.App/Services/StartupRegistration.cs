using Microsoft.Win32;

namespace MacroPop.App.Services;

/// <summary>"Start with Windows" via the per-user Run key. The exe path is read at runtime, never hardcoded.</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MacroPop";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return;
            var exe = Environment.ProcessPath;
            if (enabled && !string.IsNullOrEmpty(exe))
                key.SetValue(ValueName, $"\"{exe}\" --minimized");
            else if (key.GetValue(ValueName) is not null)
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch { /* policy may block HKCU Run; the toggle then simply has no effect */ }
    }
}
