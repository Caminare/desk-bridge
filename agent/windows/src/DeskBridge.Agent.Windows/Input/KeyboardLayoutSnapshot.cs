using System.Runtime.InteropServices;
using DeskBridge.Agent.Core.Input;
using Windows.Win32;

namespace DeskBridge.Agent.Windows.Input;

/// <summary>
/// The keyboard layout of the foreground window's thread, read once per chord: that is the layout the user types
/// with, which can differ from the agent's own thread's layout.
/// </summary>
/// <remarks>
/// The three layout functions are declared here with the layout handle as a plain <c>nint</c> rather than through
/// CsWin32: the handle returned by <c>GetKeyboardLayout</c> is borrowed, and a generated SafeHandle wrapper for
/// <c>HKL</c> would unload the user's layout when released.
/// </remarks>
internal sealed partial class KeyboardLayoutSnapshot : IKeyboardLayout
{
    private const uint MapvkVkToVscEx = 4;

    private readonly nint _layout;

    private KeyboardLayoutSnapshot(nint layout) => _layout = layout;

    public static KeyboardLayoutSnapshot ForForegroundWindow() =>
        // No foreground window (thread id 0) gives the calling thread's layout, the best remaining guess.
        new(GetKeyboardLayout(ForegroundThreadId()));

    public bool TryMapCharacter(char c, out ushort virtualKey, out Modifiers required) =>
        InputMath.TryDecodeVkKeyScan(VkKeyScanEx(c, _layout), out virtualKey, out required);

    /// <summary><c>MapVirtualKeyEx(MAPVK_VK_TO_VSC_EX)</c>: the scancode, with 0xE0 or 0xE1 in the high byte for prefixed keys.</summary>
    public uint MapToScan(ushort virtualKey) => MapVirtualKeyEx(virtualKey, MapvkVkToVscEx, _layout);

    private static unsafe uint ForegroundThreadId() =>
        PInvoke.GetWindowThreadProcessId(PInvoke.GetForegroundWindow(), null);

    [LibraryImport("user32.dll")]
    private static partial nint GetKeyboardLayout(uint idThread);

    [LibraryImport("user32.dll", EntryPoint = "VkKeyScanExW")]
    private static partial short VkKeyScanEx(ushort ch, nint dwhkl);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    private static partial uint MapVirtualKeyEx(uint uCode, uint uMapType, nint dwhkl);
}
