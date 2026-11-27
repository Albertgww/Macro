namespace MacroPop.Core.Input;

public readonly record struct ModifierState(bool Ctrl, bool Alt, bool Shift, bool Win)
{
    public static readonly ModifierState None = default;
}

/// <summary>A key or mouse button plus optional modifiers, e.g. "Ctrl+Alt+R", "XButton1", "Shift+F13".</summary>
public readonly record struct Hotkey(int Vk, bool Ctrl = false, bool Alt = false, bool Shift = false, bool Win = false)
{
    public bool IsValid => Vk != 0;
    public bool IsMouse => KeyNames.IsMouseButton(Vk);
    public ModifierState Modifiers => new(Ctrl, Alt, Shift, Win);

    public static Hotkey? Parse(string? text) => TryParse(text, out var hk) ? hk : null;

    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text) || text.TrimEnd().EndsWith('+')) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;

        bool ctrl = false, alt = false, shift = false, win = false;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl": case "control": ctrl = true; break;
                case "alt": alt = true; break;
                case "shift": shift = true; break;
                case "win": case "windows": win = true; break;
                default: return false;
            }
        }
        if (!KeyNames.TryGetVk(parts[^1], out var vk)) return false;

        // "Ctrl+Shift" → key is Shift with Ctrl modifier; don't also flag the key itself as its own modifier.
        hotkey = new Hotkey(vk, ctrl, alt, shift, win);
        return true;
    }

    public override string ToString()
    {
        if (!IsValid) return "";
        var parts = new List<string>(5);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        parts.Add(KeyNames.GetName(Vk));
        return string.Join("+", parts);
    }

    /// <summary>
    /// True when a key-down of <paramref name="vk"/> with the given held modifiers fires this hotkey.
    /// Left/right modifier variants are treated alike. Modifiers must match exactly, except that the
    /// hotkey's own key is ignored when it is itself a modifier.
    /// </summary>
    public bool Matches(int vk, ModifierState mods)
    {
        if (!IsValid) return false;
        int a = KeyNames.NormalizeModifier(vk), b = KeyNames.NormalizeModifier(Vk);
        if (a != b) return false;
        bool ctrl = mods.Ctrl, alt = mods.Alt, shift = mods.Shift, win = mods.Win;
        switch (b)
        {
            case KeyNames.Control: ctrl = Ctrl; break;
            case KeyNames.Alt: alt = Alt; break;
            case KeyNames.Shift: shift = Shift; break;
            case KeyNames.LWin: win = Win; break;
        }
        return ctrl == Ctrl && alt == Alt && shift == Shift && win == Win;
    }

    /// <summary>True when <paramref name="vk"/> is this hotkey's main key (any modifier state).</summary>
    public bool IsSameKey(int vk) => IsValid && KeyNames.NormalizeModifier(vk) == KeyNames.NormalizeModifier(Vk);
}

/// <summary>Warns about trigger/hotkey choices that collide with common system shortcuts.</summary>
public static class HotkeyValidator
{
    private static readonly HashSet<string> CommonCombos = new(StringComparer.OrdinalIgnoreCase)
    {
        "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Z", "Ctrl+Y", "Ctrl+A", "Ctrl+S", "Ctrl+F", "Ctrl+P",
        "Ctrl+N", "Ctrl+O", "Ctrl+W", "Ctrl+T", "Ctrl+Tab", "Ctrl+Esc", "Alt+Tab", "Alt+F4", "Alt+Esc",
        "Alt+Space", "Ctrl+Alt+Delete", "Ctrl+Shift+Esc", "Shift+Delete", "Ctrl+Shift+Tab",
    };

    public static string? GetWarning(Hotkey hk)
    {
        if (!hk.IsValid) return "No key chosen.";
        var text = hk.ToString();
        if (hk.Win || hk.Vk is KeyNames.LWin or KeyNames.RWin)
            return $"{text} uses the Windows key; Windows reserves most Win+ shortcuts.";
        if (CommonCombos.Contains(text))
            return $"{text} is a common system shortcut; it will stop working normally in other apps.";
        bool noMods = !hk.Ctrl && !hk.Alt && !hk.Shift;
        if (noMods && hk.Vk is KeyNames.LButton or KeyNames.RButton)
            return $"{text} alone is used for normal clicking; every click will be delayed.";
        if (noMods && hk.Vk is KeyNames.Escape or 0x0D or 0x09 or 0x20 or 0x08)
            return $"{text} alone is used constantly in most apps.";
        if (noMods && hk.Vk is >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39)
            return $"{text} alone is a typing key; consider a modifier, a mouse button or F13–F24.";
        return null;
    }
}
