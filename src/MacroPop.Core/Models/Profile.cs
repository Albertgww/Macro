namespace MacroPop.Core.Models;

/// <summary>
/// A folder of macros (called a profile in the config file). Its macros show in the pop-up while one of its apps
/// is in front; the Global folder covers every other app.
/// </summary>
public sealed class Profile
{
    public const string GlobalId = "global";

    public string Id { get; set; } = Macro.NewId();
    public string Name { get; set; } = "New folder";
    /// <summary>Process names this profile applies to, e.g. "notepad" or "notepad.exe" (case-insensitive).</summary>
    public List<string> Processes { get; set; } = new();
    /// <summary>Optional extra filter: the window title must contain this text.</summary>
    public string? TitleContains { get; set; }
    /// <summary>When false, the trigger passes straight through in this profile's apps.</summary>
    public bool PopupEnabled { get; set; } = true;
    /// <summary>User-defined modes, e.g. "Building", "Farming".</summary>
    public List<string> Modes { get; set; } = new();
    public string? ActiveMode { get; set; }
    /// <summary>Optional hotkey that cycles <see cref="ActiveMode"/>.</summary>
    public string? ModeHotkey { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsGlobal => Id == GlobalId;

    [System.Text.Json.Serialization.JsonIgnore]
    public string ProcessesText
    {
        get => string.Join(", ", Processes);
        set => Processes = (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string ModesText
    {
        get => string.Join(", ", Modes);
        set
        {
            Modes = (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                 .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (ActiveMode is not null && !Modes.Contains(ActiveMode, StringComparer.OrdinalIgnoreCase))
                ActiveMode = Modes.FirstOrDefault();
            ActiveMode ??= Modes.FirstOrDefault();
        }
    }

    /// <summary>Switch to the next mode (wraps around). Returns the new mode, or null when there are no modes.</summary>
    public string? CycleMode()
    {
        if (Modes.Count == 0) { ActiveMode = null; return null; }
        int i = ActiveMode is null ? -1 : Modes.FindIndex(m => string.Equals(m, ActiveMode, StringComparison.OrdinalIgnoreCase));
        ActiveMode = Modes[(i + 1) % Modes.Count];
        return ActiveMode;
    }

    public static Profile CreateGlobal() => new() { Id = GlobalId, Name = "Global" };
}
