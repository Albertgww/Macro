using MacroPop.Core.Models;

namespace MacroPop.Core.Playback;

/// <summary>
/// Everything the playback engine needs from the OS. The Windows implementation lives in
/// MacroPop.Input (SendInput); tests use a fake.
/// </summary>
public interface IInputSink
{
    void KeyDown(int vk);
    void KeyUp(int vk);
    void TypeText(string text);
    void MouseDown(MouseButton button);
    void MouseUp(MouseButton button);
    /// <summary>Move the cursor to absolute screen pixels.</summary>
    void MoveTo(int x, int y);
    void Scroll(int delta, bool horizontal);

    (int X, int Y) GetCursorPosition();
    /// <summary>Top-left of the foreground window, or null if unknown.</summary>
    (int X, int Y)? GetForegroundWindowOrigin();
    /// <summary>Physical key/button state (works for keys MacroPop itself swallows).</summary>
    bool IsKeyDown(int vk);
    /// <summary>Screen pixel as 0xRRGGBB.</summary>
    int GetPixel(int x, int y);

    /// <summary>Release every key/button this sink pressed and has not released.</summary>
    void ReleaseAll();
}
