using MacroPop.Core.Models;

namespace MacroPop.Core.Menu;

/// <summary>New = record a brand-new macro for the app in front.</summary>
public enum PopupEntryKind { Stop, Run, Mode, New, More }

public sealed record PopupEntry(PopupEntryKind Kind, string Label, string Icon, string? MacroId, string Section)
{
    /// <summary>1-based number key shown next to the entry.</summary>
    public int Number { get; init; }
    /// <summary>Right-aligned hint, e.g. the macro's own hotkey.</summary>
    public string Hint { get; init; } = "";
    /// <summary>The macro was re-recorded and has not been played since.</summary>
    public bool Updated { get; init; }
    /// <summary>Run entries can also be re-recorded from the pop-up.</summary>
    public bool CanRecord => Kind == PopupEntryKind.Run;
}

public static class PopupMenuBuilder
{
    public const int MinItems = 5, MaxItems = 8;

    /// <summary>
    /// Sections in order: running macros ("Stop …"), pinned favorites, most used in this context,
    /// the mode switcher (if the profile has modes), "+ New macro", then "More…". Never more than <paramref name="maxItems"/>.
    /// </summary>
    public static List<PopupEntry> Build(AppConfig config, Profile profile, IReadOnlyCollection<string> runningIds, int maxItems)
    {
        maxItems = Math.Clamp(maxItems, MinItems, MaxItems);
        var entries = new List<PopupEntry>();
        int reserved = 2 + (profile.Modes.Count > 0 ? 1 : 0); // + New, More… (+ mode switcher)
        int budget = maxItems - reserved;

        // Running macros come first, from any profile, so they can always be stopped.
        foreach (var id in runningIds)
        {
            if (entries.Count >= budget) break;
            var m = config.FindMacro(id);
            if (m is null) continue;
            entries.Add(new PopupEntry(PopupEntryKind.Stop, "Stop " + m.Name, "■", m.Id, "running"));
        }

        var running = runningIds.ToHashSet();
        var visible = config.MacrosFor(profile)
            .Where(m => !running.Contains(m.Id))
            .Where(m => string.IsNullOrEmpty(m.Mode) || string.Equals(m.Mode, profile.ActiveMode, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var m in visible.Where(m => m.Pinned).OrderBy(m => m.Order))
        {
            if (entries.Count >= budget) break;
            entries.Add(RunEntry(m, "pinned"));
        }

        foreach (var m in visible.Where(m => !m.Pinned)
                                 .OrderByDescending(m => m.UsageCount)
                                 .ThenByDescending(m => m.LastUsedUtc ?? DateTime.MinValue)
                                 .ThenBy(m => m.Order))
        {
            if (entries.Count >= budget) break;
            entries.Add(RunEntry(m, "used"));
        }

        if (profile.Modes.Count > 0)
            entries.Add(new PopupEntry(PopupEntryKind.Mode, "Mode: " + (profile.ActiveMode ?? profile.Modes[0]), "◆", null, "mode"));

        entries.Add(new PopupEntry(PopupEntryKind.New, "New macro (record)", "+", null, "new"));
        entries.Add(new PopupEntry(PopupEntryKind.More, "More…", "…", null, "more"));

        for (int i = 0; i < entries.Count; i++)
            entries[i] = entries[i] with { Number = i + 1 };
        return entries;
    }

    private static PopupEntry RunEntry(Macro m, string section) =>
        new(PopupEntryKind.Run, m.Name, m.Icon, m.Id, section)
        {
            Hint = m.RecentlyUpdated ? "UPDATED" : m.Hotkey ?? "",
            Updated = m.RecentlyUpdated,
        };
}
