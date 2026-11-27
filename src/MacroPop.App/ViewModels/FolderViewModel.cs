using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MacroPop.Core.Context;
using MacroPop.Core.Models;

namespace MacroPop.App.ViewModels;

/// <summary>An app with a window that is running now, offered in the folder settings' app picker.</summary>
public sealed class RunningApp : ObservableObject
{
    private bool _added;

    public RunningApp(string process, string title, ImageSource? icon)
    {
        Process = process;
        Title = title;
        Icon = icon;
    }

    /// <summary>Normalized process name, e.g. "notepad".</summary>
    public string Process { get; }
    public string Label => FolderRow.AppLabel(Process);
    /// <summary>The window title right now; shown only, never saved.</summary>
    public string Title { get; }
    public ImageSource? Icon { get; }

    public bool Added
    {
        get => _added;
        set { if (Set(ref _added, value)) Raise(nameof(NotAdded)); }
    }

    public bool NotAdded => !Added;
}

/// <summary>Settings of one folder (a profile): name, apps, pop-up on/off, modes. Every change applies and saves at once.</summary>
public sealed class FolderViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _typedApp = "";

    public FolderViewModel(Profile profile, MainViewModel main, bool isNew)
    {
        Profile = profile;
        _main = main;
        IsNew = isNew;
        foreach (var p in profile.Processes) Apps.Add(ProfileResolver.NormalizeProcess(p));

        AddAppCommand = new RelayCommand(p => AddApp(p as string ?? (p as RunningApp)?.Process));
        RemoveAppCommand = new RelayCommand(p => RemoveApp(p as string));
        AddTypedAppCommand = new RelayCommand(() => { AddApp(TypedApp); TypedApp = ""; });
        RefreshAppsCommand = new RelayCommand(RefreshRunning);
        RefreshRunning();
    }

    public Profile Profile { get; }
    public bool IsNew { get; }
    public bool IsGlobal => Profile.IsGlobal;
    public bool NotGlobal => !Profile.IsGlobal;

    public string Name
    {
        get => Profile.Name;
        set
        {
            if (IsGlobal) return; // the macros outside folders have no name of their own
            if (string.IsNullOrWhiteSpace(value)) return; // keep the old name while the box is empty
            Profile.Name = value.Trim();
            Raise();
            Raise(nameof(Header));
            Changed();
        }
    }

    public string Header => IsGlobal ? "NOT IN A FOLDER" : Profile.Name.ToUpperInvariant();

    public string Info
    {
        get
        {
            int n = _main.Config.MacrosFor(Profile).Count();
            var macros = n == 1 ? "1 MACRO" : $"{n} MACROS";
            return IsGlobal
                ? $"{macros} OUTSIDE FOLDERS · SHOWN IN EVERY APP WITHOUT A FOLDER"
                : $"{macros} · SHOWN WHEN ONE OF THESE APPS IS IN FRONT";
        }
    }

    // ------------------------------------------------------------------ apps

    /// <summary>Normalized process names of this folder's apps.</summary>
    public ObservableCollection<string> Apps { get; } = new();
    public bool HasNoApps => Apps.Count == 0;

    public ObservableCollection<RunningApp> RunningApps { get; } = new();

    public string TypedApp
    {
        get => _typedApp;
        set => Set(ref _typedApp, value ?? "");
    }

    private void AddApp(string? process)
    {
        if (IsGlobal) return; // macros outside folders already show in every app without a folder
        var name = ProfileResolver.NormalizeProcess(process);
        if (name.Length == 0 || Apps.Contains(name)) return;
        Apps.Add(name);
        // A new folder takes the name of its first app, e.g. "Notepad".
        if (Profile.Name == "New folder")
            Name = char.ToUpperInvariant(name[0]) + name[1..];
        SyncApps();
    }

    private void RemoveApp(string? process)
    {
        if (process is null || !Apps.Remove(process)) return;
        SyncApps();
    }

    private void SyncApps()
    {
        Profile.Processes = Apps.ToList();
        foreach (var r in RunningApps) r.Added = Apps.Contains(r.Process);
        Raise(nameof(HasNoApps));
        Changed();
    }

    /// <summary>List the apps that have a window open right now (not MacroPop itself), one row per app.</summary>
    private void RefreshRunning()
    {
        RunningApps.Clear();
        int self = Environment.ProcessId;
        var seen = new HashSet<string>();
        var rows = new List<RunningApp>();
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                if (p.Id == self || p.MainWindowHandle == 0 || string.IsNullOrWhiteSpace(p.MainWindowTitle)) continue;
                var name = ProfileResolver.NormalizeProcess(p.ProcessName);
                if (name.Length == 0 || !seen.Add(name)) continue;
                rows.Add(new RunningApp(name, p.MainWindowTitle, IconOf(p)) { Added = Apps.Contains(name) });
            }
            catch { /* the process exited or is protected */ }
            finally { p.Dispose(); }
        }
        foreach (var r in rows.OrderBy(r => r.Process)) RunningApps.Add(r);
    }

    private static ImageSource? IconOf(Process p)
    {
        try
        {
            var path = p.MainModule?.FileName;
            if (string.IsNullOrEmpty(path)) return null;
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch { return null; } // elevated or 32/64-bit mismatch: no icon
    }

    // ------------------------------------------------------------------ other settings

    public string TitleContains
    {
        get => Profile.TitleContains ?? "";
        set { Profile.TitleContains = string.IsNullOrWhiteSpace(value) ? null : value; Changed(); }
    }

    public bool PopupEnabled
    {
        get => Profile.PopupEnabled;
        set { Profile.PopupEnabled = value; Raise(); Changed(); }
    }

    public string ModesText
    {
        get => Profile.ModesText;
        set
        {
            Profile.ModesText = value;
            Raise();
            Raise(nameof(ModeOptions));
            Raise(nameof(ActiveMode));
            Changed();
        }
    }

    public IReadOnlyList<string> ModeOptions => Profile.Modes.ToList();

    public string? ActiveMode
    {
        get => Profile.ActiveMode;
        set { Profile.ActiveMode = value; Changed(); }
    }

    public string? ModeHotkey
    {
        get => Profile.ModeHotkey;
        set { Profile.ModeHotkey = string.IsNullOrWhiteSpace(value) ? null : value; Changed(); }
    }

    private void Changed()
    {
        _main.Edited();
        _main.RefreshLibrary();
    }

    public ICommand AddAppCommand { get; }
    public ICommand RemoveAppCommand { get; }
    public ICommand AddTypedAppCommand { get; }
    public ICommand RefreshAppsCommand { get; }
}
