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
        var rule = Assert.Single(back.Macros.Single(m => m.Name == "Farm").AllRules());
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
        var rule = Assert.Single(back.AllRules());
        Assert.Equal("key F", rule.Script);
        Assert.False(rule.PauseMacro);
        Assert.True(back.Playback.LoopUntilStopped);
        Assert.IsType<WaitStep>(back.Steps.Last()); // after the IF box the rule became
    }

    [Fact]
    public void Rules_SurviveJson_AndCloneIsDeep()
    {
        var cfg = AppConfig.CreateDefault();
        var m = new Macro { Name = "M", Rules = { new MacroRule { Name = "r", Not = true, Repeat = RuleRepeat.OncePerRun, Script = "key F", PauseMacro = false } } };
        cfg.Macros.Add(m);
        var back = Json.DeserializeConfig(Json.SerializeConfig(cfg)).Macros.Single(x => x.Name == "M");
        var r = Assert.Single(back.AllRules());
        Assert.Equal(("r", true, RuleRepeat.OncePerRun, "key F", false), (r.Name, r.Not, r.Repeat, r.Script, r.PauseMacro));

        var copy = back.Clone(newId: true);
        copy.AllRules().First().X = 99;
        Assert.Equal(0, r.X);
    }

    // ------------------------------------------------------------------ IF blocks in the steps

    private static IfStep If(int rgb, bool keep = false, int waitMs = 0) => new()
    {
        KeepChecking = keep, WaitMs = waitMs,
        Rule = new MacroRule { Color = $"#{rgb:X6}", Tolerance = 0, CheckMs = 10, PauseMacro = false, ReturnCursor = false },
    };

    private static string[] Downs(Sink s) => s.Snapshot().Where(l => l.StartsWith("down ")).Select(l => l[5..]).ToArray();

    [Fact]
    public async Task IfBlock_CheckHere_DoesTheBlockOnlyWhenItHolds()
    {
        var m = new Macro { Name = "m", Steps = { If(0x00FF00), new KeyStep { Key = "F" }, new EndIfStep(), new KeyStep { Key = "G" } } };
        var (engine, sink, _) = Setup(m);

        sink.Pixel = 0xFF0000;
        await engine.Start(m)!;
        Assert.Equal(new[] { "G" }, Downs(sink));

        sink.Log.Clear();
        sink.Pixel = 0x00FF00;
        await engine.Start(m)!;
        Assert.Equal(new[] { "F", "G" }, Downs(sink));
    }

    [Fact]
    public async Task IfBlock_CheckHere_DoesItsScriptThenTheBoxThenItsThenIfs()
    {
        // IF green: script S, box {B}, THEN IF green: T, THEN IF green: U. Then G after the box.
        var f = If(0x00FF00);
        f.Rule.Script = "key S";
        f.Rule.Then = new()
        {
            new MacroRule { Color = "#00FF00", Tolerance = 0, CheckMs = 10, Script = "key T" },
            new MacroRule { Color = "#0000FF", Tolerance = 0, CheckMs = 10, GiveUpMs = 50, Script = "key X" },
            new MacroRule { Color = "#00FF00", Tolerance = 0, CheckMs = 10, Script = "key U" },
        };
        var m = new Macro { Name = "m", Steps = { f, new KeyStep { Key = "B" }, new EndIfStep(), new KeyStep { Key = "G" } } };
        var (engine, sink, _) = Setup(m);

        sink.Pixel = 0x00FF00;
        await engine.Start(m)!;
        Assert.Equal(new[] { "S", "B", "T", "U", "G" }, Downs(sink));

        sink.Log.Clear();
        sink.Pixel = 0xFF0000;
        await engine.Start(m)!;
        Assert.Equal(new[] { "G" }, Downs(sink));
    }

    [Fact]
    public async Task IfBlock_KeepChecking_DoesItsScriptAndThenIfs()
    {
        var keep = If(0x00FF00, keep: true);
        keep.Rule.Script = "key S";
        keep.Rule.Then = new() { new MacroRule { Color = "#00FF00", Tolerance = 0, CheckMs = 10, Script = "key T" } };
        var m = new Macro
        {
            Name = "m", Playback = { LoopUntilStopped = true },
            Steps = { keep, new KeyStep { Key = "K" }, new EndIfStep(), new WaitStep { Ms = 20 } },
        };
        var (engine, sink, _) = Setup(m);
        var task = engine.Start(m)!;
        sink.Pixel = 0x00FF00;
        await WaitFor(() => Downs(sink).Contains("T"));
        var d = Downs(sink);
        Assert.True(Array.IndexOf(d, "S") < Array.IndexOf(d, "K") && Array.IndexOf(d, "K") < Array.IndexOf(d, "T"), string.Join(",", sink.Snapshot()));
        engine.StopAll();
        await task;
    }

    [Fact]
    public void IfBlock_ScriptAndThenIfsSaveAndLoad()
    {
        var f = If(0x00FF00);
        f.Rule.Script = "key S";
        f.Rule.Then = new() { new MacroRule { Color = "#0000FF", Script = "key T", Then = new() { new MacroRule { Script = "key U" } } } };
        var m = new Macro { Name = "m", Steps = { f, new EndIfStep() } };
        var back = System.Text.Json.JsonSerializer.Deserialize<Macro>(System.Text.Json.JsonSerializer.Serialize(m, Json.Options), Json.Options)!;
        var g = Assert.IsType<IfStep>(back.Steps[0]);
        Assert.Equal("key S", g.Rule.Script);
        Assert.Equal("key T", g.Rule.Then![0].Script);
        var copy = (IfStep)f.Clone();
        copy.Rule.Then![0].Script = "changed";
        Assert.Equal("key T", f.Rule.Then[0].Script);
    }

    [Fact]
    public void Load_MovesVariablesIntoTheStepsAsKeepCheckingIfBoxes()
    {
        var a = new MacroRule { Name = "a", Color = "#00FF00", Script = "key A", Then = new() { new MacroRule { Script = "key B" } } };
        var b = new MacroRule { Name = "b", Color = "#FF0000", Script = "key C", UntilRuleId = a.Id };
        var m = new Macro { Name = "m", Steps = { new KeyStep { Key = "X" } }, Rules = { a, b } };
        var config = new AppConfig { Macros = { m } };
        config.Normalize();

        Assert.Empty(m.Rules);
        Assert.Equal(5, m.Steps.Count);
        var f = Assert.IsType<IfStep>(m.Steps[0]);
        Assert.True(f.KeepChecking);
        Assert.Same(a, f.Rule);
        Assert.IsType<EndIfStep>(m.Steps[1]);
        Assert.Same(b, Assert.IsType<IfStep>(m.Steps[2]).Rule);
        Assert.IsType<EndIfStep>(m.Steps[3]);
        Assert.IsType<KeyStep>(m.Steps[4]);
        Assert.Same(a, b.UntilRule(m.AllRules()));

        config.Normalize(); // a second load changes nothing
        Assert.Equal(5, m.Steps.Count);
    }

    [Fact]
    public async Task MovedVariable_StillActsOncePerShowingAcrossLoopPasses()
    {
        // A top-level keep-checking IF watches the whole run like a variable did: a spot that stays green
        // acts once, not once per pass.
        var rule = new MacroRule { Color = "#00FF00", Tolerance = 0, CheckMs = 10, PauseMacro = false, ReturnCursor = false, Script = "key K" };
        var m = new Macro { Name = "m", Playback = { LoopUntilStopped = true }, Steps = { new WaitStep { Ms = 15 } }, Rules = { rule } };
        new AppConfig { Macros = { m } }.Normalize();
        var (engine, sink, _) = Setup(m);
        sink.Pixel = 0x00FF00;
        var task = engine.Start(m)!;
        await WaitFor(() => Downs(sink).Contains("K"));
        await Task.Delay(300);
        Assert.Single(Downs(sink), "K");
        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task IfBlock_CheckHere_WaitsUpToItsTime()
    {
        var m = new Macro { Name = "m", Steps = { If(0x00FF00, waitMs: 2000), new KeyStep { Key = "F" }, new EndIfStep() } };
        var (engine, sink, _) = Setup(m);
        sink.Pixel = 0xFF0000;
        var task = engine.Start(m)!;
        await Task.Delay(80);
        Assert.Empty(Downs(sink));
        sink.Pixel = 0x00FF00;
        await task;
        Assert.Equal(new[] { "F" }, Downs(sink));
    }

    [Fact]
    public async Task IfBlock_NestsAndAMissingEndRunsToTheEnd()
    {
        // IF green { A, IF red { B } , C } D, IF green { E   (no END IF)
        var m = new Macro
        {
            Name = "m",
            Steps =
            {
                If(0x00FF00), new KeyStep { Key = "A" }, If(0xFF0000), new KeyStep { Key = "B" }, new EndIfStep(),
                new KeyStep { Key = "C" }, new EndIfStep(), new KeyStep { Key = "D" }, If(0x00FF00), new KeyStep { Key = "E" },
            },
        };
        var (engine, sink, _) = Setup(m);
        sink.Pixel = 0x00FF00;
        await engine.Start(m)!;
        Assert.Equal(new[] { "A", "C", "D", "E" }, Downs(sink));
    }

    [Fact]
    public async Task IfBlock_KeepChecking_WatchesTheWholeRunAtTopLevel()
    {
        var keep = If(0x00FF00, keep: true);
        var m = new Macro
        {
            Name = "m", Playback = { LoopUntilStopped = true },
            Steps = { keep, new KeyStep { Key = "K" }, new EndIfStep(), new WaitStep { Ms = 20 } },
        };
        var (engine, sink, _) = Setup(m);
        var task = engine.Start(m)!;
        await Task.Delay(100);
        Assert.Empty(Downs(sink)); // not done in line
        sink.Pixel = 0x00FF00;
        await WaitFor(() => Downs(sink).Contains("K"));
        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task IfBlock_KeepChecking_InsideABlock_WatchesOnlyWhileTheMacroIsInThatBlock()
    {
        // IF green (check here) { IF blue (keep checking) { B }, wait 400 }, X, wait 400
        var m = new Macro
        {
            Name = "m",
            Steps =
            {
                If(0x00FF00), If(0x0000FF, keep: true), new KeyStep { Key = "B" }, new EndIfStep(), new WaitStep { Ms = 400 }, new EndIfStep(),
                new KeyStep { Key = "X" }, new WaitStep { Ms = 400 },
            },
        };
        var (engine, sink, _) = Setup(m);

        // Blue only after the block is done: never acts.
        sink.Pixel = 0x00FF00;
        var task = engine.Start(m)!;
        await WaitFor(() => Downs(sink).Contains("X"));
        sink.Pixel = 0x0000FF;
        await task;
        Assert.DoesNotContain("B", Downs(sink));

        // Blue while inside the block: acts.
        sink.Log.Clear();
        sink.Pixel = 0x00FF00;
        task = engine.Start(m)!;
        await Task.Delay(100);
        sink.Pixel = 0x0000FF;
        await task;
        Assert.Contains("B", Downs(sink));
    }

    [Fact]
    public void IfBlock_SavesAndLoads()
    {
        var m = new Macro { Name = "m", Steps = { If(0x00FF00, keep: true, waitMs: 5), new KeyStep { Key = "F" }, new EndIfStep() } };
        var json = System.Text.Json.JsonSerializer.Serialize(m, Json.Options);
        var back = System.Text.Json.JsonSerializer.Deserialize<Macro>(json, Json.Options)!;
        var f = Assert.IsType<IfStep>(back.Steps[0]);
        Assert.True(f.KeepChecking);
        Assert.Equal(5, f.WaitMs);
        Assert.Equal("#00FF00", f.Rule.Color);
        Assert.IsType<EndIfStep>(back.Steps[2]);
    }

    [Fact]
    public void StepBlocks_LayoutIndentsAndHidesFoldedBlocks()
    {
        var outer = If(0); var inner = If(0);
        inner.Rule.Collapsed = true;
        var steps = new List<MacroStep> { outer, inner, new KeyStep(), new EndIfStep(), new KeyStep(), new EndIfStep(), new KeyStep() };
        StepBlocks.Layout(steps);
        Assert.Equal(new[] { 0, 1, 2, 1, 1, 0, 0 }, steps.Select(s => s.Depth));
        Assert.Equal(new[] { false, false, true, true, false, false, false }, steps.Select(s => s.Hidden));
        Assert.Equal(4, StepBlocks.BlockEnd(steps, 1));
        Assert.Equal(6, StepBlocks.BlockEnd(steps, 0));
    }

    // ------------------------------------------------------------------ stop / stop if / start if

    [Fact]
    public async Task KeepChecking_If_with_stop_ends_a_macro_that_loops_forever()
    {
        var watch = If(0x00FF00, keep: true);
        watch.Rule.Script = "stop";
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { watch, new EndIfStep(), new WaitStep { Ms = 30 } },
        };
        var (engine, sink, _) = Setup(m);
        sink.Pixel = 0x00FF00;

        var run = engine.Start(m)!;
        var first = await Task.WhenAny(run, Task.Delay(3000));
        Assert.Same(run, first);
        Assert.False(engine.IsRunning(m.Id));
    }

    [Fact]
    public async Task Stop_if_turns_another_IF_off_and_start_if_turns_it_on()
    {
        // "A" watches all the time and presses A while green. "B" (check here) runs first: stop if A.
        Macro Make(string bScript)
        {
            var a = If(0x00FF00, keep: true);
            a.Rule.Name = "A";
            a.Rule.Script = "key A";
            a.Rule.Repeat = RuleRepeat.WhileTrue;
            a.Rule.StartDelayMs = 150; // B always gets there first
            var b = If(0x00FF00);
            b.Rule.Name = "B";
            b.Rule.Script = bScript;
            return new Macro { Name = "m", Steps = { a, new EndIfStep(), b, new EndIfStep(), new WaitStep { Ms = 500 } } };
        }

        var off = Make("stop if a");
        var (engine, sink, _) = Setup(off);
        sink.Pixel = 0x00FF00;
        await engine.Start(off)!;
        Assert.DoesNotContain("A", Downs(sink));

        var on = Make("stop if A\nstart if A");
        (engine, sink, _) = Setup(on);
        sink.Pixel = 0x00FF00;
        await engine.Start(on)!;
        Assert.Contains("A", Downs(sink));
    }

    [Fact]
    public async Task CheckHere_If_then_stop_ends_the_macro()
    {
        var f = If(0x00FF00);
        f.Rule.Script = "key S";
        f.Rule.After = RuleAfter.StopMacro;
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { f, new EndIfStep(), new KeyStep { Key = "G" } },
        };
        var (engine, sink, _) = Setup(m);
        sink.Pixel = 0x00FF00;

        var run = engine.Start(m)!;
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(3000)));
        Assert.Equal(new[] { "S" }, Downs(sink)); // stopped before G
    }

    [Fact]
    public async Task CheckHere_If_then_start_again_skips_the_rest_of_the_pass()
    {
        // IF green: key S, then start again. G after the box never runs; a later "stop" ends it.
        var f = If(0x00FF00);
        f.Rule.Script = "key S";
        f.Rule.After = RuleAfter.RestartMacro;
        var m = new Macro { Name = "m", Steps = { f, new EndIfStep(), new KeyStep { Key = "G" } } };
        var (engine, sink, _) = Setup(m);
        sink.Pixel = 0x00FF00;

        var run = engine.Start(m)!;
        await WaitFor(() => Downs(sink).Count(d => d == "S") >= 3);
        engine.Stop(m.Id);
        await run;
        Assert.DoesNotContain("G", Downs(sink));
    }

    [Fact]
    public async Task Stop_other_macro_stops_it()
    {
        var other = new Macro { Name = "other", Playback = { LoopUntilStopped = true }, Steps = { new WaitStep { Ms = 20 } } };
        var stopper = new Macro { Name = "stopper", Steps = { new WaitStep { Ms = 50 } } };
        var f = If(0x00FF00);
        f.Rule.Script = "stop other";
        stopper.Steps.Insert(0, new EndIfStep());
        stopper.Steps.Insert(0, f);
        var (engine, sink, _) = Setup(other, stopper);
        sink.Pixel = 0x00FF00;

        var otherRun = engine.Start(other)!;
        await engine.Start(stopper)!;
        var first = await Task.WhenAny(otherRun, Task.Delay(3000));
        Assert.Same(otherRun, first);
    }
}
