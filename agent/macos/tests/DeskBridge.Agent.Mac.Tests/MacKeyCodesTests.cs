using DeskBridge.Agent.Core.Input;
using DeskBridge.Agent.Mac.Input;

namespace DeskBridge.Agent.Mac.Tests;

public class MacKeyCodesTests
{
    private static ushort Map(string code)
    {
        Assert.True(KeyCodes.TryGet(code, out PhysicalKey key), code);
        Assert.True(MacKeyCodes.TryMap(key, out ushort mac), code);
        return mac;
    }

    [Theory]
    [InlineData("KeyA", 0x00)]
    [InlineData("KeyS", 0x01)]
    [InlineData("KeyQ", 0x0C)]
    [InlineData("KeyZ", 0x06)]
    [InlineData("KeyL", 0x25)]
    [InlineData("Digit1", 0x12)]
    [InlineData("Digit0", 0x1D)]
    [InlineData("Enter", 0x24)]
    [InlineData("NumpadEnter", 0x4C)]
    [InlineData("Backspace", 0x33)]
    [InlineData("Delete", 0x75)]
    [InlineData("Insert", 0x72)]
    [InlineData("Numpad0", 0x52)]
    [InlineData("Slash", 0x2C)]
    [InlineData("NumpadDivide", 0x4B)]
    [InlineData("MetaLeft", 0x37)]
    [InlineData("OSLeft", 0x37)]
    [InlineData("MetaRight", 0x36)]
    [InlineData("AltLeft", 0x3A)]
    [InlineData("AltRight", 0x3D)]
    [InlineData("ControlRight", 0x3E)]
    [InlineData("ArrowUp", 0x7E)]
    [InlineData("F1", 0x7A)]
    [InlineData("F12", 0x6F)]
    [InlineData("F20", 0x5A)]
    [InlineData("IntlBackslash", 0x0A)]
    [InlineData("IntlRo", 0x5E)]
    [InlineData("AudioVolumeMute", 0x4A)]
    public void Dom_codes_reach_the_key_in_the_same_position(string code, int expected) =>
        Assert.Equal(expected, Map(code));

    [Theory]
    [InlineData("PrintScreen")]
    [InlineData("ScrollLock")]
    [InlineData("Pause")]
    [InlineData("F24")]
    [InlineData("BrowserBack")]
    [InlineData("MediaPlayPause")]
    [InlineData("KanaMode")]
    public void Keys_a_mac_lacks_are_not_mapped(string code)
    {
        Assert.True(KeyCodes.TryGet(code, out PhysicalKey key));
        Assert.False(MacKeyCodes.TryMap(key, out _));
    }

    [Fact]
    public void Keys_that_share_a_scancode_but_not_the_extended_flag_stay_apart()
    {
        // Same scancode, E0 or not: Insert/Numpad0, Enter/NumpadEnter, Slash/NumpadDivide, KeyD/AudioVolumeMute.
        Assert.NotEqual(Map("Insert"), Map("Numpad0"));
        Assert.NotEqual(Map("Enter"), Map("NumpadEnter"));
        Assert.NotEqual(Map("Slash"), Map("NumpadDivide"));
        Assert.NotEqual(Map("KeyD"), Map("AudioVolumeMute"));
    }

    [Fact]
    public void Every_mapped_dom_code_is_one_key_codes_knows_and_mac_keys_are_unique_apart_from_aliases()
    {
        var seen = new Dictionary<ushort, string>();
        foreach ((string code, ushort mac) in MacKeyCodes.ByDomCode)
        {
            Assert.True(KeyCodes.TryGet(code, out _), code);
            if (code.StartsWith("OS", StringComparison.Ordinal)) continue; // OSLeft/OSRight alias MetaLeft/MetaRight.
            Assert.True(seen.TryAdd(mac, code), $"{code} and {(seen.TryGetValue(mac, out string? other) ? other : "?")} share 0x{mac:X2}");
        }
    }

    [Fact]
    public void Chord_keys_and_modifiers_map_from_windows_virtual_keys()
    {
        Assert.True(MacKeyCodes.TryMap(PhysicalKey.FromVirtualKey('C'), out ushort c));
        Assert.Equal(0x08, c);
        Assert.True(MacKeyCodes.TryMap(PhysicalKey.FromVirtualKey(NamedKeys.VkLWin), out ushort cmd));
        Assert.Equal(MacKeyCodes.Command, cmd);
        Assert.True(MacKeyCodes.TryMap(PhysicalKey.FromVirtualKey(NamedKeys.VkLMenu), out ushort option));
        Assert.Equal(MacKeyCodes.Option, option);
        Assert.True(MacKeyCodes.TryMap(PhysicalKey.FromVirtualKey(NamedKeys.VkLControl), out ushort control));
        Assert.Equal(MacKeyCodes.Control, control);
        Assert.False(MacKeyCodes.TryMap(KeyboardState.MenuMaskKey, out _));
    }

    [Theory]
    [InlineData("Enter")]
    [InlineData("Tab")]
    [InlineData("Escape")]
    [InlineData("Backspace")]
    [InlineData("Delete")]
    [InlineData("Home")]
    [InlineData("End")]
    [InlineData("PageUp")]
    [InlineData("PageDown")]
    [InlineData("ArrowLeft")]
    [InlineData("ArrowRight")]
    [InlineData("ArrowUp")]
    [InlineData("ArrowDown")]
    [InlineData("Space")]
    [InlineData("F5")]
    [InlineData("F12")]
    [InlineData("Win")]
    [InlineData("Shift")]
    [InlineData("Ctrl")]
    [InlineData("Alt")]
    [InlineData("ContextMenu")]
    public void Named_chord_keys_the_controller_sends_have_a_mac_key(string name)
    {
        Assert.True(NamedKeys.TryGetVirtualKey(name, out ushort vk));
        Assert.True(MacKeyCodes.TryMap(PhysicalKey.FromVirtualKey(vk), out _), name);
    }

    [Fact]
    public void Modifier_flags_carry_the_side()
    {
        Assert.Equal(0x100008UL, MacKeyCodes.ModifierFlags(MacKeyCodes.Command));
        Assert.Equal(0x100010UL, MacKeyCodes.ModifierFlags(MacKeyCodes.RightCommand));
        Assert.Equal(0x20002UL, MacKeyCodes.ModifierFlags(MacKeyCodes.Shift));
        Assert.Equal(0x40001UL, MacKeyCodes.ModifierFlags(MacKeyCodes.Control));
        Assert.Equal(0x80020UL, MacKeyCodes.ModifierFlags(MacKeyCodes.Option));
        Assert.Equal(0UL, MacKeyCodes.ModifierFlags(0x00));
        Assert.False(MacKeyCodes.IsModifier(0x39)); // Caps Lock toggles; it is not held state.
    }
}
