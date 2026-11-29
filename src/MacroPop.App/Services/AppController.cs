using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Threading;
using MacroPop.Core.Context;
using MacroPop.Core.Input;
using MacroPop.Core.Menu;
using MacroPop.Core.Models;
using MacroPop.Core.Playback;
using MacroPop.Core.Recording;
using MacroPop.Core.Triggers;
using MacroPop.Input;
using MacroPop.Overlay;
using MacroPop.Storage;

namespace MacroPop.App.Services;

/// <summary>
/// Wires everything together:
///   hook thread  → Filter (fast swallow decision + command code) → queue
///   worker thread → trigger state machine, recorder, command handling
///   UI thread    → config, pop-up, flash, main window
/// Config is only ever touched on the UI thread.
/// </summary>
public sealed class AppController : IDisposable
{
    private const int CmdNone = 0, CmdPanic = 1, CmdPassThrough = 2, CmdRecord = 3, CmdPopupKey = 4,
        CmdTriggerDown = 5, CmdTriggerUp = 6, CmdModeHotkey = 7, CmdPopupKeyRecord = 8, CmdMacroHotkeyBase = 1000;
    private const int VkDelete = 0x2E, VkE = 0x45;

    private readonly Dispatcher _ui;
    private readonly GlobalHooks _hooks = new();
    private readonly InputSender _sender;
    private readonly TriggerDetector _detector = new();
    private readonly MacroRecorder _recorder;
    private readonly ConcurrentQueue<Action> _workerActions = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly DispatcherTimer _saveTimer;
    private readonly bool[] _swallowedDown = new bool[256]; // hook thread only
    private Thread? _worker;
    private Timer? _contextTimer;
    private PopupWindow? _popup;
    private FlashWindow? _flash;
    private MoreWindow? _more;
    private RecordingBadge? _badge;
    /// <summary>Macro whose steps the current recording replaces; null = the recording makes a new macro.</summary>
    private string? _recordTargetId;
    /// <summary>Set while recording for the editor: the recorded steps go here instead of into a macro.</summary>
    private Action<List<MacroStep>>? _recordDeliver;

    // State shared with the hook thread: immutable snapshots / volatile flags only.
    private volatile KeyTable _keys = KeyTable.Empty;
    private volatile Profile _currentProfile;
    private volatile bool _suspended, _popupOpen, _recording;
    private volatile int _triggerVk;
    private string? _recordProfileId;
    private WindowContext _context = WindowContext.Empty;

    public AppController(Dispatcher ui, ConfigStore store, AppConfig config)
    {
        _ui = ui;
        Store = store;
        Config = config;
        _currentProfile = config.GlobalProfile;
        _sender = new InputSender(_hooks.IsPhysicallyDown);
        Engine = new PlaybackEngine(_sender);
        _recorder = new MacroRecorder(config.Settings.Recording);
        _saveTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => SaveNow(), ui);
        _saveTimer.Stop();

        Engine.RunningChanged += () => _ui.BeginInvoke(() => StateChanged?.Invoke());
        Engine.MacroFailed += (m, ex) => _ui.BeginInvoke(() => Flash($"{m.Name}: {ex.Message}", danger: true));
        Engine.RuleFired += (m, r) => _ui.BeginInvoke(() =>
            Flash("◉ " + m.Name + ": " + (r.Name.Length > 0 ? r.Name : $"IF at {r.X},{r.Y}")));
        // Read from playback threads; a snapshot keeps a list edit on the UI thread from breaking a lookup.
        Engine.ResolveMacro = id =>
        {
            try { return Config.Macros.ToArray().FirstOrDefault(m => m.Id == id); }
            catch (InvalidOperationException) { return null; }
        };
        Engine.FindMacroIdByName = name =>
        {
            try { return Config.Macros.ToArray().FirstOrDefault(m => m.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))?.Id; }
            catch (InvalidOperationException) { return null; }
        };
    }

    public AppConfig Config { get; }
    public ConfigStore Store { get; }
    public PlaybackEngine Engine { get; }

    /// <summary>Running/suspended/recording state changed (UI thread).</summary>
    public event Action? StateChanged;
    /// <summary>Foreground app or matching profile changed (UI thread).</summary>
    public event Action? ContextChanged;
    /// <summary>A recording finished and was added to the config (UI thread).</summary>
    public event Action<Macro>? MacroRecorded;
    /// <summary>A recording replaced the steps of an existing macro (UI thread).</summary>
    public event Action<Macro>? MacroUpdated;
    /// <summary>A macro was deleted, from the pop-up or the main window (UI thread).</summary>
    public event Action<Macro>? MacroDeleted;
    /// <summary>✎ in the pop-up: open this macro in the editor window.</summary>
    public event Action<Macro>? EditRequested;
    /// <summary>Config changed from outside the editor, e.g. usage counts or mode switches (UI thread).</summary>
    public event Action? ConfigChangedExternally;
    /// <summary>Request to show a message to the user, e.g. via tray balloon (UI thread).</summary>
    public event Action<string>? Notify;

    public bool IsSuspended => _suspended;
    public bool IsRecording => _recording;
    public bool AnyRunning => Engine.AnyRunning;
    public Profile CurrentProfile => _currentProfile;
    public WindowContext CurrentContext => _context;
    /// <summary>Last foreground process that wasn't MacroPop itself (for "use current app" in the profile editor).</summary>
    public string LastExternalProcess { get; private set; } = "";

    /// <summary>While true (a hotkey box has focus), the hooks swallow nothing so any key can be captured.</summary>
    public volatile bool CaptureMode;

    // ======================================================================= lifecycle

    public void Start()
    {
        _popup = new PopupWindow();
        _popup.AutoFaded += () => _workerActions.Enqueue(() => { _popupOpen = false; _detector.Dismiss(); UpdateMoveQueueing(); });
        _flash = new FlashWindow();
        _badge = new RecordingBadge();

        ApplySettings();
        _hooks.Filter = Filter;
        _hooks.Start();

        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "MacroPop worker" };
        _worker.Start();

        _contextTimer = new Timer(_ => PollContext(), null, 0, 200);
    }

    public void Dispose()
    {
        _contextTimer?.Dispose();
        _cts.Cancel();
        _hooks.Filter = null;
        _hooks.Stop();
        _worker?.Join(500);
        EmergencyRelease();
        if (_saveTimer.IsEnabled) SaveNow();
        _flash?.Close();
        _badge?.Close();
        _popup?.Close();
        _hooks.Dispose();
    }

    /// <summary>Stop all macros and release every held key/button. Safe to call from any thread, including crash handlers.</summary>
    public void EmergencyRelease()
    {
        try { Engine.StopAll(); } catch { }
        try { _sender.ReleaseAll(); } catch { }
    }

    /// <summary>Re-read settings into the detector, hotkey table and theme. Call after settings change (UI thread).</summary>
    public void ApplySettings()
    {
        var s = Config.Settings;
        _detector.Configure(s.Trigger, s.Popup);
        RebuildKeyTable();
        UpdateMoveQueueing();
    }

    // ======================================================================= saving

    /// <summary>Debounced save (UI thread). Each save keeps a rotating backup.</summary>
    public void MarkDirty()
    {
        RebuildKeyTable();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        // Macros without a screen size (older ones, new empty ones, imports from older versions) get this
        // screen's, so they stretch correctly once shared to a screen of another size.
        var screen = Input.InputSender.PrimaryScreenSize();
        foreach (var m in Config.Macros) m.EnsureScreenSize(screen);
        try { Store.Save(Config); }
        catch (Exception ex) { Notify?.Invoke("Could not save settings: " + ex.Message); }
    }

    // ======================================================================= hotkey table

    private sealed record KeyTable(
        Hotkey? Trigger, Hotkey? Panic, Hotkey? PassThrough, Hotkey? Record,
        (Hotkey Key, string MacroId, string ProfileId)[] Macros,
        (Hotkey Key, string ProfileId)[] ModeKeys)
    {
        public static readonly KeyTable Empty = new(null, null, null, null, Array.Empty<(Hotkey, string, string)>(), Array.Empty<(Hotkey, string)>());
    }

    private void RebuildKeyTable()
    {
        var h = Config.Settings.Hotkeys;
        var trigger = Hotkey.Parse(Config.Settings.Trigger.Input);
        _triggerVk = trigger?.Vk ?? 0;
        _keys = new KeyTable(
            trigger,
            Hotkey.Parse(h.Panic),
            Hotkey.Parse(h.PassThroughToggle),
            Hotkey.Parse(h.RecordToggle),
            Config.Macros.Select(m => (Key: Hotkey.Parse(m.Hotkey), m.Id, m.ProfileId))
                .Where(x => x.Key.HasValue).Select(x => (x.Key!.Value, x.Id, x.ProfileId)).ToArray(),
            Array.Empty<(Hotkey, string)>()); // modes were removed; old mode hotkeys do nothing
    }

    // ======================================================================= hook thread

    /// <summary>Runs inside the low-level hook. No locks, no allocation-heavy work, no UI.</summary>
    private int Filter(in InputEvent e, out bool swallow)
    {
        swallow = false;
        int vk = e.Vk;
        if (vk is <= 0 or >= 256) return CmdNone; // moves and wheel are never swallowed

        if (e.IsUp)
        {
            if (!_swallowedDown[vk]) return CmdNone;
            _swallowedDown[vk] = false;
            swallow = true;
            return vk == _triggerVk ? CmdTriggerUp : CmdNone;
        }
        if (!e.IsDown) return CmdNone;

        var k = _keys;
        var mods = _hooks.Modifiers;

        int command = CmdNone;
        if (k.Panic?.Matches(vk, mods) == true) command = CmdPanic;
        else if (k.PassThrough?.Matches(vk, mods) == true) command = CmdPassThrough;
        else if (_suspended || CaptureMode) return CmdNone;
        else if (k.Record?.Matches(vk, mods) == true) command = CmdRecord;
        else if (_recording)
        {
            // While recording, pressing the pop-up trigger also stops the recording (and is not recorded).
            if (vk == _triggerVk && k.Trigger?.Matches(vk, mods) == true) command = CmdRecord;
            else return CmdNone;
        }
        else if (_popupOpen && (KeyNames.MenuIndexForKey(vk) >= 0 || vk == KeyNames.Escape || vk == VkDelete || vk == VkE))
            command = mods.Shift ? CmdPopupKeyRecord : CmdPopupKey;
        else if (_swallowedDown[vk] && vk == _triggerVk) command = CmdTriggerDown; // auto-repeat of a held trigger
        else if (k.Trigger?.Matches(vk, mods) == true && _currentProfile.PopupEnabled) command = CmdTriggerDown;
        else
        {
            var profileId = _currentProfile.Id;
            for (int i = 0; i < k.Macros.Length; i++)
            {
                var (key, _, pid) = k.Macros[i];
                if ((pid == profileId || pid == Profile.GlobalId) && key.Matches(vk, mods)) { command = CmdMacroHotkeyBase + i; break; }
            }
            if (command == CmdNone)
                foreach (var (key, pid) in k.ModeKeys)
                    if (pid == profileId && key.Matches(vk, mods)) { command = CmdModeHotkey; break; }
        }

        if (command == CmdNone) return CmdNone;
        _swallowedDown[vk] = true;
        swallow = true;
        return command;
    }

    // ======================================================================= worker thread

    private void WorkerLoop()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_hooks.Events.TryTake(out var he, 10, ct)) Handle(he);
                while (_workerActions.TryDequeue(out var a)) a();
                HandleSignal(_detector.Tick(Environment.TickCount64));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                _ui.BeginInvoke(() => Flash("Internal error: " + ex.Message, danger: true));
            }
        }
    }

    private void Handle(HookedEvent he)
    {
        var e = he.Event;
        switch (he.Command)
        {
            case CmdPanic: Panic(); return;
            case CmdPassThrough: ToggleSuspended(); return;
            case CmdRecord: _ui.BeginInvoke(ToggleRecording); return;
            case CmdPopupKey: PopupKey(e.Vk, record: false); return;
            case CmdPopupKeyRecord: PopupKey(e.Vk, record: true); return;
            case CmdTriggerDown: HandleSignal(_detector.OnDown(e.Time)); return;
            case CmdTriggerUp: HandleSignal(_detector.OnUp(e.Time)); return;
            case CmdModeHotkey: _ui.BeginInvoke(() => CycleMode(_currentProfile)); return;
        }

        if (he.Command >= CmdMacroHotkeyBase)
        {
            var table = _keys.Macros;
            int i = he.Command - CmdMacroHotkeyBase;
            if (i < table.Length)
            {
                var id = table[i].MacroId;
                int heldVk = e.Vk;
                _ui.BeginInvoke(() => { if (Config.FindMacro(id) is { } m) ToggleMacro(m, heldVk); });
            }
            return;
        }

        if (_recording)
        {
            _recorder.Add(e);
            return;
        }

        if (e.Kind == InputKind.MouseMove && _popupOpen)
            _ui.BeginInvoke(() => _popup?.Hover(e.X, e.Y));
    }

    private void HandleSignal(TriggerSignal signal)
    {
        switch (signal)
        {
            case TriggerSignal.ShowPopup:
                _popupOpen = true;
                UpdateMoveQueueing();
                var (cx, cy) = _sender.GetCursorPosition();
                _ui.BeginInvoke(() => ShowPopup(cx, cy));
                break;

            case TriggerSignal.Release:
            {
                var (x, y) = _sender.GetCursorPosition();
                long held = _detector.LastHoldMs;
                _popupOpen = false;
                UpdateMoveQueueing();
                _ui.BeginInvoke(() =>
                {
                    // In games that lock the cursor, the pop-up moves its own pointer; release where that pointer is.
                    var (px, py) = _popup?.PointerPosition(x, y) ?? (x, y);
                    var (index, zone) = _popup?.HitTestZone(px, py) ?? (-1, PopupZone.None);
                    var entry = _popup?.EntryAt(index);
                    _popup?.Dismiss(animate: entry is null);
                    var s = Config.Settings.Trigger;
                    switch (TriggerDetector.ResolveRelease(s.Mode, held, s.HoldThresholdMs, entry is not null))
                    {
                        case ReleaseOutcome.Select: Activate(entry!, zone); break;
                        case ReleaseOutcome.Tap: _sender.ReplayTap(_triggerVk); break;
                    }
                });
                break;
            }

            case TriggerSignal.Tap:
                _sender.ReplayTap(_triggerVk);
                break;

            case TriggerSignal.StopAll:
                // Pop-up button held for 6 s: same as the panic key. The detector waits for the release itself.
                _popupOpen = false;
                UpdateMoveQueueing();
                EmergencyRelease();
                _ui.BeginInvoke(() =>
                {
                    _popup?.Dismiss(animate: false);
                    Flash("■ Held 6 s · all macros stopped", danger: true);
                    StateChanged?.Invoke();
                });
                break;
        }
    }

    /// <param name="record">Shift+number: re-record the entry instead of playing it.</param>
    private void PopupKey(int vk, bool record)
    {
        if (!_popupOpen) return;
        _popupOpen = false;
        _detector.Dismiss();
        UpdateMoveQueueing();
        _ui.BeginInvoke(() =>
        {
            // Del and E act on the row under the cursor; number keys pick a row directly.
            bool hovered = vk is VkDelete or VkE;
            int index = hovered ? _popup?.HighlightedIndex ?? -1 : KeyNames.MenuIndexForKey(vk);
            var zone = vk == VkDelete ? PopupZone.Delete : vk == VkE ? PopupZone.Edit : record ? PopupZone.Record : PopupZone.Play;
            var entry = vk == KeyNames.Escape ? null : _popup?.EntryAt(index);
            if (entry is not null) _popup?.Highlight(index, entry.CanRecord ? zone : PopupZone.Play);
            _popup?.Dismiss(animate: true);
            if (entry is not null) Activate(entry, zone);
        });
    }

    private void UpdateMoveQueueing() =>
        _hooks.QueueMouseMoves = _popupOpen || (_recording && !Config.Settings.Recording.IgnoreMouseMovement);

    // ======================================================================= context (timer thread → UI)

    private void PollContext()
    {
        try
        {
            // Our own windows (main, editor, pop-up, "More…") keep the previous context.
            if (ForegroundWindow.CurrentProcessIdOfForeground() == (uint)Environment.ProcessId) return;
            // Only apps with a taskbar button count. A tray menu or flyout, the taskbar or the desktop in front
            // means "no app": the macros outside any folder are used.
            var ctx = ForegroundWindow.Get();
            _ui.BeginInvoke(() =>
            {
                var profile = ProfileResolver.Resolve(Config, ctx);
                bool changed = !ctx.Equals(_context) || !ReferenceEquals(profile, _currentProfile);
                _context = ctx;
                LastExternalProcess = ctx.ProcessName;
                _currentProfile = profile;
                if (changed) ContextChanged?.Invoke();
            });
        }
        catch { /* the foreground window can vanish between calls */ }
    }

    // ======================================================================= UI-thread actions

    private void ShowPopup(int cx, int cy)
    {
        if (_popup is null) return;
        var profile = _currentProfile;
        var entries = PopupMenuBuilder.Build(Config, profile, Engine.RunningIds, Config.Settings.Popup.ItemCount);
        var label = profile.Name + (profile.ActiveMode is { Length: > 0 } m ? " · " + m : "");
        _popup.ShowEntries(entries, label, Config.Settings.Popup, cx, cy);
    }

    private void Activate(PopupEntry entry, PopupZone zone = PopupZone.Play)
    {
        if (entry.CanRecord && Config.FindMacro(entry.MacroId) is { } target)
        {
            if (zone == PopupZone.Record) { StartRecording(target.ProfileId, target.Id); return; }
            if (zone == PopupZone.Delete) { DeleteMacro(target, System.Windows.Application.Current?.MainWindow); return; }
            if (zone == PopupZone.Edit) { EditRequested?.Invoke(target); return; }
        }
        if (zone is PopupZone.Delete or PopupZone.Edit) return; // Del / E on a row that is not a macro: nothing to do
        switch (entry.Kind)
        {
            case PopupEntryKind.Stop when entry.MacroId is not null:
                Engine.Stop(entry.MacroId);
                Flash("■ Stopped " + Config.FindMacro(entry.MacroId)?.Name, danger: true);
                break;
            case PopupEntryKind.Run when Config.FindMacro(entry.MacroId) is { } m:
                ToggleMacro(m, heldVk: 0);
                break;
            case PopupEntryKind.Mode:
                CycleMode(_currentProfile);
                break;
            case PopupEntryKind.More:
                ShowMore();
                break;
            case PopupEntryKind.New:
                // Record a new macro into the profile of the app in front; the red badge shows it is recording.
                StartRecording(_currentProfile.Id);
                break;
        }
    }

    /// <summary>
    /// Delete a macro after a confirm box (UI thread). Used by the pop-up and the main window.
    /// Returns true when it was deleted. The previous config stays in the backups folder.
    /// </summary>
    public bool DeleteMacro(Macro macro, System.Windows.Window? owner)
    {
        if (Config.FindMacro(macro.Id) is null) return false;
        var details = $"{macro.Steps.Count} step{(macro.Steps.Count == 1 ? "" : "s")}"
                      + (string.IsNullOrEmpty(macro.Hotkey) ? "" : $" · hotkey {macro.Hotkey}")
                      + (macro.UsageCount > 0 ? $" · used {macro.UsageCount}×" : "");
        if (!ConfirmWindow.Ask($"Delete \"{macro.Name}\"?",
                $"{details}.\nThis removes the macro. The previous version stays in the backups folder (General → Open data folder).",
                "Delete", owner))
            return false;

        Engine.Stop(macro.Id);
        Config.Macros.Remove(macro);
        MarkDirty();
        Flash($"✕ Deleted {macro.Name}", danger: true);
        MacroDeleted?.Invoke(macro);
        return true;
    }

    public void ShowMore()
    {
        _more?.Close();
        var profiles = Config.Profiles.ToDictionary(p => p.Id, p => p.Name);
        var items = Config.Macros
            .OrderByDescending(m => m.ProfileId == _currentProfile.Id)
            .ThenByDescending(m => m.UsageCount).ThenBy(m => m.Name)
            .Select(m =>
            {
                var ctx = profiles.GetValueOrDefault(m.ProfileId, "?") + (string.IsNullOrEmpty(m.Mode) ? "" : " · " + m.Mode);
                return new MoreItem(m.Id, m.Name, m.Icon, ctx.ToUpperInvariant(),
                    $"{m.Name} {m.Group} {string.Join(' ', m.Tags)} {ctx}");
            });
        _more = new MoreWindow(items);
        _more.Picked += id =>
        {
            // Give focus a moment to return to the app the user was in before typing into it.
            RunDelayed(id, 150);
        };
        _more.Closed += (_, _) => _more = null;
        _more.ShowAtCursor();
    }

    /// <summary>Start the macro, or stop it if it is already running (UI thread).</summary>
    public void ToggleMacro(Macro macro, int heldVk)
    {
        if (Engine.IsRunning(macro.Id))
        {
            Engine.Stop(macro.Id);
            Flash("■ Stopped " + macro.Name, danger: true);
            return;
        }
        if (_suspended) { Flash("Hooks paused", danger: true); return; }

        macro.UsageCount++;
        macro.LastUsedUtc = DateTime.UtcNow;
        Func<bool>? isHeld = heldVk > 0 ? () => _hooks.IsPhysicallyDown(heldVk) : null;
        Engine.Start(macro, isHeld);
        Flash("▶ " + macro.Name);
        MarkDirty();
        ConfigChangedExternally?.Invoke();
    }

    /// <summary>Run after a delay (e.g. "Test run" from the editor, so you can switch windows first).</summary>
    public void RunDelayed(string macroId, int delayMs)
    {
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(Math.Max(1, delayMs)), DispatcherPriority.Normal, (s, _) =>
        {
            ((DispatcherTimer)s!).Stop();
            if (Config.FindMacro(macroId) is { } m) ToggleMacro(m, 0);
        }, _ui);
        timer.Start();
    }

    public void CycleMode(Profile profile)
    {
        var mode = profile.CycleMode();
        if (mode is null) { Flash("No modes in " + profile.Name); return; }
        Flash("◆ Mode: " + mode);
        MarkDirty();
        ConfigChangedExternally?.Invoke();
    }

    public void Panic()
    {
        _recording = false;
        _popupOpen = false;
        _workerActions.Enqueue(() => _detector.Reset());
        UpdateMoveQueueing();
        EmergencyRelease();
        _ui.BeginInvoke(() =>
        {
            if (_recorder.IsRecording) _recorder.Stop();
            _recordTargetId = null;
            if (_recordDeliver is { } deliver) { _recordDeliver = null; deliver(new List<MacroStep>()); }
            _badge?.HideBadge();
            _popup?.Dismiss(animate: false);
            Flash("PANIC · all macros stopped", danger: true);
            StateChanged?.Invoke();
        });
    }

    public void StopAll()
    {
        EmergencyRelease();
        Flash("■ All macros stopped", danger: true);
    }

    public void ToggleSuspended()
    {
        _suspended = !_suspended;
        if (_suspended)
        {
            _popupOpen = false;
            _workerActions.Enqueue(() => _detector.Reset());
            UpdateMoveQueueing();
        }
        _ui.BeginInvoke(() =>
        {
            if (_suspended) _popup?.Dismiss(animate: false);
            Flash(_suspended ? "Hooks paused (pass-through)" : "Hooks active", danger: _suspended);
            StateChanged?.Invoke();
        });
    }

    // ---------- recording (UI thread) ----------

    public void ToggleRecording()
    {
        if (_recording) StopRecording(); else StartRecording(null);
    }

    /// <param name="profileId">Profile for the new macro; null = the profile of the app in front.</param>
    /// <param name="targetMacroId">Re-record this macro (its steps are replaced) instead of making a new one.</param>
    public void StartRecording(string? profileId, string? targetMacroId = null)
    {
        if (_recording || _suspended) return;
        var settings = Config.Settings.Recording;
        _recordProfileId = profileId ?? _currentProfile.Id;
        var target = Config.FindMacro(targetMacroId);
        _recordTargetId = target?.Id;
        if (target is not null) Engine.Stop(target.Id);
        var (x, y) = settings.CoordinateMode switch
        {
            CoordinateMode.RelativeToCursor => _sender.GetCursorPosition(),
            CoordinateMode.RelativeToWindow => _sender.GetForegroundWindowOrigin() ?? (0, 0),
            _ => (0, 0),
        };
        // The recorder lives on the worker thread; start it there so no event is handled half-configured.
        _workerActions.Enqueue(() =>
        {
            _recorder.Start(Environment.TickCount64, x, y);
            _recording = true;
            UpdateMoveQueueing();
        });
        var stopKeys = Config.Settings.Hotkeys.RecordToggle is { Length: > 0 } rk ? ViewModels.MainViewModel.Friendly(rk) + " or " : "";
        _badge?.ShowFor(
            target is null ? "REC → new macro" : $"REC → {target.Name}",
            (target is null ? "" : "replaces its steps · ") + $"{stopKeys}{ViewModels.MainViewModel.Friendly(Config.Settings.Trigger.Input)} stops");
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Record for the macro editor: when the recording stops, <paramref name="deliver"/> gets the steps
    /// (on the UI thread, possibly empty) to put into the macro being edited.
    /// </summary>
    public bool StartRecordingInto(string macroName, Action<List<MacroStep>> deliver)
    {
        if (_recording || _suspended || _recordDeliver is not null) return false;
        StartRecording(null);
        _recordDeliver = deliver;
        var stopKeys = Config.Settings.Hotkeys.RecordToggle is { Length: > 0 } rk ? ViewModels.MainViewModel.Friendly(rk) + " or " : "";
        _badge?.ShowFor($"REC → adding to {macroName}",
            $"{stopKeys}{ViewModels.MainViewModel.Friendly(Config.Settings.Trigger.Input)} stops");
        return true;
    }

    public void StopRecording()
    {
        if (!_recording) return;
        // The moment the user stopped: the time since the last step becomes a WAIT at the end.
        long stoppedAt = Environment.TickCount64;
        _workerActions.Enqueue(() =>
        {
            _recording = false;
            UpdateMoveQueueing();
            var steps = _recorder.Stop(stoppedAt);
            _ui.BeginInvoke(() => FinishRecording(steps));
        });
    }

    private void FinishRecording(List<MacroStep> steps)
    {
        _badge?.HideBadge();
        StateChanged?.Invoke();
        if (_recordDeliver is { } deliver)
        {
            _recordDeliver = null;
            _recordTargetId = null;
            deliver(steps);
            return;
        }
        var target = Config.FindMacro(_recordTargetId);
        _recordTargetId = null;
        if (steps.Count == 0)
        {
            Flash(target is null ? "Recording empty, discarded" : $"Recording empty · {target.Name} unchanged");
            return;
        }
        if (target is not null)
        {
            int before = target.Steps.Count;
            target.ReplaceSteps(steps, DateTime.UtcNow, Input.InputSender.PrimaryScreenSize());
            MarkDirty();
            Flash($"✓ Updated {target.Name} · {before} → {steps.Count} steps");
            Notify?.Invoke($"Updated \"{target.Name}\": {before} → {steps.Count} steps. The old steps are in the backups folder.");
            MacroUpdated?.Invoke(target);
            return;
        }
        var macro = new Macro
        {
            Name = $"Recording {DateTime.Now:HH:mm:ss}",
            Icon = "●",
            ProfileId = Config.FindProfile(_recordProfileId)?.Id ?? Profile.GlobalId,
            Order = Config.Macros.Count == 0 ? 0 : Config.Macros.Max(m => m.Order) + 1,
            Steps = steps,
        };
        macro.EnsureScreenSize(Input.InputSender.PrimaryScreenSize());
        Config.Macros.Add(macro);
        MarkDirty();
        Flash($"✓ New macro \"{macro.Name}\" · {steps.Count} steps");
        MacroRecorded?.Invoke(macro);
    }

    // ---------- misc ----------

    public void Flash(string text, bool danger = false)
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(() => Flash(text, danger)); return; }
        if (!Config.Settings.Popup.ShowFlash && !danger) return;
        _flash?.Flash(text, danger);
    }

    /// <summary>Show the pop-up for a few seconds at screen center/cursor, for the settings page.</summary>
    public void PreviewPopup()
    {
        var (x, y) = _sender.GetCursorPosition();
        ShowPopup(x, y);
    }
}
