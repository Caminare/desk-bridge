using System.Runtime.InteropServices;

namespace DeskBridge.Agent.Mac.Native;

/// <summary>The Swift shim, <c>libdeskbridge_mac.dylib</c> (native/DeskBridgeMac.swift).</summary>
internal static unsafe partial class ShimNative
{
    private const string Lib = "deskbridge_mac";

    public const int StatusFrame = 0;
    public const int StatusNoChange = 1;
    public const int StatusLost = 2;

    [LibraryImport(Lib)]
    public static partial int db_capture_supported();

    [LibraryImport(Lib)]
    public static partial nint db_capture_start(uint displayId, int width, int height,
        double srcX, double srcY, double srcW, double srcH, int showCursor, int fps, byte* error, int errorLength);

    [LibraryImport(Lib)]
    public static partial int db_capture_next(nint handle, int timeoutMs, int force, byte** pixels, int* width, int* height, int* stride);

    [LibraryImport(Lib)]
    public static partial void db_capture_stop(nint handle);

    [LibraryImport(Lib)]
    public static partial int db_jpeg_encode(byte* pixels, int width, int height, int stride, double quality, byte** output);

    [LibraryImport(Lib)]
    public static partial void db_free(byte* pointer);

    [LibraryImport(Lib)]
    public static partial int db_power_hold(int held);

    [LibraryImport(Lib)]
    public static partial void db_user_activity();

    [LibraryImport(Lib)]
    public static partial int db_accessibility_trusted(int prompt);

    [LibraryImport(Lib)]
    public static partial int db_screen_capture_access(int request);

    /// <summary>True when the shim loads (it is missing in a build made without native/build.sh).</summary>
    public static bool IsAvailable()
    {
        try
        {
            return db_capture_supported() == 1;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}
