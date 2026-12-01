using DeskBridge.Agent.Core.Displays;

namespace DeskBridge.Agent.Mac.Displays;

/// <summary>
/// One display as macOS sees it. Bounds are in points on the global desktop (origin top-left of the main display,
/// y down), which is what input events use; the pixel size is the display mode's, which is what capture uses.
/// </summary>
public sealed record MacDisplay(uint Id, double X, double Y, double PointWidth, double PointHeight, int PixelWidth, int PixelHeight, bool Main)
{
    /// <summary>Pixels per point horizontally (2 on a Retina display at its default resolution).</summary>
    public double ScaleX => PointWidth > 0 ? PixelWidth / PointWidth : 1;

    /// <summary>Pixels per point vertically.</summary>
    public double ScaleY => PointHeight > 0 ? PixelHeight / PointHeight : 1;

    /// <summary>
    /// As the shared display selection wants it: the handle is the display id, the size is in pixels (what the
    /// controllers see and what streams are sized from), the position is the global origin in points, so displays
    /// keep their left-to-right, top-to-bottom order, and the name carries the id, which identifies the display when
    /// the list is read again.
    /// </summary>
    public DisplayInfo ToDisplayInfo() =>
        new((nint)Id, $"Display {Id}", (int)Math.Round(X), (int)Math.Round(Y), PixelWidth, PixelHeight, Main);
}
