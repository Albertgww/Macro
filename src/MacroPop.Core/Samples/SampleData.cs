using MacroPop.Core.Models;

namespace MacroPop.Core.Samples;

/// <summary>Example macros added on first run. Placeholder text only; no personal data.</summary>
public static class SampleData
{
    public static List<Macro> CreateSampleMacros(string profileId = Profile.GlobalId)
    {
        var signature = new Macro
        {
            Name = "Email signature",
            Icon = "✉",
            ProfileId = profileId,
            Pinned = true,
            Order = 0,
            Tags = { "sample", "text" },
            Group = "Samples",
            Steps =
            {
                new TextStep { Text = "Best regards,\nYour Name\nyour@email.com\n+00 000 000 000" },
            },
        };

        var openApps = new Macro
        {
            Name = "Open app set",
            Icon = "▣",
            ProfileId = profileId,
            Order = 1,
            Tags = { "sample", "launch" },
            Group = "Samples",
            Steps =
            {
                new KeyStep { Key = "Win", Action = KeyAction.Down },
                new KeyStep { Key = "R", Action = KeyAction.Press },
                new KeyStep { Key = "Win", Action = KeyAction.Up },
                new WaitStep { Ms = 400 },
                new TextStep { Text = "notepad" },
                new KeyStep { Key = "Enter" },
                new WaitStep { Ms = 800 },
                new KeyStep { Key = "Win", Action = KeyAction.Down },
                new KeyStep { Key = "R", Action = KeyAction.Press },
                new KeyStep { Key = "Win", Action = KeyAction.Up },
                new WaitStep { Ms = 400 },
                new TextStep { Text = "calc" },
                new KeyStep { Key = "Enter" },
            },
        };

        var clicker = new Macro
        {
            Name = "Click x10",
            Icon = "↻",
            ProfileId = profileId,
            Order = 2,
            Tags = { "sample", "mouse" },
            Group = "Samples",
            Playback = new PlaybackOptions { LoopCount = 10 },
            Steps =
            {
                new MouseClickStep { Button = MouseButton.Left, Action = ButtonAction.Click },
                new WaitStep { Ms = 100 },
            },
        };

        return new List<Macro> { signature, openApps, clicker };
    }
}
