using MacroPop.Core.Models;

namespace MacroPop.App.ViewModels;

/// <summary>
/// One "this spot is (not) this color" line of a variable. The first line edits the rule's own fields;
/// the others edit an entry of <see cref="MacroRule.MoreChecks"/>.
/// </summary>
public sealed class CheckViewModel : ObservableObject
{
    private readonly RuleViewModel _owner;
    private readonly MacroRule _rule;
    private string _now = "";
    private bool _nowMatch;

    public CheckViewModel(RuleViewModel owner, MacroRule rule, RuleCheck? extra)
    {
        _owner = owner;
        _rule = rule;
        Extra = extra;
    }

    /// <summary>The variable this check belongs to.</summary>
    public RuleViewModel Owner => _owner;

    /// <summary>Null for the first check (stored on the rule itself).</summary>
    public RuleCheck? Extra { get; }
    public bool IsFirst => Extra is null;

    public int X
    {
        get => Extra?.X ?? _rule.X;
        set { if (Extra is null) _rule.X = value; else Extra.X = value; Changed(); }
    }

    public int Y
    {
        get => Extra?.Y ?? _rule.Y;
        set { if (Extra is null) _rule.Y = value; else Extra.Y = value; Changed(); }
    }

    public string Color
    {
        get => Extra?.Color ?? _rule.Color;
        set { if (Extra is null) _rule.Color = value ?? ""; else Extra.Color = value ?? ""; Changed(); }
    }

    public bool Not
    {
        get => Extra?.Not ?? _rule.Not;
        set { if (Extra is null) _rule.Not = value; else Extra.Not = value; Changed(); }
    }

    public CoordinateMode Mode => Extra?.Mode ?? _rule.Mode;

    /// <summary>This check as a model object (a copy for the first check).</summary>
    public RuleCheck AsCheck() => Extra ?? _rule.FirstCheck();

    /// <summary>Fill in the spot and its current color.</summary>
    public void PickSpot(int x, int y, int rgb)
    {
        if (Extra is null) { _rule.X = x; _rule.Y = y; _rule.Mode = CoordinateMode.Absolute; _rule.Color = $"#{rgb:X6}"; }
        else { Extra.X = x; Extra.Y = y; Extra.Mode = CoordinateMode.Absolute; Extra.Color = $"#{rgb:X6}"; }
        Raise(nameof(X));
        Raise(nameof(Y));
        Raise(nameof(Color));
        Changed();
    }

    // ------------------------------------------------------------------ live preview

    /// <summary>Live "now #RRGGBB · yes / no" line.</summary>
    public string Now { get => _now; private set => Set(ref _now, value); }
    public bool NowMatch { get => _nowMatch; private set => Set(ref _nowMatch, value); }
    public string NowColor { get; private set; } = "#000000";

    /// <summary>Read the spot now; returns whether the check holds.</summary>
    public bool ShowNow(Func<int, int, int> getPixel)
    {
        var c = AsCheck();
        if (c.Mode != CoordinateMode.Absolute) { Now = "Live check needs screen coordinates"; NowMatch = false; return false; }
        int rgb = getPixel(c.X, c.Y);
        bool valid = WaitForPixelStep.TryParseColor(c.Color, out _);
        bool match = valid && c.Matches(rgb);
        NowColor = $"#{rgb:X6}";
        Raise(nameof(NowColor));
        Now = "Now " + NowColor + " · " + (!valid ? "color must look like #RRGGBB" : match ? "YES" : "no");
        NowMatch = match;
        return match;
    }

    private void Changed() => _owner.CheckChanged();
}
