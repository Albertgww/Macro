using MacroPop.Core.Models;

namespace MacroPop.Storage;

/// <summary>
/// Loads and saves config.json under %AppData%\MacroPop, keeping the last N copies in backups\.
/// </summary>
public sealed class ConfigStore
{
    public const string FileExtension = ".macropop.json";

    private readonly object _gate = new();

    public ConfigStore(string? directory = null, int maxBackups = 10)
    {
        Directory = directory ?? DefaultDirectory;
        MaxBackups = Math.Max(0, maxBackups);
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MacroPop");

    public string Directory { get; }
    public int MaxBackups { get; }
    public string ConfigPath => Path.Combine(Directory, "config.json");
    public string BackupDirectory => Path.Combine(Directory, "backups");
    public string IconDirectory => Path.Combine(Directory, "icons");
    /// <summary>Background pictures picked on the General page (stored by file name).</summary>
    public string BackgroundDirectory => Path.Combine(Directory, "backgrounds");

    public bool ConfigExists => File.Exists(ConfigPath);

    /// <summary>True only on the very first start: no config file and no backups either.</summary>
    public bool IsFirstRun => !File.Exists(ConfigPath) && ListBackups().Count == 0;

    /// <summary>
    /// Load config. A missing or corrupt file is replaced by the newest readable backup (a corrupt file is
    /// renamed aside first), so saved macros and settings are never silently swapped for defaults.
    /// With no file and no backups (first start) it gives a default config.
    /// </summary>
    public AppConfig Load()
    {
        lock (_gate)
        {
            if (!File.Exists(ConfigPath)) return NewestBackup() ?? AppConfig.CreateDefault();
            try
            {
                var text = File.ReadAllText(ConfigPath);
                if (string.IsNullOrWhiteSpace(text) || text.TrimStart()[0] != '{') throw new InvalidDataException("config.json is empty or damaged");
                return Json.DeserializeConfig(text);
            }
            catch (Exception)
            {
                try { File.Move(ConfigPath, ConfigPath + $".corrupt-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true); }
                catch { /* keep going */ }
                return NewestBackup() ?? AppConfig.CreateDefault();
            }
        }
    }

    private AppConfig? NewestBackup()
    {
        foreach (var backup in ListBackups())
        {
            try { return Json.DeserializeConfig(File.ReadAllText(backup)); }
            catch { /* try the next one */ }
        }
        return null;
    }

    /// <summary>Back up the current file, then write the new one atomically (temp file + replace).</summary>
    public void Save(AppConfig config)
    {
        var json = Json.SerializeConfig(config);
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(Directory);
            if (File.Exists(ConfigPath) && MaxBackups > 0)
            {
                // Skip the backup when nothing changed, so idle saves don't push out real history.
                if (File.ReadAllText(ConfigPath) == json) return;
                System.IO.Directory.CreateDirectory(BackupDirectory);
                var name = $"config-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json";
                File.Copy(ConfigPath, Path.Combine(BackupDirectory, name), overwrite: true);
                PruneBackups();
            }

            // Write the temp file all the way to the disk before swapping it in, so a power cut or a hard
            // shutdown right after saving leaves either the old file or the new one, never an empty one.
            var tmp = ConfigPath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                var bytes = new System.Text.UTF8Encoding(false).GetBytes(json);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, ConfigPath, overwrite: true);
        }
    }

    /// <summary>Backups, newest first.</summary>
    public IReadOnlyList<string> ListBackups()
    {
        if (!System.IO.Directory.Exists(BackupDirectory)) return Array.Empty<string>();
        return System.IO.Directory.GetFiles(BackupDirectory, "config-*.json")
            .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
            .ToList();
    }

    private void PruneBackups()
    {
        foreach (var old in ListBackups().Skip(MaxBackups))
        {
            try { File.Delete(old); } catch { /* ignore */ }
        }
    }

    // ---------- import / export ----------

    public static void Export(string path, IEnumerable<Macro> macros, Profile? profile = null) =>
        File.WriteAllText(path, ExportText(macros, profile));

    /// <summary>
    /// The share format as text (same as the file): macros, plus the folder when <paramref name="profile"/> is given.
    /// Usage counts are left out.
    /// </summary>
    public static string ExportText(IEnumerable<Macro> macros, Profile? profile = null)
    {
        var bundle = new ExportBundle
        {
            Profile = profile,
            Macros = macros.Select(m => m.Clone(newId: false)).ToList(),
        };
        foreach (var m in bundle.Macros) { m.UsageCount = 0; m.LastUsedUtc = null; }
        return Json.Serialize(bundle);
    }

    public static ExportBundle ReadBundle(string path) => ParseBundle(File.ReadAllText(path));

    /// <summary>Read shared text (a file's content or pasted text). Throws when it is not a MacroPop export.</summary>
    public static ExportBundle ParseBundle(string text)
    {
        ExportBundle? bundle;
        try { bundle = Json.Deserialize<ExportBundle>(text.Trim()); }
        catch (Exception e) when (e is System.Text.Json.JsonException or ArgumentException or NotSupportedException)
        { throw new InvalidDataException("Not a MacroPop export.", e); }
        if (bundle is null || !string.Equals(bundle.Format, ExportBundle.FormatName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Not a MacroPop export.");
        bundle.Macros ??= new();
        return bundle;
    }

    /// <summary>
    /// Merge a bundle into the config. Everything gets fresh ids so nothing is overwritten.
    /// Bundles with a profile create a new profile; bare macros go into <paramref name="targetProfileId"/>.
    /// Returns the imported macros.
    /// </summary>
    public static List<Macro> Import(AppConfig config, ExportBundle bundle, string targetProfileId)
    {
        string profileId = config.FindProfile(targetProfileId)?.Id ?? Profile.GlobalId;
        if (bundle.Profile is { } p)
        {
            var copy = new Profile
            {
                Name = UniqueName(p.Name, config.Profiles.Select(x => x.Name)),
                Processes = new List<string>(p.Processes ?? new()),
                TitleContains = p.TitleContains,
                PopupEnabled = p.PopupEnabled,
                Modes = new List<string>(p.Modes ?? new()),
                ActiveMode = p.ActiveMode,
                ModeHotkey = p.ModeHotkey,
            };
            config.Profiles.Add(copy);
            profileId = copy.Id;
        }

        int order = config.Macros.Count == 0 ? 0 : config.Macros.Max(m => m.Order) + 1;
        var imported = new List<Macro>();
        foreach (var m in bundle.Macros)
        {
            var copy = m.Clone(newId: true);
            copy.Hotkey = m.Hotkey; // keep the hotkey from the file; conflicts are shown in the UI
            copy.ProfileId = profileId;
            copy.Order = order++;
            config.Macros.Add(copy);
            imported.Add(copy);
        }
        config.Normalize();
        return imported;
    }

    private static string UniqueName(string name, IEnumerable<string> existing)
    {
        var set = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!set.Contains(name)) return name;
        for (int i = 2; ; i++)
            if (!set.Contains($"{name} ({i})")) return $"{name} ({i})";
    }
}
