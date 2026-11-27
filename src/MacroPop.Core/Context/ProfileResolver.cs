using MacroPop.Core.Models;

namespace MacroPop.Core.Context;

/// <summary>Foreground window facts used to pick a profile.</summary>
public readonly record struct WindowContext(string ProcessName, string Title)
{
    public static readonly WindowContext Empty = new("", "");
}

public static class ProfileResolver
{
    public static string NormalizeProcess(string? name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant();
        return n.EndsWith(".exe") ? n[..^4] : n;
    }

    /// <summary>First non-global profile whose process list (and optional title filter) matches; else Global.</summary>
    public static Profile Resolve(AppConfig config, WindowContext ctx)
    {
        var proc = NormalizeProcess(ctx.ProcessName);
        if (proc.Length > 0)
        {
            foreach (var p in config.Profiles)
            {
                if (p.IsGlobal) continue;
                if (!p.Processes.Any(x => NormalizeProcess(x) == proc)) continue;
                if (!string.IsNullOrWhiteSpace(p.TitleContains) &&
                    (ctx.Title ?? "").IndexOf(p.TitleContains, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                return p;
            }
        }
        return config.GlobalProfile;
    }
}
