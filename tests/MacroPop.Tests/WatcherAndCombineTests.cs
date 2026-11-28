using MacroPop.Core.Input;
using MacroPop.Core.Models;
using MacroPop.Core.Playback;
using MacroPop.Storage;
using Xunit;

namespace MacroPop.Tests;

public class WatcherAndCombineTests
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
            LinkedWatchers = id => all.Where(m => m.IsWatcher && m.Watcher!.MainMacroId == id),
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
    public async Task Watcher_PausesMain_Fixes_PutsCursorAndKeysBack_AndResumes()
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
        };
        var fix = new Macro
        {
            Name = "fix",
            Watcher = new ColorWatcher { Enabled = true, X = 5, Y = 5, Color = "#FF0000", Tolerance = 0, PollMs = 10, MainMacroId = main.Id },
            Steps = { new MouseClickStep { X = 500, Y = 600 }, new WaitStep { Ms = 50 } },
        };
        var (engine, sink, _) = Setup(main, fix);

        var task = engine.Start(main)!;
        await WaitFor(() => engine.IsRunning(fix.Id));              // armed with its main macro
        await WaitFor(() => sink.Snapshot().Contains("move 10,20"));
        sink.Pixel = 0xFF0000;                                      // the color appears
        await task;

        var log = sink.Snapshot().ToList();
        int fixClick = log.IndexOf("move 500,600");
        Assert.True(fixClick > 0);
        Assert.Equal("up Shift", log[fixClick - 1]);                // let go of what main held
        int back = log.IndexOf("move 10,20", fixClick);
        Assert.True(back > fixClick);                               // cursor put back
        Assert.Equal("down Shift", log[back + 1]);                  // keys pressed again
        Assert.True(log.IndexOf("down Q") > back);                  // main continued after the fix
        Assert.Equal(1, log.Count(l => l == "move 500,600"));       // fired once while the color stayed
        await WaitFor(() => !engine.AnyRunning);                    // watcher disarmed with main
    }

    [Fact]
    public async Task Watcher_FiresAgainOnlyAfterTheColorWentAway()
    {
        var fix = new Macro
        {
            Name = "fix",
            Watcher = new ColorWatcher { Enabled = true, Color = "#00FF00", Tolerance = 0, PollMs = 10, ReturnCursor = false },
            Steps = { new KeyStep { Key = "F" } },
        };
        var (engine, sink, _) = Setup(fix);
        var task = engine.Start(fix)!;

        sink.Pixel = 0x00FF00;
        await WaitFor(() => sink.Snapshot().Count(l => l == "down F") == 1);
        await Task.Delay(80);
        Assert.Equal(1, sink.Snapshot().Count(l => l == "down F"));
        sink.Pixel = 0;
        await Task.Delay(60);
        sink.Pixel = 0x00FF00;
        await WaitFor(() => sink.Snapshot().Count(l => l == "down F") == 2);

        engine.StopAll();
        await task;
        Assert.False(engine.AnyWatching);
    }

    [Fact]
    public void Json_KeepsWatcherAndRunSteps_AndNormalizeSyncsNames()
    {
        var cfg = AppConfig.CreateDefault();
        var target = new Macro { Name = "Target" };
        var m = new Macro
        {
            Name = "W",
            Watcher = new ColorWatcher { Enabled = true, X = 1, Y = 2, Color = "#123456", MainMacroId = "gone" },
            Steps = { new RunMacroStep { MacroId = target.Id, MacroName = "old name", Wait = true } },
        };
        cfg.Macros.AddRange(new[] { target, m });

        var back = Json.DeserializeConfig(Json.SerializeConfig(cfg));
        var w = back.Macros.Single(x => x.Name == "W");
        Assert.True(w.IsWatcher);
        Assert.Equal("#123456", w.Watcher!.Color);
        Assert.Null(w.Watcher.MainMacroId);                          // pointed at a deleted macro
        var run = Assert.IsType<RunMacroStep>(Assert.Single(w.Steps));
        Assert.True(run.Wait);
        Assert.Equal("Target", run.MacroName);

        var copy = w.Clone(newId: true);
        copy.Watcher!.X = 99;
        Assert.Equal(1, w.Watcher.X);
    }
}
