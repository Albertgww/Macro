using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MacroPop.Core.Menu;
using MacroPop.Core.Models;

namespace MacroPop.Overlay;

/// <summary>Which part of a pop-up row the cursor is on.</summary>
public enum PopupZone { None, Play, Edit, Record, Delete }

/// <summary>
/// The contextual pop-up. It never takes focus: hover and selection are driven from the global mouse hook
/// (screen coordinates in physical pixels), so it works on top of games running borderless-windowed.
/// Must be used from the UI thread.
/// </summary>
public partial class PopupWindow : Window
{
    private readonly DispatcherTimer _fadeTimer = new();
    private IList<PopupEntry> _entries = Array.Empty<PopupEntry>();
    private double _targetOpacity = 0.95;

    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private (int X, int Y) _lastCursor;

    public PopupWindow()
    {
        InitializeComponent();
        // Hook mouse moves drive hover too, but polling the real cursor also covers moves the hook never sees
        // (e.g. SetCursorPos from other software).
        _hoverTimer.Tick += (_, _) =>
        {
            var c = OverlayNative.Cursor();
            CheckFreed(c);
            if (c == _lastCursor) return;
            _lastCursor = c;
            Hover(c.X, c.Y);
            UpdatePointer();
        };
        SourceInitialized += (_, _) =>
        {
            OverlayNative.MakeOverlay(this, clickThrough: true);
            if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource src)
            {
                _raw = new RawMouse(src);
                _raw.Moved += OnRawMove;
            }
        };
        _fadeTimer.Tick += (_, _) =>
        {
            _fadeTimer.Stop();
            if (!IsOpen) return;
            Dismiss(animate: true);
            AutoFaded?.Invoke();
        };
    }

    /// <summary>Raised when the pop-up faded out after a period of no input.</summary>
    public event Action? AutoFaded;

    public bool IsOpen { get; private set; }
    public int HighlightedIndex => Items.SelectedIndex;

    public PopupEntry? EntryAt(int index) => index >= 0 && index < _entries.Count ? _entries[index] : null;

    public void ShowEntries(IList<PopupEntry> entries, string contextText, PopupSettings settings, int cursorX, int cursorY)
    {
        _entries = entries;
        _hoverZone = (-1, PopupZone.None);
        Items.ItemsSource = entries;
        Items.SelectedIndex = -1;
        // The pop-up shows its text 1.5x the size setting, like the bigger headers in the main window.
        Items.FontSize = Math.Clamp(settings.FontSize, 9, 24) * 1.5;
        // Rows carry ✎, ● REC and ✕ chips, so the pop-up is never narrower than 380.
        Root.Width = Math.Clamp(settings.Width, 380, 640);
        ContextText.Text = contextText.ToUpperInvariant();
        _targetOpacity = Math.Clamp(settings.Opacity, 0.3, 1.0);

        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        if (!IsVisible) Show();
        OverlayNative.MakeOverlay(this, clickThrough: false);
        UpdateLayout();

        var (work, scale) = OverlayNative.MonitorAt(cursorX, cursorY);
        int w = (int)Math.Ceiling(ActualWidth * scale), h = (int)Math.Ceiling(ActualHeight * scale);
        var (x, y) = string.Equals(settings.Position, "center", StringComparison.OrdinalIgnoreCase)
            ? PopupPlacement.Centered(w, h, work)
            : PopupPlacement.AtCursor(cursorX, cursorY, w, h, work);
        OverlayNative.MoveTo(this, x, y);

        BeginAnimation(OpacityProperty, new DoubleAnimation(0, _targetOpacity, TimeSpan.FromMilliseconds(90)));
        IsOpen = true;
        _lastCursor = (cursorX, cursorY);
        // Locked-cursor support: start the pop-up's own pointer where the real cursor is (clamped into the pop-up).
        _anchor = (cursorX, cursorY);
        _virtual = ClampToPopup(cursorX, cursorY);
        _rawTotal = 0;
        _freed = false;
        _speed = Math.Clamp(settings.LockedCursorSpeed, 0.1, 5.0);
        _locked = OverlayNative.CursorLooksLocked();
        _raw?.Start();
        UpdatePointer();
        _hoverTimer.Start();
        _fadeTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, settings.AutoFadeMs));
        _fadeTimer.Start();
    }

    // ------------------------------------------------------------------ locked cursor (games)
    //
    // Many games hide the cursor and lock it (ClipCursor to a tiny area, or re-center it every frame). The real cursor
    // then never reaches the pop-up. While the pop-up is open, raw input still reports mouse movement, so the pop-up
    // draws and moves its own pointer from that, and hover and release use it.
    //   locked: at open the cursor is hidden or clipped to a tiny area, or raw movement adds up while the real cursor
    //           stays near where it was.
    //   freed:  the real cursor moved away from where it was, so it moves normally; use it.

    private RawMouse? _raw;
    private bool _locked, _freed;
    private (int X, int Y) _anchor;
    private (double X, double Y) _virtual;
    private int _rawTotal;
    private double _speed = 1.0;
    private const int FreeDistance = 16, LockAfterCounts = 48;

    /// <summary>True while the pop-up moves its own pointer because the game locked the real cursor.</summary>
    public bool PointerLocked => IsOpen && _locked;

    /// <summary>The point to hit-test: the pop-up's own pointer while the cursor is locked, else the real cursor.</summary>
    public (int X, int Y) PointerPosition(int realX, int realY) =>
        PointerLocked ? ((int)Math.Round(_virtual.X), (int)Math.Round(_virtual.Y)) : (realX, realY);

    private void OnRawMove(int dx, int dy)
    {
        if (!IsOpen) return;
        var real = OverlayNative.Cursor();
        CheckFreed(real);
        if (!_locked && !_freed)
        {
            _rawTotal += Math.Abs(dx) + Math.Abs(dy);
            if (_rawTotal >= LockAfterCounts) _locked = true;
        }
        if (!_locked) return;
        RestartFade();
        _virtual = ClampToPopup(_virtual.X + dx * _speed, _virtual.Y + dy * _speed);
        var (i, zone) = HitTestZone((int)Math.Round(_virtual.X), (int)Math.Round(_virtual.Y));
        Items.SelectedIndex = i;
        SetZoneHover(i, zone);
        UpdatePointer();
    }

    /// <summary>The real cursor moved well away from where the pop-up opened: it is not locked.</summary>
    private void CheckFreed((int X, int Y) real)
    {
        if (_freed || !IsOpen) return;
        if (Math.Max(Math.Abs(real.X - _anchor.X), Math.Abs(real.Y - _anchor.Y)) <= FreeDistance) return;
        _freed = true;
        if (_locked) { _locked = false; UpdatePointer(); }
    }

    /// <summary>Keep a physical screen point inside the pop-up.</summary>
    private (double X, double Y) ClampToPopup(double x, double y)
    {
        if (PresentationSource.FromVisual(this) is null) return (x, y);
        var tl = PointToScreen(new Point(0, 0));
        var br = PointToScreen(new Point(ActualWidth, ActualHeight));
        return (Math.Clamp(x, tl.X + 2, Math.Max(tl.X + 2, br.X - 3)), Math.Clamp(y, tl.Y + 2, Math.Max(tl.Y + 2, br.Y - 3)));
    }

    /// <summary>Show the pop-up's pointer when the cursor is locked (at the virtual spot) or hidden (at the real spot).</summary>
    private void UpdatePointer()
    {
        bool show = IsOpen && (_locked || !OverlayNative.CursorVisible());
        PointerLayer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || PresentationSource.FromVisual(this) is null) return;
        var (x, y) = _locked ? _virtual : OverlayNative.Cursor();
        try
        {
            var p = PointFromScreen(new Point(x, y));
            Canvas.SetLeft(Pointer, p.X);
            Canvas.SetTop(Pointer, p.Y);
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>Update the highlight from a hook mouse position. Returns the hovered index or -1.</summary>
    public int Hover(int screenX, int screenY)
    {
        if (!IsOpen) return -1;
        if (_locked) return Items.SelectedIndex; // the pop-up's own pointer drives hover (see OnRawMove)
        RestartFade();
        var (i, zone) = HitTestZone(screenX, screenY);
        Items.SelectedIndex = i;
        SetZoneHover(i, zone);
        return i;
    }

    /// <summary>Highlight the row of the item at <paramref name="index"/>, e.g. when a number key picked it.</summary>
    public void Highlight(int index, PopupZone zone = PopupZone.Play)
    {
        RestartFade();
        Items.SelectedIndex = index >= 0 && index < _entries.Count ? index : -1;
        SetZoneHover(Items.SelectedIndex, zone);
    }

    private (int Index, PopupZone Zone) _hoverZone = (-1, PopupZone.None);

    /// <summary>Paint the "✎", "● REC" or "✕" chip of one row (what happens on release).</summary>
    private void SetZoneHover(int index, PopupZone zone)
    {
        if (zone is not (PopupZone.Edit or PopupZone.Record or PopupZone.Delete)) index = -1;
        if ((index, zone) == _hoverZone || (index < 0 && _hoverZone.Index < 0)) return;
        PaintZone(_hoverZone.Index, _hoverZone.Zone, false);
        _hoverZone = (index, zone);
        PaintZone(index, zone, true);
    }

    private void PaintZone(int index, PopupZone which, bool active)
    {
        if (index < 0 || ZoneOf(index, which) is not Border zone) return;
        // Edit is green (safe); re-record and delete are red.
        var hot = which == PopupZone.Edit ? "Brush.Accent" : "Brush.Danger";
        if (active) zone.SetResourceReference(Border.BackgroundProperty, hot);
        else zone.Background = Brushes.Transparent;
        zone.SetResourceReference(Border.BorderBrushProperty, active ? hot : "Brush.Border");
        if (zone.Child is System.Windows.Controls.TextBlock t)
            t.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, active ? "Brush.Popup" : "Brush.Dim");
    }

    private Border? ZoneOf(int index, PopupZone which) =>
        which is PopupZone.Edit or PopupZone.Record or PopupZone.Delete
        && Items.ItemContainerGenerator.ContainerFromIndex(index) is DependencyObject c
            ? FindNamed(c, which switch { PopupZone.Edit => "EditZone", PopupZone.Record => "RecZone", _ => "DelZone" }) as Border
            : null;

    private static FrameworkElement? FindNamed(DependencyObject parent, string name)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement fe && fe.Name == name) return fe;
            if (FindNamed(child, name) is { } hit) return hit;
        }
        return null;
    }

    public void RestartFade()
    {
        if (!IsOpen) return;
        _fadeTimer.Stop();
        _fadeTimer.Start();
    }

    /// <summary>Index of the entry under a physical screen point, or -1.</summary>
    public int HitTest(int screenX, int screenY) => HitTestZone(screenX, screenY).Index;

    /// <summary>
    /// Entry under a physical screen point and which part of the row it is on: the name (play), the "✎" chip,
    /// the "● REC" chip or the "✕" chip. Each chip counts from its left edge onward, so the far right of a row deletes.
    /// </summary>
    public (int Index, PopupZone Zone) HitTestZone(int screenX, int screenY)
    {
        if (!IsOpen || PresentationSource.FromVisual(this) is null) return (-1, PopupZone.None);
        Point p;
        try { p = PointFromScreen(new Point(screenX, screenY)); }
        catch (InvalidOperationException) { return (-1, PopupZone.None); }

        for (int i = 0; i < _entries.Count; i++)
        {
            if (Items.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
            var topLeft = c.TransformToAncestor(this).Transform(new Point(0, 0));
            var r = new Rect(topLeft, new Size(c.ActualWidth, c.ActualHeight));
            if (!r.Contains(p)) continue;
            if (_entries[i].CanRecord)
            {
                if (LeftOf(ZoneOf(i, PopupZone.Delete)) is { } del && p.X >= del - 2) return (i, PopupZone.Delete);
                if (LeftOf(ZoneOf(i, PopupZone.Record)) is { } rec && p.X >= rec - 2) return (i, PopupZone.Record);
                if (LeftOf(ZoneOf(i, PopupZone.Edit)) is { } edit && p.X >= edit - 2) return (i, PopupZone.Edit);
            }
            return (i, PopupZone.Play);
        }
        return (-1, PopupZone.None);
    }

    private double? LeftOf(FrameworkElement? e) =>
        e is { IsVisible: true } ? e.TransformToAncestor(this).Transform(new Point(0, 0)).X : null;

    public void Dismiss(bool animate)
    {
        if (!IsOpen) return;
        IsOpen = false;
        _fadeTimer.Stop();
        _hoverTimer.Stop();
        _raw?.Stop();
        _locked = false;
        PointerLayer.Visibility = Visibility.Collapsed;
        OverlayNative.MakeOverlay(this, clickThrough: true);
        if (!animate) { BeginAnimation(OpacityProperty, null); Opacity = 0; Hide(); return; }
        var anim = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(140));
        anim.Completed += (_, _) => { if (!IsOpen) Hide(); };
        BeginAnimation(OpacityProperty, anim);
    }
}
