using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MacroPop.Overlay;

/// <summary>Small click-through confirmation toast shown next to the cursor when a macro fires.</summary>
public sealed class FlashWindow : Window
{
    private readonly TextBlock _text;
    private readonly Border _border;

    public FlashWindow()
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

        _text = new TextBlock { FontWeight = FontWeights.Bold, FontSize = 13 };
        _text.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Mono");
        _border = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10, 6), Child = _text };
        _border.SetResourceReference(Border.BackgroundProperty, "Brush.Popup");
        Content = _border;
        SourceInitialized += (_, _) => OverlayNative.MakeOverlay(this, clickThrough: true);
    }

    public void Flash(string message, bool danger = false)
    {
        _text.Text = message.ToUpperInvariant();
        var key = danger ? "Brush.Danger" : "Brush.Accent";
        _text.SetResourceReference(TextBlock.ForegroundProperty, key);
        _border.SetResourceReference(Border.BorderBrushProperty, key);

        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        if (!IsVisible) Show();
        UpdateLayout();

        var (cx, cy) = OverlayNative.Cursor();
        var (work, scale) = OverlayNative.MonitorAt(cx, cy);
        int w = (int)(ActualWidth * scale), h = (int)(ActualHeight * scale);
        var (x, y) = Core.Menu.PopupPlacement.AtCursor(cx, cy, w, h, work, offset: 18);
        OverlayNative.MoveTo(this, x, y);

        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(60))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(650))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(900))));
        anim.Completed += (_, _) => { if (Opacity == 0) Hide(); };
        BeginAnimation(OpacityProperty, anim);
    }
}
