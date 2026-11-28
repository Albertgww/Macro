using System.IO;
using System.Windows;
using System.Windows.Media;
using MacroPop.Core.Models;

namespace MacroPop.Overlay.Theme;

/// <summary>
/// Swaps the color dictionary at runtime and lays the user's custom colors on top of it.
/// All styles use DynamicResource, so every window (main, editor, pop-up, toasts) follows.
/// </summary>
public static class ThemeManager
{
    private const string Base = "pack://application:,,,/MacroPop.Overlay;component/Theme/";

    public static string Current { get; private set; } = "dark";

    /// <summary>Call once at startup: loads colors + control styles into the application resources.</summary>
    public static void Initialize(Application app, GeneralSettings settings)
    {
        app.Resources.MergedDictionaries.Clear();
        app.Resources.MergedDictionaries.Add(Build(settings));
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Base + "Controls.xaml") });
        Current = Normalize(settings.Theme);
    }

    /// <summary>Folder that background pictures are read from (set once at startup).</summary>
    public static string BackgroundDirectory { get; set; } = "";

    /// <summary>The last picture read (file + change time → image), so recoloring doesn't re-read it.</summary>
    private static (string Key, ImageSource Image)? _picture;

    /// <summary>
    /// Apply the theme ("dark" / "light"), the custom colors (slot → "#RRGGBB") and the background picture
    /// of <paramref name="settings"/> to every window.
    /// </summary>
    public static void Apply(GeneralSettings settings)
    {
        var app = Application.Current;
        if (app is null) return;
        if (app.Resources.MergedDictionaries.Count == 0) { Initialize(app, settings); return; }
        app.Resources.MergedDictionaries[0] = Build(settings);
        Current = Normalize(settings.Theme);
    }

    /// <summary>The theme's own color for a slot, before custom colors ("#RRGGBB").</summary>
    public static string DefaultHex(string theme, string slot)
    {
        var d = Load(theme);
        return d["Brush." + slot] is SolidColorBrush b ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : "#000000";
    }

    private static ResourceDictionary Build(GeneralSettings settings)
    {
        var d = Load(settings.Theme);
        foreach (var (slot, value) in settings.Colors)
                if (ThemeColors.IsSlot(slot) && ThemeColors.TryParse(value, out var r, out var g, out var b))
                    d["Brush." + slot] = Frozen(Color.FromRgb(r, g, b));

        var bg = ((SolidColorBrush)d["Brush.Bg"]).Color;
        var line = ((SolidColorBrush)d["Brush.GridLine"]).Color;
        d["Color.Bg"] = bg;
        d["Color.Accent"] = ((SolidColorBrush)d["Brush.Accent"]).Color;
        // Section header bars: the panel color tinted with the accent, so they stand out in any color scheme.
        var panel = ((SolidColorBrush)d["Brush.Panel"]).Color;
        var accent = ((SolidColorBrush)d["Brush.Accent"]).Color;
        d["Brush.SectionHead"] = Frozen(Mix(panel, accent, 0.16));
        d["Brush.SubHead"] = Frozen(Mix(panel, accent, 0.08));
        var picture = PictureBrush(settings, bg);
        d["Brush.Grid"] = picture ?? GridBrush(bg, line);
        // Soft backdrop for text that sits right on the window background (page title), only over a picture.
        d["Brush.Scrim"] = picture is null ? Brushes.Transparent : Frozen(Color.FromArgb(200, bg.R, bg.G, bg.B));
        return d;
    }

    /// <summary>Width / height of the main window; the editor and folder settings have the same size.</summary>
    private const double WindowAspect = 460.0 / 740.0;

    /// <summary>
    /// The background picture, fitted like a Stream Deck key image: it always fills the whole window (no empty bars),
    /// keeps its shape, and the size and position settings pick which part shows (see <see cref="Core.Layout.BackgroundFit"/>).
    /// The window background color is laid over it at the dim setting so text stays readable. No grid lines.
    /// Null when there is no picture or it can't be read.
    /// </summary>
    private static Brush? PictureBrush(GeneralSettings settings, Color bg)
    {
        string? file = settings.BackgroundImage;
        double dim = settings.BackgroundDim;
        if (string.IsNullOrWhiteSpace(file) || BackgroundDirectory.Length == 0) return null;
        var path = Path.Combine(BackgroundDirectory, Path.GetFileName(file));
        if (!File.Exists(path)) return null;
        try
        {
            var key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
            if (_picture?.Key != key)
            {
                var load = new System.Windows.Media.Imaging.BitmapImage();
                load.BeginInit();
                load.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // don't keep the file locked
                load.UriSource = new Uri(path);
                load.DecodePixelWidth = 1600; // plenty for a 460 px window, keeps memory low
                load.EndInit();
                load.Freeze();
                _picture = (key, load);
            }
            var img = _picture.Value.Image;

            var area = new Rect(0, 0, img.Width, img.Height);
            var group = new DrawingGroup();
            group.Children.Add(new ImageDrawing(img, area));
            if (dim > 0)
                group.Children.Add(new GeometryDrawing(Frozen(Color.FromArgb((byte)(Math.Clamp(dim, 0, 0.9) * 255), bg.R, bg.G, bg.B)),
                    null, new RectangleGeometry(area)));
            var crop = Core.Layout.BackgroundFit.Crop(img.Width, img.Height, WindowAspect,
                settings.BackgroundZoom, settings.BackgroundX, settings.BackgroundY);
            var brush = new DrawingBrush(group)
            {
                // The crop already has the window's shape; UniformToFill keeps windows of another shape filled too.
                Viewbox = new Rect(crop.X, crop.Y, crop.Width, crop.Height),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.UniformToFill,
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center,
            };
            brush.Freeze();
            return brush;
        }
        catch { return null; }
    }

    /// <summary>The 32px pixel grid behind the windows, in the background and grid-line colors.</summary>
    private static Brush GridBrush(Color bg, Color line)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Frozen(bg), null, new RectangleGeometry(new Rect(0, 0, 32, 32))));
        var lines = new GeometryGroup();
        lines.Children.Add(new RectangleGeometry(new Rect(0, 0, 32, 1)));
        lines.Children.Add(new RectangleGeometry(new Rect(0, 0, 1, 32)));
        group.Children.Add(new GeometryDrawing(Frozen(line), null, lines));
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 32, 32), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 32, 32), ViewboxUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }

    /// <summary><paramref name="a"/> moved <paramref name="t"/> (0..1) of the way toward <paramref name="b"/>.</summary>
    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static string Normalize(string? theme) =>
        string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";

    private static ResourceDictionary Load(string theme) =>
        new() { Source = new Uri(Base + (Normalize(theme) == "light" ? "Colors.Light.xaml" : "Colors.Dark.xaml")) };
}
