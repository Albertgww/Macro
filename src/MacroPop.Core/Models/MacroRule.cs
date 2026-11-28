namespace MacroPop.Core.Models;

/// <summary>When a rule's script runs again.</summary>
public enum RuleRepeat
{
    /// <summary>Each time the condition becomes true (it must turn false before it runs again).</summary>
    WhenItAppears,
    /// <summary>Again after every check while the condition stays true.</summary>
    WhileTrue,
    /// <summary>Only the first time per run of the macro.</summary>
    OncePerRun,
}

/// <summary>
/// "IF pixel X,Y is COLOR THEN run SCRIPT", checked in the background while its macro runs.
/// The cursor does not need to be over the pixel.
/// </summary>
public sealed class MacroRule
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "";

    // ---- IF
    public int X { get; set; }
    public int Y { get; set; }
    public CoordinateMode Mode { get; set; } = CoordinateMode.Absolute;
    /// <summary>Hex color, "#RRGGBB".</summary>
    public string Color { get; set; } = "#FFFFFF";
    /// <summary>Max per-channel difference still counted as a match (0–255).</summary>
    public int Tolerance { get; set; } = 10;
    /// <summary>True: the rule fires when the pixel is NOT that color.</summary>
    public bool Not { get; set; }
    public int CheckMs { get; set; } = 100;
    public RuleRepeat Repeat { get; set; } = RuleRepeat.WhenItAppears;

    // ---- THEN
    /// <summary>The steps to run, written in <see cref="StepScript"/> text.</summary>
    public string Script { get; set; } = "";
    /// <summary>Pause the macro (and what it started) while the script runs; held keys are let go and pressed again after.</summary>
    public bool PauseMacro { get; set; } = true;
    /// <summary>Move the cursor back to where it was when the script is done.</summary>
    public bool ReturnCursor { get; set; } = true;

    public MacroRule Clone() => (MacroRule)MemberwiseClone();

    /// <summary>Whether a pixel value satisfies the condition. False when the color is not valid "#RRGGBB".</summary>
    public bool Matches(int rgb) =>
        WaitForPixelStep.TryParseColor(Color, out var want)
        && WaitForPixelStep.ColorsMatch(rgb, want, Tolerance) != Not;
}
