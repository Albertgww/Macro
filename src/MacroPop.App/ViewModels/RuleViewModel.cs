using MacroPop.Core.Models;

namespace MacroPop.App.ViewModels;

/// <summary>One "WHEN these spots show these colors, DO THIS" variable card in the macro editor.</summary>
public sealed class RuleViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private string _now = "";
    private bool _nowMatch;

    public RuleViewModel(MainViewModel owner, MacroRule rule, RuleViewModel? parent = null, IfStep? step = null)
    {
        _owner = owner;
        Rule = rule;
        Parent = parent;
        Step = step;
        if (string.IsNullOrEmpty(rule.Id)) rule.Id = MacroRule.NewId();
        rule.MoreChecks ??= new();
        Checks.Add(new CheckViewModel(this, rule, null));
        foreach (var c in rule.MoreChecks) Checks.Add(new CheckViewModel(this, rule, c));
        if (rule.Then is { } then) foreach (var s in then) Stages.Add(new RuleViewModel(owner, s, this));
    }

    public MacroRule Rule { get; }

    // ------------------------------------------------------------------ IF block in the steps

    /// <summary>Set when this edits an IF block in the step list (its checks live in <see cref="Rule"/>).</summary>
    public IfStep? Step { get; }

    public static IReadOnlyList<Choice<bool>> HowChoices { get; } = new[]
    {
        new Choice<bool>(false, "Check once, when the macro gets here"),
        new Choice<bool>(true, "Keep checking (while in the block around it)"),
    };

    /// <summary>IF block: false = check once here, true = keep checking in the background.</summary>
    public bool KeepChecking
    {
        get => Step?.KeepChecking ?? false;
        set
        {
            if (Step is null || Step.KeepChecking == value) return;
            Step.KeepChecking = value;
            Raise();
            Raise(nameof(CheckHere));
            Changed();
        }
    }
    public bool CheckHere => !KeepChecking;

    /// <summary>IF block, check here: wait up to this long for it (0 = look once).</summary>
    public int WaitMs
    {
        get => Step?.WaitMs ?? 0;
        set { if (Step is null) return; Step.WaitMs = Math.Max(0, value); Changed(); }
    }

    // ------------------------------------------------------------------ THEN IF stages

    /// <summary>Set for a "THEN IF" stage: the IF card it belongs to.</summary>
    public RuleViewModel? Parent { get; }
    public bool IsStage => Parent is not null;
    public bool IsTop => Parent is null;

    /// <summary>Heading over the checks: "IF:" on the card, "THEN IF:" on a stage.</summary>
    public string IfLabel => IsStage ? $"THEN IF ({Parent!.Stages.IndexOf(this) + 2}):" : "IF:";

    /// <summary>The "THEN IF" stages, done in order after this card's steps.</summary>
    public System.Collections.ObjectModel.ObservableCollection<RuleViewModel> Stages { get; } = new();

    /// <summary>Add a "THEN IF" stage watching a spot (with its color now). It waits for it, then does its steps.</summary>
    public void AddStage(int x, int y, int rgb)
    {
        var s = new MacroRule
        {
            Name = "", X = x, Y = y, Color = $"#{rgb:X6}", Tolerance = Rule.Tolerance, CheckMs = Rule.CheckMs,
            Script = "click\nwait 500",
        };
        (Rule.Then ??= new()).Add(s);
        Stages.Add(new RuleViewModel(_owner, s, this));
        foreach (var st in Stages) st.Raise(nameof(IfLabel));
        Changed();
    }

    public void RemoveStage(RuleViewModel stage)
    {
        Rule.Then?.Remove(stage.Rule);
        if (Rule.Then is { Count: 0 }) Rule.Then = null;
        Stages.Remove(stage);
        foreach (var st in Stages) st.Raise(nameof(IfLabel));
        Changed();
    }

    /// <summary>Stages only: give up waiting after this long (0 = never).</summary>
    public int GiveUpMs { get => Rule.GiveUpMs; set { Rule.GiveUpMs = Math.Max(0, value); Changed(); } }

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

    /// <summary>An entry of the "Keep doing it until" drop-down; a null id is "just once".</summary>
    public sealed record UntilChoice(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>The "Repeat" choice that means "until a picture (or pixel) of its own shows".</summary>
    public const string UntilPicture = "@picture";

    /// <summary>"Just once", "until a new picture shows", then every other IF of this macro.</summary>
    public IReadOnlyList<UntilChoice> UntilChoices =>
        new[] { new UntilChoice(null, "Just once"), new UntilChoice(UntilPicture, "Until a picture shows (drag a box)") }
            .Concat(_owner.AllRuleVms.Where(r => r != this && r != Parent).Select(r => new UntilChoice(r.Rule.Id, $"Until \"{r.Title}\" sees its spot")))
            .ToList();

    /// <summary>
    /// What stops the repeating: <see cref="UntilPicture"/> (its own check), another IF's id, or null (the steps run once).
    /// </summary>
    public string? UntilRuleId
    {
        get => Rule.UntilCheck is not null ? UntilPicture : Rule.UntilRuleId;
        set
        {
            var v = string.IsNullOrEmpty(value) ? null : value;
            if (UntilRuleId == v) return;
            if (v == UntilPicture)
            {
                // A stand-in until the box is dragged: the IF's own first spot.
                Rule.UntilCheck = new RuleCheck { X = Rule.X, Y = Rule.Y, Mode = Rule.Mode, Color = Rule.Color, Tolerance = Rule.Tolerance };
                Rule.UntilRuleId = null;
                UntilIsNew = true;
            }
            else
            {
                Rule.UntilCheck = null;
                Rule.UntilRuleId = v;
            }
            _untilVm = null;
            Raise();
            RaiseUntilCheck();
            Changed();
        }
    }

    private CheckViewModel? _untilVm;
    /// <summary>The "until this picture shows" check, or null.</summary>
    public CheckViewModel? UntilCheckVm =>
        Rule.UntilCheck is { } c ? _untilVm ??= new CheckViewModel(this, Rule, c) : null;
    public bool HasUntilCheck => Rule.UntilCheck is not null;
    /// <summary>The until check was just made and its box is not dragged yet.</summary>
    public bool UntilIsNew { get; set; }

    private void RaiseUntilCheck()
    {
        Raise(nameof(UntilCheckVm));
        Raise(nameof(HasUntilCheck));
    }

    /// <summary>The list of other IFs changed (added, removed, renamed).</summary>
    internal void RefreshUntil()
    {
        if (Rule.UntilRuleId is { } id && !_owner.AllRuleVms.Any(r => r != this && r != Parent && r.Rule.Id == id)) Rule.UntilRuleId = null;
        Raise(nameof(UntilChoices));
        Raise(nameof(UntilRuleId));
        Raise(nameof(Summary));
        foreach (var s in Stages) s.RefreshUntil();
    }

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
            if (Rule.UntilCheck is { } uc)
                extras += uc.IsArea ? " · until picture" : $" · until {uc.X},{uc.Y}";
            else if (Rule.UntilRule(_owner.AllRuleVms.Select(r => r.Rule)) is { } u)
                extras += $" · until {(u.Name.Length > 0 ? u.Name : "Variable")}";
            if (Rule.Then is { Count: > 0 } then) extras += $" · +{then.Count} THEN IF";
            if (Rule.HoldMs > 0) extras += $" · hold {Rule.HoldMs}ms";
            if (Rule.CooldownMs > 0) extras += $" · wait {Rule.CooldownMs}ms";
            if (Rule.MaxTimes > 0) extras += $" · max {Rule.MaxTimes}×";
            return $"{(Rule.Enabled ? "" : "OFF · ")}{when} → {lines} step{(lines == 1 ? "" : "s")}{after}{extras}";
        }
    }

    public bool Enabled { get => Rule.Enabled; set { Rule.Enabled = value; Changed(); } }
    public string Name { get => Rule.Name; set { Rule.Name = value ?? ""; Changed(); _owner.RefreshRuleNames(this); } }

    /// <summary>How close each color must be; applies to every check.</summary>
    public int Tolerance
    {
        get => Rule.Tolerance;
        set
        {
            Rule.Tolerance = Math.Clamp(value, 0, 255);
            foreach (var c in Rule.MoreChecks) c.Tolerance = Rule.Tolerance;
            if (Rule.UntilCheck is { } u) u.Tolerance = Rule.Tolerance;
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

    public enum StepKind { Click, RightClick, DoubleClick, Move, Key, Type, Wait, RunMacro, StartMacro, StopMacro, StopIf, StartIf, StopOtherMacro }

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
        new Choice<StepKind>(StepKind.StopMacro, "Stop this macro"),
        new Choice<StepKind>(StepKind.StopIf, "Stop another IF (it stops checking)"),
        new Choice<StepKind>(StepKind.StartIf, "Start an IF again"),
        new Choice<StepKind>(StepKind.StopOtherMacro, "Stop another macro"),
    };

    private StepKind _addKind = StepKind.Click;
    /// <summary>The kind of step the "+ ADD" button puts at the end of the script.</summary>
    public StepKind AddKind
    {
        get => _addKind;
        set
        {
            if (!Set(ref _addKind, value)) return;
            Raise(nameof(AddNeedsMacro));
            Raise(nameof(AddNeedsIf));
            if (AddNeedsIf) { Raise(nameof(IfNames)); if (_addIf.Length == 0) AddIf = IfNames.FirstOrDefault() ?? ""; }
        }
    }

    public bool AddNeedsSpot => _addKind is StepKind.Click or StepKind.RightClick or StepKind.DoubleClick or StepKind.Move;
    public bool AddNeedsMacro => _addKind is StepKind.RunMacro or StepKind.StartMacro or StepKind.StopOtherMacro;
    public bool AddNeedsIf => _addKind is StepKind.StopIf or StepKind.StartIf;

    private string _addMacro = "";
    public string AddMacro { get => _addMacro; set { if (value is not null) Set(ref _addMacro, value); } }

    /// <summary>The names of the macro's other IFs, for "stop if" / "start if" (IFs without a name can't be picked).</summary>
    public IReadOnlyList<string> IfNames => _owner.AllRuleVms
        .Where(r => r != this && r.Rule.Name.Trim().Length > 0)
        .Select(r => r.Rule.Name.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private string _addIf = "";
    public string AddIf { get => _addIf; set { if (value is not null) Set(ref _addIf, value); } }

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
            StepKind.StopMacro => "stop",
            StepKind.StopIf => "stop if " + _addIf,
            StepKind.StartIf => "start if " + _addIf,
            StepKind.StopOtherMacro => "stop " + _addMacro,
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
            var r = StepScript.Parse(Rule.Script, _owner.FindMacroIdByName, _owner.HasIfNamed);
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
        UntilCheckVm?.ShowNow(getPixel, capture);
        foreach (var s in Stages) s.ShowNow(getPixel, capture);
    }

    private void Changed()
    {
        Raise(nameof(Title));
        Raise(nameof(Summary));
        Parent?.Changed();
        _owner.Edited();
        if (Step is not null) _owner.RelayoutSteps(); // its row shows its checks and how it checks
    }
}
