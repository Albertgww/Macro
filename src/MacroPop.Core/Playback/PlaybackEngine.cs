using System.Collections.Concurrent;
using MacroPop.Core.Input;
using MacroPop.Core.Models;

namespace MacroPop.Core.Playback;

/// <summary>
/// Runs macros on background threads. Each run has its own CancellationTokenSource and tracks the
/// keys/buttons it pressed, so stopping one macro releases only what that macro holds.
/// </summary>
public sealed class PlaybackEngine
{
    /// <summary>Minimum pause between typed characters, so target apps keep up.</summary>
    public const double MinCharGapMs = 12;

    private readonly IInputSink _sink;
    private readonly ConcurrentDictionary<string, Run> _runs = new();

    public PlaybackEngine(IInputSink sink) => _sink = sink;

    /// <summary>Raised (on a background thread) whenever a macro starts or stops.</summary>
    public event Action? RunningChanged;
    /// <summary>Raised (on a background thread) when a macro throws.</summary>
    public event Action<Macro, Exception>? MacroFailed;

    public bool AnyRunning => !_runs.IsEmpty;
    public IReadOnlyCollection<string> RunningIds => _runs.Keys.ToArray();
    public bool IsRunning(string macroId) => _runs.ContainsKey(macroId);

    /// <summary>
    /// Start a macro. Returns null if it is already running.
    /// <paramref name="isHeld"/> drives <see cref="PlaybackOptions.RepeatWhileHeld"/>.
    /// </summary>
    public Task? Start(Macro macro, Func<bool>? isHeld = null)
    {
        var run = new Run(macro, new CancellationTokenSource());
        if (!_runs.TryAdd(macro.Id, run)) { run.Cts.Dispose(); return null; }

        // CancellationToken.None: Execute must always run so its finally block removes the run.
        var task = Task.Factory.StartNew(() => Execute(run, isHeld), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        RunningChanged?.Invoke();
        return task;
    }

    public void Stop(string macroId)
    {
        if (_runs.TryGetValue(macroId, out var run)) run.Cts.Cancel();
    }

    /// <summary>Panic: cancel everything and release every held key/button immediately.</summary>
    public void StopAll()
    {
        foreach (var r in _runs.Values) r.Cts.Cancel();
        foreach (var r in _runs.Values) r.ReleaseHeld(_sink);
        _sink.ReleaseAll();
    }

    private void Execute(Run run, Func<bool>? isHeld)
    {
        var macro = run.Macro;
        var ct = run.Cts.Token;
        try
        {
            var opts = macro.Playback ?? new PlaybackOptions();
            double speed = PlaybackOptions.ClampSpeed(opts.Speed);
            var cursor = _sink.GetCursorPosition();
            var window = _sink.GetForegroundWindowOrigin() ?? (0, 0);
            var ctx = new StepContext(run, speed, cursor, window, ct);

            int done = 0;
            int loops = Math.Max(1, opts.LoopCount);
            while (!ct.IsCancellationRequested)
            {
                foreach (var step in macro.Steps)
                {
                    ct.ThrowIfCancellationRequested();
                    ExecuteStep(step, ctx);
                }
                done++;

                bool again = opts.LoopUntilStopped
                    || (opts.RepeatWhileHeld && isHeld is not null ? isHeld() : done < loops);
                if (!again) break;
                // Never spin with zero delay if the macro has no waits at all.
                if (macro.Steps.Count == 0 || macro.EstimatedDurationMs() == 0) Sleep(1, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { MacroFailed?.Invoke(macro, ex); }
        finally
        {
            run.ReleaseHeld(_sink);
            _runs.TryRemove(macro.Id, out _);
            run.Cts.Dispose();
            RunningChanged?.Invoke();
        }
    }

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
                    Sleep(gap, c.Token);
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
                // Same path, timed to DurationMs; a stopwatch keeps long paths from drifting.
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < p.Points.Count; i++)
                {
                    c.Token.ThrowIfCancellationRequested();
                    Sleep(p.TimeOf(i) / c.Speed - clock.Elapsed.TotalMilliseconds, c.Token);
                    var (x, y) = c.Resolve(p.Points[i].X, p.Points[i].Y, p.Mode);
                    _sink.MoveTo(x, y);
                }
                Sleep(p.DurationMs / c.Speed - clock.Elapsed.TotalMilliseconds, c.Token);
                break;
            }

            case ScrollStep s:
                _sink.Scroll(s.Delta, s.Horizontal);
                break;

            case WaitStep w:
                Sleep(w.Ms / c.Speed, c.Token);
                break;

            case WaitForKeyStep wk:
            {
                if (!KeyNames.TryGetVk(wk.Key, out var wvk)) throw new InvalidOperationException($"Unknown key '{wk.Key}'.");
                WaitUntil(() => _sink.IsKeyDown(wvk), wk.TimeoutMs, 10, c.Token);
                break;
            }

            case WaitForPixelStep wp:
            {
                if (!WaitForPixelStep.TryParseColor(wp.Color, out var want))
                    throw new InvalidOperationException($"Bad color '{wp.Color}', use #RRGGBB.");
                var (x, y) = c.Resolve(wp.X, wp.Y, wp.Mode);
                WaitUntil(() => WaitForPixelStep.ColorsMatch(_sink.GetPixel(x, y), want, wp.Tolerance),
                    wp.TimeoutMs, Math.Max(5, wp.PollMs), c.Token);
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

    private static void Sleep(double ms, CancellationToken ct)
    {
        if (ms <= 0) return;
        if (ct.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(ms))) ct.ThrowIfCancellationRequested();
    }

    /// <summary>Polls until the condition is true. A timeout ends the wait and the macro continues.</summary>
    private static void WaitUntil(Func<bool> condition, int timeoutMs, int pollMs, CancellationToken ct)
    {
        long start = Environment.TickCount64;
        while (!condition())
        {
            if (timeoutMs > 0 && Environment.TickCount64 - start >= timeoutMs) return;
            Sleep(pollMs, ct);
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
        public Run(Macro macro, CancellationTokenSource cts) { Macro = macro; Cts = cts; }
        public Macro Macro { get; }
        public CancellationTokenSource Cts { get; }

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
