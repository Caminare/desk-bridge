using DeskBridge.Agent.Core.Displays;
using DeskBridge.Agent.Mac.Native;

namespace DeskBridge.Agent.Mac.Displays;

/// <summary>Lists the active displays through Core Graphics.</summary>
public static unsafe class MacDisplays
{
    private const int MaxDisplays = 16;

    public static IReadOnlyList<MacDisplay> List()
    {
        uint* ids = stackalloc uint[MaxDisplays];
        uint count = 0;
        if (CoreGraphicsNative.CGGetActiveDisplayList(MaxDisplays, ids, &count) != 0 || count == 0)
        {
            return [Describe(CoreGraphicsNative.CGMainDisplayID())];
        }
        var list = new List<MacDisplay>((int)count);
        for (int i = 0; i < count; i++) list.Add(Describe(ids[i]));
        return list;
    }

    /// <summary>The list in the shared shape; never empty.</summary>
    public static IReadOnlyList<DisplayInfo> ListInfos() => List().Select(d => d.ToDisplayInfo()).ToList();

    /// <summary>The display with this id, read fresh (its mode may have changed), or null when it is gone.</summary>
    public static MacDisplay? Find(uint id) => List().FirstOrDefault(d => d.Id == id);

    public static MacDisplay Describe(uint id)
    {
        CGRect bounds = CoreGraphicsNative.CGDisplayBounds(id);
        int pw = (int)Math.Round(bounds.Size.Width);
        int ph = (int)Math.Round(bounds.Size.Height);
        nint mode = CoreGraphicsNative.CGDisplayCopyDisplayMode(id);
        if (mode != 0)
        {
            try
            {
                pw = (int)CoreGraphicsNative.CGDisplayModeGetPixelWidth(mode);
                ph = (int)CoreGraphicsNative.CGDisplayModeGetPixelHeight(mode);
            }
            finally
            {
                CoreGraphicsNative.CGDisplayModeRelease(mode);
            }
        }
        return new MacDisplay(id, bounds.Origin.X, bounds.Origin.Y, bounds.Size.Width, bounds.Size.Height,
            Math.Max(1, pw), Math.Max(1, ph), id == CoreGraphicsNative.CGMainDisplayID());
    }
}
