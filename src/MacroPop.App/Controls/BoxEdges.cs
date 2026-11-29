using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MacroPop.App.Controls;

/// <summary>
/// The left and right edges of every IF box a step row sits in (one pair per level), the full height of the
/// row, so the boxes look closed around their steps. Put the row's content inside a margin of
/// <see cref="Step"/> × level on the left and <see cref="RightStep"/> × level on the right.
/// </summary>
public sealed class BoxEdges : Grid
{
    public const double Step = 10, RightStep = 6;

    public static readonly DependencyProperty DepthProperty = DependencyProperty.Register(
        nameof(Depth), typeof(int), typeof(BoxEdges), new PropertyMetadata(0, (d, _) => ((BoxEdges)d).Rebuild()));

    public static readonly DependencyProperty EdgeBrushProperty = DependencyProperty.Register(
        nameof(EdgeBrush), typeof(Brush), typeof(BoxEdges), new PropertyMetadata(Brushes.SteelBlue, (d, _) => ((BoxEdges)d).Rebuild()));

    public int Depth { get => (int)GetValue(DepthProperty); set => SetValue(DepthProperty, value); }
    public Brush EdgeBrush { get => (Brush)GetValue(EdgeBrushProperty); set => SetValue(EdgeBrushProperty, value); }

    public BoxEdges() => IsHitTestVisible = false;

    private void Rebuild()
    {
        Children.Clear();
        for (int i = 0; i < Depth; i++)
        {
            Children.Add(new Rectangle { Width = 2, Fill = EdgeBrush, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(i * Step, 0, 0, 0) });
            Children.Add(new Rectangle { Width = 2, Fill = EdgeBrush, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, i * RightStep, 0) });
        }
    }
}

/// <summary>A row's depth to the room its IF box edges need around its content.</summary>
public sealed class BoxMarginConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is int d ? new Thickness(d * BoxEdges.Step, 0, d * BoxEdges.RightStep, 0) : new Thickness(0);
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
