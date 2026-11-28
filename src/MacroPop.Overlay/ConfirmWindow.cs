using System.Windows.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using MacroPop.Core.Menu;

namespace MacroPop.Overlay;

/// <summary>
/// Small themed "are you sure?" box used before anything is deleted. Cancel has the keyboard focus, so Enter or Esc
/// never deletes by accident; only clicking the red button (or pressing its shortcut, D) confirms.
/// </summary>
public sealed class ConfirmWindow : Window
{
    private bool _confirmed;
    private bool _wasActive;
    private bool _closing;
    private readonly Button _cancel;

    private ConfirmWindow(string title, string message, string confirmText)
    {
        Title = "Macro";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Topmost = true;
        SetResourceReference(FontFamilyProperty, "Font.Mono");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Aliased);
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "Brush.Popup");
        SetResourceReference(BorderBrushProperty, "Brush.Danger");
        SetResourceReference(TextElement.FontFamilyProperty, "Font.Mono");

        var icon = new TextBlock { Text = "✕", FontSize = 13, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger");
        var head = new TextBlock { Text = title.ToUpperInvariant(), FontSize = 13, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
                                   TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
        head.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
        var body = new TextBlock { Text = message, FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 360, Margin = new Thickness(0, 10, 0, 14), LineHeight = 17 };
        body.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Dim");

        _cancel = new Button { Content = "CANCEL", IsCancel = true };
        _cancel.SetResourceReference(StyleProperty, "Btn.Dim");
        _cancel.Click += (_, _) => Close();
        var ok = new Button { Content = confirmText.ToUpperInvariant(), ToolTip = "Shortcut: D" };
        ok.SetResourceReference(StyleProperty, "Btn.Danger");
        ok.Click += (_, _) => { _confirmed = true; Close(); };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _cancel, ok } };
        Content = new StackPanel
        {
            Margin = new Thickness(18, 14, 14, 12),
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, head } }, body, buttons },
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.D) { _confirmed = true; e.Handled = true; Close(); }
        };
        Activated += (_, _) => _wasActive = true;
        // Closing deactivates the window too; don't call Close() again then (WPF throws).
        Closing += (_, _) => _closing = true;
        // Clicking somewhere else counts as "no".
        Deactivated += (_, _) => { if (_wasActive && IsVisible && !_closing) Close(); };
        Loaded += (_, _) => { Activate(); _cancel.Focus(); };
    }

    /// <summary>
    /// Ask before deleting. Shown centered on <paramref name="owner"/> when it is visible, otherwise at the cursor
    /// (e.g. when asked from the pop-up while the main window is in the tray). Returns true only on an explicit yes.
    /// </summary>
    public static bool Ask(string title, string message, string confirmText = "Delete", Window? owner = null)
    {
        var w = new ConfirmWindow(title, message, confirmText);
        if (owner is { IsVisible: true } && owner.WindowState != WindowState.Minimized)
        {
            w.Owner = owner;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Loaded += (_, _) =>
            {
                var (cx, cy) = OverlayNative.Cursor();
                var (work, scale) = OverlayNative.MonitorAt(cx, cy);
                var (x, y) = PopupPlacement.AtCursor(cx, cy, (int)(w.ActualWidth * scale), (int)(w.ActualHeight * scale), work);
                OverlayNative.MoveTo(w, x, y);
            };
        }
        w.ShowDialog();
        return w._confirmed;
    }
}
