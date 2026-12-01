using System.Globalization;
using DeskBridge.Agent.Core.Input;

namespace DeskBridge.Agent.Mac.Input;

/// <summary>
/// macOS virtual key codes (<c>kVK_*</c> in Carbon's <c>Events.h</c>), which name a key's position, and the maps from
/// what the shared input code produces: DOM <c>KeyboardEvent.code</c> values (key events), the scancode keys
/// <see cref="KeyCodes"/> turns them into, and Windows virtual keys (chords and named keys).
/// </summary>
/// <remarks>
/// The DOM code to kVK pairs follow Chromium's <c>dom_code_data.inc</c> (Mac column). Keys a Mac keyboard doesn't
/// have (PrintScreen, ScrollLock, Pause, F21 to F24, the browser and most media keys, the JIS conversion keys) are
/// left out, so they are dropped rather than sent as some other key. Insert is the Mac's Help key, NumLock its
/// keypad Clear, as on Apple's extended keyboards.
/// </remarks>
public static class MacKeyCodes
{
    public const ushort Return = 0x24;
    public const ushort Tab = 0x30;
    public const ushort Escape = 0x35;
    public const ushort Command = 0x37;
    public const ushort RightCommand = 0x36;
    public const ushort Shift = 0x38;
    public const ushort RightShift = 0x3C;
    public const ushort Option = 0x3A;
    public const ushort RightOption = 0x3D;
    public const ushort Control = 0x3B;
    public const ushort RightControl = 0x3E;
    public const ushort AnsiL = 0x25;
    public const ushort AnsiQ = 0x0C;

    // CGEventFlags: the device-independent mask plus the left/right bit (NX_DEVICE*KEYMASK in IOLLEvent.h).
    public const ulong FlagShift = 0x20000;
    public const ulong FlagControl = 0x40000;
    public const ulong FlagOption = 0x80000;
    public const ulong FlagCommand = 0x100000;

    /// <summary>A..Z in alphabetical order.</summary>
    private static readonly ushort[] Letters =
    [
        0x00, 0x0B, 0x08, 0x02, 0x0E, 0x03, 0x05, 0x04, 0x22, 0x26, 0x28, 0x25, 0x2E,
        0x2D, 0x1F, 0x23, 0x0C, 0x0F, 0x01, 0x11, 0x20, 0x09, 0x0D, 0x07, 0x10, 0x06,
    ];

    /// <summary>0..9.</summary>
    private static readonly ushort[] Digits = [0x1D, 0x12, 0x13, 0x14, 0x15, 0x17, 0x16, 0x1A, 0x1C, 0x19];

    /// <summary>Keypad 0..9.</summary>
    private static readonly ushort[] KeypadDigits = [0x52, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5B, 0x5C];

    /// <summary>F1..F20.</summary>
    private static readonly ushort[] FunctionKeys =
    [
        0x7A, 0x78, 0x63, 0x76, 0x60, 0x61, 0x62, 0x64, 0x65, 0x6D,
        0x67, 0x6F, 0x69, 0x6B, 0x71, 0x6A, 0x40, 0x4F, 0x50, 0x5A,
    ];

    private static readonly Dictionary<string, ushort> DomCodes = BuildDomCodes();
    private static readonly Dictionary<PhysicalKey, ushort> PhysicalKeys = BuildPhysicalKeys();
    private static readonly Dictionary<ushort, ushort> VirtualKeys = BuildVirtualKeys();

    /// <summary>Every DOM code with a Mac key, for tests and diagnostics.</summary>
    public static IReadOnlyDictionary<string, ushort> ByDomCode => DomCodes;

    /// <summary>Every Windows virtual key with a Mac key, for tests and diagnostics.</summary>
    public static IReadOnlyDictionary<ushort, ushort> ByVirtualKey => VirtualKeys;

    /// <summary>The Mac key for a key from <see cref="KeyCodes"/> or <see cref="ChordResolver"/>. False when the Mac has none.</summary>
    public static bool TryMap(PhysicalKey key, out ushort macKey) =>
        key.UsesVirtualKey ? VirtualKeys.TryGetValue(key.VirtualKey, out macKey) : PhysicalKeys.TryGetValue(key, out macKey);

    /// <summary>The <c>CGEventFlags</c> a held modifier key sets; 0 for any other key.</summary>
    public static ulong ModifierFlags(ushort macKey) => macKey switch
    {
        Shift => FlagShift | 0x02,
        RightShift => FlagShift | 0x04,
        Control => FlagControl | 0x01,
        RightControl => FlagControl | 0x2000,
        Option => FlagOption | 0x20,
        RightOption => FlagOption | 0x40,
        Command => FlagCommand | 0x08,
        RightCommand => FlagCommand | 0x10,
        _ => 0,
    };

    public static bool IsModifier(ushort macKey) => ModifierFlags(macKey) != 0;

    private static Dictionary<string, ushort> BuildDomCodes()
    {
        var map = new Dictionary<string, ushort>(StringComparer.Ordinal);
        for (int i = 0; i < Letters.Length; i++) map.Add("Key" + (char)('A' + i), Letters[i]);
        for (int d = 0; d <= 9; d++)
        {
            string n = d.ToString(CultureInfo.InvariantCulture);
            map.Add("Digit" + n, Digits[d]);
            map.Add("Numpad" + n, KeypadDigits[d]);
        }
        for (int f = 1; f <= FunctionKeys.Length; f++) map.Add("F" + f.ToString(CultureInfo.InvariantCulture), FunctionKeys[f - 1]);

        map.Add("Backquote", 0x32);
        map.Add("Minus", 0x1B);
        map.Add("Equal", 0x18);
        map.Add("BracketLeft", 0x21);
        map.Add("BracketRight", 0x1E);
        map.Add("Backslash", 0x2A);
        map.Add("Semicolon", 0x29);
        map.Add("Quote", 0x27);
        map.Add("Comma", 0x2B);
        map.Add("Period", 0x2F);
        map.Add("Slash", 0x2C);
        map.Add("IntlBackslash", 0x0A); // kVK_ISO_Section
        map.Add("IntlRo", 0x5E);        // kVK_JIS_Underscore
        map.Add("IntlYen", 0x5D);       // kVK_JIS_Yen
        map.Add("Lang1", 0x68);         // kVK_JIS_Kana
        map.Add("Lang2", 0x66);         // kVK_JIS_Eisu

        map.Add("Backspace", 0x33);
        map.Add("Tab", Tab);
        map.Add("Enter", Return);
        map.Add("CapsLock", 0x39);
        map.Add("Space", 0x31);
        map.Add("Escape", Escape);
        map.Add("ShiftLeft", Shift);
        map.Add("ShiftRight", RightShift);
        map.Add("ControlLeft", Control);
        map.Add("ControlRight", RightControl);
        map.Add("AltLeft", Option);
        map.Add("AltRight", RightOption);
        map.Add("MetaLeft", Command);
        map.Add("MetaRight", RightCommand);
        map.Add("OSLeft", Command);
        map.Add("OSRight", RightCommand);
        map.Add("ContextMenu", 0x6E);

        map.Add("Insert", 0x72);        // kVK_Help
        map.Add("Delete", 0x75);        // kVK_ForwardDelete
        map.Add("Home", 0x73);
        map.Add("End", 0x77);
        map.Add("PageUp", 0x74);
        map.Add("PageDown", 0x79);
        map.Add("ArrowLeft", 0x7B);
        map.Add("ArrowRight", 0x7C);
        map.Add("ArrowDown", 0x7D);
        map.Add("ArrowUp", 0x7E);

        map.Add("NumLock", 0x47);       // kVK_ANSI_KeypadClear
        map.Add("NumpadAdd", 0x45);
        map.Add("NumpadSubtract", 0x4E);
        map.Add("NumpadMultiply", 0x43);
        map.Add("NumpadDivide", 0x4B);
        map.Add("NumpadDecimal", 0x41);
        map.Add("NumpadComma", 0x5F);   // kVK_JIS_KeypadComma
        map.Add("NumpadEqual", 0x51);
        map.Add("NumpadEnter", 0x4C);

        map.Add("AudioVolumeMute", 0x4A);
        map.Add("AudioVolumeDown", 0x49);
        map.Add("AudioVolumeUp", 0x48);
        return map;
    }

    // Key events arrive as KeyCodes' scancode keys; take each DOM code's scancode key to its Mac key.
    private static Dictionary<PhysicalKey, ushort> BuildPhysicalKeys()
    {
        var map = new Dictionary<PhysicalKey, ushort>();
        foreach ((string code, PhysicalKey key) in KeyCodes.All)
        {
            if (!key.UsesVirtualKey && DomCodes.TryGetValue(code, out ushort macKey)) map.TryAdd(key, macKey);
        }
        return map;
    }

    private static Dictionary<ushort, ushort> BuildVirtualKeys()
    {
        var map = new Dictionary<ushort, ushort>
        {
            [NamedKeys.VkBack] = 0x33,
            [NamedKeys.VkTab] = Tab,
            [NamedKeys.VkReturn] = Return,
            [0x14] = 0x39,              // VK_CAPITAL
            [NamedKeys.VkEscape] = Escape,
            [NamedKeys.VkSpace] = 0x31,
            [0x21] = 0x74,              // VK_PRIOR
            [0x22] = 0x79,              // VK_NEXT
            [0x23] = 0x77,              // VK_END
            [0x24] = 0x73,              // VK_HOME
            [0x25] = 0x7B,              // VK_LEFT
            [0x26] = 0x7E,              // VK_UP
            [0x27] = 0x7C,              // VK_RIGHT
            [0x28] = 0x7D,              // VK_DOWN
            [0x2D] = 0x72,              // VK_INSERT -> Help
            [0x2E] = 0x75,              // VK_DELETE -> forward delete
            [NamedKeys.VkLWin] = Command,
            [0x5C] = RightCommand,      // VK_RWIN
            [0x5D] = 0x6E,              // VK_APPS
            [0x6A] = 0x43,              // VK_MULTIPLY
            [0x6B] = 0x45,              // VK_ADD
            [0x6D] = 0x4E,              // VK_SUBTRACT
            [0x6E] = 0x41,              // VK_DECIMAL
            [0x6F] = 0x4B,              // VK_DIVIDE
            [0x90] = 0x47,              // VK_NUMLOCK -> keypad Clear
            [0x10] = Shift,             // VK_SHIFT
            [0x11] = Control,           // VK_CONTROL
            [0x12] = Option,            // VK_MENU
            [NamedKeys.VkLShift] = Shift,
            [0xA1] = RightShift,
            [NamedKeys.VkLControl] = Control,
            [0xA3] = RightControl,
            [NamedKeys.VkLMenu] = Option,
            [0xA5] = RightOption,
            [0xAD] = 0x4A,              // VK_VOLUME_MUTE
            [0xAE] = 0x49,              // VK_VOLUME_DOWN
            [0xAF] = 0x48,              // VK_VOLUME_UP
            [0xBA] = 0x29,              // ;
            [0xBB] = 0x18,              // =
            [0xBC] = 0x2B,              // ,
            [0xBD] = 0x1B,              // -
            [0xBE] = 0x2F,              // .
            [0xBF] = 0x2C,              // /
            [0xC0] = 0x32,              // `
            [0xDB] = 0x21,              // [
            [0xDC] = 0x2A,              // \
            [0xDD] = 0x1E,              // ]
            [0xDE] = 0x27,              // '
        };
        for (int i = 0; i < Letters.Length; i++) map[(ushort)('A' + i)] = Letters[i];
        for (int d = 0; d <= 9; d++)
        {
            map[(ushort)('0' + d)] = Digits[d];
            map[(ushort)(0x60 + d)] = KeypadDigits[d];
        }
        for (int f = 1; f <= FunctionKeys.Length; f++) map[(ushort)(0x6F + f)] = FunctionKeys[f - 1];
        return map;
    }
}
