namespace MacroPop.Core.Layout;

/// <summary>Result of <see cref="TextFit.Compute"/>: how much to scale the UI and which layout to use.</summary>
/// <param name="Scale">Multiplier for all text and controls (1 = designed size).</param>
/// <param name="Compact">Use the compact layout: narrower columns, small header.</param>
/// <param name="LayoutWidth">Width to lay the content out at, before scaling.</param>
/// <param name="LayoutHeight">Height to lay the content out at, before scaling.</param>
public readonly record struct FitResult(double Scale, bool Compact, double LayoutWidth, double LayoutHeight);

/// <summary>
/// Picks a text size for the main window that stays readable.
/// Instead of shrinking everything to fit a small window, it first switches to a compact layout, never scales text
/// below <see cref="MinAutoScale"/>, and lets the window scroll when even that does not fit.
/// Large windows get slightly bigger text, up to <see cref="MaxAutoScale"/>.
/// </summary>
public static class TextFit
{
    /// <summary>Content size the full layout is designed for (without the outer margins).</summary>
    public const double FullWidth = 1120, FullHeight = 690;
    /// <summary>Content size the compact layout is designed for.</summary>
    public const double CompactWidth = 880, CompactHeight = 570;
    /// <summary>Below this the compact layout gets scrollbars instead of being squeezed.</summary>
    public const double CompactMinWidth = 760, CompactMinHeight = 500;
    /// <summary>Automatic text size never goes below 95% or above 120% of the designed size.</summary>
    public const double MinAutoScale = 0.95, MaxAutoScale = 1.2;

    /// <summary>Choices for the "Text size" setting: "auto" or a percentage.</summary>
    public static IReadOnlyList<string> Options { get; } = new[] { "auto", "90%", "100%", "115%", "130%", "150%" };

    /// <summary>Parses "115%" / "1.15"; returns null for "auto" or anything unreadable.</summary>
    public static double? ParseFixed(string? textSize)
    {
        if (string.IsNullOrWhiteSpace(textSize)) return null;
        var t = textSize.Trim().TrimEnd('%');
        if (!double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) return null;
        if (textSize.Contains('%') || v > 3) v /= 100;
        return v is >= 0.5 and <= 2.5 ? v : null;
    }

    /// <param name="width">Available content width in device-independent pixels (outer margins already removed).</param>
    /// <param name="height">Available content height.</param>
    /// <param name="textSize">"auto" or a fixed percentage such as "115%".</param>
    public static FitResult Compute(double width, double height, string? textSize)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);

        double scale;
        bool compact;
        if (ParseFixed(textSize) is { } fixedScale)
        {
            scale = fixedScale;
            compact = width / scale < FullWidth || height / scale < FullHeight;
        }
        else
        {
            double fitFull = Math.Min(width / FullWidth, height / FullHeight);
            if (fitFull >= MinAutoScale)
            {
                scale = Math.Min(fitFull, MaxAutoScale);
                compact = false;
            }
            else
            {
                double fitCompact = Math.Min(width / CompactWidth, height / CompactHeight);
                scale = Math.Clamp(fitCompact, MinAutoScale, 1.0);
                compact = true;
            }
        }
        scale = Math.Round(scale, 2);

        double minW = compact ? CompactMinWidth : FullWidth, minH = compact ? CompactMinHeight : FullHeight;
        return new FitResult(scale, compact, Math.Max(width / scale, minW), Math.Max(height / scale, minH));
    }
}
