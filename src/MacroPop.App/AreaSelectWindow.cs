using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MacroPop.App;

/// <summary>
/// Full-screen "drag a box" picker, like selecting on the Windows desktop: press, drag, let go.
/// Esc or right-click cancels. Reports the box in physical screen pixels.
/// </summary>
public sealed class AreaSelectWindow : Window
{
    private readonly Canvas _canvas = new();
    private readonly Rectangle _box = new()
    {
        Fill = new SolidColorBrush(Color.FromArgb(0x66, 0x00, 0x78, 0xD7)),
        Stroke = new SolidColorBrush(Color.FromRgb(0x33, 0x99, 0xFF)),
        StrokeThickness = 2,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };
    private readonly TextBlock _size = new()
    {
        Foreground = Brushes.White,
        Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)),
        Padding = new Thickness(4, 1, 4, 1),
        FontSize = 13,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };
    private Point? _start;
    private Int32Rect? _result;

    private AreaSelectWindow(string hint)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        ShowInTaskbar = false;
        Topmost = true;
        // Almost clear, so the screen stays readable but the window still gets the mouse.
        Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0));
        Cursor = Cursors.Cross;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        var tip = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x10, 0x14, 0x1C)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x99, 0xFF)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6, 10, 6),
            IsHitTestVisible = false,
            Child = new TextBlock { Text = hint, Foreground = Brushes.White, FontSize = 14 },
        };
        _canvas.Children.Add(_box);
        _canvas.Children.Add(_size);
        _canvas.Children.Add(tip);
        Content = _canvas;
        Loaded += (_, _) =>
        {
            tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // Centred near the top of the main screen.
            Canvas.SetLeft(tip, -Left + (SystemParameters.PrimaryScreenWidth - tip.DesiredSize.Width) / 2);
            Canvas.SetTop(tip, -Top + 24);
            Activate();
            Focus();
        };
    }

    /// <summary>Let the user drag a box; <paramref name="done"/> gets it in physical screen pixels, or null if cancelled.</summary>
    public static void Pick(string hint, Action<Int32Rect?> done)
    {
        var w = new AreaSelectWindow(hint);
        w.Closed += (_, _) => done(w._result);
        w.Show();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        base.OnKeyDown(e);
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e) => Close();

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _start = e.GetPosition(_canvas);
        CaptureMouse();
        Update(_start.Value);
        _box.Visibility = Visibility.Visible;
        _size.Visibility = Visibility.Visible;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_start is not null) Update(e.GetPosition(_canvas));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_start is not { } s) return;
        ReleaseMouseCapture();
        var end = e.GetPosition(_canvas);
        var a = PointToScreen(s);
        var b = PointToScreen(end);
        int x = (int)Math.Round(Math.Min(a.X, b.X)), y = (int)Math.Round(Math.Min(a.Y, b.Y));
        int w = (int)Math.Round(Math.Abs(a.X - b.X)), h = (int)Math.Round(Math.Abs(a.Y - b.Y));
        _start = null;
        if (w >= 3 && h >= 3) _result = new Int32Rect(x, y, w, h);
        else { _box.Visibility = Visibility.Collapsed; _size.Visibility = Visibility.Collapsed; return; } // a click, not a drag
        Close();
    }

    private void Update(Point p)
    {
        if (_start is not { } s) return;
        double x = Math.Min(s.X, p.X), y = Math.Min(s.Y, p.Y);
        _box.Width = Math.Abs(p.X - s.X);
        _box.Height = Math.Abs(p.Y - s.Y);
        Canvas.SetLeft(_box, x);
        Canvas.SetTop(_box, y);
        var a = PointToScreen(s);
        var b = PointToScreen(p);
        _size.Text = $"{(int)Math.Abs(a.X - b.X)} × {(int)Math.Abs(a.Y - b.Y)}";
        Canvas.SetLeft(_size, x);
        Canvas.SetTop(_size, Math.Max(0, y - 22));
    }
}
