using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacroPop.Overlay;

/// <summary>Shows a macro icon: an image file (png/jpg/ico/bmp/gif) if the text is a path, else the text/emoji itself.</summary>
public sealed class IconView : ContentControl
{
    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".ico", ".bmp", ".gif" };

    /// <summary>Folder that relative icon paths resolve against (set at startup to %AppData%\MacroPop\icons).</summary>
    public static string? IconDirectory { get; set; }

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(IconView), new PropertyMetadata("", (d, _) => ((IconView)d).Rebuild()));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(IconView), new PropertyMetadata(14.0, (d, _) => ((IconView)d).Rebuild()));

    public string Icon { get => (string)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    public IconView()
    {
        Focusable = false;
        IsTabStop = false;
        Rebuild();
    }

    private void Rebuild()
    {
        var icon = Icon ?? "";
        var image = TryLoadImage(icon);
        if (image is not null)
        {
            Content = new Image { Source = image, Width = Size, Height = Size, Stretch = Stretch.Uniform };
            return;
        }
        var tb = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(icon) ? "▶" : icon,
            FontSize = Size,
            FontFamily = new FontFamily("Segoe UI Symbol, Segoe UI Emoji, Cascadia Mono"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Icon");
        Content = tb;
    }

    private static ImageSource? TryLoadImage(string icon)
    {
        if (icon.Length < 5 || !ImageExtensions.Any(e => icon.EndsWith(e, StringComparison.OrdinalIgnoreCase))) return null;
        try
        {
            var path = Path.IsPathRooted(icon) || IconDirectory is null ? icon : Path.Combine(IconDirectory, icon);
            if (!File.Exists(path)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad; // don't lock the file
            bmp.UriSource = new Uri(Path.GetFullPath(path));
            bmp.DecodePixelWidth = 64;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
