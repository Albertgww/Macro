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
[JsonDerivedType(typeof(ScrollStep), "scroll")]
[JsonDerivedType(typeof(WaitStep), "wait")]
[JsonDerivedType(typeof(WaitForKeyStep), "waitKey")]
[JsonDerivedType(typeof(WaitForPixelStep), "waitPixel")]
public abstract class MacroStep
{
    [JsonIgnore] public abstract string Kind { get; }

    /// <summary>One-line, human-readable summary used by the editor timeline.</summary>
    [JsonIgnore] public string Summary => Describe();

    public abstract string Describe();

    /// <summary>All step fields are value types or strings, so a shallow copy is a full copy.</summary>
    public MacroStep Clone() => (MacroStep)MemberwiseClone();

    public static IReadOnlyList<string> AllKinds { get; } =
        new[] { "Key", "Text", "Mouse Click", "Mouse Move", "Scroll", "Wait", "Wait for key", "Wait for pixel" };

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
