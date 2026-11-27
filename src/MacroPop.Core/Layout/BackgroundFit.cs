namespace MacroPop.Core.Layout;

/// <summary>
/// Which part of a background picture shows in a window, like a Stream Deck key image: the picture always fills
/// the window (never stretched, no empty bars), and the user picks the size (zoom) and which part shows (position).
/// </summary>
public static class BackgroundFit
{
    /// <summary>
    /// The part of the picture (in picture pixels) to show in a window with aspect ratio
    /// <paramref name="windowAspect"/> (width / height).
    /// <paramref name="zoom"/> 1 = the largest part that fits, 2 = half as wide and tall (picture looks twice as big).
    /// <paramref name="x"/> / <paramref name="y"/>: 0 = left / top edge, 0.5 = center, 1 = right / bottom edge.
    /// </summary>
    public static (double X, double Y, double Width, double Height) Crop(
        double imageWidth, double imageHeight, double windowAspect, double zoom, double x, double y)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || windowAspect <= 0) return (0, 0, imageWidth, imageHeight);
        double w, h;
        if (imageWidth / imageHeight > windowAspect) { h = imageHeight; w = h * windowAspect; } // wider: crop the sides
        else { w = imageWidth; h = w / windowAspect; }                                          // taller: crop top/bottom
        zoom = Math.Clamp(zoom, 1, 4);
        w /= zoom;
        h /= zoom;
        return ((imageWidth - w) * Math.Clamp(x, 0, 1), (imageHeight - h) * Math.Clamp(y, 0, 1), w, h);
    }
}
