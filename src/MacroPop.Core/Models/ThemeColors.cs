using System.Globalization;

namespace MacroPop.Core.Models;

/// <summary>The colors a user can change, and parsing of the "#RRGGBB" values stored in the settings.</summary>
public static class ThemeColors
{
    /// <summary>One changeable color: settings key (also the "Brush.{Key}" resource name) and a short UI label.</summary>
    public sealed record Slot(string Key, string Label);

    public static readonly IReadOnlyList<Slot> Slots =
    [
        new("Accent", "ACCENT (BUTTONS, SELECTION)"),
        new("AccentSoft", "ACCENT BACKGROUND"),
        new("Text", "TEXT"),
        new("Dim", "GRAY TEXT"),
        new("Icon", "ICONS"),
        new("Danger", "DANGER (DELETE, REC)"),
        new("DangerSoft", "DANGER BACKGROUND"),
        new("Bg", "WINDOW BACKGROUND"),
        new("GridLine", "BACKGROUND GRID LINES"),
        new("Panel", "CARDS"),
        new("PanelHead", "CARD HEADERS"),
        new("Input", "TEXT BOXES"),
        new("Border", "BORDERS"),
        new("BorderHi", "STRONG BORDERS"),
        new("Popup", "POP-UP BACKGROUND"),
    ];

    public static bool IsSlot(string key) => Slots.Any(s => s.Key == key);

    /// <summary>
    /// Parse "#RRGGBB", "RRGGBB", "#RGB" or "RGB" (case and spaces ignored) into "#RRGGBB" upper case.
    /// </summary>
    public static bool TryNormalize(string? text, out string hex)
    {
        hex = "";
        var t = (text ?? "").Trim().TrimStart('#');
        if (t.Length == 3) t = string.Concat(t.Select(c => $"{c}{c}"));
        if (t.Length != 6 || !uint.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)) return false;
        hex = "#" + t.ToUpperInvariant();
        return true;
    }

    /// <summary>Red, green and blue bytes of a value that <see cref="TryNormalize"/> accepts.</summary>
    public static bool TryParse(string? text, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (!TryNormalize(text, out var hex)) return false;
        var v = uint.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        r = (byte)(v >> 16); g = (byte)(v >> 8); b = (byte)v;
        return true;
    }
}
