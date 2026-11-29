namespace MacroPop.Core.Models;

public sealed class AppSettings
{
    public GeneralSettings General { get; set; } = new();
    public PopupSettings Popup { get; set; } = new();
    public TriggerSettings Trigger { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public RecordingSettings Recording { get; set; } = new();
}

public sealed class GeneralSettings
{
    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    /// <summary>The "How to use" tips on the Pop-up page were dismissed.</summary>
    public bool HideHowTo { get; set; }
    /// <summary>"dark" or "light".</summary>
    public string Theme { get; set; } = "dark";
    /// <summary>
    /// Custom colors on top of the theme: slot name (see <see cref="ThemeColors.Slots"/>) to "#RRGGBB".
    /// A slot that is not listed uses the theme's own color.
    /// </summary>
    public Dictionary<string, string> Colors { get; set; } = new();
    /// <summary>
    /// Background picture behind the windows (replaces the grid lines): a file name in the data folder's
    /// "backgrounds" folder, so configs stay portable. Empty = the plain grid background.
    /// </summary>
    public string BackgroundImage { get; set; } = "";
    /// <summary>How much the window background color is laid over the picture so text stays readable (0–0.9).</summary>
    public double BackgroundDim { get; set; } = 0.35;
    /// <summary>Picture size: 1 = just fills the window (edges cropped), 2 = twice as big, up to 4.</summary>
    public double BackgroundZoom { get; set; } = 1;
    /// <summary>Which part of the picture shows, 0 = left edge … 1 = right edge (0.5 = centered).</summary>
    public double BackgroundX { get; set; } = 0.5;
    /// <summary>Which part of the picture shows, 0 = top edge … 1 = bottom edge (0.5 = centered).</summary>
    public double BackgroundY { get; set; } = 0.5;
    /// <summary>Show the "getting started" card at the top of the main window.</summary>
    public bool ShowWelcome { get; set; } = true;
    /// <summary>Titles of the main-window sections that are folded shut (▸). All sections start open.</summary>
    public List<string> FoldedSections { get; set; } = new();
    /// <summary>Main window text size: "auto" (fits the window, stays readable) or a percentage like "115%".</summary>
    public string TextSize { get; set; } = "auto";
}

public sealed class PopupSettings
{
    public double Width { get; set; } = 400;
    public double Opacity { get; set; } = 0.95;
    public double FontSize { get; set; } = 12;
    /// <summary>"cursor" or "center".</summary>
    public string Position { get; set; } = "cursor";
    /// <summary>How long the trigger must be held before the pop-up shows.</summary>
    public int OpenDelayMs { get; set; } = 150;
    /// <summary>Maximum entries in the pop-up (5–8), including "More…".</summary>
    public int ItemCount { get; set; } = 8;
    public int AutoFadeMs { get; set; } = 3000;
    public bool ShowFlash { get; set; } = true;
    /// <summary>
    /// Speed of the pop-up's own pointer in games that lock the mouse cursor (pixels per mouse count, 0.1–5).
    /// </summary>
    public double LockedCursorSpeed { get; set; } = 1.0;
}

public enum TriggerMode { Hold, DoubleTap }

public sealed class TriggerSettings
{
    /// <summary>Hotkey string. Mouse Button 4 is "XButton1".</summary>
    public string Input { get; set; } = "XButton1";
    public TriggerMode Mode { get; set; } = TriggerMode.Hold;
    /// <summary>Releases shorter than this (and not over an item) are passed through as a normal tap.</summary>
    public int HoldThresholdMs { get; set; } = 300;
    public int DoubleTapWindowMs { get; set; } = 250;
}

public sealed class HotkeySettings
{
    public string Panic { get; set; } = "Pause";
    public string PassThroughToggle { get; set; } = "Ctrl+Alt+P";
    public string RecordToggle { get; set; } = "Ctrl+Alt+R";
}

public sealed class RecordingSettings
{
    /// <summary>Off by default: recordings keep mouse movement. Turn on to keep only clicks (each at its position).</summary>
    public bool IgnoreMouseMovement { get; set; }
    /// <summary>Mouse moves closer together than this are dropped.</summary>
    public int MinMoveIntervalMs { get; set; } = 15;
    /// <summary>Gaps shorter than this are not stored as Wait steps.</summary>
    public int MinWaitMs { get; set; } = 10;
    public CoordinateMode CoordinateMode { get; set; } = CoordinateMode.Absolute;
}
