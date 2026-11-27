using System.Windows;
using System.Windows.Input;
using MacroPop.Core.Menu;

namespace MacroPop.Overlay;

public sealed record MoreItem(string MacroId, string Name, string Icon, string Context, string SearchText);

/// <summary>"More…": every macro, with a search box. Unlike the pop-up, this window takes focus so you can type.</summary>
public partial class MoreWindow : Window
{
    private readonly List<MoreItem> _all;
    private bool _closing;

    public MoreWindow(IEnumerable<MoreItem> items)
    {
        InitializeComponent();
        _all = items.ToList();
        Apply("");
        Loaded += (_, _) => { Activate(); Search.Focus(); };
        Deactivated += (_, _) => SafeClose();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; SafeClose(); } };
    }

    public event Action<string>? Picked;

    public void ShowAtCursor()
    {
        var (cx, cy) = OverlayNative.Cursor();
        var (work, scale) = OverlayNative.MonitorAt(cx, cy);
        Show();
        var (x, y) = PopupPlacement.AtCursor(cx, cy, (int)(Width * scale), (int)(Height * scale), work);
        OverlayNative.MoveTo(this, x, y);
        Activate();
    }

    private void Apply(string query)
    {
        var q = query.Trim();
        var filtered = q.Length == 0 ? _all : _all.Where(i => i.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        List.ItemsSource = filtered;
        if (filtered.Count > 0) List.SelectedIndex = 0;
    }

    private void Search_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => Apply(Search.Text);

    private void Search_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        int n = List.Items.Count;
        switch (e.Key)
        {
            case Key.Down when n > 0:
                List.SelectedIndex = (List.SelectedIndex + 1) % n;
                List.ScrollIntoView(List.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up when n > 0:
                List.SelectedIndex = (List.SelectedIndex - 1 + n) % n;
                List.ScrollIntoView(List.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                Pick();
                e.Handled = true;
                break;
        }
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e) => Pick();

    private void Pick()
    {
        if (List.SelectedItem is not MoreItem item) return;
        SafeClose();
        Picked?.Invoke(item.MacroId);
    }

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }
}
