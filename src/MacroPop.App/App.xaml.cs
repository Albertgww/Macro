using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MacroPop.App.Controls;
using MacroPop.App.Services;
using MacroPop.App.ViewModels;
using MacroPop.Core.Models;
using MacroPop.Core.Samples;
using MacroPop.Overlay;
using MacroPop.Overlay.Theme;
using MacroPop.Storage;

namespace MacroPop.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private AppController? _controller;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private ConfigStore? _store;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Downloaded exe started from e.g. Downloads: offer to install (or update) it first.
        if (Installer.ShouldOffer(e.Args))
        {
            var setup = new SetupWindow();
            setup.ShowDialog();
            if (setup.Result != SetupWindow.Choice.RunHere)
            {
                if (setup.Result == SetupWindow.Choice.Installed)
                {
                    try { Installer.StartInstalled(); }
                    catch (Exception ex) { MessageBox.Show("Installed, but could not start it:\n\n" + ex.Message, "Macro"); }
                }
                Shutdown();
                return;
            }
        }

        _singleInstance = new Mutex(true, @"Local\MacroPop.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("Macro is already running. Look for its icon in the notification area.", "Macro");
            Shutdown();
            return;
        }

        // Safety net: whatever happens, never leave keys or buttons stuck down.
        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            _controller?.EmergencyRelease();
            WriteCrashLog(args.ExceptionObject as Exception);
            TrySave();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _controller?.EmergencyRelease();
        TaskScheduler.UnobservedTaskException += (_, args) => { WriteCrashLog(args.Exception); args.SetObserved(); };

        // --data <folder>: portable mode / testing. Default is %AppData%\MacroPop.
        int dataArg = Array.FindIndex(e.Args, a => string.Equals(a, "--data", StringComparison.OrdinalIgnoreCase));
        string? dataDir = dataArg >= 0 && dataArg + 1 < e.Args.Length ? Path.GetFullPath(e.Args[dataArg + 1]) : null;
        _store = new ConfigStore(dataDir);
        // Only a real first start gets the sample macros; a missing config.json is restored from backups.
        bool firstRun = _store.IsFirstRun;
        var config = _store.Load();
        if (firstRun)
        {
            config.Macros.AddRange(SampleData.CreateSampleMacros());
            // Start with Windows is on by default (turn it off on the General page).
            // Portable/test runs (--data) never touch the registry.
            config.Settings.General.StartWithWindows = dataDir is null;
            config.Normalize();
        }
        // Load repairs old or broken entries (e.g. a renamed Global profile); write the repaired file back now.
        else _store.Save(config);
        // Re-write the Run key on every start so it follows the exe if it was moved or updated.
        if (dataDir is null) StartupRegistration.Apply(config.Settings.General.StartWithWindows);

        ThemeManager.BackgroundDirectory = _store.BackgroundDirectory;
        ThemeManager.Initialize(this, config.Settings.General);
        IconView.IconDirectory = _store.IconDirectory;

        _controller = new AppController(Dispatcher, _store, config);
        HotkeyBox.CaptureChanged = capturing => _controller.CaptureMode = capturing;
        try
        {
            _controller.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not install the keyboard/mouse hooks:\n\n" + ex.Message, "Macro", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        if (firstRun) _controller.SaveNow();
        // Windows shutting down or logging off: write any edit that is still waiting to be saved.
        SessionEnding += (_, _) => _controller?.SaveNow();
        // Sleep or hibernate can turn into a power cut (battery dies, PC switched off): save first.
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        var vm = new MainViewModel(_controller);
        _window = new MainWindow(vm);
        MainWindow = _window;
        // ✎ in the library or the pop-up: the editor opens in its own always-on-top window.
        vm.EditRequested += (macro, focusName) => MacroEditorWindow.Open(vm, macro, focusName);

        _tray = new TrayIcon(OpenWindow, _controller.ToggleSuspended, _controller.StopAll, ExitApp);
        _controller.StateChanged += () => _tray.Update(_controller.AnyRunning, _controller.IsRecording, _controller.IsSuspended, _controller.Engine.AnyWatching);
        _controller.Notify += _tray.ShowMessage;

        if (!e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
            _window.Show();
        else if (firstRun)
            _tray.ShowMessage($"Running in the background. Hold {config.Settings.Trigger.Input} for the pop-up.");
    }

    private void OpenWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void ExitApp()
    {
        MacroEditorWindow.CloseIfOpen();
        if (_window is not null)
        {
            _window.AllowClose = true;
            _window.Close();
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _controller?.Dispose();
        _tray?.Dispose();
        try { _singleInstance?.ReleaseMutex(); } catch { }
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend) Dispatcher.Invoke(TrySave);
    }

    /// <summary>Save what is there without ever throwing (crash and power handlers).</summary>
    private void TrySave()
    {
        try { if (_store is not null && _controller is not null) _store.Save(_controller.Config); }
        catch { /* the last good file and the backups are still there */ }
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _controller?.EmergencyRelease();
        WriteCrashLog(e.Exception);
        TrySave();
        MessageBox.Show("Something went wrong. All macros were stopped and held keys released.\n\n" + e.Exception.Message,
            "Macro", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    private void WriteCrashLog(Exception? ex)
    {
        if (ex is null) return;
        try
        {
            var dir = _store?.Directory ?? ConfigStore.DefaultDirectory;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), $"[{DateTime.Now:u}] {ex}\n\n");
        }
        catch { }
    }
}
