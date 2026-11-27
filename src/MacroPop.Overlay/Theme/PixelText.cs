using System.Windows;
using System.Windows.Media;

namespace MacroPop.Overlay.Theme;

/// <summary>Renders text with <see cref="PixelFont"/> as crisp square pixels, e.g. "MACROS/(".</summary>
public sealed class PixelText : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(PixelText),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PixelSizeProperty = DependencyProperty.Register(
        nameof(PixelSize), typeof(double), typeof(PixelText),
        new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(PixelText),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public PixelText()
    {
        SnapsToDevicePixels = true;
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double PixelSize { get => (double)GetValue(PixelSizeProperty); set => SetValue(PixelSizeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        int n = Text?.Length ?? 0;
        if (n == 0) return new Size(0, PixelFont.Height * PixelSize);
        return new Size((n * (PixelFont.Width + 1) - 1) * PixelSize, PixelFont.Height * PixelSize);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var text = Text ?? "";
        double px = PixelSize;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            for (int i = 0; i < text.Length; i++)
            {
                var glyph = PixelFont.Get(text[i]);
                if (glyph is null) continue;
                double ox = i * (PixelFont.Width + 1) * px;
                for (int row = 0; row < PixelFont.Height; row++)
                for (int col = 0; col < PixelFont.Width; col++)
                {
                    if (glyph[row][col] != '#') continue;
                    double x = ox + col * px, y = row * px;
                    g.BeginFigure(new Point(x, y), true, true);
                    g.LineTo(new Point(x + px, y), false, false);
                    g.LineTo(new Point(x + px, y + px), false, false);
                    g.LineTo(new Point(x, y + px), false, false);
                }
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(Foreground, null, geometry);
    }
}
