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
        // While a macro runs, the editor stops staying on top: otherwise it can cover the spots the macro's
        // variables look at (they read the screen) and catch the clicks meant for the app behind it.
        vm.Controller.StateChanged += OnRunStateChanged;
        Closed += (_, _) =>
        {
            vm.Controller.StateChanged -= OnRunStateChanged;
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
        w.Topmost = !vm.Controller.AnyRunning;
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

    private void OnRunStateChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(OnRunStateChanged); return; }
        Topmost = !_vm.Controller.AnyRunning;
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
        RedrawChangedRows();
    }

    /// <summary>What a step row shows, to tell which rows need redrawing.</summary>
    private readonly record struct RowLook(string Text, int BoxPart, string Fold, int? DelayMs, int Depth, bool Hidden)
    {
        public static RowLook Of(MacroStep s) => new(s.RowText, s.BoxPart, s.FoldGlyph, s.DelayMs, s.Depth, s.Hidden);
        /// <summary>Same row content (hidden or not does not count).</summary>
        public bool SameContent(RowLook o) => Text == o.Text && BoxPart == o.BoxPart && Fold == o.Fold && DelayMs == o.DelayMs;
    }

    private readonly Dictionary<MacroStep, RowLook> _rowLooks = new(ReferenceEqualityComparer.Instance);
    private List<MacroStep> _rowOrder = new();

    /// <summary>
    /// Redraw only the step rows whose text, box part or time changed. Redrawing every row after each edit
    /// rebuilt every IF box too, which made the editor lag on long macros. When steps were added, removed,
    /// moved or nested differently, everything is redrawn as before (row numbers). Folding an IF box only
    /// shows or hides the rows inside it.
    /// </summary>
    private void RedrawChangedRows()
    {
        var steps = _vm.Steps.ToList();
        bool sameRows = steps.Count == _rowOrder.Count && steps.Zip(_rowOrder).All(p => ReferenceEquals(p.First, p.Second));
        var looks = new Dictionary<MacroStep, RowLook>(ReferenceEqualityComparer.Instance);
        foreach (var s in steps) looks[s] = RowLook.Of(s);
        if (!sameRows || steps.Any(s => !_rowLooks.TryGetValue(s, out var old) || old.Depth != looks[s].Depth))
        {
            StepList.Items.Refresh();
        }
        else
        {
            foreach (var s in steps)
            {
                RowLook old = _rowLooks[s], now = looks[s];
                if (old == now) continue;
                if (StepList.ItemContainerGenerator.ContainerFromItem(s) is not ListBoxItem row) continue;
                // A fold: the row style's Hidden trigger does not see the change, so set it on the row itself.
                if (old.Hidden != now.Hidden) row.Visibility = now.Hidden ? Visibility.Collapsed : Visibility.Visible;
                if (old.SameContent(now)) continue;
                // Setting the same content again does nothing, so clear it first: this rebuilds just this row.
                row.Content = null;
                row.Content = s;
            }
        }
        _rowOrder = steps;
        _rowLooks.Clear();
        foreach (var kv in looks) _rowLooks[kv.Key] = kv.Value;
    }

    /// <summary>Enter in a row's time box applies the new time.</summary>
    private void StepList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+Up / Ctrl+Down move the selected step (the list would otherwise use them to move the focus).
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Up or Key.Down && e.OriginalSource is not TextBox)
        {
            var cmd = e.Key == Key.Up ? _vm.MoveStepUpCommand : _vm.MoveStepDownCommand;
            if (cmd.CanExecute(null)) cmd.Execute(null);
            if (StepList.SelectedItem is { } item)
            {
                StepList.ScrollIntoView(item);
                (StepList.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
            }
            e.Handled = true;
            return;
        }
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
        // Typing in an IF box (its name, a spot, a time) selects that IF.
        else if (e.NewFocus is FrameworkElement { DataContext: ViewModels.RuleViewModel { Step: { } f } }) _vm.SelectedStep = f;
        else if (e.NewFocus is FrameworkElement { DataContext: ViewModels.CheckViewModel { Owner.Step: { } g } }) _vm.SelectedStep = g;
        else if (e.NewFocus is FrameworkElement { DataContext: ViewModels.RuleViewModel { Parent.Step: { } h } }) _vm.SelectedStep = h;
        else if (e.NewFocus is FrameworkElement { DataContext: ViewModels.CheckViewModel { Owner.Parent.Step: { } k } }) _vm.SelectedStep = k;
    }

    /// <summary>Clicking a row scrolls the step editor into view so its fields are easy to find.</summary>
    private void StepList_Clicked(object sender, MouseButtonEventArgs e)
    {
        if (StepList.SelectedItem is not null and not IfStep && e.OriginalSource is not TextBox)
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
            var cur = System.Windows.Forms.Cursor.Position;
            var sink = new Input.InputSender();
            int rgb = sink.GetPixel(cur.X, cur.Y);
            var p = ToMacro(cur);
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

    /// <summary>Live "Right now" lines on each open IF, so you can see if it would start.</summary>
    /// <remarks>
    /// Reading the screen (GetDC + GetPixel / BitBlt) is slow with desktop composition, often several ms per
    /// read. Done on the UI thread every tick it made the whole editor lag. So the UI only shows the last values
    /// read, and a background task reads the same spots again for the next tick. A spot seen for the first time
    /// is read at once, so a new check never shows a wrong value.
    /// </remarks>
    private void ShowWatchedColor()
    {
        if (!TabSteps.IsVisible || WindowState == WindowState.Minimized) return;
        var scale = MainViewModel.ScreenScaleOf(_vm.SelectedMacro);
        var pixelKeys = new HashSet<(int X, int Y)>();
        var areaKeys = new HashSet<(int X, int Y, int W, int H)>();
        int Read(int x, int y)
        {
            var s = scale.Apply(x, y);
            var k = (s.X, s.Y);
            pixelKeys.Add(k);
            lock (_pixelCache)
                if (_pixelCache.TryGetValue(k, out var v)) return v;
            int rgb = _pixels.GetPixel(s.X, s.Y);
            lock (_pixelCache) _pixelCache[k] = rgb;
            return rgb;
        }
        (int[]?, int, int) Grab(int x, int y, int w, int h)
        {
            var p = scale.Apply(x, y);
            var s = scale.Apply(w, h);
            int sw = Math.Max(1, s.X), sh = Math.Max(1, s.Y);
            var k = (p.X, p.Y, sw, sh);
            areaKeys.Add(k);
            lock (_areaCache)
                if (_areaCache.TryGetValue(k, out var v)) return (v, sw, sh);
            var px = _pixels.Capture(p.X, p.Y, sw, sh);
            lock (_areaCache) _areaCache[k] = px;
            return (px, sw, sh);
        }
        // Every open IF box in the step list shows live whether its checks hold.
        foreach (var f in _vm.Steps.OfType<IfStep>())
            if (!f.Hidden && !f.Rule.Collapsed) _vm.IfVm(f).ShowNow(Read, Grab);

        if (_reading || (pixelKeys.Count == 0 && areaKeys.Count == 0)) return;
        _reading = true;
        Task.Run(() =>
        {
            try
            {
                var pixels = pixelKeys.ToDictionary(k => k, k => _bgPixels.GetPixel(k.X, k.Y));
                var areas = areaKeys.ToDictionary(k => k, k => _bgPixels.Capture(k.X, k.Y, k.W, k.H));
                // Spots no longer watched drop out of the caches.
                lock (_pixelCache) { _pixelCache.Clear(); foreach (var kv in pixels) _pixelCache[kv.Key] = kv.Value; }
                lock (_areaCache) { _areaCache.Clear(); foreach (var kv in areas) _areaCache[kv.Key] = kv.Value; }
            }
            catch { /* a failed read keeps the old values */ }
            finally { _reading = false; }
        });
    }

    private readonly Input.InputSender _bgPixels = new();
    private readonly Dictionary<(int X, int Y), int> _pixelCache = new();
    private readonly Dictionary<(int X, int Y, int W, int H), int[]?> _areaCache = new();
    private volatile bool _reading;

    /// <summary>The ▾ / ▸ arrow on an IF row folds or opens its block.</summary>
    private void Fold_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: IfStep f }) _vm.ToggleFold(f);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ area checks

    /// <summary>
    /// Hide the editor, let the user drag a box over the screen, then remember what is inside it.
    /// <paramref name="done"/> gets the box's top-left corner (macro coordinates) and the remembered area.
    /// </summary>
    private void SelectArea(Action<int, int, AreaSpec> done, Action? cancelled = null)
    {
        var before = WindowState;
        WindowState = WindowState.Minimized;
        AreaSelectWindow.Pick("Drag a box around the area to watch · Esc to cancel", rect =>
        {
            if (rect is not { } r) { WindowState = before; Activate(); cancelled?.Invoke(); return; }
            // Give the selection window a moment to disappear before reading the screen.
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                var px = _pixels.Capture(r.X, r.Y, r.Width, r.Height);
                WindowState = before;
                Activate();
                if (px is null) { _vm.Controller.Flash("Could not read that area", danger: true); cancelled?.Invoke(); return; }
                var scale = MainViewModel.ScreenScaleOf(_vm.SelectedMacro);
                var pos = scale.Invert(r.X, r.Y);
                var size = scale.Invert(r.Width, r.Height);
                var area = AreaSpec.From(px, r.Width, r.Height, size.X, size.Y);
                done(pos.X, pos.Y, area);
                _vm.Controller.Flash($"Area {area.W}×{area.H} @ {pos.X},{pos.Y} saved");
            };
            t.Start();
        });
    }

    private void PickArea_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ViewModels.CheckViewModel c }) return;
        SelectArea((x, y, area) => c.SetArea(x, y, area));
    }

    /// <summary>"Until a new picture shows" was just picked in a Repeat drop-down: drag a box over that picture.</summary>
    private void Until_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ViewModels.RuleViewModel r }) return;
        // Wait for the drop-down to close (and the choice to be stored) before the editor hides.
        Dispatcher.BeginInvoke(() =>
        {
            if (r.UntilCheckVm is not { } c || !r.UntilIsNew) return;
            r.UntilIsNew = false;
            SelectArea((x, y, area) => c.SetArea(x, y, area), () => r.UntilRuleId = null);
        }, DispatcherPriority.Background);
    }

    private void AddAreaCheck_Click(object sender, RoutedEventArgs e)
    {
        if (RuleOf(sender) is not { } r) return;
        SelectArea((x, y, area) => r.AddAreaCheck(x, y, area));
    }

    /// <summary>A spot on this screen in the macro's own coordinates (it may have been made on another screen size).</summary>
    private (int X, int Y) ToMacro(System.Drawing.Point p) => MainViewModel.ScreenScaleOf(_vm.SelectedMacro).Invert(p.X, p.Y);

    // ------------------------------------------------------------------ variables

    /// <summary>The Steps / Settings tabs under the title bar.</summary>
    private void EditTab_Checked(object sender, RoutedEventArgs e)
    {
        if (TabSteps is null || TabSettings is null) return; // still loading
        TabSteps.Visibility = TabStepsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TabSettings.Visibility = TabSettingsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private static ViewModels.RuleViewModel? RuleOf(object sender) =>
        sender is FrameworkElement { DataContext: ViewModels.RuleViewModel r } ? r : null;

    /// <summary>A ⋯ button opens its menu under it.</summary>
    private void RuleMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } b) return;
        menu.PlacementTarget = b;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.DataContext = b.DataContext;
        menu.IsOpen = true;
    }

    private void PickCheck_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ViewModels.CheckViewModel c }) return;
        AfterThreeSeconds("Hold the mouse over the spot while the color shows · 3 s", p =>
        {
            var q = ToMacro(p);
            c.PickSpot(q.X, q.Y, _pixels.GetPixel(p.X, p.Y));
            _vm.Controller.Flash($"Check: {c.Color} @ {q.X},{q.Y}");
        });
    }

    private void AddCheck_Click(object sender, RoutedEventArgs e)
    {
        if (RuleOf(sender) is not { } r) return;
        AfterThreeSeconds("Hold the mouse over the spot for the new check · 3 s", p =>
        {
            var q = ToMacro(p);
            r.AddCheck(q.X, q.Y, _pixels.GetPixel(p.X, p.Y));
            _vm.Controller.Flash($"Added check: {q.X},{q.Y}");
        });
    }

    /// <summary>"+ THEN IF": after the card's steps, wait for another spot (picked like a check), then do more steps.</summary>
    private void AddStage_Click(object sender, RoutedEventArgs e)
    {
        if (RuleOf(sender) is not { } r) return;
        AfterThreeSeconds("Hold the mouse over the spot to wait for · 3 s", p =>
        {
            var q = ToMacro(p);
            r.AddStage(q.X, q.Y, _pixels.GetPixel(p.X, p.Y));
            _vm.Controller.Flash($"THEN IF: {q.X},{q.Y} · switch it to an area with ▭");
        });
    }

    private void RemoveStage_Click(object sender, RoutedEventArgs e)
    {
        if (RuleOf(sender) is { Parent: { } parent } stage) parent.RemoveStage(stage);
    }

    private void RemoveCheck_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ViewModels.CheckViewModel c }) return;
        c.Owner.RemoveCheck(c);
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

    // ------------------------------------------------------------------ recording into this macro

    private bool _recordArmed;

    /// <summary>
    /// Record keys and clicks and put them after the selected step. The editor gets out of the way and
    /// recording starts after 3 seconds (Shift-click: at once), so switching to the other window is not recorded.
    /// </summary>
    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedMacro is not { } macro) return;
        RecordThen(macro.Name, steps =>
        {
            int n = ReferenceEquals(_vm.SelectedMacro, macro) ? _vm.InsertSteps(steps) : 0;
            _vm.Controller.Flash(n == 0 ? "Nothing recorded" : $"✓ Added {n} recorded steps");
            if (n > 0 && _vm.SelectedStep is { } last) StepList.ScrollIntoView(last);
        });
    }

    /// <summary>
    /// ● REC under a DO THIS script (of an IF box or a THEN IF): record keys and clicks and write them as script
    /// lines at the end, so the script does not have to be typed.
    /// </summary>
    private void RecordScript_Click(object sender, RoutedEventArgs e)
    {
        if (RuleOf(sender) is not { } r || _vm.SelectedMacro is not { } macro) return;
        RecordThen((r.Rule.Name.Length > 0 ? r.Rule.Name : "IF") + " · DO THIS", steps =>
        {
            if (!ReferenceEquals(_vm.SelectedMacro, macro) || steps.Count == 0) { _vm.Controller.Flash("Nothing recorded"); return; }
            // Recorded in this screen's pixels; scripts use the macro's own coordinates.
            MainViewModel.ScreenScaleOf(macro).InvertSteps(steps);
            var lines = Core.Models.StepScript.Format(steps, id => _vm.Config.FindMacro(id)?.Name).TrimEnd();
            if (lines.Length == 0) { _vm.Controller.Flash("Nothing recorded"); return; }
            r.AppendLine(lines);
            _vm.Controller.Flash($"✓ Added {lines.Split('\n').Length} recorded lines");
        });
    }

    /// <summary>
    /// Record keys and clicks, then hand them to <paramref name="done"/>. The editor gets out of the way and
    /// recording starts after 3 seconds (Shift-click: at once), so switching to the other window is not recorded.
    /// </summary>
    private void RecordThen(string label, Action<List<MacroStep>> done)
    {
        if (_recordArmed) return;
        if (_vm.Controller.IsSuspended) { _vm.Controller.Flash("Hooks are paused · turn them on to record", danger: true); return; }
        _recordArmed = true;
        string name = label;
        WindowState = WindowState.Minimized;

        void Begin()
        {
            bool started = _vm.Controller.StartRecordingInto(name, steps =>
            {
                _recordArmed = false;
                WindowState = WindowState.Normal;
                Activate();
                done(steps);
            });
            if (!started)
            {
                _recordArmed = false;
                WindowState = WindowState.Normal;
                _vm.Controller.Flash("Already recording", danger: true);
            }
        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) { Begin(); return; }
        int left = 3;
        _vm.Controller.Flash($"Recording starts in {left} s · switch to your window");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            if (--left > 0) { _vm.Controller.Flash($"Recording starts in {left} s"); return; }
            timer.Stop();
            Begin();
        };
        timer.Start();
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
            var p = ToMacro(System.Windows.Forms.Cursor.Position);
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
