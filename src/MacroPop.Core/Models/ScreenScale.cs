namespace MacroPop.Core.Models;

/// <summary>
/// Macros remember the screen size they were made on (<see cref="Macro.ScreenWidth"/> / <see cref="Macro.ScreenHeight"/>).
/// When one plays on a screen of another size, every position (clicks, moves, paths, pixel checks) is stretched
/// to fit, so a shared macro lands on the same spots on any resolution. Width and height scale separately.
/// </summary>
public readonly record struct ScreenScale(double X, double Y)
{
    public static readonly ScreenScale None = new(1, 1);

    public bool IsNone => Math.Abs(X - 1) < 1e-9 && Math.Abs(Y - 1) < 1e-9;

    /// <summary>Factor from the macro's own coordinates to a screen of the given size (1 when either is unknown).</summary>
    public static ScreenScale For(Macro macro, (int W, int H) screen) =>
        macro.ScreenWidth is int w and > 0 && macro.ScreenHeight is int h and > 0 && screen.W > 0 && screen.H > 0
            ? new ScreenScale((double)screen.W / w, (double)screen.H / h)
            : None;

    /// <summary>Macro coordinates to screen coordinates.</summary>
    public (int X, int Y) Apply(int x, int y) =>
        IsNone ? (x, y) : ((int)Math.Round(x * X), (int)Math.Round(y * Y));

    /// <summary>Screen coordinates (for example a picked spot) to the macro's own coordinates.</summary>
    public (int X, int Y) Invert(int x, int y) =>
        IsNone ? (x, y) : ((int)Math.Round(x / X), (int)Math.Round(y / Y));

    /// <summary>Rewrite the positions in steps made on this screen into the macro's coordinates.</summary>
    public void InvertSteps(IEnumerable<MacroStep> steps)
    {
        if (IsNone) return;
        foreach (var s in steps)
        {
            switch (s)
            {
                case MouseClickStep c when c.X.HasValue && c.Y.HasValue:
                    (c.X, c.Y) = Invert(c.X.Value, c.Y.Value);
                    break;
                case MouseMoveStep m:
                    (m.X, m.Y) = Invert(m.X, m.Y);
                    break;
                case MousePathStep p:
                    foreach (var pt in p.Points) (pt.X, pt.Y) = Invert(pt.X, pt.Y);
                    break;
                case WaitForPixelStep w:
                    (w.X, w.Y) = Invert(w.X, w.Y);
                    break;
            }
        }
    }
}
