using DeskBridge.Agent.Core.Input;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Input;

public class KeyCodesTests
{
    [Theory]
    // Letters and digits (QWERTY positions).
    [InlineData("KeyA", 0x1E)]
    [InlineData("KeyQ", 0x10)]
    [InlineData("KeyL", 0x26)]
    [InlineData("KeyM", 0x32)]
    [InlineData("KeyZ", 0x2C)]
    [InlineData("Digit1", 0x02)]
    [InlineData("Digit9", 0x0A)]
    [InlineData("Digit0", 0x0B)]
    // Punctuation, including the keys the old US-only table could not reach.
    [InlineData("Quote", 0x28)]
    [InlineData("Backquote", 0x29)]
    [InlineData("Backslash", 0x2B)]
    [InlineData("Semicolon", 0x27)]
    [InlineData("BracketLeft", 0x1A)]
    [InlineData("BracketRight", 0x1B)]
    [InlineData("Minus", 0x0C)]
    [InlineData("Equal", 0x0D)]
    [InlineData("Comma", 0x33)]
    [InlineData("Period", 0x34)]
    [InlineData("Slash", 0x35)]
    // ISO / ABNT2 / JIS keys.
    [InlineData("IntlBackslash", 0x56)]
    [InlineData("IntlRo", 0x73)]
    [InlineData("IntlYen", 0x7D)]
    [InlineData("NumpadComma", 0x7E)]
    // Functional keys and left modifiers.
    [InlineData("Escape", 0x01)]
    [InlineData("Backspace", 0x0E)]
    [InlineData("Tab", 0x0F)]
    [InlineData("Enter", 0x1C)]
    [InlineData("CapsLock", 0x3A)]
    [InlineData("Space", 0x39)]
    [InlineData("ShiftLeft", 0x2A)]
    [InlineData("ShiftRight", 0x36)]
    [InlineData("ControlLeft", 0x1D)]
    [InlineData("AltLeft", 0x38)]
    [InlineData("Lang1", 0x72)]
    [InlineData("Lang2", 0x71)]
    // Numpad (not extended, except Enter and Divide below).
    [InlineData("NumLock", 0x45)]
    [InlineData("Numpad0", 0x52)]
    [InlineData("Numpad7", 0x47)]
    [InlineData("NumpadDecimal", 0x53)]
    [InlineData("NumpadMultiply", 0x37)]
    [InlineData("NumpadSubtract", 0x4A)]
    [InlineData("NumpadAdd", 0x4E)]
    // Function row.
    [InlineData("F1", 0x3B)]
    [InlineData("F10", 0x44)]
    [InlineData("F11", 0x57)]
    [InlineData("F12", 0x58)]
    [InlineData("F13", 0x64)]
    [InlineData("F23", 0x6E)]
    [InlineData("F24", 0x76)]
    [InlineData("ScrollLock", 0x46)]
    public void Plain_keys_map_to_their_scancode_without_the_extended_flag(string code, int scan)
    {
        Assert.True(KeyCodes.TryGet(code, out PhysicalKey key));
        Assert.Equal(new PhysicalKey((ushort)scan, false), key);
    }

    [Theory]
    [InlineData("ControlRight", 0x1D)]
    [InlineData("AltRight", 0x38)]
    [InlineData("MetaLeft", 0x5B)]
    [InlineData("MetaRight", 0x5C)]
    [InlineData("OSLeft", 0x5B)]
    [InlineData("ContextMenu", 0x5D)]
    [InlineData("Insert", 0x52)]
    [InlineData("Delete", 0x53)]
    [InlineData("Home", 0x47)]
    [InlineData("End", 0x4F)]
    [InlineData("PageUp", 0x49)]
    [InlineData("PageDown", 0x51)]
    [InlineData("ArrowUp", 0x48)]
    [InlineData("ArrowDown", 0x50)]
    [InlineData("ArrowLeft", 0x4B)]
    [InlineData("ArrowRight", 0x4D)]
    [InlineData("NumpadEnter", 0x1C)]
    [InlineData("NumpadDivide", 0x35)]
    [InlineData("PrintScreen", 0x37)]
    [InlineData("AudioVolumeMute", 0x20)]
    [InlineData("MediaPlayPause", 0x22)]
    public void E0_keys_map_to_their_scancode_with_the_extended_flag(string code, int scan)
    {
        Assert.True(KeyCodes.TryGet(code, out PhysicalKey key));
        Assert.Equal(new PhysicalKey((ushort)scan, true), key);
    }

    [Fact]
    public void Pause_is_injected_by_virtual_key_because_its_scancode_would_be_numlock()
    {
        Assert.True(KeyCodes.TryGet("Pause", out PhysicalKey pause));
        Assert.True(pause.UsesVirtualKey);
        Assert.Equal(0x13, pause.VirtualKey);
        Assert.Equal(0x45, pause.ScanCode);
        Assert.False(pause.Extended);

        Assert.True(KeyCodes.TryGet("NumLock", out PhysicalKey numLock));
        Assert.False(numLock.UsesVirtualKey);
        Assert.NotEqual(pause, numLock);
    }

    [Fact]
    public void Every_letter_digit_and_function_key_is_present()
    {
        for (char c = 'A'; c <= 'Z'; c++) Assert.True(KeyCodes.TryGet("Key" + c, out _), "Key" + c);
        for (int d = 0; d <= 9; d++) Assert.True(KeyCodes.TryGet("Digit" + d, out _), "Digit" + d);
        for (int d = 0; d <= 9; d++) Assert.True(KeyCodes.TryGet("Numpad" + d, out _), "Numpad" + d);
        for (int f = 1; f <= 24; f++) Assert.True(KeyCodes.TryGet("F" + f, out _), "F" + f);
    }

    [Fact]
    public void Each_key_has_one_code_except_the_legacy_os_aliases()
    {
        // Numpad digits share scancodes with the navigation keys, but those carry the extended flag.
        var duplicates = KeyCodes.All
            .GroupBy(pair => pair.Value)
            .Where(group => group.Count() > 1)
            .Select(group => string.Join("/", group.Select(pair => pair.Key).Order(StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "MetaLeft/OSLeft", "MetaRight/OSRight" }, duplicates);
    }

    [Fact]
    public void Codes_are_case_sensitive_and_unknown_codes_are_rejected()
    {
        Assert.False(KeyCodes.TryGet("keya", out _));
        Assert.False(KeyCodes.TryGet("", out _));
        Assert.False(KeyCodes.TryGet("Unidentified", out _));
        Assert.False(KeyCodes.TryGet(null!, out _));
    }

    [Theory]
    [InlineData("Power")]
    [InlineData("Sleep")]
    [InlineData("WakeUp")]
    public void Power_keys_are_left_out(string code)
    {
        Assert.False(KeyCodes.TryGet(code, out _));
    }

    [Fact]
    public void Modifier_classification_covers_both_sides()
    {
        string[] modifiers = ["ShiftLeft", "ShiftRight", "ControlLeft", "ControlRight", "AltLeft", "AltRight", "MetaLeft", "MetaRight"];
        foreach (string code in modifiers)
        {
            Assert.True(KeyCodes.TryGet(code, out PhysicalKey key));
            Assert.True(KeyCodes.IsModifier(key), code);
        }
        Assert.True(KeyCodes.TryGet("CapsLock", out PhysicalKey caps));
        Assert.False(KeyCodes.IsModifier(caps));
        Assert.True(KeyCodes.IsMeta(KeyCodes.MetaRight));
        Assert.True(KeyCodes.IsControl(KeyCodes.ControlRight));
        Assert.False(KeyCodes.IsControl(KeyCodes.AltLeft));
    }
}

public class NamedKeysTests
{
    [Theory]
    [InlineData("Enter", 0x0D)]
    [InlineData("Tab", 0x09)]
    [InlineData("Escape", 0x1B)]
    [InlineData("Backspace", 0x08)]
    [InlineData("Delete", 0x2E)]
    [InlineData("Insert", 0x2D)]
    [InlineData("Home", 0x24)]
    [InlineData("End", 0x23)]
    [InlineData("PageUp", 0x21)]
    [InlineData("PageDown", 0x22)]
    [InlineData("ArrowUp", 0x26)]
    [InlineData("ArrowDown", 0x28)]
    [InlineData("ArrowLeft", 0x25)]
    [InlineData("ArrowRight", 0x27)]
    [InlineData("F1", 0x70)]
    [InlineData("F12", 0x7B)]
    [InlineData("F24", 0x87)]
    [InlineData("PrintScreen", 0x2C)]
    [InlineData("Pause", 0x13)]
    [InlineData("CapsLock", 0x14)]
    [InlineData("ContextMenu", 0x5D)]
    [InlineData("Space", 0x20)]
    [InlineData("AudioVolumeMute", 0xAD)]
    [InlineData("VolumeUp", 0xAF)]
    [InlineData("MediaPlayPause", 0xB3)]
    [InlineData("Meta", 0x5B)]
    [InlineData("Win", 0x5B)]
    [InlineData("Shift", 0xA0)]
    [InlineData("Control", 0xA2)]
    [InlineData("Alt", 0xA4)]
    public void W3C_names_and_legacy_names_map_to_virtual_keys(string name, int vk)
    {
        Assert.True(NamedKeys.TryGetVirtualKey(name, out ushort actual));
        Assert.Equal(vk, actual);
    }

    [Fact]
    public void Names_are_case_insensitive()
    {
        Assert.True(NamedKeys.TryGetVirtualKey("esc", out ushort esc));
        Assert.Equal(0x1B, esc);
        Assert.True(NamedKeys.TryGetVirtualKey("PGDN", out ushort pgdn));
        Assert.Equal(0x22, pgdn);
    }

    [Fact]
    public void Single_characters_are_not_named_keys()
    {
        Assert.False(NamedKeys.TryGetVirtualKey("a", out _));
        Assert.False(NamedKeys.TryGetVirtualKey("+", out _));
        Assert.False(NamedKeys.TryGetVirtualKey(null!, out _));
    }
}
