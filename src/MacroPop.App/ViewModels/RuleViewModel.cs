using MacroPop.Core.Models;

namespace MacroPop.App.ViewModels;

/// <summary>One "WHEN these spots show these colors, DO THIS" variable card in the macro editor.</summary>
public sealed class RuleViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private string _now = "";
    private bool _nowMatch;

    public RuleViewModel(MainViewModel owner, MacroRule rule)
    {
        _owner = owner;
        Rule = rule;
        rule.MoreChecks ??= new();
        Checks.Add(new CheckViewModel(this, rule, null));
        foreach (var c in rule.MoreChecks) Checks.Add(new CheckViewModel(this, rule, c));
    }

    public MacroRule Rule { get; }

    /// <summary>What has to be true: the first check plus any added ones.</summary>
    public System.Collections.ObjectModel.ObservableCollection<CheckViewModel> Checks { get; } = new();
    public bool HasManyChecks => Checks.Count > 1;

    public static IReadOnlyList<Choice<bool>> MatchChoices { get; } = new[]
    {
        new Choice<bool>(false, "ALL of these are true"),
        new Choice<bool>(true, "ANY one of these is true"),
    };

    public bool MatchAny { get => Rule.MatchAny; set { Rule.MatchAny = value; Changed(); } }

    /// <summary>Add another check (at the given spot, with its color now).</summary>
    public void AddCheck(int x, int y, int rgb)
    {
        var c = new RuleCheck { X = x, Y = y, Color = $"#{rgb:X6}", Tolerance = Rule.Tolerance, Mode = CoordinateMode.Absolute };
        Rule.MoreChecks.Add(c);
        Checks.Add(new CheckViewModel(this, Rule, c));
        Raise(nameof(HasManyChecks));
        Changed();
    }

    /// <summary>Add another check that watches a screen area.</summary>
    public void AddAreaCheck(int x, int y, AreaSpec area)
    {
        var c = new RuleCheck { X = x, Y = y, Area = area, Tolerance = Rule.Tolerance, Mode = CoordinateMode.Absolute };
        Rule.MoreChecks.Add(c);
        Checks.Add(new CheckViewModel(this, Rule, c));
        Raise(nameof(HasManyChecks));
        Changed();
    }

    /// <summary>Remove a check. Removing the first one moves the next one into its place; the last one stays.</summary>
    public void RemoveCheck(CheckViewModel check)
    {
        if (Checks.Count <= 1) return;
        if (check.IsFirst)
        {
            var next = Rule.MoreChecks[0];
            Rule.X = next.X; Rule.Y = next.Y; Rule.Mode = next.Mode; Rule.Color = next.Color; Rule.Tolerance = next.Tolerance; Rule.Not = next.Not; Rule.Area = next.Area;
            Rule.MoreChecks.RemoveAt(0);
        }
        else Rule.MoreChecks.Remove(check.Extra!);
        Checks.Clear();
        Checks.Add(new CheckViewModel(this, Rule, null));
        foreach (var c in Rule.MoreChecks) Checks.Add(new CheckViewModel(this, Rule, c));
        Raise(nameof(HasManyChecks));
        Changed();
    }

    /// <summary>A check's spot or color changed.</summary>
    internal void CheckChanged() => Changed();

    public sealed record Choice<T>(T Value, string Name)
    {
        public override string ToString() => Name;
    }

    public static IReadOnlyList<Choice<bool>> IsChoices { get; } = new[]
    {
        new Choice<bool>(false, "is"),
        new Choice<bool>(true, "is not"),
    };

    public static IReadOnlyList<Choice<RuleRepeat>> RepeatChoices { get; } = new[]
    {
        new Choice<RuleRepeat>(RuleRepeat.WhenItAppears, "Each time it shows up"),
        new Choice<RuleRepeat>(RuleRepeat.WhileTrue, "Over and over while it matches"),
        new Choice<RuleRepeat>(RuleRepeat.OncePerRun, "Only the first time"),
    };

    public static IReadOnlyList<Choice<RuleAfter>> AfterChoices { get; } = new[]
    {
        new Choice<RuleAfter>(RuleAfter.Continue, "Carry on where it was"),
        new Choice<RuleAfter>(RuleAfter.RestartMacro, "Start the macro again from the top"),
        new Choice<RuleAfter>(RuleAfter.StopMacro, "Stop the macro"),
    };

    public RuleAfter After { get => Rule.After; set { Rule.After = value; Changed(); } }
    public int HoldMs { get => Rule.HoldMs; set { Rule.HoldMs = Math.Max(0, value); Changed(); } }
    public int CooldownMs { get => Rule.CooldownMs; set { Rule.CooldownMs = Math.Max(0, value); Changed(); } }
    public int MaxTimes { get => Rule.MaxTimes; set { Rule.MaxTimes = Math.Max(0, value); Changed(); } }
    public int StartDelayMs { get => Rule.StartDelayMs; set { Rule.StartDelayMs = Math.Max(0, value); Changed(); } }

    /// <summary>The card shows only its title line.</summary>
    public bool Collapsed
    {
        get => Rule.Collapsed;
        set { if (Rule.Collapsed == value) return; Rule.Collapsed = value; Raise(); Raise(nameof(Expanded)); _owner.Edited(); }
    }
    public bool Expanded => !Rule.Collapsed;

    /// <summary>One line shown next to the title when the card is folded.</summary>
    public string Summary
    {
        get
        {
            int lines = Rule.Script.Split('\n').Count(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#'));
            var after = Rule.After switch
            {
                RuleAfter.RestartMacro => " · then restart",
                RuleAfter.StopMacro => " · then stop",
                _ => "",
            };
            int more = Rule.MoreChecks?.Count ?? 0;
            // One readable line: when <first spot> (+ the others) → steps, then only the options that are not default.
            var when = (Rule.Area is { } a
                           ? $"when area {Rule.X},{Rule.Y} {a.W}×{a.H} is {(Rule.Not ? "not " : "")}the same"
                           : $"when {Rule.X},{Rule.Y} is {(Rule.Not ? "not " : "")}{Rule.Color}")
                       + (more == 0 ? "" : $" +{more} ({(Rule.MatchAny ? "any" : "all")})");
            var extras = "";
            if (Rule.HoldMs > 0) extras += $" · hold {Rule.HoldMs}ms";
            if (Rule.CooldownMs > 0) extras += $" · wait {Rule.CooldownMs}ms";
            if (Rule.MaxTimes > 0) extras += $" · max {Rule.MaxTimes}×";
            return $"{(Rule.Enabled ? "" : "OFF · ")}{when} → {lines} step{(lines == 1 ? "" : "s")}{after}{extras}";
        }
    }

    public bool Enabled { get => Rule.Enabled; set { Rule.Enabled = value; Changed(); } }
    public string Name { get => Rule.Name; set { Rule.Name = value ?? ""; Changed(); } }

    /// <summary>How close each color must be; applies to every check.</summary>
    public int Tolerance
    {
        get => Rule.Tolerance;
        set
        {
            Rule.Tolerance = Math.Clamp(value, 0, 255);
            foreach (var c in Rule.MoreChecks) c.Tolerance = Rule.Tolerance;
            Changed();
        }
    }

    /// <summary>What X/Y are counted from; applies to every check.</summary>
    public CoordinateMode Mode
    {
        get => Rule.Mode;
        set
        {
            Rule.Mode = value;
            foreach (var c in Rule.MoreChecks) c.Mode = value;
            Changed();
        }
    }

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

    public string Title => Rule.Name.Length > 0 ? Rule.Name : "Variable";

    /// <summary>Live "Right now: WOULD RUN / would not run" line for the whole variable.</summary>
    public string Now { get => _now; private set => Set(ref _now, value); }
    public bool NowMatch { get => _nowMatch; private set => Set(ref _nowMatch, value); }

    public void ShowNow(Func<int, int, int> getPixel, Func<int, int, int, int, (int[]? Pixels, int W, int H)> capture)
    {
        var results = Checks.Select(c => c.ShowNow(getPixel, capture)).ToList();
        bool match = Rule.MatchAny ? results.Any(r => r) : results.All(r => r);
        Now = "Right now: " + (match ? "WOULD START" : "would not start")
              + (results.Count > 1 ? $" ({results.Count(r => r)} of {results.Count} true)" : "");
        NowMatch = match;
    }

    private void Changed()
    {
        Raise(nameof(Title));
        Raise(nameof(Summary));
        _owner.Edited();
    }
}
