using MacroPop.Core.Input;
using MacroPop.Core.Models;
using MacroPop.Core.Playback;
using MacroPop.Storage;
using Xunit;

namespace MacroPop.Tests;

/// <summary>Rule options: what happens after the steps, and when a rule may act.</summary>
public class RuleOptionsTests
{
    private sealed class Sink : IInputSink
    {
        private readonly List<string> _log = new();
        public volatile int Pixel;
        private void Add(string s) { lock (_log) _log.Add(s); }
        public string[] Snapshot() { lock (_log) return _log.ToArray(); }
        public int Count(string s) => Snapshot().Count(l => l == s);
        public void KeyDown(int vk) => Add("down " + KeyNames.GetName(vk));
        public void KeyUp(int vk) => Add("up " + KeyNames.GetName(vk));
        public void TypeText(string text) => Add("type " + text);
        public void MouseDown(MouseButton b) => Add("mdown " + b);
        public void MouseUp(MouseButton b) => Add("mup " + b);
        public void MoveTo(int x, int y) => Add($"move {x},{y}");
        public void Scroll(int delta, bool horizontal) { }
        public (int X, int Y) GetCursorPosition() => (0, 0);
        public (int X, int Y)? GetForegroundWindowOrigin() => (0, 0);
        public bool IsKeyDown(int vk) => false;
        /// <summary>Per-spot colors; spots not in it read as <see cref="Pixel"/>.</summary>
        public readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), int> Spots = new();
        public int GetPixel(int x, int y) => Spots.TryGetValue((x, y), out var c) ? c : Pixel;
        public void ReleaseAll() { }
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

    private static MacroRule Green(Action<MacroRule>? set = null)
    {
        var r = new MacroRule { Color = "#00FF00", Tolerance = 0, CheckMs = 10, ReturnCursor = false, Script = "key F" };
        set?.Invoke(r);
        return r;
    }

    [Fact]
    public async Task After_RestartMacro_StartsAgainFromTheFirstStep()
    {
        var m = new Macro
        {
            Name = "m",
            Steps = { new KeyStep { Key = "A" }, new WaitStep { Ms = 5000 }, new KeyStep { Key = "B" } },
            Rules = { Green(r => r.After = RuleAfter.RestartMacro) },
        };
        var sink = new Sink();
        var engine = new PlaybackEngine(sink);
        var task = engine.Start(m)!;

        await WaitFor(() => sink.Count("down A") == 1);
        sink.Pixel = 0x00FF00;
        await WaitFor(() => sink.Count("down A") == 2);       // back at the top, long before the 5 s wait ends
        var log = sink.Snapshot().ToList();
        Assert.True(log.IndexOf("down F") < log.LastIndexOf("down A"));
        Assert.Equal(0, sink.Count("down B"));
        Assert.True(engine.IsRunning(m.Id));

        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task After_RestartMacro_LetsGoOfHeldKeys()
    {
        var m = new Macro
        {
            Name = "m",
            Steps = { new KeyStep { Key = "Shift", Action = KeyAction.Down }, new WaitStep { Ms = 5000 } },
            Rules = { Green(r => r.After = RuleAfter.RestartMacro) },
        };
        var sink = new Sink();
        var engine = new PlaybackEngine(sink);
        var task = engine.Start(m)!;
        await WaitFor(() => sink.Count("down Shift") == 1);
        sink.Pixel = 0x00FF00;
        await WaitFor(() => sink.Count("down Shift") == 2);
        // Shift was let go before F and not pressed again until the macro's own first step.
        var log = sink.Snapshot().ToList();
        int f = log.IndexOf("down F");
        Assert.True(log.IndexOf("up Shift") < f);
        Assert.True(log.LastIndexOf("down Shift") > f);
        await Task.Delay(100);
        Assert.Equal(2, sink.Count("down Shift"));             // not pressed again by the rule as well

        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task After_StopMacro_StopsIt()
    {
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { new WaitStep { Ms = 20 } },
            Rules = { Green(r => r.After = RuleAfter.StopMacro) },
        };
        var sink = new Sink { Pixel = 0x00FF00 };
        var engine = new PlaybackEngine(sink);
        var task = engine.Start(m)!;
        var done = await Task.WhenAny(task, Task.Delay(3000));
        Assert.Same(task, done);
        Assert.Equal(1, sink.Count("down F"));
        Assert.False(engine.AnyRunning);
    }

    [Fact]
    public async Task MaxTimes_LimitsHowOftenItActs()
    {
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { new WaitStep { Ms = 20 } },
            Rules = { Green(r => { r.Repeat = RuleRepeat.WhileTrue; r.MaxTimes = 3; }) },
        };
        var sink = new Sink { Pixel = 0x00FF00 };
        var engine = new PlaybackEngine(sink);
        var task = engine.Start(m)!;
        await WaitFor(() => sink.Count("down F") == 3);
        await Task.Delay(150);
        Assert.Equal(3, sink.Count("down F"));
        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task Cooldown_SpacesOutRuns()
    {
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { new WaitStep { Ms = 20 } },
            Rules = { Green(r => { r.Repeat = RuleRepeat.WhileTrue; r.CooldownMs = 400; }) },
        };
        var sink = new Sink { Pixel = 0x00FF00 };
        var engine = new PlaybackEngine(sink);
        var task = engine.Start(m)!;
        await WaitFor(() => sink.Count("down F") == 1);
        await Task.Delay(200);
        Assert.Equal(1, sink.Count("down F"));                  // still cooling down
        await WaitFor(() => sink.Count("down F") == 2);          // then again
        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task HoldMs_IgnoresShortFlickers()
    {
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { new WaitStep { Ms = 20 } },
            Rules = { Green(r => r.HoldMs = 300) },
        };
        var sink = new Sink();
        var engine = new PlaybackEngine(sink);
        var task = engine.Start(m)!;
        sink.Pixel = 0x00FF00;
        await Task.Delay(100);
        sink.Pixel = 0;                                          // a flicker
        await Task.Delay(100);
        Assert.Equal(0, sink.Count("down F"));
        sink.Pixel = 0x00FF00;                                   // now it stays
        await WaitFor(() => sink.Count("down F") == 1);
        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task StartDelay_IgnoresTheSpotAtFirst()
    {
        var m = new Macro
        {
            Name = "m",
            Playback = { LoopUntilStopped = true },
            Steps = { new WaitStep { Ms = 20 } },
            Rules = { Green(r => r.StartDelayMs = 300) },
        };
        var sink = new Sink { Pixel = 0x00FF00 };
        var engine = new PlaybackEngine(sink);
        var task = engine.Start(m)!;
        await Task.Delay(150);
        Assert.Equal(0, sink.Count("down F"));
        await WaitFor(() => sink.Count("down F") == 1);
        engine.StopAll();
        await task;
    }

    private static Macro TwoChecks(bool any) => new()
    {
        Name = "m",
        Playback = { LoopUntilStopped = true },
        Steps = { new WaitStep { Ms = 20 } },
        Rules =
        {
            Green(r =>
            {
                r.X = 1; r.Y = 1;
                r.MoreChecks.Add(new RuleCheck { X = 2, Y = 2, Color = "#FF0000", Tolerance = 0 });
                r.MatchAny = any;
            }),
        },
    };

    [Fact]
    public async Task AllChecks_MustBeTrue()
    {
        var m = TwoChecks(any: false);
        var sink = new Sink();
        var engine = new PlaybackEngine(sink);
        var task = engine.Start(m)!;
        sink.Spots[(1, 1)] = 0x00FF00;                           // only the first one
        await Task.Delay(120);
        Assert.Equal(0, sink.Count("down F"));
        sink.Spots[(2, 2)] = 0xFF0000;                           // now both
        await WaitFor(() => sink.Count("down F") == 1);
        engine.StopAll();
        await task;
    }

    [Fact]
    public async Task AnyCheck_IsEnough()
    {
        var m = TwoChecks(any: true);
        var sink = new Sink();
        var engine = new PlaybackEngine(sink);
        var task = engine.Start(m)!;
        await Task.Delay(80);
        Assert.Equal(0, sink.Count("down F"));
        sink.Spots[(2, 2)] = 0xFF0000;                           // only the second one
        await WaitFor(() => sink.Count("down F") == 1);
        engine.StopAll();
        await task;
    }

    [Fact]
    public void Evaluate_AllAndAny_AndCloneCopiesChecks()
    {
        var r = new MacroRule { X = 1, Y = 1, Color = "#00FF00", Tolerance = 0 };
        r.MoreChecks.Add(new RuleCheck { X = 2, Y = 2, Color = "#FF0000", Tolerance = 0, Not = true });
        Func<RuleCheck, bool> firstOnly = c => c.X == 1;
        Assert.False(r.Evaluate(firstOnly));
        r.MatchAny = true;
        Assert.True(r.Evaluate(firstOnly));

        var copy = r.Clone();
        copy.MoreChecks[0].X = 99;
        Assert.Equal(2, r.MoreChecks[0].X);                      // a deep copy
        Assert.Equal(2, r.AllChecks().Count());
        Assert.True(r.MoreChecks[0].Matches(0x000000));          // "not red" holds on black
    }

    [Fact]
    public void OldFile_WithoutMoreChecks_LoadsWithOneCheck()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mp-ruleold-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "config.json"),
                "{\"version\":1,\"macros\":[{\"name\":\"m\",\"rules\":[{\"x\":5,\"y\":6,\"color\":\"#123456\",\"script\":\"key F\"}]}]}");
            var r = new ConfigStore(dir).Load().Macros.Single(x => x.Name == "m").AllRules().Single();
            Assert.NotNull(r.MoreChecks);
            Assert.Empty(r.MoreChecks);
            Assert.False(r.MatchAny);
            Assert.Equal((5, 6, "#123456"), (r.X, r.Y, r.Color));
            Assert.Single(r.AllChecks());
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void NewOptions_SaveAndLoad()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mp-ruleopts-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ConfigStore(dir);
            var cfg = store.Load();
            cfg.Macros.Add(new Macro
            {
                Name = "m",
                Rules =
                {
                    new MacroRule
                    {
                        After = RuleAfter.RestartMacro, HoldMs = 1, CooldownMs = 2, MaxTimes = 3, StartDelayMs = 4, Collapsed = true,
                        MatchAny = true, MoreChecks = { new RuleCheck { X = 7, Y = 8, Color = "#ABCDEF", Not = true } },
                    },
                },
            });
            store.Save(cfg);
            var r = new ConfigStore(dir).Load().Macros.Single(x => x.Name == "m").AllRules().Single();
            Assert.Equal((RuleAfter.RestartMacro, 1, 2, 3, 4, true), (r.After, r.HoldMs, r.CooldownMs, r.MaxTimes, r.StartDelayMs, r.Collapsed));
            Assert.True(r.MatchAny);
            var c = Assert.Single(r.MoreChecks);
            Assert.Equal((7, 8, "#ABCDEF", true), (c.X, c.Y, c.Color, c.Not));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
