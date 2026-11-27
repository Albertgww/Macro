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
    private readonly HashSet<int> _down = new();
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
        _down.Clear();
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
            _steps.Add(new WaitStep { Ms = (int)Math.Min(gap, int.MaxValue) });
        _steps.Add(step);
        _lastEventTime = e.Time;
    }

    /// <summary>
    /// Stop and return the steps. Keys still held at the end (typically the modifiers of the stop hotkey)
    /// are trimmed from the tail, so the macro never leaves a key stuck down.
    /// </summary>
    public List<MacroStep> Stop()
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

        // Any other key still down (pressed mid-recording, never released): release it at the end.
        var stillDown = _down.Where(vk => result.Any(s => s is KeyStep { Action: KeyAction.Down } k && k.Key == KeyNames.GetName(vk))).ToList();
        foreach (var vk in stillDown)
            result.Add(new KeyStep { Key = KeyNames.GetName(vk), Action = KeyAction.Up });

        _steps.Clear();
        _down.Clear();
        return MousePathStep.Collapse(result);
    }
}
