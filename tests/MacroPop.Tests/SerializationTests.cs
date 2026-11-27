using MacroPop.Core.Models;
using MacroPop.Core.Samples;
using MacroPop.Storage;

namespace MacroPop.Tests;

public class SerializationTests
{
    private static AppConfig SampleConfig()
    {
        var cfg = AppConfig.CreateDefault();
        var game = new Profile { Name = "Game", Processes = { "game.exe" }, Modes = { "Building", "Farming" }, ActiveMode = "Farming" };
        cfg.Profiles.Add(game);
        cfg.Macros.AddRange(SampleData.CreateSampleMacros());
        cfg.Macros.Add(new Macro
        {
            Name = "Everything",
            ProfileId = game.Id,
            Mode = "Building",
            Hotkey = "Ctrl+Alt+1",
            Steps =
            {
                new KeyStep { Key = "Ctrl", Action = KeyAction.Down },
                new TextStep { Text = "héllo ✓\nline 2", DelayPerCharMs = 5 },
                new MouseClickStep { Button = MouseButton.Right, Action = ButtonAction.DoubleClick, X = 10, Y = -4, Mode = CoordinateMode.RelativeToWindow },
                new MouseMoveStep { X = 5, Y = 6, Mode = CoordinateMode.RelativeToCursor },
                new ScrollStep { Delta = -240, Horizontal = true },
                new WaitStep { Ms = 75 },
                new WaitForKeyStep { Key = "F13", TimeoutMs = 1000 },
                new WaitForPixelStep { X = 1, Y = 2, Color = "#12AB34", Tolerance = 3 },
            },
        });
        return cfg;
    }

    [Fact]
    public void Config_RoundTrips_AllStepTypes()
    {
        var cfg = SampleConfig();
        var json = Json.SerializeConfig(cfg);
        var back = Json.DeserializeConfig(json);

        Assert.Equal(cfg.Macros.Count, back.Macros.Count);
        var a = cfg.Macros[^1];
        var b = back.Macros[^1];
        Assert.Equal(a.Steps.Count, b.Steps.Count);
        for (int i = 0; i < a.Steps.Count; i++)
        {
            Assert.Equal(a.Steps[i].GetType(), b.Steps[i].GetType());
            Assert.Equal(a.Steps[i].Describe(), b.Steps[i].Describe());
        }
        Assert.Equal("héllo ✓\nline 2", ((TextStep)b.Steps[1]).Text);
        Assert.Equal(-4, ((MouseClickStep)b.Steps[2]).Y);
        Assert.Equal("Building", b.Mode);
        Assert.Equal("Ctrl+Alt+1", b.Hotkey);
        Assert.Equal("Farming", back.Profiles[1].ActiveMode);

        // Stable: serializing again gives identical text.
        Assert.Equal(json, Json.SerializeConfig(back));
    }

    [Fact]
    public void Json_IsHumanReadable()
    {
        var json = Json.SerializeConfig(SampleConfig());
        Assert.Contains("\"type\": \"text\"", json);
        Assert.Contains("\"action\": \"doubleClick\"", json);
        Assert.Contains("✓", json); // not escaped
        Assert.Contains("\n  ", json); // indented
    }

    [Fact]
    public void HandWrittenJson_WithCommentsAndTrailingCommas_Loads()
    {
        const string json = """
        {
          // comment
          "macros": [
            { "name": "Hi", "steps": [ { "type": "text", "text": "hi" }, { "type": "wait", "ms": 5 }, ] },
          ],
        }
        """;
        var cfg = Json.DeserializeConfig(json);
        Assert.Single(cfg.Macros);
        Assert.IsType<TextStep>(cfg.Macros[0].Steps[0]);
        Assert.Contains(cfg.Profiles, p => p.IsGlobal); // Normalize() adds Global
    }

    [Fact]
    public void Normalize_FixesOrphanedMacrosAndClampsItemCount()
    {
        var cfg = new AppConfig { Macros = { new Macro { ProfileId = "missing" } } };
        cfg.Settings.Popup.ItemCount = 42;
        cfg.Normalize();
        Assert.Equal(Profile.GlobalId, cfg.Macros[0].ProfileId);
        Assert.Equal(8, cfg.Settings.Popup.ItemCount);
    }

    [Fact]
    public void Store_SavesBacksUpAndKeepsLastN()
    {
        var dir = Path.Combine(Path.GetTempPath(), "macropop-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ConfigStore(dir, maxBackups: 3);
            var cfg = AppConfig.CreateDefault();
            for (int i = 0; i < 6; i++)
            {
                cfg.Macros.Add(new Macro { Name = "m" + i });
                store.Save(cfg);
                Thread.Sleep(5); // distinct backup timestamps
            }
            Assert.Equal(3, store.ListBackups().Count);
            Assert.Equal(6, store.Load().Macros.Count);

            // Saving identical content does not create another backup.
            var before = store.ListBackups().ToList();
            store.Save(cfg);
            Assert.Equal(before, store.ListBackups());
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Store_CorruptConfig_FallsBackToBackup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "macropop-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ConfigStore(dir);
            var cfg = AppConfig.CreateDefault();
            cfg.Macros.Add(new Macro { Name = "keep me" });
            store.Save(cfg);
            cfg.Macros.Add(new Macro { Name = "second" });
            store.Save(cfg); // first version is now a backup
            File.WriteAllText(store.ConfigPath, "{ not json");

            var loaded = store.Load();
            Assert.Contains(loaded.Macros, m => m.Name == "keep me");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void ExportImport_Profile_GetsFreshIds()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ConfigStore.FileExtension);
        try
        {
            var cfg = SampleConfig();
            var game = cfg.Profiles[1];
            ConfigStore.Export(path, cfg.MacrosFor(game), game);

            var bundle = ConfigStore.ReadBundle(path);
            Assert.NotNull(bundle.Profile);
            int before = cfg.Macros.Count;
            var imported = ConfigStore.Import(cfg, bundle, Profile.GlobalId);

            Assert.Equal(before + 1, cfg.Macros.Count);
            Assert.Equal(3, cfg.Profiles.Count);
            var newProfile = cfg.Profiles[^1];
            Assert.Equal("Game (2)", newProfile.Name);
            Assert.All(imported, m => Assert.Equal(newProfile.Id, m.ProfileId));
            Assert.DoesNotContain(imported, m => cfg.Macros.Count(x => x.Id == m.Id) > 1);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ReadBundle_RejectsForeignFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{ \"format\": \"something-else\", \"macros\": [] }");
            Assert.Throws<InvalidDataException>(() => ConfigStore.ReadBundle(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ShippedSampleFile_Loads()
    {
        var path = FindRepoFile(Path.Combine("samples", "sample-profile.macropop.json"));
        var bundle = ConfigStore.ReadBundle(path);
        Assert.Equal(3, bundle.Macros.Count);
        Assert.NotNull(bundle.Profile);
    }

    private static string FindRepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relative))) dir = dir.Parent;
        return dir is null ? throw new FileNotFoundException(relative) : Path.Combine(dir.FullName, relative);
    }
}
