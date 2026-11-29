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

    // ------------------------------------------------------------------ area checks

    /// <summary>The area this check watches, or null for a one-pixel color check.</summary>
    public AreaSpec? Area
    {
        get => Extra is null ? _rule.Area : Extra.Area;
        private set { if (Extra is null) _rule.Area = value; else Extra.Area = value; }
    }

    public bool IsArea => Area is not null;
    public bool IsPixel => Area is null;
    public string AreaSize => Area is { } a ? $"{a.W}×{a.H}" : "";

    /// <summary>How much of the area must look the same, in percent.</summary>
    public int MatchPercent
    {
        get => Area?.MatchPercent ?? 90;
        set { if (Area is { } a) { a.MatchPercent = Math.Clamp(value, 1, 100); Changed(); } }
    }

    /// <summary>The remembered area as a small blocky picture.</summary>
    public System.Windows.Media.ImageSource? AreaThumb
    {
        get
        {
            if (Area is not { IsValid: true } a || AreaPattern.Decode(a.Data) is not { } g) return null;
            var bmp = new System.Windows.Media.Imaging.WriteableBitmap(a.Cols, a.Rows, 96, 96, System.Windows.Media.PixelFormats.Rgb24, null);
            bmp.WritePixels(new System.Windows.Int32Rect(0, 0, a.Cols, a.Rows), g, a.Cols * 3, 0);
            bmp.Freeze();
            return bmp;
        }
    }

    /// <summary>Make this an area check: the area's top-left corner, size and what it looks like.</summary>
    public void SetArea(int x, int y, AreaSpec area)
    {
        if (Area is { } old) area.MatchPercent = old.MatchPercent;
        if (Extra is null) { _rule.X = x; _rule.Y = y; _rule.Mode = CoordinateMode.Absolute; }
        else { Extra.X = x; Extra.Y = y; Extra.Mode = CoordinateMode.Absolute; }
        Area = area;
        RaiseKind();
        Changed();
    }

    private void RaiseKind()
    {
        Raise(nameof(X)); Raise(nameof(Y)); Raise(nameof(Color));
        Raise(nameof(Area)); Raise(nameof(IsArea)); Raise(nameof(IsPixel));
        Raise(nameof(AreaSize)); Raise(nameof(AreaThumb)); Raise(nameof(MatchPercent));
    }

    /// <summary>This check as a model object (a copy for the first check).</summary>
    public RuleCheck AsCheck() => Extra ?? _rule.FirstCheck();

    /// <summary>Fill in the spot and its current color.</summary>
    public void PickSpot(int x, int y, int rgb)
    {
        if (Extra is null) { _rule.X = x; _rule.Y = y; _rule.Mode = CoordinateMode.Absolute; _rule.Color = $"#{rgb:X6}"; }
        else { Extra.X = x; Extra.Y = y; Extra.Mode = CoordinateMode.Absolute; Extra.Color = $"#{rgb:X6}"; }
        Area = null; // picking a spot makes it a pixel check again
        RaiseKind();
        Changed();
    }

    // ------------------------------------------------------------------ live preview

    /// <summary>Live "now #RRGGBB · yes / no" line.</summary>
    public string Now { get => _now; private set => Set(ref _now, value); }
    public bool NowMatch { get => _nowMatch; private set => Set(ref _nowMatch, value); }
    public string NowColor { get; private set; } = "#000000";

    /// <summary>The swatch redraws only when its color really changes (the live check runs 4 times a second).</summary>
    private void SetNowColor(string c)
    {
        if (c == NowColor) return;
        NowColor = c;
        Raise(nameof(NowColor));
    }

    /// <summary>Read the spot now; returns whether the check holds.</summary>
    public bool ShowNow(Func<int, int, int> getPixel, Func<int, int, int, int, (int[]? Pixels, int W, int H)> capture)
    {
        var c = AsCheck();
        if (c.Mode != CoordinateMode.Absolute) { Now = "Live check needs screen coordinates"; NowMatch = false; return false; }
        if (c.Area is { } a)
        {
            var (px, w, h) = capture(c.X, c.Y, a.W, a.H);
            double same = px is null ? 0 : a.Compare(px, w, h, c.Tolerance);
            bool hold = px is not null && c.MatchesArea(px, w, h);
            SetNowColor(hold ? "#3399FF" : "#000000");
            Now = px is null ? "Can't read that area" : $"Now {same * 100:0}% the same · {(hold ? "YES" : "no")}";
            NowMatch = hold;
            return hold;
        }
        int rgb = getPixel(c.X, c.Y);
        bool valid = WaitForPixelStep.TryParseColor(c.Color, out _);
        bool match = valid && c.Matches(rgb);
        SetNowColor($"#{rgb:X6}");
        Now = "Now " + NowColor + " · " + (!valid ? "color must look like #RRGGBB" : match ? "YES" : "no");
        NowMatch = match;
        return match;
    }

    private void Changed() => _owner.CheckChanged();
}
