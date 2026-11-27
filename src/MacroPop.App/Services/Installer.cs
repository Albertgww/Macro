using System.Diagnostics;
using System.IO;

namespace MacroPop.App.Services;

/// <summary>
/// First-run setup for the downloaded single-file exe: copy it to %LOCALAPPDATA%\Programs\MacroPop
/// (per user, no admin), add Start menu / desktop shortcuts and start the installed copy.
/// Nothing is downloaded; the exe copies itself.
/// </summary>
public static class Installer
{
    public static string InstallDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MacroPop");

    public static string InstalledExe => Path.Combine(InstallDirectory, "MacroPop.exe");

    private static string CurrentExe => Environment.ProcessPath ?? "";

    public static bool IsInstalled => File.Exists(InstalledExe);

    /// <summary>
    /// Offer setup only for the published single-file exe started from somewhere else (e.g. Downloads).
    /// Never for portable runs (--data), developer builds (MacroPop.dll next to the exe) or the installed copy.
    /// </summary>
    public static bool ShouldOffer(string[] args)
    {
        if (args.Any(a => a.Equals("--data", StringComparison.OrdinalIgnoreCase) ||
                          a.Equals("--no-setup", StringComparison.OrdinalIgnoreCase) ||
                          a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (CurrentExe.Length == 0 || File.Exists(Path.Combine(AppContext.BaseDirectory, "MacroPop.dll")))
            return false;
        return !SamePath(CurrentExe, InstalledExe);
    }

    /// <summary>Copy this exe into the install folder (closing a running installed copy first) and add shortcuts.</summary>
    public static void Install(bool startMenu, bool desktop)
    {
        Directory.CreateDirectory(InstallDirectory);
        StopInstalledCopy();
        // The closed copy may hold the file for a moment.
        for (int attempt = 0; ; attempt++)
        {
            try { File.Copy(CurrentExe, InstalledExe, overwrite: true); break; }
            catch (IOException) when (attempt < 20) { Thread.Sleep(250); }
        }

        if (startMenu)
            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Macro.lnk"));
        if (desktop)
            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Macro.lnk"));
    }

    public static void StartInstalled() =>
        Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = true, WorkingDirectory = InstallDirectory });

    /// <summary>A running installed copy holds its file; close it so it can be replaced (it saves as you edit).</summary>
    private static void StopInstalledCopy()
    {
        foreach (var p in Process.GetProcessesByName("MacroPop"))
        {
            try
            {
                if (p.Id == Environment.ProcessId || !SamePath(p.MainModule?.FileName ?? "", InstalledExe)) continue;
                p.Kill();
                p.WaitForExit(5000);
            }
            catch (Exception) { /* not ours to touch, or already gone */ }
            finally { p.Dispose(); }
        }
    }

    private static void CreateShortcut(string lnkPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(lnkPath);
            link.TargetPath = InstalledExe;
            link.WorkingDirectory = InstallDirectory;
            link.IconLocation = InstalledExe + ",0";
            link.Description = "Macro: keyboard and mouse macros from a pop-up";
            link.Save();
        }
        catch (Exception) { /* a shortcut is a nice-to-have; the install itself worked */ }
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }
}
