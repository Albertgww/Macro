using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace MacroPop.Overlay;

/// <summary>
/// Click-through badge at the top of the screen while a recording runs, e.g.
/// "● REC → EMAIL SIGNATURE (REPLACES ITS STEPS)". Stays until <see cref="HideBadge"/>.
/// </summary>
public sealed class RecordingBadge : Window
{
    private readonly TextBlock _dot;
    private readonly TextBlock _text;
    private readonly TextBlock _sub;
    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(500) };

    public RecordingBadge()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        SetResourceReference(FontFamilyProperty, "Font.Mono");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Aliased);
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;

        _dot = new TextBlock { Text = "●", FontSize = 13, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        _dot.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger");
        _text = new TextBlock { FontWeight = FontWeights.Bold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        _text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
        _sub = new TextBlock { FontSize = 13, Margin = new Thickness(21, 3, 0, 0) };
        _sub.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Dim");

        var line = new StackPanel { Orientation = Orientation.Horizontal, Children = { _dot, _text } };
        var stack = new StackPanel { Children = { line, _sub } };
        stack.SetResourceReference(TextElement.FontFamilyProperty, "Font.Mono");
        var border = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(12, 7, 14, 8), Child = stack };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Popup");
        border.SetResourceReference(Border.BorderBrushProperty, "Brush.Danger");
        Content = border;

        _blink.Tick += (_, _) => _dot.Opacity = _dot.Opacity > 0.5 ? 0.15 : 1;
        SourceInitialized += (_, _) => OverlayNative.MakeOverlay(this, clickThrough: true);
    }

    public void ShowFor(string title, string detail)
    {
        _text.Text = title.ToUpperInvariant();
        _sub.Text = detail.ToUpperInvariant();
        Opacity = 1;
        if (!IsVisible) Show();
        UpdateLayout();

        var (cx, cy) = OverlayNative.Cursor();
        var (work, scale) = OverlayNative.MonitorAt(cx, cy);
        int w = (int)Math.Ceiling(ActualWidth * scale);
        int x = work.Left + Math.Max(0, (work.Right - work.Left - w) / 2);
        OverlayNative.MoveTo(this, x, work.Top + (int)(14 * scale));
        _dot.Opacity = 1;
        _blink.Start();
    }

    public void HideBadge()
    {
        _blink.Stop();
        if (IsVisible) Hide();
    }
}
