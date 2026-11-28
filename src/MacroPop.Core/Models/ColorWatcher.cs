namespace MacroPop.Core.Models;

/// <summary>
/// Turns a macro into a color watcher: while it runs, it reads one screen pixel (the cursor does not need to be
/// there). Each time the color appears, it pauses the main macro, runs its own steps, puts the cursor and held keys
/// back, and lets the main macro continue.
/// </summary>
public sealed class ColorWatcher
{
    public bool Enabled { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public CoordinateMode Mode { get; set; } = CoordinateMode.Absolute;
    /// <summary>Hex color, "#RRGGBB".</summary>
    public string Color { get; set; } = "#FFFFFF";
    /// <summary>Max per-channel difference still counted as a match (0–255).</summary>
    public int Tolerance { get; set; } = 10;
    public int PollMs { get; set; } = 50;
    /// <summary>The macro to pause while fixing. The watcher is also armed automatically while that macro runs.</summary>
    public string? MainMacroId { get; set; }
    /// <summary>Move the cursor back to where it was after the fix.</summary>
    public bool ReturnCursor { get; set; } = true;

    public ColorWatcher Clone() => (ColorWatcher)MemberwiseClone();
}

/// <summary>Links between macros made by "Run macro" steps.</summary>
public static class MacroGraph
{
    /// <summary>
    /// If <paramref name="start"/> ends up running itself through "Run macro" steps, the loop as text
    /// ("A → B → A"); otherwise null.
    /// </summary>
    public static string? FindCycle(Macro start, Func<string, Macro?> resolve)
    {
        var path = new List<Macro>();
        var done = new HashSet<string>();

        string? Visit(Macro m)
        {
            int at = path.FindIndex(p => p.Id == m.Id);
            if (at >= 0) return string.Join(" → ", path.Skip(at).Append(m).Select(p => p.Name));
            if (!done.Add(m.Id)) return null;
            path.Add(m);
            foreach (var step in m.Steps.OfType<RunMacroStep>())
                if (resolve(step.MacroId) is { } next && Visit(next) is { } loop) return loop;
            path.RemoveAt(path.Count - 1);
            return null;
        }

        return Visit(start);
    }
}
