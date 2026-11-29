using MacroPop.Core.Context;
using MacroPop.Core.Input;
using MacroPop.Core.Menu;
using MacroPop.Core.Models;
using MacroPop.Core.Playback;
using MacroPop.Core.Recording;

namespace MacroPop.Tests;

public class MacroModelTests
{
    [Fact]
    public void ReplaceSteps_MarksUpdatedUntilPlayed()
    {
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var m = new Macro { LastUsedUtc = t0, Steps = { new WaitStep() } };
        Assert.False(m.RecentlyUpdated);

        m.ReplaceSteps(new List<MacroStep> { new KeyStep { Key = "A" }, new KeyStep { Key = "B" } }, t0.AddMinutes(1));
        Assert.Equal(2, m.Steps.Count);
        Assert.True(m.RecentlyUpdated);

        m.LastUsedUtc = t0.AddMinutes(2); // played after the update
        Assert.False(m.RecentlyUpdated);
        Assert.Null(m.Clone(newId: true).UpdatedUtc);
    }

    [Fact]
    public void Menu_RunEntriesCanRecordAndShowUpdated()
    {
        var cfg = AppConfig.CreateDefault();
        var fresh = new Macro { Name = "fresh", Hotkey = "F13" };
        fresh.ReplaceSteps(new List<MacroStep> { new WaitStep() }, DateTime.UtcNow);
        var plain = new Macro { Name = "plain", Hotkey = "F14" };
        cfg.Macros.AddRange(new[] { fresh, plain });

        var entries = PopupMenuBuilder.Build(cfg, cfg.GlobalProfile, Array.Empty<string>(), 8);
        var f = entries.Single(e => e.MacroId == fresh.Id);
        var p = entries.Single(e => e.MacroId == plain.Id);
        Assert.True(f.CanRecord && f.Updated);
        Assert.Equal("UPDATED", f.Hint);
        Assert.False(p.Updated);
        Assert.Equal("F14", p.Hint);
        Assert.False(entries[^1].CanRecord); // More…
    }

    [Fact]
    public void Clone_WithNewId_IsDeepAndDropsHotkeyAndUsage()
    {
        var m = new Macro { Name = "A", Hotkey = "F13", UsageCount = 9, Tags = { "x" }, Steps = { new WaitStep { Ms = 10 } } };
        var c = m.Clone(newId: true);
        Assert.NotEqual(m.Id, c.Id);
        Assert.Null(c.Hotkey);
        Assert.Equal(0, c.UsageCount);
        ((WaitStep)c.Steps[0]).Ms = 99;
        c.Tags.Add("y");
        Assert.Equal(10, ((WaitStep)m.Steps[0]).Ms);
        Assert.Single(m.Tags);
    }

    [Fact]
    public void TagsText_SplitsTrimsAndDedupes()
    {
        var m = new Macro { TagsText = " a, b ,A,, c " };
        Assert.Equal(new[] { "a", "b", "c" }, m.Tags);
        Assert.Equal("a, b, c", m.TagsText);
    }

    [Fact]
    public void EstimatedDuration_SumsWaitsAndTypingDelay()
    {
        var m = new Macro { Steps = { new WaitStep { Ms = 100 }, new TextStep { Text = "abc", DelayPerCharMs = 10 }, new KeyStep() } };
        Assert.Equal(130, m.EstimatedDurationMs());
    }

    [Fact]
    public void Profile_CycleMode_Wraps()
    {
        var p = new Profile { Modes = { "Build", "Farm" } };
        Assert.Equal("Build", p.CycleMode());
        Assert.Equal("Farm", p.CycleMode());
        Assert.Equal("Build", p.CycleMode());
        Assert.Null(new Profile().CycleMode());
    }

    [Fact]
    public void ModesText_KeepsActiveModeValid()
    {
        var p = new Profile { ModesText = "A, B", ActiveMode = "B" };
        p.ModesText = "A, C";
        Assert.Equal("A", p.ActiveMode);
    }

    [Theory]
    [InlineData("Ctrl+Alt+R", 0x52, true, true, false, false)]
    [InlineData("XButton1", 0x05, false, false, false, false)]
    [InlineData("shift+f13", 0x7C, false, false, true, false)]
    [InlineData("Win+Space", 0x20, false, false, false, true)]
    [InlineData("Pause", 0x13, false, false, false, false)]
    public void Hotkey_Parses(string text, int vk, bool ctrl, bool alt, bool shift, bool win)
    {
        Assert.True(Hotkey.TryParse(text, out var hk));
        Assert.Equal(new Hotkey(vk, ctrl, alt, shift, win), hk);
        Assert.True(Hotkey.TryParse(hk.ToString(), out var again));
        Assert.Equal(hk, again);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Hyper+A")]
    [InlineData("NotAKey")]
    public void Hotkey_RejectsGarbage(string text) => Assert.False(Hotkey.TryParse(text, out _));

    [Fact]
    public void Hotkey_MatchesLeftRightModifiersAndExactModifierSet()
    {
        var hk = Hotkey.Parse("Ctrl+Alt+R")!.Value;
        Assert.True(hk.Matches(0x52, new ModifierState(true, true, false, false)));
        Assert.False(hk.Matches(0x52, new ModifierState(true, true, true, false))); // extra Shift
        Assert.False(hk.Matches(0x52, new ModifierState(true, false, false, false)));

        var ctrlOnly = Hotkey.Parse("Ctrl")!.Value;
        Assert.True(ctrlOnly.Matches(KeyNames.RControl, new ModifierState(true, false, false, false)));
    }

    [Theory]
    [InlineData("Ctrl+C", true)]
    [InlineData("Alt+Tab", true)]
    [InlineData("Win+E", true)]
    [InlineData("LButton", true)]
    [InlineData("A", true)]
    [InlineData("XButton1", false)]
    [InlineData("F13", false)]
    [InlineData("Ctrl+Alt+R", false)]
    public void Validator_WarnsOnCommonShortcuts(string text, bool warns) =>
        Assert.Equal(warns, HotkeyValidator.GetWarning(Hotkey.Parse(text)!.Value) is not null);

    [Fact]
    public void KeyNames_RoundTripAndMenuIndex()
    {
        Assert.True(KeyNames.TryGetVk("Esc", out var esc));
        Assert.Equal("Esc", KeyNames.GetName(esc));
        Assert.True(KeyNames.TryGetVk("VK5B", out var win));
        Assert.Equal(0x5B, win);
        Assert.Equal(0, KeyNames.MenuIndexForKey(0x31));
        Assert.Equal(7, KeyNames.MenuIndexForKey(0x68));
        Assert.Equal(-1, KeyNames.MenuIndexForKey(0x39));
    }

    [Fact]
    public void ColorsMatch_RespectsTolerance()
    {
        Assert.True(WaitForPixelStep.TryParseColor("#102030", out var c));
        Assert.True(WaitForPixelStep.ColorsMatch(c, 0x121E30, 2));
        Assert.False(WaitForPixelStep.ColorsMatch(c, 0x141E30, 2));
    }

    // ---------------------------------------------------------------- context + menu

    [Fact]
    public void ProfileResolver_MatchesProcessAndTitle_ElseGlobal()
    {
        var cfg = AppConfig.CreateDefault();
        var any = new Profile { Name = "Notepad", Processes = { "Notepad.exe" } };
        var titled = new Profile { Name = "Docs", Processes = { "chrome" }, TitleContains = "Docs" };
        cfg.Profiles.Add(any);
        cfg.Profiles.Add(titled);

        Assert.Same(any, ProfileResolver.Resolve(cfg, new WindowContext("notepad", "x")));
        Assert.Same(titled, ProfileResolver.Resolve(cfg, new WindowContext("chrome", "My Docs - Chrome")));
        Assert.Same(cfg.GlobalProfile, ProfileResolver.Resolve(cfg, new WindowContext("chrome", "News")));
        Assert.Same(cfg.GlobalProfile, ProfileResolver.Resolve(cfg, WindowContext.Empty));
    }

    [Fact]
    public void Menu_OrdersRunningMostUsedThenMore()
    {
        var cfg = AppConfig.CreateDefault();
        var p = cfg.GlobalProfile;
        Macro M(string name, int uses = 0, bool pinned = false, int order = 0) =>
            new() { Name = name, UsageCount = uses, Pinned = pinned, Order = order };
        var running = M("running");
        var hot = M("hot", uses: 50);
        var warm = M("warm", uses: 5);
        var cold = M("cold");
        cfg.Macros.AddRange(new[] { cold, warm, hot, running });

        var entries = PopupMenuBuilder.Build(cfg, p, new[] { running.Id }, 8);

        Assert.Equal(new[] { "Stop running", "hot", "warm", "cold", "New macro (record)", "More…" }, entries.Select(e => e.Label));
        Assert.DoesNotContain(entries, e => e.Kind == PopupEntryKind.Mode);
        Assert.Equal(PopupEntryKind.Stop, entries[0].Kind);
        Assert.Equal(Enumerable.Range(1, entries.Count), entries.Select(e => e.Number));
    }

    [Fact]
    public void Menu_RespectsItemCount_AndIgnoresOldModes()
    {
        var cfg = AppConfig.CreateDefault();
        var p = new Profile { Modes = { "Build", "Farm" }, ActiveMode = "Farm" };
        cfg.Profiles.Add(p);
        for (int i = 0; i < 10; i++) cfg.Macros.Add(new Macro { Name = "m" + i, ProfileId = p.Id, Order = i });
        cfg.Macros.Add(new Macro { Name = "build-only", ProfileId = p.Id, Mode = "Build", UsageCount = 100 });

        var entries = PopupMenuBuilder.Build(cfg, p, Array.Empty<string>(), 5);

        Assert.Equal(5, entries.Count);
        Assert.Equal("build-only", entries[0].Label); // modes are gone: every macro shows
        Assert.Equal(PopupEntryKind.New, entries[^2].Kind);
        Assert.Equal(PopupEntryKind.More, entries[^1].Kind);
        Assert.DoesNotContain(entries, e => e.Kind == PopupEntryKind.Mode);
    }

    [Theory]
    [InlineData(100, 100, 112, 112)]     // room below-right
    [InlineData(1890, 100, 1588, 112)]   // flips left near the right edge
    [InlineData(100, 1030, 112, 718)]    // flips up near the bottom
    [InlineData(1890, 1030, 1588, 718)]  // both
    public void Placement_FlipsAtEdges(int cx, int cy, int ex, int ey)
    {
        var (x, y) = PopupPlacement.AtCursor(cx, cy, 290, 300, new ScreenRect(0, 0, 1920, 1040));
        Assert.Equal((ex, ey), (x, y));
    }

    [Fact]
    public void Placement_ClampsOnTinyScreens()
    {
        var (x, y) = PopupPlacement.AtCursor(50, 50, 400, 400, new ScreenRect(0, 0, 300, 300));
        Assert.Equal((0, 0), (x, y));
    }

    // ---------------------------------------------------------------- recorder

    [Fact]
    public void Recorder_ProducesStepsWithWaits_AndTrimsStopHotkeyModifiers()
    {
        var r = new MacroRecorder(new RecordingSettings { IgnoreMouseMovement = true, MinWaitMs = 10 });
        r.Start(1000);
        r.Add(InputEvent.Key(KeyNames.LControl, false, 1001)); // up of a key held before start: ignored
        r.Add(InputEvent.Key(0x41, true, 1100));
        r.Add(InputEvent.Key(0x41, true, 1130)); // auto-repeat: ignored
        r.Add(InputEvent.Key(0x41, false, 1150));
        r.Add(InputEvent.Move(5, 5, 1160));       // ignored
        r.Add(InputEvent.Mouse(KeyNames.LButton, true, 30, 40, 1300));
        r.Add(InputEvent.Mouse(KeyNames.LButton, false, 30, 40, 1305));
        r.Add(InputEvent.Key(KeyNames.LControl, true, 2000)); // stop hotkey modifiers…
        r.Add(InputEvent.Key(KeyNames.LAlt, true, 2010));
        var steps = r.Stop();

        Assert.Equal(new[]
        {
            "KEY      A [DOWN]",
            "WAIT     50 ms",
            "KEY      A [UP]",
            "WAIT     150 ms",
            "CLICK    LEFT [DOWN] @ 30,40",
            "CLICK    LEFT [UP] @ 30,40",
        }, steps.Select(s => s.Describe()));
        Assert.False(r.IsRecording);
    }

    [Fact]
    public void Recorder_KeepsTheTimeBeforeTheFirstStepAndAfterTheLastStep()
    {
        var r = new MacroRecorder(new RecordingSettings { IgnoreMouseMovement = true, MinWaitMs = 10 });
        r.Start(1000);
        r.Add(InputEvent.Key(0x41, true, 1400));
        r.Add(InputEvent.Key(0x41, false, 1450));
        r.Add(InputEvent.Key(KeyNames.LControl, true, 2000)); // stop hotkey modifier: trimmed
        var steps = r.Stop(now: 2600);

        Assert.Equal(new[]
        {
            "WAIT     400 ms",
            "KEY      A [DOWN]",
            "WAIT     50 ms",
            "KEY      A [UP]",
            "WAIT     1150 ms", // from the last kept step (1450) to stopping (2600)
        }, steps.Select(s => s.Describe()));
    }

    [Fact]
    public void Recorder_EndWaitGoesBeforeReleasingKeysStillHeld_AndStaysOutOfMousePaths()
    {
        var r = new MacroRecorder(new RecordingSettings { IgnoreMouseMovement = false, MinMoveIntervalMs = 0, MinWaitMs = 1 });
        r.Start(0);
        r.Add(InputEvent.Key(0x41, true, 100));
        r.Add(InputEvent.Move(10, 10, 200));
        r.Add(InputEvent.Move(20, 20, 300));
        var steps = r.Stop(now: 1000);

        Assert.IsType<WaitStep>(steps[0]);
        Assert.Equal(100, ((WaitStep)steps[0]).Ms);
        var path = steps.OfType<MousePathStep>().Single();
        Assert.Equal(200, path.DurationMs); // key to last move; the 700 ms after it is not added to the MOVE
        Assert.Equal(700, ((WaitStep)steps[^2]).Ms);
        Assert.True(steps[^1] is KeyStep { Action: KeyAction.Up });
    }

    [Fact]
    public void Recorder_EmptyRecordingStaysEmpty()
    {
        var r = new MacroRecorder(new RecordingSettings());
        r.Start(0);
        Assert.Empty(r.Stop(now: 5000));
    }

    [Fact]
    public void Recorder_RelativeToCursor_OffsetsCoordinates_AndThrottlesMoves()
    {
        var r = new MacroRecorder(new RecordingSettings { IgnoreMouseMovement = false, MinMoveIntervalMs = 15, CoordinateMode = CoordinateMode.RelativeToCursor });
        r.Start(0, originX: 100, originY: 200);
        r.Add(InputEvent.Move(110, 210, 0));
        r.Add(InputEvent.Move(111, 211, 5));   // throttled
        r.Add(InputEvent.Move(120, 220, 20));
        var steps = r.Stop();
        var path = Assert.IsType<MousePathStep>(Assert.Single(steps));
        Assert.Equal(2, path.Points.Count);
        Assert.Equal((10, 10), (path.Points[0].X, path.Points[0].Y));
        Assert.Equal(CoordinateMode.RelativeToCursor, path.Mode);
    }

    // ---------------------------------------------------------------- playback engine (fake sink)

    private sealed class FakeSink : IInputSink
    {
        public readonly List<string> Log = new();
        public void KeyDown(int vk) { lock (Log) Log.Add("down " + KeyNames.GetName(vk)); }
        public void KeyUp(int vk) { lock (Log) Log.Add("up " + KeyNames.GetName(vk)); }
        public void TypeText(string text) { lock (Log) Log.Add("type " + text); }
        public void MouseDown(MouseButton b) { lock (Log) Log.Add("mdown " + b); }
        public void MouseUp(MouseButton b) { lock (Log) Log.Add("mup " + b); }
        public void MoveTo(int x, int y) { lock (Log) Log.Add($"move {x},{y}"); }
        public void Scroll(int delta, bool horizontal) { lock (Log) Log.Add("scroll " + delta); }
        public (int X, int Y) GetCursorPosition() => (100, 100);
        public (int X, int Y)? GetForegroundWindowOrigin() => (50, 60);
        public (int W, int H) Screen = (0, 0);
        public (int W, int H) GetScreenSize() => Screen;
        public bool IsKeyDown(int vk) => false;
        public int GetPixel(int x, int y) => 0x123456;
        public void ReleaseAll() { lock (Log) Log.Add("releaseAll"); }
    }

    [Fact]
    public async Task Engine_StretchesPositionsToTheScreenSize()
    {
        // Made on 1920x1080, played on 1280x720: every position is two thirds.
        var sink = new FakeSink { Screen = (1280, 720) };
        var engine = new PlaybackEngine(sink);
        var m = new Macro
        {
            ScreenWidth = 1920, ScreenHeight = 1080,
            Playback = { Speed = 10 },
            Steps =
            {
                new MouseMoveStep { X = 1500, Y = 900 },
                new MouseClickStep { X = 960, Y = 540 },
                new MousePathStep { Points = { new PathPoint { X = 300, Y = 150, T = 0 } }, RecordedMs = 0, DurationMs = 0 },
                new MouseMoveStep { X = 30, Y = 30, Mode = CoordinateMode.RelativeToCursor },
            },
        };
        await engine.Start(m)!;
        Assert.Equal(new[] { "move 1000,600", "move 640,360", "mdown Left", "mup Left", "move 200,100", "move 120,120" }, sink.Log);
    }

    [Fact]
    public async Task Engine_LeavesPositionsAloneWithoutAScreenSize()
    {
        var sink = new FakeSink { Screen = (1280, 720) };
        var engine = new PlaybackEngine(sink);
        var m = new Macro { Steps = { new MouseMoveStep { X = 1500, Y = 900 } } };
        await engine.Start(m)!;
        Assert.Equal(new[] { "move 1500,900" }, sink.Log);
    }

    [Fact]
    public void ReplaceSteps_KeepsTheMacrosScreenSizeAndConvertsTheRecording()
    {
        var m = new Macro { ScreenWidth = 1920, ScreenHeight = 1080 };
        m.ReplaceSteps(new List<MacroStep> { new MouseClickStep { X = 640, Y = 360 } }, DateTime.UtcNow, (1280, 720));
        Assert.Equal((1920, 1080), (m.ScreenWidth, m.ScreenHeight));
        var c = Assert.IsType<MouseClickStep>(m.Steps[0]);
        Assert.Equal((960, 540), (c.X, c.Y));

        var fresh = new Macro();
        fresh.ReplaceSteps(new List<MacroStep> { new MouseClickStep { X = 10, Y = 20 } }, DateTime.UtcNow, (1280, 720));
        Assert.Equal((1280, 720), (fresh.ScreenWidth, fresh.ScreenHeight));
        Assert.Equal((10, 20), (((MouseClickStep)fresh.Steps[0]).X, ((MouseClickStep)fresh.Steps[0]).Y));
    }

    [Fact]
    public async Task Engine_RunsStepsLoopsAndResolvesRelativeCoordinates()
    {
        var sink = new FakeSink();
        var engine = new PlaybackEngine(sink);
        var m = new Macro
        {
            Playback = { LoopCount = 2, Speed = 10 },
            Steps =
            {
                new KeyStep { Key = "A" },
                new MouseMoveStep { X = 1, Y = 2, Mode = CoordinateMode.RelativeToCursor },
                new MouseClickStep { X = 3, Y = 4, Mode = CoordinateMode.RelativeToWindow },
                new WaitStep { Ms = 10 },
            },
        };
        await engine.Start(m)!;
        Assert.Equal(new[]
        {
            "down A", "up A", "move 101,102", "move 53,64", "mdown Left", "mup Left",
            "down A", "up A", "move 101,102", "move 53,64", "mdown Left", "mup Left",
        }, sink.Log);
        Assert.False(engine.AnyRunning);
    }

    [Fact]
    public async Task Engine_StopReleasesKeysTheMacroHeld()
    {
        var sink = new FakeSink();
        var engine = new PlaybackEngine(sink);
        var m = new Macro
        {
            Playback = { LoopUntilStopped = true },
            Steps = { new KeyStep { Key = "Shift", Action = KeyAction.Down }, new WaitStep { Ms = 20 } },
        };
        var task = engine.Start(m)!;
        Assert.Null(engine.Start(m)); // already running
        await Task.Delay(60);
        Assert.True(engine.IsRunning(m.Id));
        engine.Stop(m.Id);
        await task;
        Assert.False(engine.IsRunning(m.Id));
        Assert.Equal("up Shift", sink.Log[^1]);
    }

    [Fact]
    public async Task Engine_WaitForPixel_TimesOutAndContinues()
    {
        var sink = new FakeSink();
        var engine = new PlaybackEngine(sink);
        var m = new Macro { Steps = { new WaitForPixelStep { Color = "#FFFFFF", TimeoutMs = 30, PollMs = 5 }, new TextStep { Text = "done" } } };
        await engine.Start(m)!;
        Assert.Equal("type e", sink.Log[^1]);
    }

    [Fact]
    public async Task Engine_TypesTextOneRuneAtATime()
    {
        var sink = new FakeSink();
        var engine = new PlaybackEngine(sink);
        var m = new Macro { Steps = { new TextStep { Text = "a😀\nb" } } };
        await engine.Start(m)!;
        Assert.Equal(new[] { "type a", "type 😀", "type \n", "type b" }, sink.Log);
    }
}
