namespace MacroPop.Core.Input;

/// <summary>
/// Maps Windows virtual-key codes to readable names (and back) so the JSON stays human-readable.
/// Mouse buttons use their virtual-key codes too (LButton=1, RButton=2, MButton=4, XButton1=5, XButton2=6).
/// </summary>
public static class KeyNames
{
    public const int LButton = 0x01, RButton = 0x02, MButton = 0x04, XButton1 = 0x05, XButton2 = 0x06;
    public const int Shift = 0x10, Control = 0x11, Alt = 0x12, Escape = 0x1B;
    public const int LWin = 0x5B, RWin = 0x5C;
    public const int LShift = 0xA0, RShift = 0xA1, LControl = 0xA2, RControl = 0xA3, LAlt = 0xA4, RAlt = 0xA5;

    private static readonly Dictionary<string, int> NameToVk = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, string> VkToName = new();

    static KeyNames()
    {
        void Add(string name, int vk, bool canonical = true)
        {
            NameToVk[name] = vk;
            if (canonical && !VkToName.ContainsKey(vk)) VkToName[vk] = name;
        }

        Add("LButton", 0x01); Add("RButton", 0x02); Add("MButton", 0x04);
        Add("XButton1", 0x05); Add("XButton2", 0x06);
        Add("Mouse4", 0x05, false); Add("Mouse5", 0x06, false);
        Add("Backspace", 0x08); Add("Back", 0x08, false);
        Add("Tab", 0x09);
        Add("Enter", 0x0D); Add("Return", 0x0D, false);
        Add("Shift", 0x10); Add("Ctrl", 0x11); Add("Control", 0x11, false); Add("Alt", 0x12); Add("Menu", 0x12, false);
        Add("Pause", 0x13); Add("CapsLock", 0x14);
        Add("Esc", 0x1B); Add("Escape", 0x1B, false);
        Add("Space", 0x20);
        Add("PageUp", 0x21); Add("PageDown", 0x22); Add("End", 0x23); Add("Home", 0x24);
        Add("Left", 0x25); Add("Up", 0x26); Add("Right", 0x27); Add("Down", 0x28);
        Add("PrintScreen", 0x2C); Add("Insert", 0x2D); Add("Ins", 0x2D, false); Add("Delete", 0x2E); Add("Del", 0x2E, false);
        for (int i = 0; i <= 9; i++) Add(i.ToString(), 0x30 + i);
        for (char c = 'A'; c <= 'Z'; c++) Add(c.ToString(), c);
        Add("Win", 0x5B); Add("LWin", 0x5B, false); Add("RWin", 0x5C); Add("Apps", 0x5D);
        for (int i = 0; i <= 9; i++) Add("Num" + i, 0x60 + i);
        Add("NumMultiply", 0x6A); Add("NumAdd", 0x6B); Add("NumSubtract", 0x6D); Add("NumDecimal", 0x6E); Add("NumDivide", 0x6F);
        for (int i = 1; i <= 24; i++) Add("F" + i, 0x6F + i);
        Add("NumLock", 0x90); Add("ScrollLock", 0x91);
        Add("LShift", 0xA0); Add("RShift", 0xA1); Add("LCtrl", 0xA2); Add("RCtrl", 0xA3); Add("LAlt", 0xA4); Add("RAlt", 0xA5);
        Add("VolumeMute", 0xAD); Add("VolumeDown", 0xAE); Add("VolumeUp", 0xAF);
        Add("MediaNext", 0xB0); Add("MediaPrev", 0xB1); Add("MediaStop", 0xB2); Add("MediaPlayPause", 0xB3);
        Add("Semicolon", 0xBA); Add("Plus", 0xBB); Add("Comma", 0xBC); Add("Minus", 0xBD); Add("Period", 0xBE);
        Add("Slash", 0xBF); Add("Tilde", 0xC0); Add("LBracket", 0xDB); Add("Backslash", 0xDC); Add("RBracket", 0xDD); Add("Quote", 0xDE);
    }

    public static IEnumerable<string> AllNames => VkToName.Values;

    public static string GetName(int vk) => VkToName.TryGetValue(vk, out var n) ? n : $"VK{vk:X2}";

    public static bool TryGetVk(string? name, out int vk)
    {
        vk = 0;
        if (string.IsNullOrWhiteSpace(name)) return false;
        name = name.Trim();
        if (NameToVk.TryGetValue(name, out vk)) return true;
        if (name.StartsWith("VK", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(name.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out vk) && vk is > 0 and < 256)
            return true;
        vk = 0;
        return false;
    }

    public static bool IsMouseButton(int vk) => vk is LButton or RButton or MButton or XButton1 or XButton2;

    public static bool IsModifier(int vk) => NormalizeModifier(vk) is Shift or Control or Alt or LWin;

    /// <summary>Collapses left/right variants: LShift→Shift, RCtrl→Ctrl, RWin→Win, etc.</summary>
    public static int NormalizeModifier(int vk) => vk switch
    {
        LShift or RShift => Shift,
        LControl or RControl => Control,
        LAlt or RAlt => Alt,
        RWin => LWin,
        _ => vk,
    };

    /// <summary>Number-row 1–8 or numpad 1–8 → index 0–7, else -1.</summary>
    public static int MenuIndexForKey(int vk) => vk switch
    {
        >= 0x31 and <= 0x38 => vk - 0x31,
        >= 0x61 and <= 0x68 => vk - 0x61,
        _ => -1,
    };
}
