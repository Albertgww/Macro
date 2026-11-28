using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MacroPop.App.Controls;

/// <summary>
/// Foldable cards. Every Border whose Tag is "Fold" (or "Fold:KEY") folds like a folder: click its header row
/// (the first child of its panel) to hide or show the rest. A ▾ / ▸ arrow is added on the right.
/// The fold state is remembered under the KEY, or the header's title when there is no KEY.
/// </summary>
public static class Folding
{
    public static void Apply(FrameworkElement scope, Func<string, bool> isFolded, Action<string, bool> setFolded, string keyPrefix = "")
    {
        var headStyle = (Style)scope.FindResource("HeadText");
        foreach (var card in FindFoldCards(scope).ToList())
        {
            if (card.Child is not Panel root || root.Children.Count < 2) continue;
            var header = root.Children[0];
            var tag = (string)card.Tag;
            var key = keyPrefix + (tag.StartsWith("Fold:", StringComparison.Ordinal) ? tag[5..] : FindHeadText(header, headStyle) ?? "");
            var dock = DockPanel.GetDock(header);
            root.Children.RemoveAt(0);

            var arrow = new TextBlock { FontSize = 19.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            arrow.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
            DockPanel.SetDock(arrow, Dock.Right);
            var inner = new DockPanel();
            inner.Children.Add(arrow);
            inner.Children.Add(header);
            // The header is a tinted bar across the top of the card with an accent edge on the left,
            // so each section starts clearly. It reaches the card edges by undoing the card padding.
            var pad = card.Padding;
            var row = new Border
            {
                Child = inner,
                Cursor = Cursors.Hand,
                ToolTip = "Open / close",
                BorderThickness = new Thickness(3, 0, 0, 0),
                Padding = new Thickness(Math.Max(0, pad.Left - 3), 12, pad.Right, 12),
            };
            row.SetResourceReference(Border.BackgroundProperty, "Brush.SectionHead");
            row.SetResourceReference(Border.BorderBrushProperty, "Brush.Accent");
            DockPanel.SetDock(row, dock);
            Thickness RowMargin(bool folded) => new(-pad.Left, -pad.Top, -pad.Right, folded ? -pad.Bottom : 12);

            // In a plain stack the rest moves into one body panel, so children that hide themselves
            // (bound or styled Visibility) keep working. Other panels hide their children one by one.
            Action<bool> setBody;
            if (root is StackPanel { Orientation: Orientation.Vertical })
            {
                var body = new StackPanel();
                var rest = root.Children.Cast<UIElement>().ToList();
                root.Children.Clear();
                foreach (var c in rest) body.Children.Add(c);
                root.Children.Add(row);
                root.Children.Add(body);
                setBody = folded => body.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                root.Children.Insert(0, row);
                setBody = folded =>
                {
                    for (int i = 1; i < root.Children.Count; i++)
                        root.Children[i].Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
                };
            }

            void Show(bool folded)
            {
                arrow.Text = folded ? "▸" : "▾";
                row.Margin = RowMargin(folded);
                setBody(folded);
            }
            Show(isFolded(key));
            row.MouseLeftButtonDown += (_, e) =>
            {
                // buttons and boxes in the header keep working
                for (var d = e.OriginalSource as DependencyObject; d is not null && !ReferenceEquals(d, row); d = VisualTreeHelper.GetParent(d))
                    if (d is ButtonBase or TextBoxBase) return;
                bool folded = !isFolded(key);
                setFolded(key, folded);
                Show(folded);
                e.Handled = true;
            };
        }
    }

    private static IEnumerable<Border> FindFoldCards(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is Border { Tag: string t } b && (t == "Fold" || t.StartsWith("Fold:", StringComparison.Ordinal))) yield return b;
            foreach (var inner in FindFoldCards(child)) yield return inner;
        }
    }

    /// <summary>The section title: the first TextBlock in the header with the HeadText style.</summary>
    private static string? FindHeadText(object header, Style headStyle)
    {
        if (header is TextBlock t && ReferenceEquals(t.Style, headStyle)) return t.Text;
        if (header is DependencyObject d)
            foreach (var child in LogicalTreeHelper.GetChildren(d))
                if (FindHeadText(child, headStyle) is { } text) return text;
        return null;
    }
}
