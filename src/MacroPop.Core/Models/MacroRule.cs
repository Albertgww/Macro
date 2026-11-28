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

/// <summary>What the macro does once a rule's steps are done.</summary>
public enum RuleAfter
{
    /// <summary>Carry on from where it was.</summary>
    Continue,
    /// <summary>Start the macro again from its first step.</summary>
    RestartMacro,
    /// <summary>Stop the macro.</summary>
    StopMacro,
}

/// <summary>One "spot X,Y is (not) COLOR" check of a rule.</summary>
public sealed class RuleCheck
{
    public int X { get; set; }
    public int Y { get; set; }
    public CoordinateMode Mode { get; set; } = CoordinateMode.Absolute;
    /// <summary>Hex color, "#RRGGBB".</summary>
    public string Color { get; set; } = "#FFFFFF";
    /// <summary>Max per-channel difference still counted as a match (0–255).</summary>
    public int Tolerance { get; set; } = 10;
    /// <summary>True: the check holds when the pixel is NOT that color.</summary>
    public bool Not { get; set; }
    /// <summary>
    /// Set: an area check. X/Y is the area's top-left corner and the check holds when the area looks the same
    /// as when it was picked. Null: a one-pixel color check.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AreaSpec? Area { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsArea => Area is not null;

    public RuleCheck Clone()
    {
        var copy = (RuleCheck)MemberwiseClone();
        copy.Area = Area?.Clone();
        return copy;
    }

    /// <summary>Whether a pixel value satisfies the check. False when the color is not valid "#RRGGBB".</summary>
    public bool Matches(int rgb) =>
        WaitForPixelStep.TryParseColor(Color, out var want)
        && WaitForPixelStep.ColorsMatch(rgb, want, Tolerance) != Not;

    /// <summary>Area check: whether captured pixels (w × h, 0xRRGGBB) look the same (or not, with <see cref="Not"/>).</summary>
    public bool MatchesArea(int[] pixels, int w, int h) =>
        Area is { IsValid: true } a && (a.Compare(pixels, w, h, Tolerance) * 100 >= Math.Clamp(a.MatchPercent, 1, 100)) != Not;
}

/// <summary>
/// "IF pixel X,Y is COLOR [and/or more checks] THEN run SCRIPT", checked in the background while its macro runs.
/// Shown as a "variable" in the app. The cursor does not need to be over the pixels.
/// The first check lives in the rule's own X/Y/Color fields (older files have only that one); the rest are in <see cref="MoreChecks"/>.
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
    /// <summary>Set: the first check is an area check (see <see cref="RuleCheck.Area"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AreaSpec? Area { get; set; }
    /// <summary>More checks besides the first one.</summary>
    public List<RuleCheck> MoreChecks { get; set; } = new();
    /// <summary>False: every check must hold. True: any one check is enough.</summary>
    public bool MatchAny { get; set; }
    public int CheckMs { get; set; } = 100;
    public RuleRepeat Repeat { get; set; } = RuleRepeat.WhenItAppears;
    /// <summary>The spot must keep matching this long before the rule acts (0 = at once). Skips short flickers.</summary>
    public int HoldMs { get; set; }
    /// <summary>After acting, the rule waits this long before it can act again (0 = no wait).</summary>
    public int CooldownMs { get; set; }
    /// <summary>The rule acts at most this many times per run of the macro (0 = no limit).</summary>
    public int MaxTimes { get; set; }
    /// <summary>The rule ignores the spot for this long after the macro starts or restarts.</summary>
    public int StartDelayMs { get; set; }

    // ---- THEN
    /// <summary>The steps to run, written in <see cref="StepScript"/> text.</summary>
    public string Script { get; set; } = "";
    /// <summary>Pause the macro (and what it started) while the script runs; held keys are let go and pressed again after.</summary>
    public bool PauseMacro { get; set; } = true;
    /// <summary>Move the cursor back to where it was when the script is done.</summary>
    public bool ReturnCursor { get; set; } = true;
    /// <summary>What the macro does when the steps are done: carry on, start again from the top, or stop.</summary>
    public RuleAfter After { get; set; } = RuleAfter.Continue;

    /// <summary>Editor only: the rule's card is folded to its title line.</summary>
    public bool Collapsed { get; set; }

    public MacroRule Clone()
    {
        var copy = (MacroRule)MemberwiseClone();
        copy.MoreChecks = (MoreChecks ?? new()).Select(c => c.Clone()).ToList();
        copy.Area = Area?.Clone();
        return copy;
    }

    /// <summary>Whether a pixel value satisfies the first check. False when the color is not valid "#RRGGBB".</summary>
    public bool Matches(int rgb) => FirstCheck().Matches(rgb);

    /// <summary>The first check, as a separate object (changing it does not change the rule).</summary>
    public RuleCheck FirstCheck() => new() { X = X, Y = Y, Mode = Mode, Color = Color, Tolerance = Tolerance, Not = Not, Area = Area?.Clone() };

    /// <summary>Every check: the first one, then <see cref="MoreChecks"/>.</summary>
    public IEnumerable<RuleCheck> AllChecks()
    {
        yield return FirstCheck();
        if (MoreChecks is not null) foreach (var c in MoreChecks) yield return c;
    }

    /// <summary>Whether the rule's condition holds, given how to test one check (all of them, or any one).</summary>
    public bool Evaluate(Func<RuleCheck, bool> holds) =>
        MatchAny ? AllChecks().Any(holds) : AllChecks().All(holds);
}
