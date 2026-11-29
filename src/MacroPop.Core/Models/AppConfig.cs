namespace MacroPop.Core.Models;

/// <summary>Everything MacroPop stores, saved as config.json.</summary>
public sealed class AppConfig
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public AppSettings Settings { get; set; } = new();
    public List<Profile> Profiles { get; set; } = new();
    public List<Macro> Macros { get; set; } = new();

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        cfg.Profiles.Add(Profile.CreateGlobal());
        return cfg;
    }

    /// <summary>Repairs invariants after loading: a Global profile exists, macros point at real profiles.</summary>
    /// <summary>
    /// A color watcher from the 1.5 preview becomes a rule. Linked to a main macro: the rule goes on the main macro
    /// (its script is the watcher's steps) and the watcher stays as a plain macro. On its own: the rule goes on the
    /// watcher itself, which then just waits until stopped.
    /// </summary>
    private static void MigrateWatcher(Macro m, Dictionary<string, Macro> byId)
    {
        if (m.Watcher is not { } w) return;
        m.Watcher = null;
        if (!w.Enabled) return;
        var main = w.MainMacroId is { } id && id != m.Id && byId.TryGetValue(id, out var mm) ? mm : null;
        var rule = new MacroRule
        {
            Name = m.Name,
            X = w.X, Y = w.Y, Mode = w.Mode, Color = w.Color, Tolerance = w.Tolerance, CheckMs = w.PollMs,
            Script = StepScript.Format(m.Steps, mid => byId.TryGetValue(mid, out var x) ? x.Name : null),
            PauseMacro = main is not null,
            ReturnCursor = w.ReturnCursor,
        };
        if (main is not null) { main.Rules.Add(rule); return; }
        m.Rules.Add(rule);
        m.Steps = new List<MacroStep> { new WaitStep { Ms = 1000 } };
        m.Playback.LoopUntilStopped = true;
    }

    public void Normalize()
    {
        Settings ??= new AppSettings();
        Settings.General ??= new GeneralSettings();
        // Custom colors: keep known slots with valid "#RRGGBB" values only (hand-edited JSON may have typos).
        var colors = new Dictionary<string, string>();
        foreach (var (key, value) in Settings.General.Colors ?? new())
            if (ThemeColors.IsSlot(key) && ThemeColors.TryNormalize(value, out var hex)) colors[key] = hex;
        Settings.General.Colors = colors;
        // Background picture: a plain file name only (no folders), dim kept readable.
        var bg = Settings.General.BackgroundImage ?? "";
        Settings.General.BackgroundImage = bg.Length == 0 ? "" : Path.GetFileName(bg);
        Settings.General.BackgroundDim = double.IsFinite(Settings.General.BackgroundDim)
            ? Math.Clamp(Settings.General.BackgroundDim, 0, 0.9) : 0.35;
        static double Fix(double v, double min, double max, double fallback) => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
        Settings.General.BackgroundZoom = Fix(Settings.General.BackgroundZoom, 1, 4, 1);
        Settings.General.BackgroundX = Fix(Settings.General.BackgroundX, 0, 1, 0.5);
        Settings.General.BackgroundY = Fix(Settings.General.BackgroundY, 0, 1, 0.5);
        Profiles ??= new();
        Macros ??= new();
        if (!Profiles.Any(p => p.Id == Profile.GlobalId))
            Profiles.Insert(0, Profile.CreateGlobal());
        // The macros outside folders (Global) show in every app without a folder: no name or apps of their own.
        // Older versions let its settings window rename it and add apps, which made it look like a folder.
        foreach (var g in Profiles.Where(p => p.IsGlobal))
        {
            g.Name = "Global";
            g.Processes = new();
            g.TitleContains = null;
        }
        var ids = Profiles.Select(p => p.Id).ToHashSet();
        foreach (var m in Macros)
        {
            m.Steps ??= new();
            m.Steps = MousePathStep.Collapse(m.Steps);
            m.Tags ??= new();
            m.Playback ??= new();
            if (!ids.Contains(m.ProfileId)) m.ProfileId = Profile.GlobalId;
        }
        // Run macro steps show the current name; a watcher never pauses itself or a deleted macro.
        var byId = Macros.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var m in Macros)
        {
            m.Rules ??= new();
            foreach (var r in m.Steps.OfType<RunMacroStep>())
                r.MacroName = byId.TryGetValue(r.MacroId ?? "", out var t) ? t.Name : "";
        }
        foreach (var m in Macros.ToList()) MigrateWatcher(m, byId);
        // 1.10: the IF → DO tab is gone; its variables become IF boxes in the step list.
        foreach (var m in Macros) m.MoveRulesIntoSteps();
        Settings.Popup.ItemCount = Math.Clamp(Settings.Popup.ItemCount, 5, 8);
    }

    public Profile GlobalProfile => Profiles.First(p => p.Id == Profile.GlobalId);

    public Profile? FindProfile(string? id) => Profiles.FirstOrDefault(p => p.Id == id);

    public Macro? FindMacro(string? id) => Macros.FirstOrDefault(m => m.Id == id);

    public IEnumerable<Macro> MacrosFor(Profile p) => Macros.Where(m => m.ProfileId == p.Id);
}
