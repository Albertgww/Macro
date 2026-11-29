using System.Text.Json.Serialization;

namespace MacroPop.Core.Models;

public enum KeyAction { Press, Down, Up }

public enum MouseButton { Left, Right, Middle, X1, X2 }

public enum ButtonAction { Click, DoubleClick, Down, Up }

/// <summary>How X/Y coordinates of a mouse step are interpreted at playback time.</summary>
public enum CoordinateMode
{
    /// <summary>Screen pixels.</summary>
    Absolute,
    /// <summary>Offset from where the cursor was when the macro started.</summary>
    RelativeToCursor,
    /// <summary>Offset from the top-left corner of the foreground window when the macro started.</summary>
    RelativeToWindow,
}

/// <summary>
/// One step of a macro. Serialized polymorphically; the "type" property must be the
/// first property of each step object in hand-written JSON.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(KeyStep), "key")]
[JsonDerivedType(typeof(TextStep), "text")]
[JsonDerivedType(typeof(MouseClickStep), "click")]
[JsonDerivedType(typeof(MouseMoveStep), "move")]
[JsonDerivedType(typeof(MousePathStep), "path")]
[JsonDerivedType(typeof(ScrollStep), "scroll")]
[JsonDerivedType(typeof(WaitStep), "wait")]
[JsonDerivedType(typeof(WaitForKeyStep), "waitKey")]
[JsonDerivedType(typeof(WaitForPixelStep), "waitPixel")]
[JsonDerivedType(typeof(RunMacroStep), "run")]
[JsonDerivedType(typeof(IfStep), "if")]
[JsonDerivedType(typeof(EndIfStep), "endIf")]
[JsonDerivedType(typeof(ControlStep), "control")]
public abstract class MacroStep
{
    [JsonIgnore] public abstract string Kind { get; }

    /// <summary>Editor only: how many IF blocks this step is inside (see <see cref="StepBlocks.Layout"/>).</summary>
    [JsonIgnore] public int Depth { get; set; }
    /// <summary>Editor only: the step is inside a folded IF block.</summary>
    [JsonIgnore] public bool Hidden { get; set; }
    /// <summary>Editor only: an IF or END IF row.</summary>
    [JsonIgnore] public virtual bool IsBlock => false;
    /// <summary>Editor only: the fold arrow of an IF row ("" for other rows).</summary>
    [JsonIgnore] public virtual string FoldGlyph => "";
    /// <summary>Editor only: one entry per IF box around this row, for the box edges drawn beside it.</summary>
    [JsonIgnore] public int[] Bars => new int[Depth];
    /// <summary>Editor only: which part of an IF box this row is: 0 none, 1 open top (IF), 2 bottom (END IF), 3 folded IF.</summary>
    [JsonIgnore] public virtual int BoxPart => 0;

    /// <summary>One-line, human-readable summary used by the editor timeline.</summary>
    [JsonIgnore] public string Summary => Describe();

    public abstract string Describe();

    /// <summary>The pause this step adds (wait time or move time), editable right in the steps list; null for other steps.</summary>
    [JsonIgnore] public virtual int? DelayMs { get => null; set { } }
    [JsonIgnore] public bool HasDelay => DelayMs.HasValue;
    /// <summary>Text of the row in the steps list. Steps with a delay leave the time out: it has its own box.</summary>
    [JsonIgnore] public virtual string RowText => Describe();

    /// <summary>Step fields are value types or strings, so a shallow copy is a full copy (paths copy their points).</summary>
    public virtual MacroStep Clone() => (MacroStep)MemberwiseClone();

    public static IReadOnlyList<string> AllKinds { get; } =
        new[] { "Key", "Text", "Mouse Click", "Mouse Move", "Scroll", "Wait", "Wait for key", "Wait for pixel", "Run macro", IfOnceKind, IfWatchKind };

    /// <summary>Add-step choices that insert an IF block (an <see cref="IfStep"/> and its <see cref="EndIfStep"/>).</summary>
    public const string IfOnceKind = "IF (check here)", IfWatchKind = "IF (keep checking)";

    public static MacroStep Create(string kind) => kind switch
    {
        "Key" => new KeyStep(),
        "Text" => new TextStep(),
        "Mouse Click" => new MouseClickStep(),
        "Mouse Move" => new MouseMoveStep(),
        "Scroll" => new ScrollStep(),
        "Wait" => new WaitStep(),
        "Wait for key" => new WaitForKeyStep(),
        "Wait for pixel" => new WaitForPixelStep(),
        "Run macro" => new RunMacroStep(),
        IfOnceKind => new IfStep(),
        IfWatchKind => new IfStep { KeepChecking = true },
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown step kind"),
    };
}

public sealed class KeyStep : MacroStep
{
    public string Key { get; set; } = "A";
    public KeyAction Action { get; set; } = KeyAction.Press;

    public override string Kind => "Key";
    public override string Describe() => $"KEY      {Key} [{Action.ToString().ToUpperInvariant()}]";
}

public sealed class TextStep : MacroStep
{
    public string Text { get; set; } = "";
    /// <summary>Optional pause between characters, in ms.</summary>
    public int DelayPerCharMs { get; set; }

    public override string Kind => "Text";
    public override string Describe()
    {
        var oneLine = Text.Replace("\r", "").Replace("\n", "↵");
        if (oneLine.Length > 40) oneLine = oneLine[..40] + "…";
        return $"TEXT     \"{oneLine}\"";
    }
}

public sealed class MouseClickStep : MacroStep
{
    public MouseButton Button { get; set; } = MouseButton.Left;
    public ButtonAction Action { get; set; } = ButtonAction.Click;
    /// <summary>Null X/Y means "click wherever the cursor currently is".</summary>
    public int? X { get; set; }
    public int? Y { get; set; }
    public CoordinateMode Mode { get; set; } = CoordinateMode.Absolute;

    public override string Kind => "Mouse Click";
    public override string Describe()
    {
        var where = X.HasValue && Y.HasValue ? $" @ {X},{Y}{ModeSuffix(Mode)}" : "";
        return $"CLICK    {Button.ToString().ToUpperInvariant()} [{Action.ToString().ToUpperInvariant()}]{where}";
    }

    internal static string ModeSuffix(CoordinateMode m) => m switch
    {
        CoordinateMode.RelativeToCursor => " (cursor+)",
        CoordinateMode.RelativeToWindow => " (window+)",
        _ => "",
    };
}

public sealed class MouseMoveStep : MacroStep
{
    public int X { get; set; }
    public int Y { get; set; }
    public CoordinateMode Mode { get; set; } = CoordinateMode.Absolute;

    public override string Kind => "Mouse Move";
    public override string Describe() => $"MOVE     {X},{Y}{MouseClickStep.ModeSuffix(Mode)}";
}

/// <summary>One recorded cursor position of a <see cref="MousePathStep"/>, <see cref="T"/> ms after the path starts.</summary>
public sealed class PathPoint
{
    public int X { get; set; }
    public int Y { get; set; }
    public int T { get; set; }
}

/// <summary>
/// A recorded mouse movement between two actions, shown as one step. <see cref="DurationMs"/> is the whole
/// delay between those actions; changing it plays the same path faster or slower.
/// </summary>
public sealed class MousePathStep : MacroStep
{
    public List<PathPoint> Points { get; set; } = new();
    public CoordinateMode Mode { get; set; } = CoordinateMode.Absolute;
    /// <summary>Length of the path as recorded. Point times are relative to this.</summary>
    public int RecordedMs { get; set; }
    /// <summary>How long the path takes at speed 1.</summary>
    public int DurationMs { get; set; }

    public override string Kind => "Mouse Path";
    public override string Describe()
    {
        var end = Points.Count > 0 ? $" to {Points[^1].X},{Points[^1].Y}{MouseClickStep.ModeSuffix(Mode)}" : "";
        return $"MOVE     {DurationMs} ms{end}";
    }

    public override int? DelayMs { get => DurationMs; set => DurationMs = Math.Max(0, value ?? 0); }
    public override string RowText => Points.Count > 0
        ? $"MOVE     to {Points[^1].X},{Points[^1].Y}{MouseClickStep.ModeSuffix(Mode)}" : "MOVE";

    public override MacroStep Clone()
    {
        var copy = (MousePathStep)MemberwiseClone();
        copy.Points = Points.Select(p => new PathPoint { X = p.X, Y = p.Y, T = p.T }).ToList();
        return copy;
    }

    /// <summary>When point <paramref name="i"/> plays, in ms from the start of the path at speed 1.</summary>
    public double TimeOf(int i)
    {
        if (RecordedMs > 0) return Points[i].T * (double)DurationMs / RecordedMs;
        return Points.Count == 0 ? 0 : DurationMs * (i + 1.0) / Points.Count;
    }

    /// <summary>
    /// Replace every run of mouse moves and waits (with at least two moves, all in one coordinate mode)
    /// by a single path step. Other steps are kept as they are. Returns the same list when nothing changed.
    /// </summary>
    public static List<MacroStep> Collapse(List<MacroStep> steps)
    {
        List<MacroStep>? result = null;
        int i = 0;
        while (i < steps.Count)
        {
            if (steps[i] is not (MouseMoveStep or WaitStep)) { result?.Add(steps[i]); i++; continue; }
            int j = i;
            while (j < steps.Count && steps[j] is MouseMoveStep or WaitStep) j++;
            var moves = steps.Skip(i).Take(j - i).OfType<MouseMoveStep>().ToList();
            if (moves.Count >= 2 && moves.All(m => m.Mode == moves[0].Mode))
            {
                result ??= steps.Take(i).ToList();
                var path = new MousePathStep { Mode = moves[0].Mode };
                long t = 0;
                for (int k = i; k < j; k++)
                {
                    if (steps[k] is WaitStep w) t += Math.Max(0, w.Ms);
                    else if (steps[k] is MouseMoveStep m) path.Points.Add(new PathPoint { X = m.X, Y = m.Y, T = (int)Math.Min(t, int.MaxValue) });
                }
                path.RecordedMs = path.DurationMs = (int)Math.Min(t, int.MaxValue);
                result.Add(path);
            }
            else
                result?.AddRange(steps.Skip(i).Take(j - i));
            i = j;
        }
        return result ?? steps;
    }
}

public enum ControlAction { StopMacro, StopIf, StartIf, StopOtherMacro }

/// <summary>
/// A script line that stops things: "stop" (the macro the script belongs to), "stop if Name" / "start if Name"
/// (another IF box or variable stops or starts checking, for the rest of the run), or "stop Macro name"
/// (another running macro).
/// </summary>
public sealed class ControlStep : MacroStep
{
    public ControlAction Action { get; set; }
    /// <summary>The IF's name (stop if / start if) or the other macro's id (stop Macro name).</summary>
    public string Target { get; set; } = "";
    /// <summary>The other macro's name, for display.</summary>
    public string TargetName { get; set; } = "";

    /// <summary>Only made by scripts, so it is not in the editor's step list.</summary>
    public override string Kind => "Stop";

    public override string Describe() => Action switch
    {
        ControlAction.StopMacro => "STOP     this macro",
        ControlAction.StopIf => $"STOP     IF {Target}",
        ControlAction.StartIf => $"START    IF {Target}",
        _ => $"STOP     {(TargetName.Length > 0 ? TargetName : Target)}",
    };
}

/// <summary>Starts another macro. Not waiting = both run at the same time.</summary>
public sealed class RunMacroStep : MacroStep
{
    private string _macroId = "";
    /// <summary>
    /// The macro to run. Null is ignored: a drop-down whose list is being swapped writes null, and that must
    /// not cut the link.
    /// </summary>
    public string MacroId
    {
        get => _macroId;
        set { if (value is not null) _macroId = value; }
    }
    /// <summary>Name shown in the editor; kept in sync with the macro when the config loads.</summary>
    public string MacroName { get; set; } = "";
    /// <summary>Wait until that macro is done before the next step.</summary>
    public bool Wait { get; set; }

    public override string Kind => "Run macro";
    public override string Describe() =>
        $"RUN      {(MacroName.Length > 0 ? MacroName : "(pick a macro)")}{(Wait ? " (wait)" : " (same time)")}";
}

public sealed class ScrollStep : MacroStep
{
    /// <summary>Wheel delta. 120 = one notch up (or right when horizontal), -120 = one notch down.</summary>
    public int Delta { get; set; } = 120;
    public bool Horizontal { get; set; }

    public override string Kind => "Scroll";
    public override string Describe() => $"SCROLL   {(Horizontal ? "H " : "")}{Delta}";
}

public sealed class WaitStep : MacroStep
{
    public int Ms { get; set; } = 100;

    public override string Kind => "Wait";
    public override string Describe() => $"WAIT     {Ms} ms";
    public override int? DelayMs { get => Ms; set => Ms = Math.Max(0, value ?? 0); }
    public override string RowText => "WAIT";
}

public sealed class WaitForKeyStep : MacroStep
{
    public string Key { get; set; } = "Space";
    /// <summary>0 = wait forever (until the macro is stopped).</summary>
    public int TimeoutMs { get; set; }

    public override string Kind => "Wait for key";
    public override string Describe() => $"WAIT KEY {Key}{(TimeoutMs > 0 ? $" (max {TimeoutMs} ms)" : "")}";
}

public sealed class WaitForPixelStep : MacroStep
{
    public int X { get; set; }
    public int Y { get; set; }
    public CoordinateMode Mode { get; set; } = CoordinateMode.Absolute;
    /// <summary>Hex color, "#RRGGBB".</summary>
    public string Color { get; set; } = "#FFFFFF";
    /// <summary>Max per-channel difference still counted as a match (0–255).</summary>
    public int Tolerance { get; set; } = 10;
    /// <summary>0 = wait forever.</summary>
    public int TimeoutMs { get; set; } = 5000;
    public int PollMs { get; set; } = 50;

    public override string Kind => "Wait for pixel";
    public override string Describe() => $"WAIT PIX {Color} @ {X},{Y}{MouseClickStep.ModeSuffix(Mode)}";

    public static bool TryParseColor(string? s, out int rgb)
    {
        rgb = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim().TrimStart('#');
        return t.Length == 6 && int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out rgb);
    }

    public static bool ColorsMatch(int a, int b, int tolerance)
    {
        tolerance = Math.Clamp(tolerance, 0, 255);
        for (int shift = 0; shift <= 16; shift += 8)
        {
            int ca = (a >> shift) & 0xFF, cb = (b >> shift) & 0xFF;
            if (Math.Abs(ca - cb) > tolerance) return false;
        }
        return true;
    }
}

/// <summary>
/// The start of an IF block. The block is every step up to the matching <see cref="EndIfStep"/> (or the end of the
/// list when there is none), and blocks can sit inside blocks. "Check here" (the default): when the macro gets
/// here it looks at the screen once (or waits up to <see cref="WaitMs"/>), does the block if the checks hold and
/// skips it if not. <see cref="KeepChecking"/>: the macro skips the block and instead watches the screen in the
/// background for as long as it is inside the block around this IF (the whole run when it is not inside one);
/// when the checks hold it does the block, like a variable.
/// </summary>
public sealed class IfStep : MacroStep
{
    /// <summary>
    /// The checks (and, with <see cref="KeepChecking"/>, how it watches: repeat, hold, cooldown, pause, after).
    /// Its Name is the block's name. Its Script is not used: the block's steps are what it does.
    /// </summary>
    public MacroRule Rule { get; set; } = new() { ReturnCursor = false };
    /// <summary>False: check once when the macro gets here. True: keep checking in the background.</summary>
    public bool KeepChecking { get; set; }
    /// <summary>Check here only: wait up to this long for the checks to hold (0 = look once and move on).</summary>
    public int WaitMs { get; set; }

    public override string Kind => KeepChecking ? IfWatchKind : IfOnceKind;

    public override string Describe()
    {
        var r = Rule;
        var what = r.Name.Length > 0 ? r.Name
            : r.Area is { } a ? $"area {r.X},{r.Y} {a.W}×{a.H}{(r.Not ? " not" : "")} same"
            : $"{r.X},{r.Y} {(r.Not ? "not " : "")}{r.Color}";
        int more = r.MoreChecks?.Count ?? 0;
        if (more > 0 && r.Name.Length == 0) what += $" +{more}";
        var how = KeepChecking ? "keep checking" : WaitMs > 0 ? $"wait {WaitMs} ms" : "check here";
        return $"IF       {what} ({how}){(r.Enabled ? "" : " OFF")}";
    }

    public override bool IsBlock => true;
    public override string FoldGlyph => Rule.Collapsed ? "▸" : "▾";
    public override int BoxPart => Rule.Collapsed ? 3 : 1;

    public override MacroStep Clone()
    {
        var copy = (IfStep)MemberwiseClone();
        copy.Rule = Rule.Clone();
        copy.Rule.Id = MacroRule.NewId();
        return copy;
    }
}

/// <summary>The end of the IF block that is open before it. One without an IF does nothing.</summary>
public sealed class EndIfStep : MacroStep
{
    public override string Kind => "End if";
    public override bool IsBlock => true;
    public override int BoxPart => 2;
    public override string Describe() => "END IF";
}

/// <summary>Finds the IF blocks in a flat step list.</summary>
public static class StepBlocks
{
    /// <summary>
    /// For each <see cref="IfStep"/> at i: the index of its <see cref="EndIfStep"/>, or the list's length when it has
    /// none. -1 for every other step.
    /// </summary>
    public static int[] Ends(IReadOnlyList<MacroStep> steps)
    {
        var ends = new int[steps.Count];
        Array.Fill(ends, -1);
        var open = new Stack<int>();
        for (int i = 0; i < steps.Count; i++)
        {
            if (steps[i] is IfStep) open.Push(i);
            else if (steps[i] is EndIfStep && open.Count > 0) ends[open.Pop()] = i;
        }
        while (open.Count > 0) ends[open.Pop()] = steps.Count;
        return ends;
    }

    /// <summary>For the editor: set each step's <see cref="MacroStep.Depth"/> and <see cref="MacroStep.Hidden"/>.</summary>
    public static void Layout(IReadOnlyList<MacroStep> steps)
    {
        var open = new Stack<bool>(); // folded?
        int folded = 0;
        foreach (var s in steps)
        {
            if (s is EndIfStep && open.Count > 0)
            {
                bool f = open.Pop();
                if (f) folded--;
                s.Depth = open.Count;
                s.Hidden = f || folded > 0;
                continue;
            }
            s.Depth = open.Count;
            s.Hidden = folded > 0;
            if (s is IfStep i)
            {
                open.Push(i.Rule.Collapsed);
                if (i.Rule.Collapsed) folded++;
            }
        }
    }

    /// <summary>The index just past the block that starts at <paramref name="i"/> (its END IF included).</summary>
    public static int BlockEnd(IReadOnlyList<MacroStep> steps, int i)
    {
        if (i < 0 || i >= steps.Count || steps[i] is not IfStep) return i + 1;
        int end = Ends(steps)[i];
        return Math.Min(steps.Count, end + 1);
    }

    /// <summary>
    /// Where ▲ / ▼ moves the step at <paramref name="i"/> (an IF takes its whole block along). It passes one row
    /// you can see: a plain step, an IF or END IF line of an open box (so it goes into or out of that box), or a
    /// whole folded box at once (so it never vanishes inside a folded box). Returns the moved part's new first
    /// index, or -1 when it cannot move that way. <paramref name="count"/> is how many steps move.
    /// </summary>
    public static int MoveTarget(IReadOnlyList<MacroStep> steps, int i, int delta, out int count)
    {
        count = 0;
        if (i < 0 || i >= steps.Count || delta == 0) return -1;
        int end = BlockEnd(steps, i);
        count = end - i;
        var ends = Ends(steps);
        if (delta < 0)
        {
            if (i == 0) return -1;
            int j = i - 1;
            // The row above is inside a folded box (or is its END IF): go above the outermost such box.
            for (int p = 0; p < j; p++)
                if (steps[p] is IfStep { Rule.Collapsed: true } && ends[p] >= j && ends[p] < i) { j = p; break; }
            return j;
        }
        if (end >= steps.Count) return -1;
        int below = steps[end] is IfStep { Rule.Collapsed: true } ? BlockEnd(steps, end) : end + 1;
        return i + (below - end);
    }

    /// <summary>Move <paramref name="count"/> items at <paramref name="from"/> so the first lands at <paramref name="to"/>.</summary>
    public static void MoveRange<T>(IList<T> list, int from, int count, int to)
    {
        if (to == from || count <= 0) return;
        var part = new List<T>();
        for (int k = 0; k < count; k++) { part.Add(list[from]); list.RemoveAt(from); }
        for (int k = 0; k < count; k++) list.Insert(to + k, part[k]);
    }

    /// <summary>
    /// Give the IFs in copied steps new ids, so they never clash with the IFs of the macro they are pasted into.
    /// "Repeat until" links between the copied IFs follow the new ids; links to IFs that were not copied are kept.
    /// </summary>
    public static void FreshIds(IEnumerable<MacroStep> steps)
    {
        var rules = steps.OfType<IfStep>().Select(f => f.Rule)
            .SelectMany(r => new[] { r }.Concat(r.Then ?? new List<MacroRule>())).ToList();
        var map = new Dictionary<string, string>();
        foreach (var r in rules)
        {
            var fresh = MacroRule.NewId();
            if (!string.IsNullOrEmpty(r.Id)) map[r.Id] = fresh;
            r.Id = fresh;
        }
        foreach (var r in rules)
            if (r.UntilRuleId is { } u && map.TryGetValue(u, out var n)) r.UntilRuleId = n;
    }
}
