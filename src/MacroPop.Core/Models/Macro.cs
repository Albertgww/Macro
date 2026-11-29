namespace MacroPop.Core.Models;

public sealed class PlaybackOptions
{
    /// <summary>Playback speed multiplier. 2.0 = twice as fast (waits are halved).</summary>
    public double Speed { get; set; } = 1.0;
    /// <summary>How many times to run the steps. Ignored when <see cref="LoopUntilStopped"/> is set.</summary>
    public int LoopCount { get; set; } = 1;
    public bool LoopUntilStopped { get; set; }
    /// <summary>Keep looping while the key that launched the macro is still held down.</summary>
    public bool RepeatWhileHeld { get; set; }

    public PlaybackOptions Clone() => (PlaybackOptions)MemberwiseClone();

    public static double ClampSpeed(double s) => double.IsFinite(s) ? Math.Clamp(s, 0.1, 10.0) : 1.0;
}

public sealed class Macro
{
    public string Id { get; set; } = NewId();
    public string Name { get; set; } = "New macro";
    /// <summary>An emoji / short text, or a path to an image (relative paths resolve against the "icons" folder).</summary>
    public string Icon { get; set; } = "▶";
    public string ProfileId { get; set; } = Profile.GlobalId;
    /// <summary>Null or empty = shown in every mode of the profile.</summary>
    public string? Mode { get; set; }
    public string Group { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    /// <summary>No longer used (pinning was removed); kept so older files still load.</summary>
    public bool Pinned { get; set; }
    public int Order { get; set; }
    /// <summary>Optional direct hotkey, e.g. "Ctrl+Alt+1" or "F13".</summary>
    public string? Hotkey { get; set; }
    /// <summary>
    /// Size of the screen the positions were made on. Playback stretches them to the current screen
    /// (see <see cref="ScreenScale"/>), so the macro works on any resolution. Null = unknown, no stretching.
    /// </summary>
    public int? ScreenWidth { get; set; }
    public int? ScreenHeight { get; set; }
    public PlaybackOptions Playback { get; set; } = new();
    public List<MacroStep> Steps { get; set; } = new();
    /// <summary>
    /// Old (1.9 and earlier) IF → DO variables. They move into the step list as "keep checking" IF boxes when the
    /// config loads (see <see cref="MoveRulesIntoSteps"/>), so this is normally empty.
    /// </summary>
    public List<MacroRule> Rules { get; set; } = new();

    /// <summary>Every IF in this macro: old variables and the IF boxes in the step list.</summary>
    public IEnumerable<MacroRule> AllRules() => Rules.Concat(Steps.OfType<IfStep>().Select(f => f.Rule));

    /// <summary>
    /// Turn the old variables into "keep checking" IF boxes at the top of the step list. A box there watches for
    /// the whole run, like a variable did, and keeps its checks, script, Repeat, THEN IFs and options.
    /// </summary>
    public bool MoveRulesIntoSteps()
    {
        if (Rules is not { Count: > 0 }) return false;
        var boxes = new List<MacroStep>();
        foreach (var r in Rules)
        {
            boxes.Add(new IfStep { KeepChecking = true, Rule = r });
            boxes.Add(new EndIfStep());
        }
        Steps.InsertRange(0, boxes);
        Rules.Clear();
        return true;
    }
    /// <summary>Old (1.5 preview) color watcher; turned into a rule when the config loads.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ColorWatcher? Watcher { get; set; }
    public int UsageCount { get; set; }
    public DateTime? LastUsedUtc { get; set; }
    /// <summary>When the steps were last replaced by a new recording.</summary>
    public DateTime? UpdatedUtc { get; set; }

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Re-recorded and not played since: shown as "UPDATED" in the pop-up and the library.</summary>
    /// <summary>Library display only: 1 when this row shows as a part under a combined macro.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int ListDepth { get; set; }
    /// <summary>Library display only: "▸"/"▾" on a combined macro whose parts can be shown, else "".</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string PartsArrow { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool RecentlyUpdated => UpdatedUtc is { } u && (LastUsedUtc is null || LastUsedUtc < u);

    /// <summary>Replace the steps with a fresh recording and mark the macro as updated.</summary>
    public void ReplaceSteps(List<MacroStep> steps, DateTime nowUtc, (int W, int H)? screen = null)
    {
        // A fresh recording is in this screen's pixels. The rules (and their scripts) keep the macro's own
        // coordinates, so the new steps are turned into those instead.
        if (screen is { W: > 0, H: > 0 } s)
        {
            EnsureScreenSize(s);
            ScreenScale.For(this, s).InvertSteps(steps);
        }
        Steps = steps;
        UpdatedUtc = nowUtc;
    }

    /// <summary>Record the screen size if the macro has none yet (macros made before sizes were saved).</summary>
    public void EnsureScreenSize((int W, int H) screen)
    {
        if (ScreenWidth is > 0 && ScreenHeight is > 0) return;
        if (screen.W <= 0 || screen.H <= 0) return;
        ScreenWidth = screen.W;
        ScreenHeight = screen.H;
    }

    /// <summary>Comma-separated view of <see cref="Tags"/> for simple editing.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string TagsText
    {
        get => string.Join(", ", Tags);
        set => Tags = (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                   .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public Macro Clone(bool newId)
    {
        var copy = (Macro)MemberwiseClone();
        copy.Id = newId ? NewId() : Id;
        copy.Tags = new List<string>(Tags);
        copy.Playback = Playback.Clone();
        copy.Steps = Steps.Select(s => s.Clone()).ToList();
        copy.Watcher = Watcher?.Clone();
        copy.Rules = Rules.Select(r => r.Clone()).ToList();
        if (newId)
        {
            copy.UsageCount = 0;
            copy.LastUsedUtc = null;
            copy.UpdatedUtc = null;
            copy.Hotkey = null; // a duplicate must not steal the original's hotkey
        }
        return copy;
    }

    /// <summary>Rough playback duration of one loop at speed 1, ignoring wait-for steps.</summary>
    public int EstimatedDurationMs() =>
        Steps.Sum(s => s switch
        {
            WaitStep w => w.Ms,
            MousePathStep p => p.DurationMs,
            TextStep t => t.DelayPerCharMs * t.Text.Length,
            _ => 0,
        });
}
