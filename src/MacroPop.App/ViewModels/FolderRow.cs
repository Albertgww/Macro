using MacroPop.Core.Context;
using MacroPop.Core.Models;

namespace MacroPop.App.ViewModels;

/// <summary>
/// A folder header in the macro library. A folder is a profile: its macros show in the pop-up while one of its apps
/// is in front. Global holds the macros for every app that has no folder of its own.
/// A snapshot (record), so the library can tell when anything shown here changed.
/// </summary>
public sealed record FolderRow(Profile Profile, bool Expanded, int Count, string Name, string Apps, bool PopupOff)
{
    public static FolderRow For(Profile p, bool expanded, int count) =>
        new(p, expanded, count, p.Name, string.Join(", ", p.Processes.Select(AppLabel)), !p.PopupEnabled);

    /// <summary>"notepad" → "NOTEPAD.EXE".</summary>
    public static string AppLabel(string process) => (ProfileResolver.NormalizeProcess(process) + ".exe").ToUpperInvariant();

    public string Arrow => Expanded ? "▾" : "▸";
    public string Glyph => Profile.IsGlobal ? "◎" : "▣";
    public string Title => Name.ToUpperInvariant();
    public string CountText => Count == 1 ? "  1 MACRO" : $"  {Count} MACROS";
    public bool NeedsApps => !Profile.IsGlobal && Apps.Length == 0;

    public string AppsText => Profile.IsGlobal
        ? "ALL OTHER APPS"
        : Apps.Length == 0 ? "NO APPS YET · ⚙ TO PICK" : "IN " + Apps;
}

/// <summary>
/// The thin divider above the macros that are not in any folder (stored in the Global profile). They show in every
/// app that has no folder of its own. Also a drop target: drag a macro here to take it out of its folder.
/// </summary>
public sealed record LooseRow(Profile Profile, int Count)
{
    public string Text => Count == 1 ? "NOT IN A FOLDER · 1 MACRO" : $"NOT IN A FOLDER · {Count} MACROS";
}
