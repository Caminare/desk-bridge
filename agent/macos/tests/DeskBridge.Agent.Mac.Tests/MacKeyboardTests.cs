using DeskBridge.Agent.Core.Input;
using DeskBridge.Agent.Mac.Input;

namespace DeskBridge.Agent.Mac.Tests;

public class MacKeyboardTests
{
    private const ulong Cmd = 0x100008;
    private const ulong ShiftFlags = 0x20002;
    private const ushort C = 0x08;

    private static KeyEvent Key(string code, bool down)
    {
        Assert.True(KeyCodes.TryGet(code, out PhysicalKey key));
        return new KeyEvent(code, key, down);
    }

    [Fact]
    public void Key_events_carry_the_flags_of_modifiers_held_at_that_moment()
    {
        var keyboard = new MacKeyboard();
        Assert.Equal([new MacKeyStroke(MacKeyCodes.Command, true, Cmd)], keyboard.Apply(Key("MetaLeft", true), out _));
        Assert.Equal([new MacKeyStroke(C, true, Cmd)], keyboard.Apply(Key("KeyC", true), out _));
        Assert.Equal([new MacKeyStroke(C, false, Cmd)], keyboard.Apply(Key("KeyC", false), out _));
        Assert.Equal([new MacKeyStroke(MacKeyCodes.Command, false, 0)], keyboard.Apply(Key("MetaLeft", false), out _));
        Assert.Empty(keyboard.Held);
        Assert.Equal(0UL, keyboard.Flags);
    }

    [Fact]
    public void Repeats_are_posted_but_held_once_and_stray_ups_do_nothing()
    {
        var keyboard = new MacKeyboard();
        keyboard.Apply(Key("KeyA", true), out _);
        Assert.Single(keyboard.Apply(Key("KeyA", true), out _));
        Assert.Equal([(ushort)0x00], keyboard.Held);
        keyboard.Apply(Key("KeyA", false), out _);
        Assert.Empty(keyboard.Apply(Key("KeyA", false), out bool unmapped));
        Assert.False(unmapped);
    }

    [Fact]
    public void Keys_a_mac_lacks_are_reported_and_not_held()
    {
        var keyboard = new MacKeyboard();
        Assert.Empty(keyboard.Apply(Key("PrintScreen", true), out bool unmapped));
        Assert.True(unmapped);
        Assert.Empty(keyboard.Held);
    }

    [Fact]
    public void Release_all_lifts_other_keys_then_modifiers_with_the_flags_shrinking()
    {
        var keyboard = new MacKeyboard();
        keyboard.Apply(Key("ShiftLeft", true), out _);
        keyboard.Apply(Key("MetaLeft", true), out _);
        keyboard.Apply(Key("KeyC", true), out _);

        IReadOnlyList<MacKeyStroke> strokes = keyboard.ReleaseAll();

        Assert.Equal(
        [
            new MacKeyStroke(C, false, Cmd | ShiftFlags),
            new MacKeyStroke(MacKeyCodes.Shift, false, Cmd),
            new MacKeyStroke(MacKeyCodes.Command, false, 0),
        ], strokes);
        Assert.Empty(keyboard.Held);
        Assert.Empty(keyboard.ReleaseAll());
    }

    [Fact]
    public void A_cmd_chord_presses_command_around_the_key()
    {
        var keyboard = new MacKeyboard();
        IReadOnlyList<MacKeyStroke>? strokes = keyboard.Chord(new Chord(Modifiers.Win, ChordKey.ForCharacter('c')));
        Assert.Equal(
        [
            new MacKeyStroke(MacKeyCodes.Command, true, Cmd),
            new MacKeyStroke(C, true, Cmd),
            new MacKeyStroke(C, false, Cmd),
            new MacKeyStroke(MacKeyCodes.Command, false, 0),
        ], strokes);
    }

    [Fact]
    public void A_chord_on_an_upper_case_letter_means_the_key_not_shift()
    {
        var keyboard = new MacKeyboard();
        IReadOnlyList<MacKeyStroke>? strokes = keyboard.Chord(new Chord(Modifiers.Win, ChordKey.ForCharacter('C')));
        Assert.NotNull(strokes);
        Assert.DoesNotContain(strokes, s => s.Key == MacKeyCodes.Shift);
    }

    [Fact]
    public void A_chord_while_command_is_held_through_key_events_leaves_it_held()
    {
        var keyboard = new MacKeyboard();
        keyboard.Apply(Key("MetaLeft", true), out _);
        IReadOnlyList<MacKeyStroke>? strokes = keyboard.Chord(new Chord(Modifiers.Win, ChordKey.ForCharacter('v')));
        Assert.Equal([new MacKeyStroke(0x09, true, Cmd), new MacKeyStroke(0x09, false, Cmd)], strokes);
        Assert.Equal([MacKeyCodes.Command], keyboard.Held);
    }

    [Fact]
    public void Named_chords_and_presses_map_through_windows_virtual_keys()
    {
        var keyboard = new MacKeyboard();
        IReadOnlyList<MacKeyStroke>? tab = keyboard.Chord(new Chord(Modifiers.Win, ChordKey.Named(NamedKeys.VkTab)));
        Assert.Equal(MacKeyCodes.Tab, tab![1].Key);

        IReadOnlyList<MacKeyStroke>? forceQuit = keyboard.Press(Modifiers.Win | Modifiers.Alt, NamedKeys.VkEscape);
        Assert.Equal(
        [
            new MacKeyStroke(MacKeyCodes.Option, true, 0x80020),
            new MacKeyStroke(MacKeyCodes.Command, true, 0x80020 | Cmd),
            new MacKeyStroke(MacKeyCodes.Escape, true, 0x80020 | Cmd),
            new MacKeyStroke(MacKeyCodes.Escape, false, 0x80020 | Cmd),
            new MacKeyStroke(MacKeyCodes.Command, false, 0x80020),
            new MacKeyStroke(MacKeyCodes.Option, false, 0),
        ], forceQuit);
    }

    [Fact]
    public void A_chord_with_a_character_off_the_layout_is_dropped()
    {
        var keyboard = new MacKeyboard();
        Assert.Null(keyboard.Chord(new Chord(Modifiers.Win, ChordKey.ForCharacter('é'))));
        Assert.Null(keyboard.Chord(new Chord(Modifiers.None, ChordKey.Named(NamedKeys.VkPause))));
    }

    [Fact]
    public void Modifier_strokes_report_themselves_as_modifiers()
    {
        Assert.True(new MacKeyStroke(MacKeyCodes.Option, true, 0).IsModifier);
        Assert.False(new MacKeyStroke(C, true, 0).IsModifier);
    }
}
