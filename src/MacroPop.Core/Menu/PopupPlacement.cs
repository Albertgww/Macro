namespace MacroPop.Core.Menu;

public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public static class PopupPlacement
{
    /// <summary>
    /// Places a w×h pop-up next to the cursor: below-right by default, flipping to the left and/or above
    /// when it would leave the work area, and finally clamped so it is always fully on screen.
    /// </summary>
    public static (int X, int Y) AtCursor(int cursorX, int cursorY, int width, int height, ScreenRect workArea, int offset = 12)
    {
        int x = cursorX + offset;
        int y = cursorY + offset;
        if (x + width > workArea.Right) x = cursorX - offset - width;
        if (y + height > workArea.Bottom) y = cursorY - offset - height;
        return Clamp(x, y, width, height, workArea);
    }

    public static (int X, int Y) Centered(int width, int height, ScreenRect workArea) =>
        Clamp(workArea.Left + (workArea.Width - width) / 2, workArea.Top + (workArea.Height - height) / 2, width, height, workArea);

    private static (int X, int Y) Clamp(int x, int y, int w, int h, ScreenRect wa)
    {
        x = Math.Max(wa.Left, Math.Min(x, wa.Right - w));
        y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - h));
        return (x, y);
    }
}
