using MacroPop.Core.Models;

namespace MacroPop.App.ViewModels;

/// <summary>One "WHEN this spot is this color, DO THIS" rule card in the macro editor.</summary>
public sealed class RuleViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private string _now = "";
    private bool _nowMatch;

    public RuleViewModel(MainViewModel owner, MacroRule rule)
    {
        _owner = owner;
        Rule = rule;
    }

    public MacroRule Rule { get; }

    public sealed record Choice<T>(T Value, string Name)
    {
        public override string ToString() => Name;
    }

    public static IReadOnlyList<Choice<bool>> IsChoices { get; } = new[]
    {
        new Choice<bool>(false, "is this color"),
        new Choice<bool>(true, "is not this color"),
    };

    public static IReadOnlyList<Choice<RuleRepeat>> RepeatChoices { get; } = new[]
    {
        new Choice<RuleRepeat>(RuleRepeat.WhenItAppears, "Each time it shows up"),
        new Choice<RuleRepeat>(RuleRepeat.WhileTrue, "Over and over while it matches"),
        new Choice<RuleRepeat>(RuleRepeat.OncePerRun, "Only the first time"),
    };

    public bool Enabled { get => Rule.Enabled; set { Rule.Enabled = value; Changed(); } }
    public string Name { get => Rule.Name; set { Rule.Name = value ?? ""; Changed(); } }
    public int X { get => Rule.X; set { Rule.X = value; Changed(); } }
    public int Y { get => Rule.Y; set { Rule.Y = value; Changed(); } }
    public CoordinateMode Mode { get => Rule.Mode; set { Rule.Mode = value; Changed(); } }
    public string Color { get => Rule.Color; set { Rule.Color = value ?? ""; Changed(); } }
    public int Tolerance { get => Rule.Tolerance; set { Rule.Tolerance = Math.Clamp(value, 0, 255); Changed(); } }
    public bool Not { get => Rule.Not; set { Rule.Not = value; Changed(); } }
    public int CheckMs { get => Rule.CheckMs; set { Rule.CheckMs = Math.Max(10, value); Changed(); } }
    public RuleRepeat Repeat { get => Rule.Repeat; set { Rule.Repeat = value; Changed(); } }
    public bool PauseMacro { get => Rule.PauseMacro; set { Rule.PauseMacro = value; Changed(); } }
    public bool ReturnCursor { get => Rule.ReturnCursor; set { Rule.ReturnCursor = value; Changed(); } }

    // ------------------------------------------------------------------ what it does

    public string Script
    {
        get => Rule.Script;
        set
        {
            Rule.Script = value ?? "";
            Changed();
            RefreshErrors();
        }
    }

    public enum StepKind { Click, RightClick, DoubleClick, Move, Key, Type, Wait, RunMacro, StartMacro }

    public static IReadOnlyList<Choice<StepKind>> StepKinds { get; } = new[]
    {
        new Choice<StepKind>(StepKind.Click, "Click (pick the spot)"),
        new Choice<StepKind>(StepKind.RightClick, "Right click (pick the spot)"),
        new Choice<StepKind>(StepKind.DoubleClick, "Double click (pick the spot)"),
        new Choice<StepKind>(StepKind.Move, "Move mouse (pick the spot)"),
        new Choice<StepKind>(StepKind.Key, "Press a key"),
        new Choice<StepKind>(StepKind.Type, "Type text"),
        new Choice<StepKind>(StepKind.Wait, "Wait"),
        new Choice<StepKind>(StepKind.RunMacro, "Run a macro (wait for it)"),
        new Choice<StepKind>(StepKind.StartMacro, "Start a macro (same time)"),
    };

    private StepKind _addKind = StepKind.Click;
    /// <summary>The kind of step the "+ ADD" button puts at the end of the script.</summary>
    public StepKind AddKind
    {
        get => _addKind;
        set { if (Set(ref _addKind, value)) Raise(nameof(AddNeedsMacro)); }
    }

    public bool AddNeedsSpot => _addKind is StepKind.Click or StepKind.RightClick or StepKind.DoubleClick or StepKind.Move;
    public bool AddNeedsMacro => _addKind is StepKind.RunMacro or StepKind.StartMacro;

    private string _addMacro = "";
    public string AddMacro { get => _addMacro; set { if (value is not null) Set(ref _addMacro, value); } }

    /// <summary>The line "+ ADD" writes; <paramref name="spot"/> is the picked spot for mouse steps.</summary>
    public string NewLine((int X, int Y)? spot = null)
    {
        var at = spot is { } p ? $" {p.X},{p.Y}" : "";
        return _addKind switch
        {
            StepKind.Click => "click" + at,
            StepKind.RightClick => "click right" + at,
            StepKind.DoubleClick => "double" + at,
            StepKind.Move => "move" + at,
            StepKind.Key => "key E",
            StepKind.Type => "type hello",
            StepKind.Wait => "wait 1000",
            StepKind.RunMacro => "run " + _addMacro,
            _ => "start " + _addMacro,
        };
    }

    /// <summary>Put a line at the end of the script.</summary>
    public void AppendLine(string line)
    {
        var s = Rule.Script.TrimEnd();
        Script = s.Length == 0 ? line : s + "\n" + line;
        Raise(nameof(Script));
    }

    /// <summary>Problems, one per line; empty when it is fine.</summary>
    public string ScriptErrors
    {
        get
        {
            var r = StepScript.Parse(Rule.Script, _owner.FindMacroIdByName);
            if (!r.Ok) return string.Join("\n", r.Errors.Select(e => e.StartsWith("line ") ? "Line " + e[5..] : e));
            return r.Steps.Count == 0 ? "Nothing to do yet: add a step below." : "";
        }
    }

    public bool HasErrors => ScriptErrors.Length > 0;

    public void RefreshErrors()
    {
        Raise(nameof(ScriptErrors));
        Raise(nameof(HasErrors));
    }

    // ------------------------------------------------------------------ live preview

    public string Title => Rule.Name.Length > 0 ? Rule.Name : "Rule";

    /// <summary>Live "Right now: #RRGGBB · matches" line, so you can see whether the rule would run.</summary>
    public string Now { get => _now; private set => Set(ref _now, value); }
    public bool NowMatch { get => _nowMatch; private set => Set(ref _nowMatch, value); }
    public string NowColor { get; private set; } = "#000000";

    public void ShowNow(Func<int, int, int> getPixel)
    {
        if (Rule.Mode != CoordinateMode.Absolute) { Now = "Live check works with screen coordinates only"; NowMatch = false; return; }
        int rgb = getPixel(Rule.X, Rule.Y);
        bool valid = WaitForPixelStep.TryParseColor(Rule.Color, out _);
        bool match = valid && Rule.Matches(rgb);
        NowColor = $"#{rgb:X6}";
        Raise(nameof(NowColor));
        Now = "Right now: " + NowColor + " · " + (!valid ? "color must look like #RRGGBB" : match ? "WOULD RUN" : "would not run");
        NowMatch = match;
    }

    /// <summary>Fill in the spot and its current color.</summary>
    public void PickSpot(int x, int y, int rgb)
    {
        Rule.X = x;
        Rule.Y = y;
        Rule.Mode = CoordinateMode.Absolute;
        Rule.Color = $"#{rgb:X6}";
        Raise(nameof(X));
        Raise(nameof(Y));
        Raise(nameof(Mode));
        Raise(nameof(Color));
        Changed();
    }

    private void Changed()
    {
        Raise(nameof(Title));
        _owner.Edited();
    }
}
