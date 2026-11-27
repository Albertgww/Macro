using MacroPop.Core.Models;
using MacroPop.Storage;
using Xunit;

namespace MacroPop.Tests;

public class StorageRecoveryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "macropop-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static AppConfig WithMacro(string name)
    {
        var c = AppConfig.CreateDefault();
        c.Macros.Add(new Macro { Name = name, ProfileId = Profile.GlobalId });
        c.Normalize();
        return c;
    }

    [Fact]
    public void EmptyFolder_IsFirstRun()
    {
        var store = new ConfigStore(_dir);
        Assert.True(store.IsFirstRun);
    }

    [Fact]
    public void MissingConfig_IsRestoredFromNewestBackup_AndIsNotFirstRun()
    {
        var store = new ConfigStore(_dir);
        store.Save(WithMacro("one"));
        store.Save(WithMacro("two")); // backs up "one"
        store.Save(WithMacro("three")); // backs up "two"
        File.Delete(store.ConfigPath);

        Assert.False(store.IsFirstRun);
        var loaded = store.Load();
        Assert.Contains(loaded.Macros, m => m.Name == "two");
    }

    [Fact]
    public void SavedConfig_LoadsBack()
    {
        var store = new ConfigStore(_dir);
        var c = WithMacro("kept");
        c.Settings.General.Colors["Accent"] = "#FF0000";
        store.Save(c);

        var loaded = new ConfigStore(_dir).Load();
        Assert.Contains(loaded.Macros, m => m.Name == "kept");
        Assert.Equal("#FF0000", loaded.Settings.General.Colors["Accent"]);
    }
}
