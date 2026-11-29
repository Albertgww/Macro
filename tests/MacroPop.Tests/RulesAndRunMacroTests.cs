using MacroPop.Core.Input;
using MacroPop.Core.Models;
using MacroPop.Core.Playback;
using MacroPop.Storage;
using Xunit;

namespace MacroPop.Tests;

public class RulesAndRunMacroTests
{
    private sealed class Sink : IInputSink
    {
        public readonly List<string> Log = new();
        private int _x = 100, _y = 100;
        public volatile int Pixel = 0x000000;
        private void Add(string s) { lock (Log) Log.Add(s); }
        public string[] Snapshot() { lock (Log) return Log.ToArray(); }
        public void KeyDown(int vk) => Add("down " + KeyNames.GetName(vk));
        public void KeyUp(int vk) => Add("up " + KeyNames.GetName(vk));
        public void TypeText(string text) => Add("type " + text);
        public void MouseDown(MouseButton b) => Add("mdown " + b);
        public void MouseUp(MouseButton b) => Add("mup " + b);
        public void MoveTo(int x, int y) { lock (Log) { _x = x; _y = y; Log.Add($"move {x},{y}"); } }
        public void Scroll(int delta, bool horizontal) => Add("scroll " + delta);
        public (int X, int Y) GetCursorPosition() { lock (Log) return (_x, _y); }
        public (int X, int Y)? GetForegroundWindowOrigin() => (0, 0);
        public bool IsKeyDown(int vk) => false;
        public int GetPixel(int x, int y) => Pixel;
        public void ReleaseAll() => Add("releaseAll");
    }

    private static (PlaybackEngine Engine, Sink Sink, List<Macro> All) Setup(params Macro[] macros)
    {
        var sink = new Sink();
        var all = macros.ToList();
        var engine = new PlaybackEngine(sink)
        {
            ResolveMacro = id => all.FirstOrDefault(m => m.Id == id),
            FindMacroIdByName = n => all.FirstOrDefault(m => m.Name == n)?.Id,
        };
        return (engine, sink, all);
    }

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 3000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Combined_RunsBothAtTheSameTime_AndLastsUntilBothAreDone()
    {
        var a = new Macro { Name = "A", Steps = { new KeyStep { Key = "A" }, new WaitStep { Ms = 150 }, new KeyStep { Key = "B" } } };
        var b = new Macro { Name = "B", Steps = { new KeyStep { Key = "C" } } };
        var both = new Macro { Name = "A + B", Steps = { new RunMacroStep { MacroId = a.Id }, new RunMacroStep { MacroId = b.Id } } };
        var (engine, sink, _) = Setup(a, b, both);

        var task = engine.Start(both)!;
        await WaitFor(() => sink.Snapshot().Contains("down C"));
        Assert.DoesNotContain("down B", sink.Snapshot()); // C ran while A was still waiting
        Assert.True(engine.IsRunning(both.Id));
        await task;

        Assert.Contains("down B", sink.Snapshot());
        Assert.False(engine.AnyRunning);
    }

    [Fact]
    public async Task StoppingTheCombinedMacro_StopsWhatItStarted()
    {
        var a = new Macro { Name = "A", Playback = { LoopUntilStopped = true }, Steps = { new WaitStep { Ms = 20 } } };
        var both = new Macro { Name = "both", Steps = { new RunMacroStep { MacroId = a.Id } } };
        var (engine, _, _) = Setup(a, both);

        var task = engine.Start(both)!;
        await WaitFor(() => engine.IsRunning(a.Id));
        engine.Stop(both.Id);
        await task;
        await WaitFor(() => !engine.AnyRunning);
    }

    [Fact]
    public async Task MacroThatRunsItself_IsRefused()
    {
        var a = new Macro { Name = "A" };
        var b = new Macro { Name = "B", Steps = { new RunMacroStep { MacroId = a.Id } } };
        a.Steps.Add(new RunMacroStep { MacroId = b.Id });
        var (engine, sink, _) = Setup(a, b);
        string? error = null;
        engine.MacroFailed += (_, ex) => error = ex.Message;

        await engine.Start(a)!;

        Assert.Contains("runs itself (A → B → A)", error);
        Assert.Empty(sink.Snapshot());
    }

    [Fact]
    public void RunMacroStep_IgnoresNullFromADropDown()
    {
        var r = new RunMacroStep { MacroId = "abc" };
        r.MacroId = null!;
        Assert.Equal("abc", r.MacroId);
    }

    [Fact]
    public void FindCycle_NullWithoutLoop()
    {
        var a = new Macro { Name = "A" };
        var b = new Macro { Name = "B", Steps = { new RunMacroStep { MacroId = a.Id }, new RunMacroStep { MacroId = a.Id } } };
        var all = new[] { a, b };
        Assert.Null(MacroGraph.FindCycle(b, id => all.FirstOrDefault(m => m.Id == id)));
    }


    [Fact]
    public async Task Rule_PausesMacro_RunsScript_PutsCursorAndKeysBack_AndResumes()
    {
        var main = new Macro
        {
            Name = "main",
            Steps =
            {
                new KeyStep { Key = "Shift", Action = KeyAction.Down },
                new MouseMoveStep { X = 10, Y = 20 },
                new WaitStep { Ms = 400 },
                new KeyStep { Key = "Q" },
                new KeyStep { Key = "Shift", Action = KeyAction.Up },
            },
            Rules = { new MacroRule { X = 5, Y = 5, Color = "#FF0000", Tolerance = 0, CheckMs = 10, Script = "click 500,600\nwait 50" } },
        };
        var (engine, sink, _) = Setup(main);
        Assert.False(engine.AnyWatching);

        var task = engine.Start(main)!;
        await WaitFor(() => sink.Snapshot().Contains("move 10,20"));
        Assert.True(engine.AnyWatching);
        sink.Pixel = 0xFF0000;                                      // the color appears
        await task;

        var log = sink.Snapshot().ToList();
        int click = log.IndexOf("move 500,600");
        Assert.True(click > 0);
        Assert.Equal("up Shift", log[click - 1]);                   // let go of what main held
        int back = log.IndexOf("move 10,20", click);
        Assert.True(back > click);                                  // cursor put back
        Assert.Equal("down Shift", log[back + 1]);                  // keys pressed again
        Assert.True(log.IndexOf("down Q") > back);                  // main continued after the script
        Assert.Equal(1, log.Count(l => l == "move 500,600"));       // ran once while the color stayed
        await WaitFor(() => !engine.AnyWatching);
    }

    [Fact]
    public async Task Rule_WithoutPause_RunsAtTheSameTime_AndKeepsTheCursor()
    {
        var main = new Macro
        {
            Name = "main",
            Steps = { new WaitStep { Ms = 300 }, new KeyStep { Key = "Q" } },
            Rules = { new MacroRule { Color = "#00FF00", Tolerance = 0, CheckMs = 10, PauseMacro = false, ReturnCursor = false, Script = "move 7,8\nkey F" } },
        };
        var (engine, sink, _) = Setup(main);
        sink.Pixel = 0x00FF00;
        await engine.Start(main)!;

        var log = sink.Snapshot().ToList();
        Assert.True(log.IndexOf("down F") >= 0 && log.IndexOf("down F") < log.IndexOf("down Q"));
        Assert.Equal("move 7,8", log.Last(l => l.StartsWith("move")));
    }

    [Fact]
    public async Task AreaRule_StartsWhenTheAreaLooksTheSame()
    {
        // Remembered as all green; the sink's screen is all green, so the area matches.
        var green = Enumerable.Repeat(0x00FF00, 10 * 10).ToArray();
        var main = new Macro
        {
            Name = "main",
            Steps = { new WaitStep { Ms = 300 }, new KeyStep { Key = "Q" } },
            Rules = { new MacroRule { X = 5, Y = 5, Area = AreaSpec.From(green, 10, 10, 10, 10), Tolerance = 0, CheckMs = 10, PauseMacro = false, ReturnCursor = false, Script = "key F" } },
        };
        var (engine, sink, _) = Setup(main);
        sink.Pixel = 0x00FF00;
        await engine.Start(main)!;
        Assert.Contains("down F", sink.Snapshot());

        var (engine2, sink2, _) = Setup(main);
        sink2.Pixel = 0xFF0000;
        await engine2.Start(main)!;
        Assert.DoesNotContain("down F", sink2.Snapshot());
    }

    [Theory]
    [InlineData(RuleRepeat.WhenItAppears, 2)]
    [InlineData(RuleRepeat.OncePerRun, 1)]
    public async Task Rule_RepeatModes(RuleRepeat repeat, int expected)
    {
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { new WaitStep { Ms = 20 } },
            Rules = { new MacroRule { Color = "#00FF00", Tolerance = 0, CheckMs = 10, Repeat = repeat, ReturnCursor = false, Script = "key F" } },
        };
        var (engine, sink, _) = Setup(m);
        var task = engine.Start(m)!;

        sink.Pixel = 0x00FF00;
        await WaitFor(() => sink.Snapshot().Count(l => l == "down F") == 1);
        await Task.Delay(80);
        Assert.Equal(1, sink.Snapshot().Count(l => l == "down F"));  // not again while it stays
        sink.Pixel = 0;
        await Task.Delay(60);
        sink.Pixel = 0x00FF00;
        await Task.Delay(150);
        Assert.Equal(expected, sink.Snapshot().Count(l => l == "down F"));

        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task Rule_Until_RepeatsItsStepsUntilTheOtherRuleSeesItsSpot()
    {
        // A fires on green and keeps pressing F until B's spot (red) shows; B then presses G once.
        var b = new MacroRule { Name = "B", Color = "#FF0000", Tolerance = 0, CheckMs = 10, PauseMacro = false, ReturnCursor = false, Script = "key G" };
        var a = new MacroRule { Name = "A", Color = "#00FF00", Tolerance = 0, CheckMs = 10, PauseMacro = false, ReturnCursor = false, Script = "key F\nwait 5", UntilRuleId = b.Id };
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { new WaitStep { Ms = 20 } },
            Rules = { a, b },
        };
        var (engine, sink, _) = Setup(m);
        var task = engine.Start(m)!;

        sink.Pixel = 0x00FF00;
        await WaitFor(() => sink.Snapshot().Count(l => l == "down F") >= 3); // it repeats, green or not
        sink.Pixel = 0xFF0000;
        await WaitFor(() => sink.Snapshot().Contains("down G"));
        int fs = sink.Snapshot().Count(l => l == "down F");
        await Task.Delay(100);
        Assert.Equal(fs, sink.Snapshot().Count(l => l == "down F")); // stopped repeating

        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task Rule_ThenIf_WaitsForEachStageInOrder()
    {
        // IF green: F. THEN IF red: G. THEN IF blue: H (gives up after 100 ms if it never shows).
        var rule = new MacroRule
        {
            Color = "#00FF00", Tolerance = 0, CheckMs = 10, PauseMacro = false, ReturnCursor = false, Repeat = RuleRepeat.OncePerRun,
            Script = "key F",
            Then = new()
            {
                new MacroRule { Color = "#FF0000", Tolerance = 0, CheckMs = 10, Script = "key G" },
                new MacroRule { Color = "#0000FF", Tolerance = 0, CheckMs = 10, GiveUpMs = 100, Script = "key H" },
            },
        };
        var m = new Macro { Name = "m", Playback = { LoopUntilStopped = true }, Steps = { new WaitStep { Ms = 20 } }, Rules = { rule } };
        var (engine, sink, _) = Setup(m);
        var task = engine.Start(m)!;

        sink.Pixel = 0x00FF00;
        await WaitFor(() => sink.Snapshot().Contains("down F"));
        await Task.Delay(60);
        Assert.DoesNotContain("down G", sink.Snapshot()); // still waiting for red
        sink.Pixel = 0xFF0000;
        await WaitFor(() => sink.Snapshot().Contains("down G"));
        await Task.Delay(200);
        Assert.DoesNotContain("down H", sink.Snapshot()); // blue never showed: gave up

        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task Rule_ThenIf_GivingUpSkipsOnlyThatStage()
    {
        // IF green: F. THEN IF blue (gives up after 50 ms): H. THEN IF green: G. Blue never shows, so H is
        // skipped and G still runs.
        var rule = new MacroRule
        {
            Color = "#00FF00", Tolerance = 0, CheckMs = 10, PauseMacro = false, ReturnCursor = false, Repeat = RuleRepeat.OncePerRun,
            Script = "key F",
            Then = new()
            {
                new MacroRule { Color = "#0000FF", Tolerance = 0, CheckMs = 10, GiveUpMs = 50, Script = "key H" },
                new MacroRule { Color = "#00FF00", Tolerance = 0, CheckMs = 10, Script = "key G" },
            },
        };
        var m = new Macro { Name = "m", Playback = { LoopUntilStopped = true }, Steps = { new WaitStep { Ms = 20 } }, Rules = { rule } };
        var (engine, sink, _) = Setup(m);
        var task = engine.Start(m)!;

        sink.Pixel = 0x00FF00;
        await WaitFor(() => sink.Snapshot().Contains("down G"));
        Assert.DoesNotContain("down H", sink.Snapshot());

        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task Rule_ThenIf_StageRepeatsUntilAnotherRuleSeesItsSpot()
    {
        // IF green: F, THEN IF green: G over and over until "stop" (red) shows.
        var stop = new MacroRule { Name = "stop", Enabled = false, Color = "#FF0000", Tolerance = 0, CheckMs = 10 };
        var rule = new MacroRule
        {
            Color = "#00FF00", Tolerance = 0, CheckMs = 10, PauseMacro = false, ReturnCursor = false, Repeat = RuleRepeat.OncePerRun,
            Script = "key F",
            Then = new() { new MacroRule { Color = "#00FF00", Tolerance = 0, CheckMs = 10, Script = "key G\nwait 5", UntilRuleId = stop.Id } },
        };
        var m = new Macro { Name = "m", Playback = { LoopUntilStopped = true }, Steps = { new WaitStep { Ms = 20 } }, Rules = { rule, stop } };
        var (engine, sink, _) = Setup(m);
        var task = engine.Start(m)!;

        sink.Pixel = 0x00FF00;
        await WaitFor(() => sink.Snapshot().Count(l => l == "down G") >= 3);
        sink.Pixel = 0xFF0000;
        await Task.Delay(60);
        int gs = sink.Snapshot().Count(l => l == "down G");
        await Task.Delay(100);
        Assert.Equal(gs, sink.Snapshot().Count(l => l == "down G"));

        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task Rule_UntilPicture_RepeatsUntilItsOwnAreaShows()
    {
        // Green: press F over and over until the area looks red (its own "until" picture).
        var red = Enumerable.Repeat(0xFF0000, 10 * 10).ToArray();
        var rule = new MacroRule
        {
            Color = "#00FF00", Tolerance = 0, CheckMs = 10, PauseMacro = false, ReturnCursor = false, Repeat = RuleRepeat.OncePerRun,
            Script = "key F\nwait 5",
            UntilCheck = new RuleCheck { X = 5, Y = 5, Area = AreaSpec.From(red, 10, 10, 10, 10), Tolerance = 0 },
        };
        var m = new Macro { Name = "m", Playback = { LoopUntilStopped = true }, Steps = { new WaitStep { Ms = 20 } }, Rules = { rule } };
        var (engine, sink, _) = Setup(m);
        var task = engine.Start(m)!;

        sink.Pixel = 0x00FF00;
        await WaitFor(() => sink.Snapshot().Count(l => l == "down F") >= 3);
        sink.Pixel = 0xFF0000;
        await Task.Delay(60);
        int fs = sink.Snapshot().Count(l => l == "down F");
        await Task.Delay(100);
        Assert.Equal(fs, sink.Snapshot().Count(l => l == "down F"));

        engine.StopAll();
        await task;
    }

    [Fact]
    public void Rule_Clone_CopiesThenStages()
    {
        var r = new MacroRule { Then = new() { new MacroRule { Script = "key G" } } };
        var c = r.Clone();
        Assert.NotSame(r.Then[0], c.Then![0]);
        Assert.Equal("key G", c.Then[0].Script);
    }

    [Fact]
    public void Rule_Until_IgnoresAMissingOrSelfTarget()
    {
        var a = new MacroRule();
        a.UntilRuleId = a.Id;
        Assert.Null(a.UntilRule(new[] { a }));
        a.UntilRuleId = "nope";
        Assert.Null(a.UntilRule(new[] { a }));
        var b = new MacroRule();
        a.UntilRuleId = b.Id;
        Assert.Same(b, a.UntilRule(new[] { a, b }));
        Assert.NotEqual(a.Id, b.Id);
    }

    [Fact]
    public async Task Rule_WhileTrue_Repeats_AndIsNotFlipsTheMatch()
    {
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { new WaitStep { Ms = 20 } },
            Rules = { new MacroRule { Color = "#00FF00", Tolerance = 0, Not = true, CheckMs = 10, Repeat = RuleRepeat.WhileTrue, ReturnCursor = false, Script = "key F" } },
        };
        var (engine, sink, _) = Setup(m);
        var task = engine.Start(m)!;                                 // pixel is black: "is not green" holds
        await WaitFor(() => sink.Snapshot().Count(l => l == "down F") >= 3);
        sink.Pixel = 0x00FF00;
        await Task.Delay(50);
        int n = sink.Snapshot().Count(l => l == "down F");
        await Task.Delay(80);
        Assert.Equal(n, sink.Snapshot().Count(l => l == "down F"));
        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task Rule_WithABadScript_StopsTheMacroAndNamesTheLine()
    {
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { new WaitStep { Ms = 20 } },
            Rules = { new MacroRule { Name = "lvl", Color = "#000000", CheckMs = 10, Script = "click\njump 3" } },
        };
        var (engine, _, _) = Setup(m);
        string? error = null;
        engine.MacroFailed += (_, ex) => error = ex.Message;
        await engine.Start(m)!;
        Assert.Equal("variable 'lvl': line 2: unknown command 'jump'", error);
    }

    [Fact]
    public void Script_ParsesEveryCommand()
    {
        var text = string.Join("\n",
            "# comment", "click 1480,45", "click right 2,3", "double", "mouse down left 4,5", "move 6,7",
            "key e", "key ctrl+c", "key down shift", "type hello world", "wait 1.5s", "wait 250ms", "scroll -2",
            "run Other", "start Other");
        var r = StepScript.Parse(text, n => n == "Other" ? "id1" : null);
        Assert.True(r.Ok, string.Join(";", r.Errors));
        Assert.Equal(16, r.Steps.Count);
        var c = Assert.IsType<MouseClickStep>(r.Steps[0]);
        Assert.Equal((1480, 45), (c.X, c.Y));
        Assert.Equal(MouseButton.Right, ((MouseClickStep)r.Steps[1]).Button);
        Assert.Equal(ButtonAction.DoubleClick, ((MouseClickStep)r.Steps[2]).Action);
        Assert.Equal(ButtonAction.Down, ((MouseClickStep)r.Steps[3]).Action);
        Assert.Equal("E", ((KeyStep)r.Steps[5]).Key);
        Assert.Equal(new[] { KeyAction.Down, KeyAction.Press, KeyAction.Up }, r.Steps.Skip(6).Take(3).Select(s => ((KeyStep)s).Action));
        Assert.Equal(KeyAction.Down, ((KeyStep)r.Steps[9]).Action);
        Assert.Equal("hello world", ((TextStep)r.Steps[10]).Text);
        Assert.Equal(1500, ((WaitStep)r.Steps[11]).Ms);
        Assert.Equal(250, ((WaitStep)r.Steps[12]).Ms);
        Assert.Equal(-240, ((ScrollStep)r.Steps[13]).Delta);
        Assert.True(((RunMacroStep)r.Steps[14]).Wait);
        Assert.False(((RunMacroStep)r.Steps[15]).Wait);
        Assert.Equal("id1", ((RunMacroStep)r.Steps[15]).MacroId);
    }

    [Fact]
    public void Script_ReportsErrorsWithLineNumbers()
    {
        var r = StepScript.Parse("click\nkey nosuchkey\nwait soon\nrun Missing", _ => null);
        Assert.Equal(new[]
        {
            "line 2: unknown key 'nosuchkey'",
            "line 3: write 'wait 500' (ms) or 'wait 1.5s'",
            "line 4: no macro called 'Missing'",
        }, r.Errors);
    }

    [Fact]
    public void Script_FormatThenParse_GivesTheSameSteps()
    {
        var steps = new List<MacroStep>
        {
            new MouseClickStep { X = 1480, Y = 45 }, new WaitStep { Ms = 1500 },
            new MouseClickStep { Button = MouseButton.Right, Action = ButtonAction.Down },
            new KeyStep { Key = "Shift", Action = KeyAction.Up }, new TextStep { Text = "hi" },
        };
        var text = StepScript.Format(steps);
        Assert.Equal("click 1480,45\nwait 1500\nmouse down right\nkey up Shift\ntype hi", text.Replace("\r", ""));
        var back = StepScript.Parse(text);
        Assert.True(back.Ok, string.Join(";", back.Errors));
        Assert.Equal(steps.Select(s => s.Describe()), back.Steps.Select(s => s.Describe()));
    }

    [Fact]
    public void OldWatcher_LinkedToAMainMacro_BecomesARuleOnIt()
    {
        var cfg = AppConfig.CreateDefault();
        var main = new Macro { Name = "Farm" };
        var w = new Macro
        {
            Name = "Level up",
            Watcher = new ColorWatcher { Enabled = true, X = 140, Y = 892, Color = "#A45221", Tolerance = 16, PollMs = 100, MainMacroId = main.Id },
            Steps = { new MouseClickStep { X = 1480, Y = 45 }, new WaitStep { Ms = 1500 } },
        };
        cfg.Macros.AddRange(new[] { main, w });

        var back = Json.DeserializeConfig(Json.SerializeConfig(cfg));
        var rule = Assert.Single(back.Macros.Single(m => m.Name == "Farm").Rules);
        Assert.Equal((140, 892, "#A45221", 16, 100), (rule.X, rule.Y, rule.Color, rule.Tolerance, rule.CheckMs));
        Assert.Equal("click 1480,45\nwait 1500", rule.Script.Replace("\r", ""));
        Assert.True(rule.PauseMacro);
        Assert.Equal("Level up", rule.Name);
        Assert.All(back.Macros, m => Assert.Null(m.Watcher));
        Assert.DoesNotContain("\"watcher\"", Json.SerializeConfig(back));
    }

    [Fact]
    public void OldWatcher_OnItsOwn_GetsTheRuleItself_AndJustWaits()
    {
        var cfg = AppConfig.CreateDefault();
        var w = new Macro
        {
            Name = "W",
            Watcher = new ColorWatcher { Enabled = true, Color = "#123456", MainMacroId = "gone" },
            Steps = { new KeyStep { Key = "F" } },
        };
        cfg.Macros.Add(w);
        var back = Json.DeserializeConfig(Json.SerializeConfig(cfg)).Macros.Single(m => m.Name == "W");
        var rule = Assert.Single(back.Rules);
        Assert.Equal("key F", rule.Script);
        Assert.False(rule.PauseMacro);
        Assert.True(back.Playback.LoopUntilStopped);
        Assert.IsType<WaitStep>(Assert.Single(back.Steps));
    }

    [Fact]
    public void Rules_SurviveJson_AndCloneIsDeep()
    {
        var cfg = AppConfig.CreateDefault();
        var m = new Macro { Name = "M", Rules = { new MacroRule { Name = "r", Not = true, Repeat = RuleRepeat.OncePerRun, Script = "key F", PauseMacro = false } } };
        cfg.Macros.Add(m);
        var back = Json.DeserializeConfig(Json.SerializeConfig(cfg)).Macros.Single(x => x.Name == "M");
        var r = Assert.Single(back.Rules);
        Assert.Equal(("r", true, RuleRepeat.OncePerRun, "key F", false), (r.Name, r.Not, r.Repeat, r.Script, r.PauseMacro));

        var copy = back.Clone(newId: true);
        copy.Rules[0].X = 99;
        Assert.Equal(0, r.X);
    }
}
