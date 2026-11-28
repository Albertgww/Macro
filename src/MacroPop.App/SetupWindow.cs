using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MacroPop.App.Services;

namespace MacroPop.App;

/// <summary>
/// Shown when the downloaded MacroPop.exe is started outside its install folder: install (or update) it,
/// or run it once from where it is. Built in code with its own colors because the theme is not loaded yet.
/// </summary>
public sealed class SetupWindow : Window
{
    public enum Choice { Cancel, Installed, RunHere }

    public Choice Result { get; private set; } = Choice.Cancel;

    private static readonly Brush Bg = Brush("#18191D"), Panel = Brush("#22242A"), Text = Brush("#E6E8EC"),
        Dim = Brush("#8B9099"), Accent = Brush("#7FE0B0"), Border = Brush("#3A3D45");

    public SetupWindow()
    {
        bool update = Installer.IsInstalled;
        Title = update ? "Update Macro" : "Install Macro";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Bg;
        Foreground = Text;
        FontFamily = new FontFamily(new Uri("pack://application:,,,/MacroPop.Overlay;component/Theme/"), "./Fonts/#Macro Pixel, Segoe UI Symbol, Consolas");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Aliased);
        FontSize = 13;
        try { Icon = new BitmapImage(new Uri("pack://application:,,,/MacroPop;component/Assets/MacroPop.ico")); } catch { }

        var root = new StackPanel { Margin = new Thickness(22) };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        head.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri("pack://application:,,,/MacroPop;component/Assets/AppIcon.png")),
            Width = 40, Height = 40,
        });
        head.Children.Add(new TextBlock
        {
            Text = update ? "Update Macro" : "Install Macro", FontSize = 26, Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        root.Children.Add(head);

        root.Children.Add(Para(update
            ? "Macro is already installed. Update it with this version? Your macros and settings stay."
            : "Install Macro for your Windows user. No admin rights needed, nothing is downloaded."));
        root.Children.Add(Para("Install folder:", Dim, top: 10));
        root.Children.Add(new TextBox
        {
            Text = Installer.InstallDirectory, IsReadOnly = true, Background = Panel, Foreground = Accent,
            BorderBrush = Border, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 4, 0, 0),
        });

        var startMenu = Check("Start menu shortcut", true, top: 12);
        var desktop = Check("Desktop shortcut", !update, top: 4);
        root.Children.Add(startMenu);
        root.Children.Add(desktop);

        root.Children.Add(Para("If your antivirus blocks Macro, add the install folder above to its exceptions.",
            Dim, top: 12, size: 11));
        if (update)
            root.Children.Add(Para("A running Macro is closed first.", Dim, top: 4, size: 11));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var runHere = Button("Run without installing", primary: false);
        runHere.Click += (_, _) => { Result = Choice.RunHere; Close(); };
        var install = Button(update ? "UPDATE" : "INSTALL", primary: true);
        install.IsDefault = true;
        install.Click += (_, _) =>
        {
            try
            {
                Installer.Install(startMenu.IsChecked == true, desktop.IsChecked == true);
                Result = Choice.Installed;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not install:\n\n" + ex.Message, "Macro", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        buttons.Children.Add(runHere);
        buttons.Children.Add(install);
        root.Children.Add(buttons);

        Content = root;
    }

    private static TextBlock Para(string text, Brush? color = null, double top = 0, double size = 12.5) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = color ?? Text, FontSize = size,
        Margin = new Thickness(0, top, 0, 0), LineHeight = size + 5,
    };

    private static CheckBox Check(string text, bool on, double top) => new()
    {
        Content = new TextBlock { Text = text, Foreground = Text }, IsChecked = on, Margin = new Thickness(0, top, 0, 0),
    };

    private static Button Button(string text, bool primary) => new()
    {
        Content = text, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6),
        Background = primary ? Accent : Panel, Foreground = primary ? Bg : Text, BorderBrush = primary ? Accent : Border,
        Cursor = System.Windows.Input.Cursors.Hand, FontWeight = primary ? FontWeights.Bold : FontWeights.Normal,
    };

    private static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
