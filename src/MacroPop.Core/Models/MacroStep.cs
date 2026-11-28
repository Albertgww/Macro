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
public abstract class MacroStep
{
    [JsonIgnore] public abstract string Kind { get; }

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
        new[] { "Key", "Text", "Mouse Click", "Mouse Move", "Scroll", "Wait", "Wait for key", "Wait for pixel", "Run macro" };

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
