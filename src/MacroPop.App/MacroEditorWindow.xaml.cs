using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using MacroPop.App.ViewModels;
using MacroPop.Core.Models;
using Microsoft.Win32;

namespace MacroPop.App;

/// <summary>
/// The macro editor: name, icon, folder, hotkey, steps and playback of the selected macro. Opens from the ✎ buttons
/// in the library and the pop-up, at the main window's fixed size, docked to its right, and stays on top of other apps.
/// There is one editor; opening another macro switches it to that macro. Edits autosave; ✓ SAVE saves and closes.
/// </summary>
public partial class MacroEditorWindow : Window
{
    private static MacroEditorWindow? _instance;

    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _refreshTimer;
    private bool _refreshing;
    private readonly DispatcherTimer _watchTimer;
    private readonly Input.InputSender _pixels = new();

    private MacroEditorWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        Controls.Folding.Apply(this, k => vm.IsFolded(k), (k, f) => vm.SetFolded(k, f), "EDIT/");
        _refreshTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, (_, _) => RefreshNow(), Dispatcher);
        _refreshTimer.Stop();

        AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) => OnEdited(e.OriginalSource)));
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) => OnEdited(e.OriginalSource)));
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, e) => OnEdited(e.OriginalSource)));
        AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, e) => OnEdited(e.OriginalSource)));
        AddHandler(LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => { if (e.OriginalSource is TextBox) OnEdited(e.OriginalSource); }));

        _watchTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => ShowWatchedColor(), Dispatcher);
        Closed += (_, _) => _watchTimer.Stop();

        vm.StepsDisplayChanged += OnStepsDisplayChanged;
        vm.PropertyChanged += OnVmChanged;
        vm.SelectedMacroDeleted += OnDeleted;
        Closed += (_, _) =>
        {
            vm.StepsDisplayChanged -= OnStepsDisplayChanged;
            vm.PropertyChanged -= OnVmChanged;
            vm.SelectedMacroDeleted -= OnDeleted;
            if (ReferenceEquals(_instance, this)) _instance = null;
        };
    }

    /// <summary>Open the editor on <paramref name="macro"/> (UI thread), or bring it to the front if it is open.</summary>
    public static void Open(MainViewModel vm, Macro macro, bool focusName = false)
    {
        vm.Select(macro);
        var w = _instance ??= new MacroEditorWindow(vm);
        if (!w.IsVisible)
        {
            w.DockNextToMain();
            w.Show();
        }
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        if (focusName)
            w.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { w.NameBox.Focus(); w.NameBox.SelectAll(); });
    }

    /// <summary>
    /// Place the editor (same size as the main window) just right of the main window, top edges lined up.
    /// No room on the right: left of it. Main window hidden or minimized (opened from the pop-up): centered.
    /// </summary>
    private void DockNextToMain()
    {
        var main = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
        if (main is null || !main.IsVisible || main.WindowState == WindowState.Minimized)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }
        const double gap = 8;
        double screenLeft = SystemParameters.VirtualScreenLeft, screenTop = SystemParameters.VirtualScreenTop;
        double screenRight = screenLeft + SystemParameters.VirtualScreenWidth;
        double screenBottom = screenTop + SystemParameters.VirtualScreenHeight;
        double left = main.Left + main.ActualWidth + gap;
        if (left + Width > screenRight) left = main.Left - Width - gap;
        if (left < screenLeft) left = Math.Max(screenLeft, screenRight - Width);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = left;
        Top = Math.Max(screenTop, Math.Min(main.Top, screenBottom - Height));
    }

    /// <summary>Close the editor if it is open (e.g. when the app exits).</summary>
    public static void CloseIfOpen() => _instance?.Close();

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedMacro) && _vm.SelectedMacro is null) Close();
    }

    /// <summary>The macro shown here was deleted (here, in the library or from the pop-up): nothing left to edit.</summary>
    private void OnDeleted()
    {
        _closingForDelete = true;
        Close();
    }

    private bool _closingForDelete;

    private void OnStepsDisplayChanged()
    {
        // Redrawing the rows would throw away a time box that is being typed in; it redraws once it loses focus.
        if (Keyboard.FocusedElement is TextBox t && StepList.IsAncestorOf(t)) return;
        StepList.Items.Refresh();
    }

    /// <summary>Enter in a row's time box applies the new time.</summary>
    private void StepList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not TextBox t) return;
        t.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
        StepList.Focus();
        OnEdited(t);
    }

    /// <summary>Typing in a row's time box selects that row, so the step editor below shows it too.</summary>
    private void StepList_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is TextBox { DataContext: MacroStep step }) _vm.SelectedStep = step;
    }

    /// <summary>Clicking a row scrolls the step editor into view so its fields are easy to find.</summary>
    private void StepList_Clicked(object sender, MouseButtonEventArgs e)
    {
        if (StepList.SelectedItem is not null && e.OriginalSource is not TextBox)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => StepEditor.BringIntoView());
    }

    private void OnEdited(object source)
    {
        if (_refreshing || !IsLoaded) return;
        if (source is ListBox) return; // picking a step is not an edit
        _vm.Edited();
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private void RefreshNow()
    {
        _refreshTimer.Stop();
        _refreshing = true;
        try { _vm.RefreshDisplays(); }
        finally { _refreshing = false; }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closingForDelete) RefreshNow();
        _vm.Controller.SaveNow();
        base.OnClosing(e);
    }

    // ------------------------------------------------------------------ window chrome

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>✓ SAVE (or Ctrl+S): save now, say so, close the editor.</summary>
    private void Save_Click(object sender, RoutedEventArgs e) => SaveAndClose();

    private void SaveAndClose()
    {
        RefreshNow();
        _vm.Controller.SaveNow();
        if (_vm.SelectedMacro is { } m) _vm.Controller.Flash($"✓ Saved {m.Name}");
        Close();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Ctrl+S saves and closes (not while a hotkey box is recording a shortcut).
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not Controls.HotkeyBox)
        {
            // Push a half-typed text box value into the macro first.
            (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            SaveAndClose();
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedMacro is { } m) _vm.Controller.DeleteMacro(m, this);
    }

    // ------------------------------------------------------------------ helpers

    private void PickIcon_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedMacro is not { } m) return;
        var iconDir = _vm.Controller.Store.IconDirectory;
        Directory.CreateDirectory(iconDir);
        var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.ico;*.bmp;*.gif", InitialDirectory = iconDir };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            // Copy into the icons folder and store a relative name, so configs stay portable.
            var name = Path.GetFileName(dlg.FileName);
            var dest = Path.Combine(iconDir, name);
            if (!string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                File.Copy(dlg.FileName, dest, overwrite: true);
            m.Icon = name;
            _vm.Edited();
            Rebind();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Macro"); }
    }

    private void PickPixel_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedStep is not WaitForPixelStep step) return;
        _vm.Controller.Flash("Move the cursor to the pixel · 3 s");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var p = System.Windows.Forms.Cursor.Position;
            var sink = new Input.InputSender();
            int rgb = sink.GetPixel(p.X, p.Y);
            step.X = p.X;
            step.Y = p.Y;
            step.Mode = CoordinateMode.Absolute;
            step.Color = $"#{rgb:X6}";
            _vm.Controller.Flash($"Picked {step.Color} @ {p.X},{p.Y}");
            _vm.Edited();
            Rebind();
            StepList.Items.Refresh();
        };
        timer.Start();
    }

    /// <summary>Live "Right now: #RRGGBB" line on each rule, so you can see if it would run.</summary>
    private void ShowWatchedColor()
    {
        foreach (var r in _vm.Rules) r.ShowNow(_pixels.GetPixel);
    }

    private void AddRule_Click(object sender, RoutedEventArgs e) => _vm.AddRule();

    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ViewModels.RuleViewModel r }) _vm.DeleteRule(r);
    }

    /// <summary>Wait 3 s so the user can put the mouse over the spot, then hand them the cursor position.</summary>
    private void AfterThreeSeconds(string hint, Action<System.Drawing.Point> done)
    {
        _vm.Controller.Flash(hint);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            done(System.Windows.Forms.Cursor.Position);
        };
        timer.Start();
    }

    private void PickRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ViewModels.RuleViewModel r }) return;
        AfterThreeSeconds("Hold the mouse over the spot while the color shows · 3 s", p =>
        {
            r.PickSpot(p.X, p.Y, _pixels.GetPixel(p.X, p.Y));
            _vm.Controller.Flash($"Rule: {r.Color} @ {p.X},{p.Y}");
        });
    }

    private void AddStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ViewModels.RuleViewModel r }) return;
        if (!r.AddNeedsSpot) { r.AppendLine(r.NewLine()); return; }
        AfterThreeSeconds("Hold the mouse on the spot · 3 s", p =>
        {
            r.AppendLine(r.NewLine((p.X, p.Y)));
            _vm.Controller.Flash($"Added: {p.X},{p.Y}");
        });
    }

    /// <summary>A Run macro step remembers the name of the macro it runs, for the steps list.</summary>
    private void RunMacroPick_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { DataContext: RunMacroStep step, SelectedItem: MainViewModel.MacroChoice c })
        {
            step.MacroName = c.Name;
            StepList.Items.Refresh();
        }
    }

    private void PickPosition_Click(object sender, RoutedEventArgs e)
    {
        var step = _vm.SelectedStep;
        if (step is not (MouseClickStep or MouseMoveStep)) return;
        _vm.Controller.Flash("Move the cursor to the spot · 3 s");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var p = System.Windows.Forms.Cursor.Position;
            if (step is MouseClickStep c) { c.X = p.X; c.Y = p.Y; c.Mode = CoordinateMode.Absolute; }
            if (step is MouseMoveStep mv) { mv.X = p.X; mv.Y = p.Y; mv.Mode = CoordinateMode.Absolute; }
            _vm.Controller.Flash($"Picked {p.X},{p.Y}");
            _vm.Edited();
            Rebind();
            StepList.Items.Refresh();
        };
        timer.Start();
    }

    private void Rebind()
    {
        var step = _vm.SelectedStep;
        _vm.SelectedStep = null;
        _vm.SelectedStep = step;
        EditorScroll.DataContext = null;
        EditorScroll.DataContext = _vm;
    }
}
