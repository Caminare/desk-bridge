using System.Runtime.InteropServices;

namespace DeskBridge.Agent.Mac.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct CGPoint(double x, double y)
{
    public double X = x;
    public double Y = y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGSize
{
    public double Width;
    public double Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGRect
{
    public CGPoint Origin;
    public CGSize Size;
}

/// <summary>
/// Core Graphics display and event calls. Values are copied from the macOS SDK headers
/// (<c>CGEventTypes.h</c>, <c>CGRemoteOperation.h</c>, <c>CGEventSource.h</c>).
/// </summary>
internal static unsafe partial class CoreGraphicsNative
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    // CGEventType
    public const uint LeftMouseDown = 1;
    public const uint LeftMouseUp = 2;
    public const uint RightMouseDown = 3;
    public const uint RightMouseUp = 4;
    public const uint MouseMoved = 5;
    public const uint LeftMouseDragged = 6;
    public const uint RightMouseDragged = 7;
    public const uint KeyDown = 10;
    public const uint KeyUp = 11;
    public const uint FlagsChanged = 12;
    public const uint OtherMouseDown = 25;
    public const uint OtherMouseUp = 26;
    public const uint OtherMouseDragged = 27;

    // CGMouseButton
    public const uint ButtonLeft = 0;
    public const uint ButtonRight = 1;
    public const uint ButtonCenter = 2;

    // CGEventField
    public const int MouseEventClickState = 1;

    // CGScrollEventUnit
    public const uint ScrollUnitLine = 1;

    // CGEventTapLocation / CGEventSourceStateID
    public const uint HidEventTap = 0;
    public const int SourceStateHidSystem = 1;

    [LibraryImport(CoreGraphics)]
    public static partial int CGGetActiveDisplayList(uint maxDisplays, uint* displays, uint* count);

    [LibraryImport(CoreGraphics)]
    public static partial uint CGMainDisplayID();

    [LibraryImport(CoreGraphics)]
    public static partial CGRect CGDisplayBounds(uint display);

    [LibraryImport(CoreGraphics)]
    public static partial nint CGDisplayCopyDisplayMode(uint display);

    [LibraryImport(CoreGraphics)]
    public static partial nuint CGDisplayModeGetPixelWidth(nint mode);

    [LibraryImport(CoreGraphics)]
    public static partial nuint CGDisplayModeGetPixelHeight(nint mode);

    [LibraryImport(CoreGraphics)]
    public static partial void CGDisplayModeRelease(nint mode);

    [LibraryImport(CoreGraphics)]
    public static partial nint CGEventSourceCreate(int stateId);

    [LibraryImport(CoreGraphics)]
    public static partial nint CGEventCreate(nint source);

    [LibraryImport(CoreGraphics)]
    public static partial CGPoint CGEventGetLocation(nint ev);

    [LibraryImport(CoreGraphics)]
    public static partial nint CGEventCreateMouseEvent(nint source, uint type, CGPoint position, uint button);

    [LibraryImport(CoreGraphics)]
    public static partial nint CGEventCreateKeyboardEvent(nint source, ushort virtualKey, [MarshalAs(UnmanagedType.U1)] bool keyDown);

    [LibraryImport(CoreGraphics)]
    public static partial nint CGEventCreateScrollWheelEvent2(nint source, uint units, uint wheelCount, int wheel1, int wheel2, int wheel3);

    [LibraryImport(CoreGraphics)]
    public static partial void CGEventKeyboardSetUnicodeString(nint ev, nuint length, char* text);

    [LibraryImport(CoreGraphics)]
    public static partial void CGEventSetFlags(nint ev, ulong flags);

    [LibraryImport(CoreGraphics)]
    public static partial void CGEventSetType(nint ev, uint type);

    [LibraryImport(CoreGraphics)]
    public static partial void CGEventSetIntegerValueField(nint ev, int field, long value);

    [LibraryImport(CoreGraphics)]
    public static partial void CGEventPost(uint tap, nint ev);

    [LibraryImport(CoreFoundation)]
    public static partial void CFRelease(nint obj);
}
