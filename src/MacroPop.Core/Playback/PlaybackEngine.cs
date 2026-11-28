using System.Collections.Concurrent;
using System.Diagnostics;
using MacroPop.Core.Input;
using MacroPop.Core.Models;

namespace MacroPop.Core.Playback;

/// <summary>
/// Runs macros on background threads. Each run has its own CancellationTokenSource and tracks the
/// keys/buttons it pressed, so stopping one macro releases only what that macro holds.
/// Runs can start other runs ("Run macro" steps, linked color watchers) and can be paused between steps.
/// </summary>
public sealed class PlaybackEngine
{
    /// <summary>Minimum pause between typed characters, so target apps keep up.</summary>
    public const double MinCharGapMs = 12;
    /// <summary>How long a color watcher waits for the main macro to reach a safe point before acting anyway.</summary>
    public const int PauseTimeoutMs = 1000;

    private readonly IInputSink _sink;
    private readonly ConcurrentDictionary<string, Run> _runs = new();
    /// <summary>One watcher fix at a time, so two watchers never fight over the mouse.</summary>
    private readonly object _fixLock = new();

    public PlaybackEngine(IInputSink sink) => _sink = sink;

    /// <summary>Raised (on a background thread) whenever a macro starts or stops.</summary>
    public event Action? RunningChanged;
    /// <summary>Raised (on a background thread) when a macro throws.</summary>
    public event Action<Macro, Exception>? MacroFailed;
    /// <summary>Raised (on a background thread) when a color watcher sees its color and starts its steps.</summary>
    public event Action<Macro>? WatcherFired;

    /// <summary>Finds a macro by id, for "Run macro" steps. Set by the app.</summary>
    public Func<string, Macro?>? ResolveMacro { get; set; }
    /// <summary>The enabled color watchers linked to a main macro id. Set by the app.</summary>
    public Func<string, IEnumerable<Macro>>? LinkedWatchers { get; set; }

    public bool AnyRunning => !_runs.IsEmpty;
    /// <summary>A color watcher is armed (running).</summary>
    public bool AnyWatching => _runs.Values.Any(r => r.Macro.IsWatcher);
    public IReadOnlyCollection<string> RunningIds => _runs.Keys.ToArray();
    public bool IsRunning(string macroId) => _runs.ContainsKey(macroId);

    /// <summary>
    /// Start a macro. Returns null if it is already running.
    /// <paramref name="isHeld"/> drives <see cref="PlaybackOptions.RepeatWhileHeld"/>.
    /// </summary>
    public Task? Start(Macro macro, Func<bool>? isHeld = null)
    {
        var run = new Run(macro, new CancellationTokenSource());
        if (!_runs.TryAdd(macro.Id, run)) return null;

        // CancellationToken.None: Execute must always run so its finally block removes the run.
        var task = Task.Factory.StartNew(() => Execute(run, isHeld), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        RunningChanged?.Invoke();
        return task;
    }

    public void Stop(string macroId)
    {
        if (_runs.TryGetValue(macroId, out var run)) run.Cancel();
    }

    /// <summary>Panic: cancel everything (watchers too) and release every held key/button immediately.</summary>
    public void StopAll()
    {
        foreach (var r in _runs.Values) r.Cancel();
        foreach (var r in _runs.Values) r.ReleaseHeld(_sink);
        _sink.ReleaseAll();
    }

    private void Execute(Run run, Func<bool>? isHeld)
    {
        var macro = run.Macro;
        var ct = run.Token;
        try
        {
            if (ResolveMacro is not null && MacroGraph.FindCycle(macro, ResolveMacro) is { } loop)
                throw new InvalidOperationException($"it runs itself ({loop}). Remove that Run macro step.");

            var opts = macro.Playback ?? new PlaybackOptions();
            double speed = PlaybackOptions.ClampSpeed(opts.Speed);
            var cursor = _sink.GetCursorPosition();
            var window = _sink.GetForegroundWindowOrigin() ?? (0, 0);
            var ctx = new StepContext(run, speed, cursor, window, ct);

            if (macro.IsWatcher) { Watch(run, ctx); return; }

            // Color watchers linked to this macro are armed while it runs.
            foreach (var w in LinkedWatchers?.Invoke(macro.Id) ?? Enumerable.Empty<Macro>())
                if (w.Id != macro.Id && Start(w) is not null) run.AddChild(w.Id);

            int done = 0;
            int loops = Math.Max(1, opts.LoopCount);
            while (!ct.IsCancellationRequested)
            {
                foreach (var step in macro.Steps)
                {
                    ct.ThrowIfCancellationRequested();
                    run.Checkpoint(ct);
                    ExecuteStep(step, ctx);
                }
                // Macros started by "Run macro" steps belong to this run: it lasts until they are done.
                WaitForChildren(run);
                done++;

                bool again = opts.LoopUntilStopped
                    || (opts.RepeatWhileHeld && isHeld is not null ? isHeld() : done < loops);
                if (!again) break;
                // Never spin with zero delay if the macro has no waits at all.
                if (macro.Steps.Count == 0 || macro.EstimatedDurationMs() == 0) run.Wait(1, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { MacroFailed?.Invoke(macro, ex); }
        finally
        {
            foreach (var id in run.ChildIds) Stop(id);
            run.ReleaseHeld(_sink);
            run.MarkFinished();
            _runs.TryRemove(macro.Id, out _);
            RunningChanged?.Invoke();
        }
    }

    private void WaitForChildren(Run run)
    {
        while (run.ChildIds.Any(id => _runs.TryGetValue(id, out var c) && !c.Macro.IsWatcher))
            run.Wait(15, run.Token);
    }

    // ======================================================================= color watcher

    /// <summary>Poll the watched pixel until stopped. Each time the color appears (no match to match), fix it.</summary>
    private void Watch(Run run, StepContext ctx)
    {
        var w = run.Macro.Watcher!;
        if (!WaitForPixelStep.TryParseColor(w.Color, out var want))
            throw new InvalidOperationException($"bad color '{w.Color}', use #RRGGBB.");
        var (x, y) = ctx.Resolve(w.X, w.Y, w.Mode);
        bool Matches() => WaitForPixelStep.ColorsMatch(_sink.GetPixel(x, y), want, w.Tolerance);

        bool before = false;
        while (true)
        {
            run.Token.ThrowIfCancellationRequested();
            bool now = Matches();
            if (now && !before)
            {
                Fix(run, ctx, w);
                now = Matches();
            }
            before = now;
            run.Wait(Math.Max(10, w.PollMs), run.Token);
        }
    }

    /// <summary>
    /// Pause the main macro (and what it started), let go of what it holds, run the watcher's steps,
    /// then put the cursor and the held keys back and resume.
    /// </summary>
    private void Fix(Run watcher, StepContext ctx, ColorWatcher w)
    {
        lock (_fixLock)
        {
            var ct = watcher.Token;
            ct.ThrowIfCancellationRequested();
            WatcherFired?.Invoke(watcher.Macro);

            var paused = w.MainMacroId is { } id && _runs.TryGetValue(id, out var main)
                ? Family(main).Where(r => !ReferenceEquals(r, watcher)).ToList()
                : new List<Run>();
            foreach (var r in paused) r.RequestPause();
            foreach (var r in paused) r.WaitParked(PauseTimeoutMs, ct);

            var cursor = _sink.GetCursorPosition();
            var held = paused.Select(r => (Run: r, Keys: r.LetGoOfHeld(_sink))).ToList();
            try
            {
                foreach (var step in watcher.Macro.Steps)
                {
                    ct.ThrowIfCancellationRequested();
                    ExecuteStep(step, ctx);
                }
            }
            finally
            {
                watcher.ReleaseHeld(_sink);
                if (w.ReturnCursor) _sink.MoveTo(cursor.X, cursor.Y);
                foreach (var (r, keys) in held)
                    if (!r.IsStopping) foreach (var vk in keys) r.Down(_sink, vk);
                foreach (var r in paused) r.Resume();
            }
        }
    }

    /// <summary>A run plus every non-watcher run it started, recursively.</summary>
    private IEnumerable<Run> Family(Run root)
    {
        var seen = new HashSet<Run>();
        var queue = new Queue<Run>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var r = queue.Dequeue();
            if (r.Macro.IsWatcher || !seen.Add(r)) continue;
            yield return r;
            foreach (var cid in r.ChildIds)
                if (_runs.TryGetValue(cid, out var c)) queue.Enqueue(c);
        }
    }

    // ======================================================================= steps

    private void ExecuteStep(MacroStep step, StepContext c)
    {
        switch (step)
        {
            case KeyStep k:
                if (!KeyNames.TryGetVk(k.Key, out var vk)) throw new InvalidOperationException($"Unknown key '{k.Key}'.");
                if (k.Action is KeyAction.Press or KeyAction.Down) c.Run.Down(_sink, vk);
                if (k.Action is KeyAction.Press or KeyAction.Up) c.Run.Up(_sink, vk);
                break;

            case TextStep t:
            {
                // One character (rune, so emoji stay whole) at a time. Sending a whole string in one burst
                // makes some apps (e.g. Windows 11 Notepad) drop or garble characters.
                double gap = Math.Max(MinCharGapMs, t.DelayPerCharMs / c.Speed);
                foreach (var rune in t.Text.EnumerateRunes())
                {
                    c.Token.ThrowIfCancellationRequested();
                    _sink.TypeText(rune.ToString());
                    c.Run.Wait(gap, c.Token);
                }
                break;
            }

            case MouseClickStep m:
                if (m.X.HasValue && m.Y.HasValue)
                {
                    var (x, y) = c.Resolve(m.X.Value, m.Y.Value, m.Mode);
                    _sink.MoveTo(x, y);
                }
                int bvk = ButtonVk(m.Button);
                int clicks = m.Action switch { ButtonAction.Click => 1, ButtonAction.DoubleClick => 2, _ => 0 };
                for (int i = 0; i < clicks; i++) { c.Run.Down(_sink, bvk); c.Run.Up(_sink, bvk); }
                if (m.Action == ButtonAction.Down) c.Run.Down(_sink, bvk);
                if (m.Action == ButtonAction.Up) c.Run.Up(_sink, bvk);
                break;

            case MouseMoveStep mv:
            {
                var (x, y) = c.Resolve(mv.X, mv.Y, mv.Mode);
                _sink.MoveTo(x, y);
                break;
            }

            case MousePathStep p:
            {
                // Same path, timed to DurationMs. The run's active clock stops while paused,
                // so a pause does not make the rest of the path jump ahead.
                double start = c.Run.ActiveMs;
                for (int i = 0; i < p.Points.Count; i++)
                {
                    c.Token.ThrowIfCancellationRequested();
                    c.Run.Wait(p.TimeOf(i) / c.Speed - (c.Run.ActiveMs - start), c.Token);
                    var (x, y) = c.Resolve(p.Points[i].X, p.Points[i].Y, p.Mode);
                    _sink.MoveTo(x, y);
                }
                c.Run.Wait(p.DurationMs / c.Speed - (c.Run.ActiveMs - start), c.Token);
                break;
            }

            case ScrollStep s:
                _sink.Scroll(s.Delta, s.Horizontal);
                break;

            case WaitStep w:
                c.Run.Wait(w.Ms / c.Speed, c.Token);
                break;

            case WaitForKeyStep wk:
            {
                if (!KeyNames.TryGetVk(wk.Key, out var wvk)) throw new InvalidOperationException($"Unknown key '{wk.Key}'.");
                WaitUntil(c.Run, () => _sink.IsKeyDown(wvk), wk.TimeoutMs, 10, c.Token);
                break;
            }

            case WaitForPixelStep wp:
            {
                if (!WaitForPixelStep.TryParseColor(wp.Color, out var want))
                    throw new InvalidOperationException($"Bad color '{wp.Color}', use #RRGGBB.");
                var (x, y) = c.Resolve(wp.X, wp.Y, wp.Mode);
                WaitUntil(c.Run, () => WaitForPixelStep.ColorsMatch(_sink.GetPixel(x, y), want, wp.Tolerance),
                    wp.TimeoutMs, Math.Max(5, wp.PollMs), c.Token);
                break;
            }

            case RunMacroStep rm:
            {
                var child = ResolveMacro?.Invoke(rm.MacroId)
                    ?? throw new InvalidOperationException("a Run macro step points to a macro that no longer exists.");
                var task = Start(child);
                if (task is not null) c.Run.AddChild(child.Id);
                if (rm.Wait)
                    while (IsRunning(child.Id)) c.Run.Wait(15, c.Token);
                break;
            }

            default:
                throw new NotSupportedException(step.GetType().Name);
        }
    }

    public static int ButtonVk(MouseButton b) => b switch
    {
        MouseButton.Left => KeyNames.LButton,
        MouseButton.Right => KeyNames.RButton,
        MouseButton.Middle => KeyNames.MButton,
        MouseButton.X1 => KeyNames.XButton1,
        _ => KeyNames.XButton2,
    };

    public static MouseButton? VkToButton(int vk) => vk switch
    {
        KeyNames.LButton => MouseButton.Left,
        KeyNames.RButton => MouseButton.Right,
        KeyNames.MButton => MouseButton.Middle,
        KeyNames.XButton1 => MouseButton.X1,
        KeyNames.XButton2 => MouseButton.X2,
        _ => null,
    };

    /// <summary>Polls until the condition is true. A timeout ends the wait and the macro continues.</summary>
    private static void WaitUntil(Run run, Func<bool> condition, int timeoutMs, int pollMs, CancellationToken ct)
    {
        double start = run.ActiveMs;
        while (!condition())
        {
            if (timeoutMs > 0 && run.ActiveMs - start >= timeoutMs) return;
            run.Wait(pollMs, ct);
        }
    }

    private sealed record StepContext(Run Run, double Speed, (int X, int Y) Cursor, (int X, int Y) Window, CancellationToken Token)
    {
        public (int X, int Y) Resolve(int x, int y, CoordinateMode mode) => mode switch
        {
            CoordinateMode.RelativeToCursor => (Cursor.X + x, Cursor.Y + y),
            CoordinateMode.RelativeToWindow => (Window.X + x, Window.Y + y),
            _ => (x, y),
        };
    }

    private sealed class Run
    {
        private readonly HashSet<int> _held = new();
        private readonly CancellationTokenSource _cts;
        private readonly ConcurrentDictionary<string, byte> _children = new();
        // Pause handshake: the engine asks, the run parks at its next safe point, the engine resumes it.
        private readonly ManualResetEventSlim _pauseRequested = new(false);
        private readonly ManualResetEventSlim _resumed = new(true);
        private readonly ManualResetEventSlim _parked = new(false);
        private readonly ManualResetEventSlim _finished = new(false);
        /// <summary>Time this run has been running, not counting pauses.</summary>
        private readonly Stopwatch _active = Stopwatch.StartNew();

        public Run(Macro macro, CancellationTokenSource cts) { Macro = macro; _cts = cts; Token = cts.Token; }
        public Macro Macro { get; }
        public CancellationToken Token { get; }
        public double ActiveMs => _active.Elapsed.TotalMilliseconds;
        public bool IsStopping => Token.IsCancellationRequested || _finished.IsSet;
        public IReadOnlyCollection<string> ChildIds => _children.Keys.ToArray();

        public void AddChild(string id) => _children.TryAdd(id, 0);

        public void Cancel()
        {
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        public void MarkFinished() => _finished.Set();

        public void RequestPause() { _resumed.Reset(); _pauseRequested.Set(); }
        public void Resume() { _pauseRequested.Reset(); _resumed.Set(); }

        /// <summary>True once the run is parked; false after the timeout, or if it ended or <paramref name="ct"/> fired.</summary>
        public bool WaitParked(int timeoutMs, CancellationToken ct) =>
            WaitHandle.WaitAny(new[] { _parked.WaitHandle, _finished.WaitHandle, ct.WaitHandle }, timeoutMs) == 0;

        /// <summary>A safe point: if a pause was asked for, stop the clock and wait here until resumed.</summary>
        public void Checkpoint(CancellationToken ct)
        {
            if (!_pauseRequested.IsSet) return;
            _active.Stop();
            _parked.Set();
            try { WaitHandle.WaitAny(new[] { ct.WaitHandle, _resumed.WaitHandle }); }
            finally { _parked.Reset(); _active.Start(); }
            ct.ThrowIfCancellationRequested();
        }

        /// <summary>Wait <paramref name="ms"/> of active time; a pause in between does not count.</summary>
        public void Wait(double ms, CancellationToken ct)
        {
            double end = ActiveMs + ms;
            while (true)
            {
                Checkpoint(ct);
                double left = end - ActiveMs;
                if (left <= 0) return;
                int i = WaitHandle.WaitAny(new[] { ct.WaitHandle, _pauseRequested.WaitHandle }, TimeSpan.FromMilliseconds(left));
                if (i == 0) ct.ThrowIfCancellationRequested();
                if (i == WaitHandle.WaitTimeout) return;
            }
        }

        public void Down(IInputSink sink, int vk)
        {
            if (VkToButton(vk) is { } b) sink.MouseDown(b); else sink.KeyDown(vk);
            lock (_held) _held.Add(vk);
        }

        public void Up(IInputSink sink, int vk)
        {
            if (VkToButton(vk) is { } b) sink.MouseUp(b); else sink.KeyUp(vk);
            lock (_held) _held.Remove(vk);
        }

        /// <summary>Release what this run holds and return it, so it can be pressed again after a pause.</summary>
        public int[] LetGoOfHeld(IInputSink sink)
        {
            int[] keys;
            lock (_held) keys = _held.ToArray();
            foreach (var vk in keys) Up(sink, vk);
            return keys;
        }

        public void ReleaseHeld(IInputSink sink)
        {
            int[] keys;
            lock (_held) { keys = _held.ToArray(); _held.Clear(); }
            foreach (var vk in keys)
            {
                try { if (VkToButton(vk) is { } b) sink.MouseUp(b); else sink.KeyUp(vk); }
                catch { /* best effort */ }
            }
        }
    }
}
