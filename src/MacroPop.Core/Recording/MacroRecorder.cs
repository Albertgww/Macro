using MacroPop.Core.Input;
using MacroPop.Core.Models;
using MacroPop.Core.Playback;

namespace MacroPop.Core.Recording;

/// <summary>
/// Turns a stream of raw <see cref="InputEvent"/>s into macro steps. Pure logic; the caller feeds it
/// events from the hook queue (never from inside the hook callback).
/// </summary>
public sealed class MacroRecorder
{
    private readonly RecordingSettings _settings;
    private readonly List<MacroStep> _steps = new();
    /// <summary>When each step in <see cref="_steps"/> happened (same order).</summary>
    private readonly List<long> _times = new();
    private readonly HashSet<int> _down = new();
    private long _startTime;
    private long _lastEventTime;
    private long _lastMoveTime = long.MinValue;
    private int _originX, _originY;

    public MacroRecorder(RecordingSettings settings) => _settings = settings;

    public bool IsRecording { get; private set; }
    public int StepCount => _steps.Count;

    /// <param name="originX">Cursor X (RelativeToCursor) or window left (RelativeToWindow); ignored for Absolute.</param>
    public void Start(long now, int originX = 0, int originY = 0)
    {
        _steps.Clear();
        _times.Clear();
        _down.Clear();
        _startTime = now;
        _lastEventTime = now;
        _lastMoveTime = long.MinValue;
        _originX = _settings.CoordinateMode == CoordinateMode.Absolute ? 0 : originX;
        _originY = _settings.CoordinateMode == CoordinateMode.Absolute ? 0 : originY;
        IsRecording = true;
    }

    public void Add(InputEvent e)
    {
        if (!IsRecording) return;

        MacroStep? step = null;
        switch (e.Kind)
        {
            case InputKind.KeyDown:
                if (!_down.Add(e.Vk)) return; // auto-repeat
                step = new KeyStep { Key = KeyNames.GetName(e.Vk), Action = KeyAction.Down };
                break;

            case InputKind.KeyUp:
                if (!_down.Remove(e.Vk)) return; // key was already held when recording started
                step = new KeyStep { Key = KeyNames.GetName(e.Vk), Action = KeyAction.Up };
                break;

            case InputKind.MouseDown:
            case InputKind.MouseUp:
            {
                var button = PlaybackEngine.VkToButton(e.Vk);
                if (button is null) return;
                bool down = e.Kind == InputKind.MouseDown;
                if (down) { if (!_down.Add(e.Vk)) return; }
                else if (!_down.Remove(e.Vk)) return;
                step = new MouseClickStep
                {
                    Button = button.Value,
                    Action = down ? ButtonAction.Down : ButtonAction.Up,
                    X = e.X - _originX,
                    Y = e.Y - _originY,
                    Mode = _settings.CoordinateMode,
                };
                break;
            }

            case InputKind.MouseMove:
                if (_settings.IgnoreMouseMovement) return;
                if (_lastMoveTime != long.MinValue && e.Time - _lastMoveTime < _settings.MinMoveIntervalMs) return;
                _lastMoveTime = e.Time;
                step = new MouseMoveStep { X = e.X - _originX, Y = e.Y - _originY, Mode = _settings.CoordinateMode };
                break;

            case InputKind.Wheel:
            case InputKind.HWheel:
                step = new ScrollStep { Delta = e.Delta, Horizontal = e.Kind == InputKind.HWheel };
                break;
        }

        if (step is null) return;
        long gap = e.Time - _lastEventTime;
        if (_steps.Count > 0 && gap >= _settings.MinWaitMs)
        {
            _steps.Add(new WaitStep { Ms = (int)Math.Min(gap, int.MaxValue) });
            _times.Add(e.Time);
        }
        _steps.Add(step);
        _times.Add(e.Time);
        _lastEventTime = e.Time;
    }

    /// <summary>
    /// Stop and return the steps. Keys still held at the end (typically the modifiers of the stop hotkey)
    /// are trimmed from the tail, so the macro never leaves a key stuck down.
    /// With <paramref name="now"/> (the moment recording was stopped), the time from starting the recording
    /// to the first step becomes a WAIT at the start, and the time from the last step to stopping becomes a
    /// WAIT at the end, so the macro plays with the same timing as it was recorded.
    /// </summary>
    public List<MacroStep> Stop(long? now = null)
    {
        IsRecording = false;
        var result = new List<MacroStep>(_steps);

        // Remove trailing downs of keys that were never released, plus waits between them.
        while (result.Count > 0)
        {
            var last = result[^1];
            if (last is WaitStep) { result.RemoveAt(result.Count - 1); continue; }
            if (last is KeyStep { Action: KeyAction.Down } k && KeyNames.TryGetVk(k.Key, out var vk) && _down.Contains(vk))
            {
                result.RemoveAt(result.Count - 1);
                continue;
            }
            break;
        }
        long firstTime = result.Count > 0 ? _times[0] : _startTime;
        long lastTime = result.Count > 0 ? _times[result.Count - 1] : _startTime;

        // Any other key still down (pressed mid-recording, never released): release it at the end.
        var stillDown = _down.Where(vk => result.Any(s => s is KeyStep { Action: KeyAction.Down } k && k.Key == KeyNames.GetName(vk))).ToList();
        var releases = stillDown.Select(vk => (MacroStep)new KeyStep { Key = KeyNames.GetName(vk), Action = KeyAction.Up }).ToList();
        bool any = result.Count > 0;

        _steps.Clear();
        _times.Clear();
        _down.Clear();

        // Waits at the start and end go in after mouse paths are made, so they stay WAIT steps and never
        // slow down a MOVE.
        var steps = MousePathStep.Collapse(result);
        if (any && now is long end)
        {
            long lead = firstTime - _startTime;
            if (lead >= Math.Max(1, _settings.MinWaitMs)) steps.Insert(0, new WaitStep { Ms = (int)Math.Min(lead, int.MaxValue) });
            long tail = end - lastTime;
            if (tail >= Math.Max(1, _settings.MinWaitMs)) steps.Add(new WaitStep { Ms = (int)Math.Min(tail, int.MaxValue) });
        }
        steps.AddRange(releases);
        return steps;
    }
}
