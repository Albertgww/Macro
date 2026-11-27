using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MacroPop.App.ViewModels;
using MacroPop.Core.Models;
using Microsoft.Win32;

namespace MacroPop.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _refreshTimer;
    private bool _refreshing;
    private Point _dragStart;
    private Macro? _dragItem;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        _refreshTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, (_, _) => RefreshNow(), Dispatcher);
        _refreshTimer.Stop();

        // Any edit anywhere in the window: save (debounced) and refresh derived texts once typing settles.
        AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) => OnEdited(e.OriginalSource)));
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) => OnEdited(e.OriginalSource)));
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, e) => OnEdited(e.OriginalSource)));
        AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, e) => OnEdited(e.OriginalSource)));
        AddHandler(RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>((_, e) => OnEdited(e.OriginalSource)));
        AddHandler(LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => { if (e.OriginalSource is TextBox) OnEdited(e.OriginalSource); }));

        Viewport.SizeChanged += (_, _) => ApplyTextSize();
        Loaded += (_, _) => ApplyTextSize();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.TextSize)) ApplyTextSize(); };
        vm.FolderSettingsRequested += (folder, isNew) => FolderSettingsWindow.ShowFor(folder, vm, isNew, this);
        SetUpFolding();
    }

    // ------------------------------------------------------------------ foldable sections

    /// <summary>
    /// Every card marked Tag="Fold" folds like a folder: click its header row (the first child) to hide or show
    /// the rest. A ▾ / ▸ arrow is added on the right. Folded titles are saved in the settings.
    /// </summary>
    private void SetUpFolding()
    {
        foreach (var card in FindFoldCards(this))
        {
            if (card.Child is not Panel root || root.Children.Count < 2) continue;
            var header = root.Children[0];
            var title = FindHeadText(header) ?? "";
            var dock = DockPanel.GetDock(header);
            root.Children.RemoveAt(0);

            var arrow = new TextBlock { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            arrow.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
            DockPanel.SetDock(arrow, Dock.Right);
            var row = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Open / close" };
            row.Children.Add(arrow);
            row.Children.Add(header);
            DockPanel.SetDock(row, dock);
            root.Children.Insert(0, row);

            void Show(bool folded)
            {
                arrow.Text = folded ? "▸" : "▾";
                for (int i = 1; i < root.Children.Count; i++)
                    root.Children[i].Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
            }
            Show(_vm.IsFolded(title));
            row.MouseLeftButtonDown += (_, e) =>
            {
                // buttons in the header (RESET ALL) keep working
                for (var d = e.OriginalSource as DependencyObject; d is not null && !ReferenceEquals(d, row); d = VisualTreeHelper.GetParent(d))
                    if (d is ButtonBase) return;
                bool folded = !_vm.IsFolded(title);
                _vm.SetFolded(title, folded);
                Show(folded);
                e.Handled = true;
            };
        }
    }

    private static IEnumerable<Border> FindFoldCards(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is Border { Tag: "Fold" } b) yield return b;
            foreach (var inner in FindFoldCards(child)) yield return inner;
        }
    }

    /// <summary>The section title: the first TextBlock in the header that is not the icon.</summary>
    private string? FindHeadText(object header)
    {
        var headStyle = (Style)FindResource("HeadText");
        if (header is TextBlock t && ReferenceEquals(t.Style, headStyle)) return t.Text;
        if (header is DependencyObject d)
            foreach (var child in LogicalTreeHelper.GetChildren(d))
                if (FindHeadText(child) is { } text) return text;
        return null;
    }

    // ------------------------------------------------------------------ window chrome + text size

    /// <summary>
    /// The window has one fixed size. TEXT SIZE (General page) scales the pages: the content is laid out in a
    /// smaller box and scaled up to fill the same area, so text gets bigger and the pages scroll more.
    /// "auto" is 100%.
    /// </summary>
    private void ApplyTextSize()
    {
        double w = Viewport.ActualWidth, h = Viewport.ActualHeight;
        if (w <= 0 || h <= 0) return;
        double scale = Core.Layout.TextFit.ParseFixed(_vm.TextSize) ?? 1.0;
        bool plain = Math.Abs(scale - 1) < 0.005;
        ScaleRoot.Width = w / scale;
        ScaleRoot.Height = h / scale;
        ScaleRoot.LayoutTransform = plain ? Transform.Identity : new ScaleTransform(scale, scale);
        // Pixel-snapped "Display" text smears when scaled; use ideal text layout then.
        TextOptions.SetTextFormattingMode(ScaleRoot, plain ? TextFormattingMode.Display : TextFormattingMode.Ideal);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Set when the app is really exiting (tray → Exit), so closing isn't turned into hide-to-tray.</summary>
    public bool AllowClose { get; set; }

    private void OnEdited(object source)
    {
        if (_refreshing || !IsLoaded) return;
        // Navigation and list selection are not edits.
        if (ReferenceEquals(source, NavList) || ReferenceEquals(source, MacroList) || ReferenceEquals(source, SearchBox))
            return;
        if (source is ListBox) return;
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
        RefreshNow();
        _vm.Controller.SaveNow();
        if (!AllowClose && _vm.Settings.General.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    // ------------------------------------------------------------------ navigation

    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is not ListBoxItem { Tag: string tag } || PageMacros is null) return;
        PageTitle.Text = tag + "/(";
        PageMacros.Visibility = tag == "MACROS" ? Visibility.Visible : Visibility.Collapsed;
        PagePopup.Visibility = tag == "POP-UP" ? Visibility.Visible : Visibility.Collapsed;
        PageTriggers.Visibility = tag == "TRIGGERS" ? Visibility.Visible : Visibility.Collapsed;
        PageGeneral.Visibility = tag == "GENERAL" ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowPage(string tag)
    {
        foreach (ListBoxItem item in NavList.Items)
            if ((string)item.Tag == tag) { NavList.SelectedItem = item; break; }
    }

    // ------------------------------------------------------------------ macro list: pin + drag-to-reorder

    private void Pin_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Macro m)
        {
            _vm.TogglePinCommand.Execute(m);
            e.Handled = true;
        }
    }

    /// <summary>⇪ on a library row: share it as a file or as text (a folder brings all of its macros).</summary>
    private void Share_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: var row } btn) return;
        var file = new MenuItem { Header = "Save as file to send…" };
        file.Click += (_, _) => _vm.ShareToFile(row);
        var text = new MenuItem { Header = "Copy as text" };
        text.Click += (_, _) => _vm.ShareAsText(row);
        btn.ContextMenu = new ContextMenu { Items = { file, text }, PlacementTarget = btn, Placement = PlacementMode.Bottom };
        btn.ContextMenu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>Drop shared .json files anywhere on the window to add them.</summary>
    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var f in files.Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            _vm.ImportFile(f);
        e.Handled = true;
    }

    /// <summary>▸ / ▾ on a folder row: open or close the folder.</summary>
    private void FolderToggle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ViewModels.FolderRow f)
        {
            _vm.ToggleFolderCommand.Execute(f);
            e.Handled = true;
        }
    }

    private void MacroList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(MacroList);
        _dragItem = ItemUnder(e.OriginalSource as DependencyObject) as Macro; // only macros can be dragged
    }

    private void MacroList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragItem is null) return;
        var d = e.GetPosition(MacroList) - _dragStart;
        if (Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        var item = _dragItem;
        _dragItem = null;
        DragDrop.DoDragDrop(MacroList, item, DragDropEffects.Move);
    }

    private void MacroList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(Macro)) is not Macro source) return;
        var target = ItemUnder(e.OriginalSource as DependencyObject);
        if (target is not null) _vm.MoveMacro(source, target);
    }

    /// <summary>The library row (a Macro or a FolderRow) under a mouse event's source.</summary>
    private static object? ItemUnder(DependencyObject? d)
    {
        while (d is not null and not ListBoxItem) d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
        return (d as ListBoxItem)?.DataContext;
    }

    /// <summary>Double-click a library row: open it in the editor window (not when the click was on a button or the pin).</summary>
    private void MacroList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is not null and not ListBoxItem; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase || (d is TextBlock { Cursor: not null } t && t.Cursor == Cursors.Hand)) return;
        switch (ItemUnder(e.OriginalSource as DependencyObject))
        {
            case Macro m: _vm.Edit(m); break;
            case ViewModels.FolderRow f: _vm.ToggleFolderCommand.Execute(f); break;
        }
    }

    /// <summary>Color swatch on the General page: the Windows color picker, starting at the current color.</summary>
    private void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ColorSlotViewModel slot) return;
        Core.Models.ThemeColors.TryParse(slot.Hex, out var r, out var g, out var b);
        using var dlg = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = System.Drawing.Color.FromArgb(r, g, b),
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        slot.Set($"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}");
        slot.Refresh();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Ctrl+F: jump to the macro search box.
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not Controls.HotkeyBox)
        {
            ShowPage("MACROS");
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }
}
