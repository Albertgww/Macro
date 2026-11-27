namespace MacroPop.Core.Input;

public enum InputKind { KeyDown, KeyUp, MouseDown, MouseUp, MouseMove, Wheel, HWheel }

/// <summary>
/// One raw input event captured by the global hooks. Mouse buttons carry their virtual-key code in <see cref="Vk"/>.
/// <see cref="Time"/> is milliseconds on a monotonic clock (Environment.TickCount64).
/// </summary>
public readonly record struct InputEvent(InputKind Kind, int Vk, int X, int Y, int Delta, long Time)
{
    public bool IsDown => Kind is InputKind.KeyDown or InputKind.MouseDown;
    public bool IsUp => Kind is InputKind.KeyUp or InputKind.MouseUp;
    public bool IsButton => IsDown || IsUp;

    public static InputEvent Key(int vk, bool down, long t) => new(down ? InputKind.KeyDown : InputKind.KeyUp, vk, 0, 0, 0, t);
    public static InputEvent Mouse(int vk, bool down, int x, int y, long t) => new(down ? InputKind.MouseDown : InputKind.MouseUp, vk, x, y, 0, t);
    public static InputEvent Move(int x, int y, long t) => new(InputKind.MouseMove, 0, x, y, 0, t);
}
