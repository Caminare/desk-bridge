using DeskBridge.Agent.Core.Streaming;
using DeskBridge.Agent.Mac.Displays;

namespace DeskBridge.Agent.Mac.Capture;

/// <summary>A ScreenCaptureKit stream setup: output size, the part of the display in points (or all of it) and the pointer.</summary>
internal readonly record struct CaptureConfig(int Width, int Height, double SrcX, double SrcY, double SrcW, double SrcH, bool ShowCursor)
{
    public bool HasSource => SrcW > 0 && SrcH > 0;
}

internal static class CaptureGeometry
{
    /// <summary>
    /// The stream setup for a capture request. <paramref name="sourceRect"/> is in display pixels (what the engine
    /// works in) and becomes points, which is what ScreenCaptureKit's source rectangle takes. A rectangle that covers
    /// the whole display captures the display without one.
    /// </summary>
    public static CaptureConfig For(MacDisplay display, int width, int height, PixelRect? sourceRect, bool showCursor)
    {
        if (sourceRect is not { } r || r.Width <= 0 || r.Height <= 0
            || (r.X <= 0 && r.Y <= 0 && r.Width >= display.PixelWidth && r.Height >= display.PixelHeight))
        {
            return new CaptureConfig(width, height, 0, 0, 0, 0, showCursor);
        }
        int x = Math.Clamp(r.X, 0, display.PixelWidth - 1);
        int y = Math.Clamp(r.Y, 0, display.PixelHeight - 1);
        int w = Math.Clamp(r.Width, 1, display.PixelWidth - x);
        int h = Math.Clamp(r.Height, 1, display.PixelHeight - y);
        return new CaptureConfig(width, height, x / display.ScaleX, y / display.ScaleY, w / display.ScaleX, h / display.ScaleY, showCursor);
    }

    /// <summary>
    /// Copies a frame into a tightly packed <paramref name="width"/> x <paramref name="height"/> BGRA buffer. A frame
    /// of another size (seen while a new setup takes effect) is cropped or padded with black, so the engine always
    /// gets the size it asked for.
    /// </summary>
    public static void CopyFrame(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int sourceStride,
        Span<byte> destination, int width, int height)
    {
        int rowBytes = width * 4;
        int copyBytes = Math.Min(sourceWidth, width) * 4;
        int rows = Math.Min(sourceHeight, height);
        for (int y = 0; y < height; y++)
        {
            Span<byte> row = destination.Slice(y * rowBytes, rowBytes);
            if (y < rows)
            {
                source.Slice(y * sourceStride, copyBytes).CopyTo(row);
                if (copyBytes < rowBytes) row[copyBytes..].Clear();
            }
            else
            {
                row.Clear();
            }
        }
    }
}
