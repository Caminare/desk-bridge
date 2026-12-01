using DeskBridge.Agent.Mac.Native;

namespace DeskBridge.Agent.Mac.Host;

/// <summary>The two privacy permissions the agent needs: Screen Recording (capture) and Accessibility (input).</summary>
public static class MacPermissions
{
    /// <summary>True when the Swift shim (<c>libdeskbridge_mac.dylib</c>) loads; nothing else here works without it.</summary>
    public static bool ShimAvailable() => ShimNative.IsAvailable();

    /// <summary>True when the agent may record the screen. <paramref name="request"/> shows the system prompt once.</summary>
    public static bool ScreenRecording(bool request) => ShimNative.db_screen_capture_access(request ? 1 : 0) == 1;

    /// <summary>True when the agent may post input. <paramref name="prompt"/> opens the system prompt when not.</summary>
    public static bool Accessibility(bool prompt) => ShimNative.db_accessibility_trusted(prompt ? 1 : 0) == 1;
}
