using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace MacroPop.Overlay;

/// <summary>
/// Relative mouse movement from the documented Raw Input API (WM_INPUT), received even when another app is in front
/// (RIDEV_INPUTSINK). Games that lock the cursor keep the real cursor still, but raw input still reports how far the
/// mouse moved, so the pop-up can move its own pointer. Read-only: it does not block or change any input, and it is
/// only registered while the pop-up is open. Must be used from the UI thread.
/// </summary>
internal sealed class RawMouse
{
    private const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003, RIM_TYPEMOUSE = 0;
    private const uint RIDEV_REMOVE = 0x1, RIDEV_INPUTSINK = 0x100;
    private const ushort MOUSE_MOVE_ABSOLUTE = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public nint Target; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER { public uint Type, Size; public nint Device, WParam; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(nint hRawInput, uint command, nint data, ref uint size, uint headerSize);

    private readonly HwndSource _source;
    private bool _registered;
    private nint _buffer;
    private uint _bufferSize;

    public RawMouse(HwndSource source)
    {
        _source = source;
        _source.AddHook(WndProc);
    }

    /// <summary>Relative movement in mouse counts (no pointer acceleration).</summary>
    public event Action<int, int>? Moved;

    public void Start()
    {
        if (_registered) return;
        _registered = Register(RIDEV_INPUTSINK, _source.Handle);
    }

    public void Stop()
    {
        if (!_registered) return;
        Register(RIDEV_REMOVE, 0);
        _registered = false;
    }

    private static bool Register(uint flags, nint target) =>
        RegisterRawInputDevices(new[] { new RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x02, Flags = flags, Target = target } },
            1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != WM_INPUT || !_registered) return 0;
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        uint size = 0;
        GetRawInputData(lParam, RID_INPUT, 0, ref size, headerSize);
        if (size == 0) return 0;
        if (size > _bufferSize)
        {
            if (_buffer != 0) Marshal.FreeHGlobal(_buffer);
            _buffer = Marshal.AllocHGlobal((int)size);
            _bufferSize = size;
        }
        if (GetRawInputData(lParam, RID_INPUT, _buffer, ref size, headerSize) != size) return 0;

        var header = Marshal.PtrToStructure<RAWINPUTHEADER>(_buffer);
        if (header.Type != RIM_TYPEMOUSE) return 0;
        // RAWMOUSE: usFlags (2) + pad (2), buttons (4), ulRawButtons (4), lLastX (4), lLastY (4)
        var mouse = _buffer + (int)headerSize;
        ushort flags = (ushort)Marshal.ReadInt16(mouse, 0);
        if ((flags & MOUSE_MOVE_ABSOLUTE) != 0) return 0; // tablets / remote desktop: the real cursor moves anyway
        int dx = Marshal.ReadInt32(mouse, 12), dy = Marshal.ReadInt32(mouse, 16);
        if (dx != 0 || dy != 0) Moved?.Invoke(dx, dy);
        return 0;
    }
}
