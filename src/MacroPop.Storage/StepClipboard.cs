using MacroPop.Core.Models;

namespace MacroPop.Storage;

/// <summary>
/// Copy steps from one macro and paste them into another. The clipboard text is the normal share format (one
/// macro called "Copied steps"), so the same text also works with PASTE in the library, and a macro copied
/// with "Copy as text" can be pasted into the editor as steps.
/// </summary>
public static class StepClipboard
{
    public const string CopiedName = "Copied steps";

    /// <summary>The steps as share text. The source macro's screen size goes along, to warn when it differs.</summary>
    public static string Copy(Macro source, IEnumerable<MacroStep> steps)
    {
        var holder = new Macro
        {
            Name = CopiedName,
            ScreenWidth = source.ScreenWidth,
            ScreenHeight = source.ScreenHeight,
            Steps = steps.Select(s => s.Clone()).ToList(),
        };
        return ConfigStore.ExportText(new[] { holder });
    }

    /// <summary>What can be pasted from share text: the steps of every macro in it, as new copies.</summary>
    public sealed record Pasted(List<MacroStep> Steps, int? ScreenWidth, int? ScreenHeight)
    {
        /// <summary>The steps were made on another screen size than <paramref name="target"/> (both known).</summary>
        public bool OtherScreenThan(Macro target) =>
            ScreenWidth is > 0 && ScreenHeight is > 0 && target.ScreenWidth is > 0 && target.ScreenHeight is > 0
            && (ScreenWidth != target.ScreenWidth || ScreenHeight != target.ScreenHeight);
    }

    /// <summary>Read clipboard text. Null when it is not Macro share text or has no steps.</summary>
    public static Pasted? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        ExportBundle bundle;
        try { bundle = ConfigStore.ParseBundle(text); }
        catch (InvalidDataException) { return null; }
        var macros = bundle.Macros.Where(m => m is not null).ToList();
        var steps = macros.SelectMany(m => m.Steps ?? new List<MacroStep>()).Where(s => s is not null).Select(s => s.Clone()).ToList();
        if (steps.Count == 0) return null;
        StepBlocks.FreshIds(steps);
        var first = macros.FirstOrDefault(m => m.ScreenWidth is > 0 && m.ScreenHeight is > 0);
        return new Pasted(steps, first?.ScreenWidth, first?.ScreenHeight);
    }
}
