namespace DeskBridge.Agent.Core.Input;

/// <summary>
/// Named chord keys (W3C UI Events <c>KeyboardEvent.key</c> values) to Windows virtual keys. Names are
/// case-insensitive and a few legacy aliases are accepted (Esc, Del, PgUp, Up, Return, Apps, ...), because typed
/// combos come from users. Single characters are not here: <see cref="ChordResolver"/> resolves them on the
/// host's layout.
/// </summary>
public static class NamedKeys
{
    public const ushort VkBack = 0x08;
    public const ushort VkTab = 0x09;
    public const ushort VkReturn = 0x0D;
    public const ushort VkPause = 0x13;
    public const ushort VkEscape = 0x1B;
    public const ushort VkSpace = 0x20;
    public const ushort VkLWin = 0x5B;
    public const ushort VkLShift = 0xA0;
    public const ushort VkLControl = 0xA2;
    public const ushort VkLMenu = 0xA4;

    private static readonly Dictionary<string, ushort> Map = Build();

    /// <summary>Every known name and its virtual key, for tests and diagnostics.</summary>
    public static IReadOnlyDictionary<string, ushort> All => Map;

    public static bool TryGetVirtualKey(string name, out ushort virtualKey)
    {
        if (name is null)
        {
            virtualKey = 0;
            return false;
        }
        return Map.TryGetValue(name, out virtualKey);
    }

    private static Dictionary<string, ushort> Build()
    {
        var map = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["Enter"] = VkReturn,
            ["Return"] = VkReturn,
            ["Tab"] = VkTab,
            ["Escape"] = VkEscape,
            ["Esc"] = VkEscape,
            ["Backspace"] = VkBack,
            ["Delete"] = 0x2E,
            ["Del"] = 0x2E,
            ["Insert"] = 0x2D,
            ["Ins"] = 0x2D,
            ["Home"] = 0x24,
            ["End"] = 0x23,
            ["PageUp"] = 0x21,
            ["PgUp"] = 0x21,
            ["PageDown"] = 0x22,
            ["PgDn"] = 0x22,
            ["Space"] = VkSpace,
            ["Spacebar"] = VkSpace,
            ["ArrowUp"] = 0x26,
            ["Up"] = 0x26,
            ["ArrowDown"] = 0x28,
            ["Down"] = 0x28,
            ["ArrowLeft"] = 0x25,
            ["Left"] = 0x25,
            ["ArrowRight"] = 0x27,
            ["Right"] = 0x27,
            ["PrintScreen"] = 0x2C,
            ["PrtSc"] = 0x2C,
            ["Pause"] = VkPause,
            ["CapsLock"] = 0x14,
            ["NumLock"] = 0x90,
            ["ScrollLock"] = 0x91,
            ["ContextMenu"] = 0x5D,
            ["Apps"] = 0x5D,
            ["Menu"] = 0x5D,
            ["AudioVolumeMute"] = 0xAD,
            ["VolumeMute"] = 0xAD,
            ["AudioVolumeDown"] = 0xAE,
            ["VolumeDown"] = 0xAE,
            ["AudioVolumeUp"] = 0xAF,
            ["VolumeUp"] = 0xAF,
            ["MediaTrackNext"] = 0xB0,
            ["MediaNext"] = 0xB0,
            ["MediaTrackPrevious"] = 0xB1,
            ["MediaPrev"] = 0xB1,
            ["MediaStop"] = 0xB2,
            ["MediaPlayPause"] = 0xB3,
            ["BrowserBack"] = 0xA6,
            ["BrowserForward"] = 0xA7,
            ["BrowserRefresh"] = 0xA8,
            ["BrowserHome"] = 0xAC,
            // A modifier can be the chord's key, pressed alone ("Win" opens the Start menu).
            ["Control"] = VkLControl,
            ["Ctrl"] = VkLControl,
            ["Shift"] = VkLShift,
            ["Alt"] = VkLMenu,
            ["Meta"] = VkLWin,
            ["Win"] = VkLWin,
            ["OS"] = VkLWin,
        };
        for (int f = 1; f <= 24; f++)
        {
            map["F" + f.ToString(System.Globalization.CultureInfo.InvariantCulture)] = (ushort)(0x6F + f);
        }
        return map;
    }
}
