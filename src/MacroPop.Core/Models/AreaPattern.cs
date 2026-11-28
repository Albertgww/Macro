namespace MacroPop.Core.Models;

/// <summary>
/// What an area check remembers about a part of the screen: the area cut into a small grid (at most
/// <see cref="MaxCells"/> × <see cref="MaxCells"/>) with the average color of each cell. Averages make the
/// comparison forgiving: a one-pixel shift or a screen of another size still gives nearly the same grid.
/// </summary>
public static class AreaPattern
{
    public const int MaxCells = 24;

    /// <summary>Grid size for an area of w × h pixels.</summary>
    public static (int Cols, int Rows) GridFor(int w, int h) => (Math.Clamp(w, 1, MaxCells), Math.Clamp(h, 1, MaxCells));

    /// <summary>
    /// Average color of each grid cell, as R,G,B bytes row by row.
    /// <paramref name="pixels"/> holds w × h colors as 0xRRGGBB, row by row.
    /// </summary>
    public static byte[] Sample(int[] pixels, int w, int h, int cols, int rows)
    {
        var result = new byte[cols * rows * 3];
        if (w <= 0 || h <= 0 || pixels.Length < w * h) return result;
        for (int r = 0; r < rows; r++)
        {
            int y0 = r * h / rows, y1 = Math.Max(y0 + 1, (r + 1) * h / rows);
            for (int c = 0; c < cols; c++)
            {
                int x0 = c * w / cols, x1 = Math.Max(x0 + 1, (c + 1) * w / cols);
                long sr = 0, sg = 0, sb = 0, n = 0;
                for (int y = y0; y < y1 && y < h; y++)
                    for (int x = x0; x < x1 && x < w; x++)
                    {
                        int p = pixels[y * w + x];
                        sr += (p >> 16) & 0xFF; sg += (p >> 8) & 0xFF; sb += p & 0xFF; n++;
                    }
                int i = (r * cols + c) * 3;
                if (n == 0) continue;
                result[i] = (byte)(sr / n); result[i + 1] = (byte)(sg / n); result[i + 2] = (byte)(sb / n);
            }
        }
        return result;
    }

    /// <summary>Share of cells (0–1) whose colors are within <paramref name="tolerance"/> on every channel.</summary>
    public static double Similarity(byte[] a, byte[] b, int tolerance)
    {
        int cells = Math.Min(a.Length, b.Length) / 3;
        if (cells == 0 || a.Length != b.Length) return 0;
        int same = 0;
        for (int i = 0; i < cells * 3; i += 3)
            if (Math.Abs(a[i] - b[i]) <= tolerance && Math.Abs(a[i + 1] - b[i + 1]) <= tolerance && Math.Abs(a[i + 2] - b[i + 2]) <= tolerance)
                same++;
        return (double)same / cells;
    }

    public static string Encode(byte[] grid) => Convert.ToBase64String(grid);

    public static byte[]? Decode(string? data)
    {
        if (string.IsNullOrEmpty(data)) return null;
        try { return Convert.FromBase64String(data); } catch (FormatException) { return null; }
    }
}

/// <summary>The area part of a check: the area's size, its remembered grid and how much of it must match.</summary>
public sealed class AreaSpec
{
    /// <summary>Size in the macro's own pixels; the top-left corner is the check's X/Y.</summary>
    public int W { get; set; }
    public int H { get; set; }
    public int Cols { get; set; }
    public int Rows { get; set; }
    /// <summary>The grid (R,G,B per cell), base64.</summary>
    public string Data { get; set; } = "";
    /// <summary>Percent of the grid that must match (1–100).</summary>
    public int MatchPercent { get; set; } = 90;

    public AreaSpec Clone() => (AreaSpec)MemberwiseClone();

    public bool IsValid => W > 0 && H > 0 && Cols > 0 && Rows > 0 && AreaPattern.Decode(Data) is { } g && g.Length == Cols * Rows * 3;

    /// <summary>Share (0–1) of the remembered grid that the captured pixels (w × h, 0xRRGGBB) match.</summary>
    public double Compare(int[] pixels, int w, int h, int tolerance)
    {
        if (AreaPattern.Decode(Data) is not { } want || want.Length != Cols * Rows * 3) return 0;
        var now = AreaPattern.Sample(pixels, w, h, Cols, Rows);
        return AreaPattern.Similarity(want, now, tolerance);
    }

    /// <summary>Remember an area from captured pixels (w × h on screen; size stored in macro pixels).</summary>
    public static AreaSpec From(int[] pixels, int screenW, int screenH, int macroW, int macroH, int matchPercent = 90)
    {
        var (cols, rows) = AreaPattern.GridFor(screenW, screenH);
        return new AreaSpec
        {
            W = Math.Max(1, macroW), H = Math.Max(1, macroH), Cols = cols, Rows = rows,
            Data = AreaPattern.Encode(AreaPattern.Sample(pixels, screenW, screenH, cols, rows)),
            MatchPercent = matchPercent,
        };
    }
}
