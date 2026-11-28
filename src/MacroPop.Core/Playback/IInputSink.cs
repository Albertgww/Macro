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
    /// <summary>Size of the main screen in pixels, used to stretch macros made on another size. (0, 0) = unknown.</summary>
    (int W, int H) GetScreenSize() => (0, 0);
    /// <summary>Physical key/button state (works for keys MacroPop itself swallows).</summary>
    bool IsKeyDown(int vk);
    /// <summary>Screen pixel as 0xRRGGBB.</summary>
    int GetPixel(int x, int y);

    /// <summary>A screen area as w × h colors (0xRRGGBB, row by row), or null if it can't be read.</summary>
    int[]? Capture(int x, int y, int w, int h)
    {
        if (w <= 0 || h <= 0) return null;
        var px = new int[w * h];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
                px[j * w + i] = GetPixel(x + i, y + j);
        return px;
    }

    /// <summary>Release every key/button this sink pressed and has not released.</summary>
    void ReleaseAll();
}
