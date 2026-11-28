using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MacroPop.App.ViewModels;
using MacroPop.Core.Models;

namespace MacroPop.App;

/// <summary>
/// ⚙ settings of one library folder: its name, the apps it opens in (picked from the running apps), pop-up on/off
/// and modes. Changes apply and save at once; the window is modal over the main window.
/// </summary>
public partial class FolderSettingsWindow : Window
{
    private readonly FolderViewModel _vm;
    private readonly MainViewModel _main;

    private FolderSettingsWindow(FolderViewModel vm, MainViewModel main)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        _main = main;
        // A new folder always shows every section, so its name box can be focused.
        Controls.Folding.Apply(this, k => !vm.IsNew && main.IsFolded(k), (k, f) => main.SetFolded(k, f), "FOLDER/");
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Keyboard.FocusedElement is not Controls.HotkeyBox) { e.Handled = true; Close(); }
        };
        Loaded += (_, _) =>
        {
            // A new folder starts at its name, ready to type (or pick an app, which names it).
            if (vm.IsNew) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { NameBox.Focus(); NameBox.SelectAll(); });
        };
    }

    /// <summary>Show the settings of <paramref name="folder"/> over <paramref name="owner"/> and wait until closed.</summary>
    public static void ShowFor(Profile folder, MainViewModel main, bool isNew, Window? owner)
    {
        var w = new FolderSettingsWindow(new FolderViewModel(folder, main, isNew), main);
        if (owner is { IsVisible: true }) w.Owner = owner;
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.ShowDialog();
        main.Controller.SaveNow();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Export_Click(object sender, RoutedEventArgs e) => _main.ExportFolder(_vm.Profile);

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_main.DeleteFolder(_vm.Profile, this)) Close();
    }

    /// <summary>Double-click a running app: add it.</summary>
    private void RunningList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RunningList.SelectedItem is RunningApp app && _vm.AddAppCommand.CanExecute(app)) _vm.AddAppCommand.Execute(app);
    }
}
