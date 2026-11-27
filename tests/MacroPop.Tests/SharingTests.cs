using MacroPop.Core.Models;
using MacroPop.Storage;
using Xunit;

namespace MacroPop.Tests;

/// <summary>Sharing as text (copy / paste): a folder brings all of its macros; bad text is refused.</summary>
public class SharingTests
{
    [Fact]
    public void SharedFolderText_ImportsAsNewFolderWithAllItsMacros()
    {
        var sender = AppConfig.CreateDefault();
        var folder = new Profile { Name = "Placeholder Game", Processes = { "game.exe" } };
        sender.Profiles.Add(folder);
        sender.Macros.Add(new Macro { Name = "Macro A", ProfileId = folder.Id });
        sender.Macros.Add(new Macro { Name = "Macro B", ProfileId = folder.Id });
        sender.Macros.Add(new Macro { Name = "Not shared", ProfileId = Profile.GlobalId });
        sender.Normalize();

        var text = ConfigStore.ExportText(sender.MacrosFor(folder), folder);

        var receiver = AppConfig.CreateDefault();
        var imported = ConfigStore.Import(receiver, ConfigStore.ParseBundle(text), Profile.GlobalId);

        var newFolder = Assert.Single(receiver.Profiles, p => p.Name == "Placeholder Game");
        Assert.Equal(new[] { "game.exe" }, newFolder.Processes);
        Assert.Equal(new[] { "Macro A", "Macro B" }, imported.Select(m => m.Name).OrderBy(n => n));
        Assert.All(imported, m => Assert.Equal(newFolder.Id, m.ProfileId));
        Assert.DoesNotContain(receiver.Macros, m => m.Name == "Not shared");
    }

    [Fact]
    public void SharedMacroText_ImportsIntoTargetFolder()
    {
        var text = ConfigStore.ExportText(new[] { new Macro { Name = "Solo", UsageCount = 9 } });
        var receiver = AppConfig.CreateDefault();
        var imported = ConfigStore.Import(receiver, ConfigStore.ParseBundle("  " + text + "\n"), Profile.GlobalId);

        var m = Assert.Single(imported);
        Assert.Equal("Solo", m.Name);
        Assert.Equal(0, m.UsageCount);
        Assert.Equal(Profile.GlobalId, m.ProfileId);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("{\"format\":\"something-else\"}")]
    [InlineData("[1,2,3]")]
    public void NotAShare_IsRefused(string text)
    {
        Assert.Throws<InvalidDataException>(() => ConfigStore.ParseBundle(text));
    }
}
