using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MacroPop.Core.Input;
using HK = MacroPop.Core.Input.Hotkey;

namespace MacroPop.App.Controls;

/// <summary>
/// Click, then press a key combo or a mouse button (middle / X1 / X2, or left/right with a modifier).
/// Backspace or Delete clears. While focused, MacroPop's global hooks swallow nothing.
/// </summary>
public sealed class HotkeyBox : TextBox
{
    /// <summary>Set by the app so the global hooks pause while a box is capturing.</summary>
    public static Action<bool>? CaptureChanged { get; set; }

    public static readonly DependencyProperty HotkeyProperty = DependencyProperty.Register(
        nameof(Hotkey), typeof(string), typeof(HotkeyBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((HotkeyBox)d).Sync()));

    public static readonly DependencyProperty WarningProperty = DependencyProperty.Register(
        nameof(Warning), typeof(string), typeof(HotkeyBox), new PropertyMetadata(""));

    public static readonly DependencyProperty AllowEmptyProperty = DependencyProperty.Register(
        nameof(AllowEmpty), typeof(bool), typeof(HotkeyBox), new PropertyMetadata(true));

    public string? Hotkey { get => (string?)GetValue(HotkeyProperty); set => SetValue(HotkeyProperty, value); }
    public string Warning { get => (string)GetValue(WarningProperty); private set => SetValue(WarningProperty, value); }
    public bool AllowEmpty { get => (bool)GetValue(AllowEmptyProperty); set => SetValue(AllowEmptyProperty, value); }

    public HotkeyBox()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        Cursor = Cursors.Hand;
        ToolTip = "Click, then press a key combo or mouse button. Backspace clears.";
        Sync();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        CaptureChanged?.Invoke(true);
        Text = "press keys…";
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        CaptureChanged?.Invoke(false);
        Sync();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = false; return; } // keep Tab navigation
        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (AllowEmpty) Commit(null);
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            Text = Describe(0) + "…";
            return;
        }
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;
        Commit(Build(vk));
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (!IsKeyboardFocused) { base.OnPreviewMouseDown(e); return; }
        int vk = e.ChangedButton switch
        {
            MouseButton.Middle => KeyNames.MButton,
            MouseButton.XButton1 => KeyNames.XButton1,
            MouseButton.XButton2 => KeyNames.XButton2,
            MouseButton.Left when Keyboard.Modifiers != ModifierKeys.None => KeyNames.LButton,
            MouseButton.Right when Keyboard.Modifiers != ModifierKeys.None => KeyNames.RButton,
            _ => 0,
        };
        if (vk == 0) { base.OnPreviewMouseDown(e); return; }
        e.Handled = true;
        Commit(Build(vk));
    }

    private static HK Build(int vk)
    {
        var m = Keyboard.Modifiers;
        return new HK(vk, m.HasFlag(ModifierKeys.Control), m.HasFlag(ModifierKeys.Alt), m.HasFlag(ModifierKeys.Shift), m.HasFlag(ModifierKeys.Windows));
    }

    private static string Describe(int vk) => vk == 0
        ? string.Join("+", new[] { (ModifierKeys.Control, "Ctrl"), (ModifierKeys.Alt, "Alt"), (ModifierKeys.Shift, "Shift"), (ModifierKeys.Windows, "Win") }
            .Where(p => Keyboard.Modifiers.HasFlag(p.Item1)).Select(p => p.Item2))
        : Build(vk).ToString();

    private void Commit(HK? hk)
    {
        Hotkey = hk?.ToString() ?? "";
        GetBindingExpression(HotkeyProperty)?.UpdateSource();
        Sync();
    }

    private void Sync()
    {
        var text = Hotkey ?? "";
        Text = text.Length == 0 ? "(none)" : text;
        Warning = text.Length > 0 && HK.TryParse(text, out var hk) ? HotkeyValidator.GetWarning(hk) ?? "" : "";
    }
}
