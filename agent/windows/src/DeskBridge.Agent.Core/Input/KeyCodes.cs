namespace DeskBridge.Agent.Core.Input;

/// <summary>
/// A key as the injector sends it. Normally a PS/2 set-1 scancode, with <see cref="Extended"/> for keys whose
/// scancode carries the E0 prefix; it is injected with <c>KEYEVENTF_SCANCODE</c>, so the host's layout picks the
/// virtual key and the character. When <see cref="VirtualKey"/> is set, the key is injected by virtual key
/// instead (<see cref="ScanCode"/>, if set, is passed along for apps that read it): used for Pause, which has no
/// single scancode, for chords, and for the menu-mask key.
/// </summary>
public readonly record struct PhysicalKey(ushort ScanCode, bool Extended, ushort VirtualKey = 0)
{
    public bool UsesVirtualKey => VirtualKey != 0;

    /// <summary>A key injected by virtual key; the injector fills in its scancode from the host's layout.</summary>
    public static PhysicalKey FromVirtualKey(ushort virtualKey) => new(0, false, virtualKey);

    public override string ToString() =>
        UsesVirtualKey ? $"VK 0x{VirtualKey:X2}" : (Extended ? $"E0 {ScanCode:X2}" : $"{ScanCode:X2}");
}

/// <summary>One keyboard event to inject: a key going down or up.</summary>
public readonly record struct KeyStroke(PhysicalKey Key, bool IsDown)
{
    public static KeyStroke Down(PhysicalKey key) => new(key, true);

    public static KeyStroke Up(PhysicalKey key) => new(key, false);
}

/// <summary>
/// DOM <c>KeyboardEvent.code</c> to scancode, per the W3C UI Events KeyboardEvent code values (Windows column,
/// USB HID usage to PS/2 set 1). Codes are case-sensitive, as in the browser.
/// </summary>
/// <remarks>
/// Keys that cannot be a plain scancode under <c>SendInput</c>:
/// <list type="bullet">
/// <item><c>Pause</c> sends E1 1D 45 on real hardware; injecting scancode 45 gives NumLock, so Pause is injected
/// as <c>VK_PAUSE</c> (with scancode 45 passed along, which is what Windows reports for a real Pause).</item>
/// <item><c>PrintScreen</c> is E0 37, which Windows maps to <c>VK_SNAPSHOT</c>; a real keyboard's fake-shift
/// prefix (E0 2A) is not needed.</item>
/// </list>
/// Power, Sleep and WakeUp are left out on purpose: a stray one would put the PC to sleep with no way back
/// from the controller. Lang3 to Lang5 are left out because Lang5 shares 0x76 with F24.
/// </remarks>
public static class KeyCodes
{
    private const ushort VkPause = 0x13;

    public static readonly PhysicalKey ShiftLeft = new(0x2A, false);
    public static readonly PhysicalKey ShiftRight = new(0x36, false);
    public static readonly PhysicalKey ControlLeft = new(0x1D, false);
    public static readonly PhysicalKey ControlRight = new(0x1D, true);
    public static readonly PhysicalKey AltLeft = new(0x38, false);
    public static readonly PhysicalKey AltRight = new(0x38, true);
    public static readonly PhysicalKey MetaLeft = new(0x5B, true);
    public static readonly PhysicalKey MetaRight = new(0x5C, true);
    public static readonly PhysicalKey KeyL = new(0x26, false);
    public static readonly PhysicalKey Escape = new(0x01, false);

    private static readonly Dictionary<string, PhysicalKey> Map = Build();

    /// <summary>Every known code and its key, for tests and diagnostics.</summary>
    public static IReadOnlyDictionary<string, PhysicalKey> All => Map;

    public static bool TryGet(string code, out PhysicalKey key)
    {
        if (code is null)
        {
            key = default;
            return false;
        }
        return Map.TryGetValue(code, out key);
    }

    public static bool IsShift(PhysicalKey key) => key == ShiftLeft || key == ShiftRight;

    public static bool IsControl(PhysicalKey key) => key == ControlLeft || key == ControlRight;

    public static bool IsAlt(PhysicalKey key) => key == AltLeft || key == AltRight;

    public static bool IsMeta(PhysicalKey key) => key == MetaLeft || key == MetaRight;

    public static bool IsModifier(PhysicalKey key) => IsShift(key) || IsControl(key) || IsAlt(key) || IsMeta(key);

    private static Dictionary<string, PhysicalKey> Build()
    {
        var map = new Dictionary<string, PhysicalKey>(StringComparer.Ordinal);

        void Add(string code, ushort scan, bool extended = false) => map.Add(code, new PhysicalKey(scan, extended));

        // Writing system keys. Letters follow the QWERTY positions; the host's layout decides the letter.
        ReadOnlySpan<ushort> letters =
        [
            0x1E, 0x30, 0x2E, 0x20, 0x12, 0x21, 0x22, 0x23, 0x17, 0x24, 0x25, 0x26, 0x32, // A..M
            0x31, 0x18, 0x19, 0x10, 0x13, 0x1F, 0x14, 0x16, 0x2F, 0x11, 0x2D, 0x15, 0x2C, // N..Z
        ];
        for (int i = 0; i < letters.Length; i++)
        {
            Add("Key" + (char)('A' + i), letters[i]);
        }
        Add("Digit0", 0x0B);
        for (int d = 1; d <= 9; d++)
        {
            Add("Digit" + d.ToString(System.Globalization.CultureInfo.InvariantCulture), (ushort)(0x01 + d));
        }
        Add("Backquote", 0x29);
        Add("Minus", 0x0C);
        Add("Equal", 0x0D);
        Add("BracketLeft", 0x1A);
        Add("BracketRight", 0x1B);
        Add("Backslash", 0x2B);
        Add("Semicolon", 0x27);
        Add("Quote", 0x28);
        Add("Comma", 0x33);
        Add("Period", 0x34);
        Add("Slash", 0x35);
        Add("IntlBackslash", 0x56); // ISO key left of Z (ABNT2 '\' '|').
        Add("IntlRo", 0x73);        // ABNT2 '/' '?' and JIS Ro, right of Slash.
        Add("IntlYen", 0x7D);

        // Functional keys.
        Add("Backspace", 0x0E);
        Add("Tab", 0x0F);
        Add("Enter", 0x1C);
        Add("CapsLock", 0x3A);
        Add("Space", 0x39);
        Add("ShiftLeft", ShiftLeft.ScanCode);
        Add("ShiftRight", ShiftRight.ScanCode);
        Add("ControlLeft", ControlLeft.ScanCode);
        Add("ControlRight", ControlRight.ScanCode, extended: true);
        Add("AltLeft", AltLeft.ScanCode);
        Add("AltRight", AltRight.ScanCode, extended: true); // AltGr on layouts that have it.
        Add("MetaLeft", MetaLeft.ScanCode, extended: true);
        Add("MetaRight", MetaRight.ScanCode, extended: true);
        Add("OSLeft", MetaLeft.ScanCode, extended: true);   // Older Firefox name for MetaLeft.
        Add("OSRight", MetaRight.ScanCode, extended: true);
        Add("ContextMenu", 0x5D, extended: true);
        Add("KanaMode", 0x70);
        Add("Lang2", 0x71);
        Add("Lang1", 0x72);
        Add("Convert", 0x79);
        Add("NonConvert", 0x7B);

        // Control pad and arrows.
        Add("Insert", 0x52, extended: true);
        Add("Delete", 0x53, extended: true);
        Add("Home", 0x47, extended: true);
        Add("End", 0x4F, extended: true);
        Add("PageUp", 0x49, extended: true);
        Add("PageDown", 0x51, extended: true);
        Add("ArrowUp", 0x48, extended: true);
        Add("ArrowLeft", 0x4B, extended: true);
        Add("ArrowDown", 0x50, extended: true);
        Add("ArrowRight", 0x4D, extended: true);

        // Numpad. With NumLock off on the PC, the digits act as navigation keys, as on a real keyboard.
        Add("NumLock", 0x45);
        Add("Numpad0", 0x52);
        Add("Numpad1", 0x4F);
        Add("Numpad2", 0x50);
        Add("Numpad3", 0x51);
        Add("Numpad4", 0x4B);
        Add("Numpad5", 0x4C);
        Add("Numpad6", 0x4D);
        Add("Numpad7", 0x47);
        Add("Numpad8", 0x48);
        Add("Numpad9", 0x49);
        Add("NumpadAdd", 0x4E);
        Add("NumpadSubtract", 0x4A);
        Add("NumpadMultiply", 0x37);
        Add("NumpadDivide", 0x35, extended: true);
        Add("NumpadDecimal", 0x53);
        Add("NumpadComma", 0x7E); // ABNT2 numpad '.' (the other numpad key is NumpadDecimal ',').
        Add("NumpadEqual", 0x59);
        Add("NumpadEnter", 0x1C, extended: true);

        // Function row.
        Add("Escape", Escape.ScanCode);
        for (int f = 1; f <= 10; f++)
        {
            Add("F" + f.ToString(System.Globalization.CultureInfo.InvariantCulture), (ushort)(0x3A + f));
        }
        Add("F11", 0x57);
        Add("F12", 0x58);
        for (int f = 13; f <= 23; f++)
        {
            Add("F" + f.ToString(System.Globalization.CultureInfo.InvariantCulture), (ushort)(0x64 + f - 13));
        }
        Add("F24", 0x76);
        Add("PrintScreen", 0x37, extended: true);
        Add("ScrollLock", 0x46);
        map.Add("Pause", new PhysicalKey(0x45, false, VkPause));

        // Media and browser keys.
        Add("AudioVolumeMute", 0x20, extended: true);
        Add("AudioVolumeDown", 0x2E, extended: true);
        Add("AudioVolumeUp", 0x30, extended: true);
        Add("MediaTrackNext", 0x19, extended: true);
        Add("MediaTrackPrevious", 0x10, extended: true);
        Add("MediaStop", 0x24, extended: true);
        Add("MediaPlayPause", 0x22, extended: true);
        Add("MediaSelect", 0x6D, extended: true);
        Add("LaunchMail", 0x6C, extended: true);
        Add("LaunchApp1", 0x6B, extended: true);
        Add("LaunchApp2", 0x21, extended: true);
        Add("BrowserSearch", 0x65, extended: true);
        Add("BrowserHome", 0x32, extended: true);
        Add("BrowserBack", 0x6A, extended: true);
        Add("BrowserForward", 0x69, extended: true);
        Add("BrowserStop", 0x68, extended: true);
        Add("BrowserRefresh", 0x67, extended: true);
        Add("BrowserFavorites", 0x66, extended: true);

        return map;
    }
}
