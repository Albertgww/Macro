using System.Collections.Concurrent;
using System.Diagnostics;
using MacroPop.Core.Input;
using MacroPop.Core.Models;

namespace MacroPop.Core.Playback;

/// <summary>
/// Runs macros on background threads. Each run has its own CancellationTokenSource and tracks the
/// keys/buttons it pressed, so stopping one macro releases only what that macro holds.
/// Runs can start other runs ("Run macro" steps), and their rules (IF pixel THEN script) can pause them between steps.
/// </summary>
public sealed class PlaybackEngine
{
    /// <summary>Minimum pause between typed characters, so target apps keep up.</summary>
    public const double MinCharGapMs = 12;
    /// <summary>How long a rule waits for its macro to reach a safe point before acting anyway.</summary>
    public const int PauseTimeoutMs = 1000;

    private readonly IInputSink _sink;
    private readonly ConcurrentDictionary<string, Run> _runs = new();
    /// <summary>One rule script at a time, so two rules never fight over the mouse.</summary>
    private readonly object _fixLock = new();

    public PlaybackEngine(IInputSink sink) => _sink = sink;

    /// <summary>Raised (on a background thread) whenever a macro starts or stops.</summary>
    public event Action? RunningChanged;
    /// <summary>Raised (on a background thread) when a macro throws.</summary>
    public event Action<Macro, Exception>? MacroFailed;
    /// <summary>Raised (on a background thread) when a rule's condition is met and its script starts.</summary>
    public event Action<Macro, MacroRule>? RuleFired;

    /// <summary>Finds a macro by id, for "Run macro" steps. Set by the app.</summary>
    public Func<string, Macro?>? ResolveMacro { get; set; }
    /// <summary>Finds a macro id by name, for "run"/"start" lines in rule scripts. Set by the app.</summary>
    public Func<string, string?>? FindMacroIdByName { get; set; }

    public bool AnyRunning => !_runs.IsEmpty;
    /// <summary>A running macro has rules checking the screen.</summary>
    public bool AnyWatching => _runs.Values.Any(r => r.Macro.Rules.Any(x => x.Enabled)
        || r.Macro.Steps.Any(s => s is IfStep { KeepChecking: true, Rule.Enabled: true }));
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

    /// <summary>Panic: cancel everything (rules too) and release every held key/button immediately.</summary>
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
            var scale = ScreenScale.For(macro, _sink.GetScreenSize());
            var ctx = new StepContext(run, speed, cursor, window, ct) { Scale = scale };

            StartRules(run, ctx);

            int done = 0;
            int loops = Math.Max(1, opts.LoopCount);
            while (!ct.IsCancellationRequested)
            {
                // One pass through the steps. A rule set to "start again" cancels the pass, not the run.
                using var pass = run.BeginPass();
                var pctx = ctx with { Token = pass.Token };
                try
                {
                    RunSteps(macro.Steps, pctx, main: true, until: null);
                    // Macros started by "Run macro" steps belong to this run: it lasts until they are done.
                    WaitForChildren(run, pass.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    EndPassForRestart(run);
                    continue;
                }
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

    private void WaitForChildren(Run run, CancellationToken ct)
    {
        while (run.ChildIds.Any(id => _runs.ContainsKey(id)))
            run.Wait(15, ct);
    }

    /// <summary>Before starting again from the top: stop what the pass started and let go of what it holds.</summary>
    private void EndPassForRestart(Run run)
    {
        var children = run.ChildIds;
        foreach (var id in children) Stop(id);
        long until = Environment.TickCount64 + 2000;
        while (children.Any(id => _runs.ContainsKey(id)) && Environment.TickCount64 < until && !run.Token.IsCancellationRequested)
            Thread.Sleep(10);
        run.ClearChildren();
        run.ReleaseHeld(_sink);
        run.MarkRestarted();
    }

    // ======================================================================= rules

    /// <summary>Check the macro's enabled rules in the background for as long as the run lasts.</summary>
    private void StartRules(Run run, StepContext ctx)
    {
        if (run.Macro.Rules.Count == 0 && !run.Macro.Steps.OfType<IfStep>().Any(s => s.KeepChecking)) return;
        // Variables and the "keep checking" IFs at the top of the step list watch for the whole run, between passes too.
        var always = run.Macro.Rules.Where(r => r.Enabled).Select(r => new Watch(r, null))
            .Concat(TopWatches(run.Macro.Steps)).ToList();
        Task.Factory.StartNew(() =>
        {
            try { CheckRules(run, ctx, always); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { MacroFailed?.Invoke(run.Macro, ex); run.Cancel(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>
    /// Something watched in the background: a variable (its script) or a "keep checking" IF block (its steps,
    /// while the macro is inside the block around it).
    /// </summary>
    private sealed class Watch
    {
        public Watch(MacroRule rule, List<MacroStep>? body) { Rule = rule; Body = body; }
        public MacroRule Rule { get; }
        /// <summary>The IF block's steps; null for a variable (its script is parsed when it first acts).</summary>
        public List<MacroStep>? Body { get; }
    }

    /// <summary>What the checker remembers about one rule between checks.</summary>
    private sealed class WatchState
    {
        public Watch? Seen;
        public bool Before, Fired, Pending;
        public long Due, Since, LastFired;
        public int Count;
        public List<MacroStep>? Steps;
    }

    /// <summary>The enabled "keep checking" IFs right at the top level of the steps (not inside another IF).</summary>
    private List<Watch> TopWatches(IReadOnlyList<MacroStep> steps)
    {
        var ends = StepBlocks.Ends(steps);
        var list = new List<Watch>();
        for (int i = 0; i < steps.Count; i++)
        {
            if (steps[i] is not IfStep f) continue;
            int end = ends[i];
            if (f.KeepChecking && f.Rule.Enabled)
                list.Add(new Watch(f.Rule, IfScript(f).Concat(steps.Skip(i + 1).Take(end - i - 1)).ToList()));
            i = end;
        }
        return list;
    }

    private void CheckRules(Run run, StepContext ctx, List<Watch> always)
    {
        var ct = run.Token;
        var states = new Dictionary<MacroRule, WatchState>();

        while (!ct.IsCancellationRequested)
        {
            long now = Environment.TickCount64;
            foreach (var w in always.Concat(run.ActiveWatches()))
            {
                var rule = w.Rule;
                if (!states.TryGetValue(rule, out var st)) states[rule] = st = new WatchState();
                if (!ReferenceEquals(st.Seen, w))
                {
                    // First look, or its IF block was entered again: start fresh (its counts for this run stay).
                    st.Seen = w; st.Before = false; st.Since = 0; st.Pending = false; st.Steps = w.Body;
                }
                // Stopped by another IF's "stop if": not checked until a "start if" turns it on again.
                if (run.IsIfOff(rule)) { st.Before = false; st.Since = 0; st.Pending = false; continue; }
                if (now < st.Due) continue;
                st.Due = now + Math.Max(10, rule.CheckMs);
                if (rule.MaxTimes > 0 && st.Count >= rule.MaxTimes) continue;
                if (rule.StartDelayMs > 0 && now - run.PassStartedTick < rule.StartDelayMs)
                {
                    st.Before = false; st.Since = 0; st.Pending = false;
                    continue;
                }

                bool raw = Holds(rule, ctx);
                if (!raw) st.Since = 0;
                else if (st.Since == 0) st.Since = now;
                // HoldMs: it only counts as a match once the spot has matched that long without a break.
                bool match = raw && now - st.Since >= Math.Max(0, rule.HoldMs);
                bool edge = rule.Repeat switch
                {
                    RuleRepeat.WhileTrue => match,
                    RuleRepeat.OncePerRun => match && !st.Fired,
                    _ => match && !st.Before,
                };
                st.Before = match;
                if (st.Fired && rule.CooldownMs > 0 && now - st.LastFired < rule.CooldownMs)
                {
                    if (edge) st.Pending = true; // act when the cooldown ends, if it still matches
                    continue;
                }
                bool go = edge || (st.Pending && match);
                st.Pending = false;
                if (!go) continue;

                if (st.Steps is null)
                {
                    var parsed = StepScript.Parse(rule.Script, FindMacroIdByName);
                    if (!parsed.Ok)
                        throw new InvalidOperationException($"variable {RuleLabel(rule)}: {parsed.Errors[0]}");
                    st.Steps = parsed.Steps;
                }
                st.Fired = true;
                st.Count++;
                // Another IF's "stop if" can cut this script off; the others keep checking.
                try { RunRule(run, ctx, rule, st.Steps); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                now = Environment.TickCount64;
                st.LastFired = now;
                bool still = Holds(rule, ctx);
                st.Before = still;
                st.Since = still ? now - Math.Max(0, rule.HoldMs) : 0;
            }
            // Not run.Wait: the rules must keep checking while the macro itself is paused.
            if (ct.WaitHandle.WaitOne(10)) break;
        }
    }

    /// <summary>Whether the rule's checks hold right now (all of them, or any one).</summary>
    private bool Holds(MacroRule rule, StepContext ctx) => rule.Evaluate(c => HoldsCheck(c, ctx));

    /// <summary>Whether one check (pixel or area) holds right now.</summary>
    private bool HoldsCheck(RuleCheck c, StepContext ctx)
    {
        var (x, y) = ctx.Resolve(c.X, c.Y, c.Mode);
        if (c.Area is { } a)
        {
            var (w, h) = ctx.ScaleSize(a.W, a.H);
            return _sink.Capture(x, y, w, h) is { } px && c.MatchesArea(px, w, h);
        }
        return c.Matches(_sink.GetPixel(x, y));
    }

    /// <summary>
    /// What stops a rule's (or stage's) repeating: its own "until" check (a picture or pixel), or another rule's
    /// checks. Null: the steps run once.
    /// </summary>
    private Func<bool>? UntilOf(MacroRule rule, IEnumerable<MacroRule> rules, StepContext ctx)
    {
        if (rule.UntilCheck is { } c) return () => HoldsCheck(c, ctx);
        if (rule.UntilRule(rules) is { } other) return () => Holds(other, ctx);
        return null;
    }

    /// <summary>
    /// Do the steps once, or with <paramref name="until"/>: again and again until it is true. It is checked
    /// before every step, so the loop stops soon after the picture or spot shows.
    /// </summary>
    private void DoSteps(List<MacroStep> steps, Func<bool>? until, StepContext actx)
    {
        var ct = actx.Token;
        while (true)
        {
            if (!RunSteps(steps, actx, main: false, until)) return;
            if (until is null || until()) return;
            // A short breath between passes, so an empty or instant script does not spin the CPU.
            if (ct.WaitHandle.WaitOne(20)) ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>
    /// Do a list of steps, IF blocks included. <paramref name="main"/>: the macro's own pass (it can be paused
    /// between steps, and its "keep checking" IFs watch while it is inside their block); otherwise a variable's
    /// steps, where a "keep checking" IF is checked once like a "check here" one. False when
    /// <paramref name="until"/> became true (checked before every step).
    /// </summary>
    private bool RunSteps(IReadOnlyList<MacroStep> steps, StepContext c, bool main, Func<bool>? until) =>
        RunRange(steps, StepBlocks.Ends(steps), 0, steps.Count, c, main, until);

    private bool RunRange(IReadOnlyList<MacroStep> steps, int[] ends, int from, int to, StepContext c, bool main, Func<bool>? until)
    {
        // The "keep checking" IFs right in this range watch for as long as the macro is in it.
        List<Watch>? watches = null;
        bool top = from == 0 && to == steps.Count && ReferenceEquals(steps, c.Run.Macro.Steps);
        if (main && !top)
            for (int i = from; i < to; i++)
            {
                if (steps[i] is not IfStep f) continue;
                int end = Math.Min(ends[i], to);
                if (f.KeepChecking && f.Rule.Enabled)
                    (watches ??= new()).Add(new Watch(f.Rule, IfScript(f).Concat(steps.Skip(i + 1).Take(end - i - 1)).ToList()));
                i = end;
            }
        if (watches is not null) c.Run.AddWatches(watches);
        try
        {
            for (int i = from; i < to; i++)
            {
                c.Token.ThrowIfCancellationRequested();
                if (main) c.Run.Checkpoint(c.Token);
                if (until is not null && until()) return false;
                switch (steps[i])
                {
                    case IfStep f:
                    {
                        int end = Math.Min(ends[i], to);
                        bool watched = main && f.KeepChecking;
                        if (!watched && f.Rule.Enabled && !c.Run.Main.IsIfOff(f.Rule) && IfHolds(f, c))
                        {
                            // The box's own script (with its Repeat), then the steps inside the box, then its THEN IFs.
                            var script = IfScript(f);
                            if (script.Count > 0) DoSteps(script, UntilOf(f.Rule, c.Run.Macro.AllRules(), c), c);
                            if (!RunRange(steps, ends, i + 1, end, c, main, until)) return false;
                            RunStages(f.Rule, c.Run.Macro.AllRules(), c, c);
                            // "Then", like a keep-checking IF: carry on, start the macro again from the top, or stop it.
                            if (f.Rule.After == RuleAfter.StopMacro) { c.Run.Main.Cancel(); c.Token.ThrowIfCancellationRequested(); }
                            else if (f.Rule.After == RuleAfter.RestartMacro) { c.Run.Main.RestartPass(); c.Token.ThrowIfCancellationRequested(); }
                        }
                        i = end; // past its END IF
                        break;
                    }
                    case EndIfStep:
                        break;
                    default:
                        ExecuteStep(steps[i], c);
                        break;
                }
            }
            return true;
        }
        finally
        {
            if (watches is not null) c.Run.RemoveWatches(watches);
        }
    }

    /// <summary>A "check here" IF: do its checks hold now (or within its <see cref="IfStep.WaitMs"/>)?</summary>
    private bool IfHolds(IfStep f, StepContext c)
    {
        if (Holds(f.Rule, c)) return true;
        if (f.WaitMs <= 0) return false;
        double start = c.Run.ActiveMs;
        while (c.Run.ActiveMs - start < f.WaitMs)
        {
            c.Run.Wait(Math.Max(10, f.Rule.CheckMs), c.Token);
            if (Holds(f.Rule, c)) return true;
        }
        return false;
    }

    /// <summary>"THEN IF" stages: wait for each one's checks, then do its steps. Giving up skips that stage only.</summary>
    private void RunStages(MacroRule rule, IEnumerable<MacroRule> rules, StepContext ctx, StepContext actx)
    {
        foreach (var stage in rule.Then ?? new List<MacroRule>())
        {
            if (!WaitForStage(stage, ctx, actx.Token)) continue;
            var parsed = StepScript.Parse(stage.Script, FindMacroIdByName);
            if (!parsed.Ok)
                throw new InvalidOperationException($"variable {RuleLabel(rule)}, THEN IF: {parsed.Errors[0]}");
            DoSteps(parsed.Steps, UntilOf(stage, rules, ctx), actx);
        }
    }

    /// <summary>An IF box's own DO THIS script (empty when it has none).</summary>
    private List<MacroStep> IfScript(IfStep f)
    {
        if (string.IsNullOrWhiteSpace(f.Rule.Script)) return new List<MacroStep>();
        var parsed = StepScript.Parse(f.Rule.Script, FindMacroIdByName);
        if (!parsed.Ok) throw new InvalidOperationException($"IF {RuleLabel(f.Rule)}: {parsed.Errors[0]}");
        return parsed.Steps;
    }

    /// <summary>Wait until a "THEN IF" stage's checks hold. False when it gave up (<see cref="MacroRule.GiveUpMs"/>).</summary>
    private bool WaitForStage(MacroRule stage, StepContext ctx, CancellationToken ct)
    {
        long start = Environment.TickCount64;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (Holds(stage, ctx)) return true;
            if (stage.GiveUpMs > 0 && Environment.TickCount64 - start >= stage.GiveUpMs) return false;
            if (ct.WaitHandle.WaitOne(Math.Max(10, stage.CheckMs))) ct.ThrowIfCancellationRequested();
        }
    }

    private static string RuleLabel(MacroRule r) => r.Name.Length > 0 ? $"'{r.Name}'" : $"at {r.X},{r.Y}";

    /// <summary>
    /// Run a rule's script. With PauseMacro: pause the macro (and what it started) at a safe point, let go of
    /// what it holds, run the script, press the keys again and resume. ReturnCursor puts the cursor back.
    /// </summary>
    private void RunRule(Run owner, StepContext ctx, MacroRule rule, List<MacroStep> steps)
    {
        lock (_fixLock)
        {
            var ct = owner.Token;
            ct.ThrowIfCancellationRequested();
            RuleFired?.Invoke(owner.Macro, rule);

            var paused = rule.PauseMacro ? Family(owner).ToList() : new List<Run>();
            foreach (var r in paused) r.RequestPause();
            foreach (var r in paused) r.WaitParked(PauseTimeoutMs, ct);

            var cursor = _sink.GetCursorPosition();
            var held = paused.Select(r => (Run: r, Keys: r.LetGoOfHeld(_sink))).ToList();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var actor = new Run(owner.Macro, cts) { Owner = owner };
            owner.SetActing(rule, actor);
            bool done = false;
            try
            {
                var actx = ctx with { Run = actor, Token = actor.Token };
                DoSteps(steps, UntilOf(rule, owner.Macro.AllRules(), ctx), actx);
                RunStages(rule, owner.Macro.AllRules(), ctx, actx);
                actor.Token.ThrowIfCancellationRequested();
                done = true;
            }
            finally
            {
                owner.SetActing(rule, null);
                actor.ReleaseHeld(_sink);
                if (rule.ReturnCursor) _sink.MoveTo(cursor.X, cursor.Y);
                // After the steps: carry on (press the held keys again), start the macro again from the top, or stop it.
                if (done && rule.After == RuleAfter.StopMacro) owner.Cancel();
                else if (done && rule.After == RuleAfter.RestartMacro) owner.RestartPass();
                else
                    foreach (var (r, keys) in held)
                        if (!r.IsStopping) foreach (var vk in keys) r.Down(_sink, vk);
                foreach (var r in paused) r.Resume();
            }
        }
    }

    /// <summary>A run plus every run it started, recursively.</summary>
    private IEnumerable<Run> Family(Run root)
    {
        var seen = new HashSet<Run>();
        var queue = new Queue<Run>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var r = queue.Dequeue();
            if (!seen.Add(r)) continue;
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

            case ControlStep cs:
            {
                var main = c.Run.Main;
                switch (cs.Action)
                {
                    case ControlAction.StopMacro:
                        main.Cancel();
                        c.Token.ThrowIfCancellationRequested();
                        break;
                    case ControlAction.StopIf:
                    case ControlAction.StartIf:
                    {
                        var named = main.Macro.AllRules()
                            .Where(r => r.Name.Trim().Equals(cs.Target.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                        if (named.Count == 0) throw new InvalidOperationException($"no IF called '{cs.Target}'.");
                        bool off = cs.Action == ControlAction.StopIf;
                        main.SetIfOff(cs.Target, off);
                        // Cut off its script if it is running now (not this one's own: it finishes).
                        if (off)
                            foreach (var r in named)
                                if (main.ActorOf(r) is { } actor && !ReferenceEquals(actor, c.Run)) actor.Cancel();
                        break;
                    }
                    case ControlAction.StopOtherMacro:
                        Stop(cs.Target);
                        break;
                }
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
        /// <summary>Stretch from the macro's screen size to this screen's.</summary>
        public ScreenScale Scale { get; init; } = ScreenScale.None;

        /// <summary>An area's width and height on this screen (at least 1 × 1).</summary>
        public (int W, int H) ScaleSize(int w, int h)
        {
            var (sw, sh) = Scale.Apply(w, h);
            return (Math.Max(1, sw), Math.Max(1, sh));
        }

        public (int X, int Y) Resolve(int x, int y, CoordinateMode mode)
        {
            (x, y) = Scale.Apply(x, y);
            return mode switch
            {
                CoordinateMode.RelativeToCursor => (Cursor.X + x, Cursor.Y + y),
                CoordinateMode.RelativeToWindow => (Window.X + x, Window.Y + y),
                _ => (x, y),
            };
        }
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

        /// <summary>For a variable's script run: the macro's own run it belongs to.</summary>
        public Run? Owner { get; init; }
        /// <summary>The macro's own run (this one, or the one a variable's script belongs to).</summary>
        public Run Main => Owner ?? this;

        // "stop if Name": IFs that stopped checking for the rest of this run (by name).
        private readonly ConcurrentDictionary<string, byte> _offIfs = new(StringComparer.OrdinalIgnoreCase);
        public bool IsIfOff(MacroRule r) => r.Name.Trim().Length > 0 && _offIfs.ContainsKey(r.Name.Trim());
        public void SetIfOff(string name, bool off)
        {
            if (off) _offIfs[name.Trim()] = 0; else _offIfs.TryRemove(name.Trim(), out _);
        }

        // The variable scripts running right now, so "stop if" can cut one off midway.
        private readonly ConcurrentDictionary<MacroRule, Run> _acting = new();
        public void SetActing(MacroRule r, Run? actor)
        {
            if (actor is null) _acting.TryRemove(r, out _); else _acting[r] = actor;
        }
        public Run? ActorOf(MacroRule r) => _acting.TryGetValue(r, out var a) ? a : null;
        public CancellationToken Token { get; }
        public double ActiveMs => _active.Elapsed.TotalMilliseconds;
        public bool IsStopping => Token.IsCancellationRequested || _finished.IsSet;
        public IReadOnlyCollection<string> ChildIds => _children.Keys.ToArray();

        public void AddChild(string id) => _children.TryAdd(id, 0);

        private readonly List<Watch> _watches = new();
        /// <summary>The "keep checking" IF blocks the macro is inside of right now.</summary>
        public Watch[] ActiveWatches() { lock (_watches) return _watches.ToArray(); }
        public void AddWatches(List<Watch> w) { lock (_watches) _watches.AddRange(w); }
        public void RemoveWatches(List<Watch> w) { lock (_watches) foreach (var x in w) _watches.Remove(x); }
        public void ClearChildren() => _children.Clear();

        private CancellationTokenSource? _pass;
        private long _passStarted = Environment.TickCount64;
        /// <summary>When the run started or last started again from the top (Environment.TickCount64). Loops do not count.</summary>
        public long PassStartedTick => Interlocked.Read(ref _passStarted);
        public void MarkRestarted() => Interlocked.Exchange(ref _passStarted, Environment.TickCount64);

        /// <summary>Start a pass through the steps; <see cref="RestartPass"/> cancels it without stopping the run.</summary>
        public CancellationTokenSource BeginPass()
        {
            var pass = CancellationTokenSource.CreateLinkedTokenSource(Token);
            Volatile.Write(ref _pass, pass);
            return pass;
        }

        /// <summary>End the current pass, so the run starts again from its first step.</summary>
        public void RestartPass()
        {
            try { Volatile.Read(ref _pass)?.Cancel(); } catch (ObjectDisposedException) { }
        }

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
