using System.Windows.Media;
using MacroPop.Core.Models;

namespace MacroPop.App.ViewModels;

/// <summary>
/// One row of the COLORS card on the General page: a theme color the user can replace with their own "#RRGGBB".
/// Empty or RESET goes back to the theme's color.
/// </summary>
public sealed class ColorSlotViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _hex;

    public ColorSlotViewModel(ThemeColors.Slot slot, MainViewModel main)
    {
        Slot = slot;
        _main = main;
        _hex = Effective;
    }

    public ThemeColors.Slot Slot { get; }
    public string Label => Slot.Label;

    private Dictionary<string, string> Custom => _main.Settings.General.Colors;
    private string Default => Overlay.Theme.ThemeManager.DefaultHex(_main.Theme, Slot.Key);
    private string Effective => Custom.TryGetValue(Slot.Key, out var c) ? c : Default;

    /// <summary>True when the user picked this color (not the theme's).</summary>
    public bool IsCustom => Custom.ContainsKey(Slot.Key);

    /// <summary>False while the text box holds something that isn't a color yet.</summary>
    public bool IsValid => string.IsNullOrWhiteSpace(_hex) || ThemeColors.TryNormalize(_hex, out _);

    public Brush Swatch
    {
        get
        {
            ThemeColors.TryParse(Effective, out var r, out var g, out var b);
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>The text box: a valid value applies at once; empty goes back to the theme color.</summary>
    public string Hex
    {
        get => _hex;
        set
        {
            _hex = value ?? "";
            if (string.IsNullOrWhiteSpace(_hex)) Set(null);
            else if (ThemeColors.TryNormalize(_hex, out var hex)) Set(hex);
            Raise(nameof(IsValid));
        }
    }

    /// <summary>Use <paramref name="hex"/> for this slot (null = theme color) and recolor every window.</summary>
    public void Set(string? hex)
    {
        if (hex is null || string.Equals(hex, Default, StringComparison.OrdinalIgnoreCase)) Custom.Remove(Slot.Key);
        else Custom[Slot.Key] = hex;
        _main.ApplyColors();
        _main.Edited();
        Refresh(keepText: hex is not null);
    }

    /// <summary>Re-read after a theme switch or reset.</summary>
    public void Refresh(bool keepText = false)
    {
        if (!keepText) { _hex = Effective; Raise(nameof(Hex)); }
        Raise(nameof(IsCustom));
        Raise(nameof(IsValid));
        Raise(nameof(Swatch));
    }
}
