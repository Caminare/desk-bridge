using DeskBridge.Agent.Core.Input;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Input;

public class ChordResolverTests
{
    private const ushort LCtrl = 0xA2;
    private const ushort LShift = 0xA0;
    private const ushort LAlt = 0xA4;
    private const ushort LWin = 0x5B;

    /// <summary>A layout given as a character table, as <c>VkKeyScanEx</c> would report it.</summary>
    private sealed class FakeLayout(Dictionary<char, (ushort Vk, Modifiers Required)> keys) : IKeyboardLayout
    {
        public List<char> Asked { get; } = new();

        public bool TryMapCharacter(char c, out ushort virtualKey, out Modifiers required)
        {
            Asked.Add(c);
            if (keys.TryGetValue(c, out var entry))
            {
                (virtualKey, required) = entry;
                return true;
            }
            virtualKey = 0;
            required = Modifiers.None;
            return false;
        }
    }

    private static Dictionary<char, (ushort, Modifiers)> Letters()
    {
        var keys = new Dictionary<char, (ushort, Modifiers)>();
        for (char c = 'a'; c <= 'z'; c++)
        {
            keys[c] = (char.ToUpperInvariant(c), Modifiers.None);
            keys[char.ToUpperInvariant(c)] = (char.ToUpperInvariant(c), Modifiers.Shift);
        }
        return keys;
    }

    /// <summary>US: the quote key types ' and ", with " on Shift.</summary>
    private static FakeLayout Us()
    {
        var keys = Letters();
        keys['\''] = (0xDE, Modifiers.None);
        keys['"'] = (0xDE, Modifiers.Shift);
        keys['`'] = (0xC0, Modifiers.None);
        keys['~'] = (0xC0, Modifiers.Shift);
        keys['='] = (0xBB, Modifiers.None);
        keys['+'] = (0xBB, Modifiers.Shift);
        return new FakeLayout(keys);
    }

    /// <summary>ABNT2: ' and " left of 1, ç on its own key, ` a (dead) Shift level, € on AltGr+E.</summary>
    private static FakeLayout Abnt2()
    {
        var keys = Letters();
        keys['\''] = (0xC0, Modifiers.None);
        keys['"'] = (0xC0, Modifiers.Shift);
        keys['ç'] = (0xBA, Modifiers.None);
        keys['Ç'] = (0xBA, Modifiers.Shift);
        keys['´'] = (0xDB, Modifiers.None);
        keys['`'] = (0xDB, Modifiers.Shift);
        keys['/'] = (0xC1, Modifiers.None);
        keys['€'] = ((ushort)'E', Modifiers.Ctrl | Modifiers.Alt);
        return new FakeLayout(keys);
    }

    private static KeyStroke D(ushort vk) => KeyStroke.Down(PhysicalKey.FromVirtualKey(vk));

    private static KeyStroke U(ushort vk) => KeyStroke.Up(PhysicalKey.FromVirtualKey(vk));

    [Fact]
    public void A_named_key_without_modifiers_is_one_tap()
    {
        var strokes = ChordResolver.Resolve(new Chord(Modifiers.None, ChordKey.Named(0x0D)), Us());
        Assert.Equal(new[] { D(0x0D), U(0x0D) }, strokes!);
    }

    [Fact]
    public void Named_keys_do_not_ask_the_layout()
    {
        var layout = Us();
        ChordResolver.Resolve(new Chord(Modifiers.Ctrl, ChordKey.Named(0x74)), layout);
        Assert.Empty(layout.Asked);
    }

    [Fact]
    public void Modifiers_go_down_in_order_and_up_in_reverse()
    {
        var chord = new Chord(Modifiers.Ctrl | Modifiers.Alt | Modifiers.Shift | Modifiers.Win, ChordKey.Named(0x2E));
        Assert.Equal(
            new[] { D(LCtrl), D(LAlt), D(LShift), D(LWin), D(0x2E), U(0x2E), U(LWin), U(LShift), U(LAlt), U(LCtrl) },
            ChordResolver.Resolve(chord, Us())!);
    }

    [Fact]
    public void Ctrl_shift_t_presses_shift_because_the_chord_asks_for_it()
    {
        var chord = new Chord(Modifiers.Ctrl | Modifiers.Shift, ChordKey.ForCharacter('t'));
        Assert.Equal(new[] { D(LCtrl), D(LShift), D('T'), U('T'), U(LShift), U(LCtrl) }, ChordResolver.Resolve(chord, Us())!);
    }

    [Theory]
    [InlineData('a')]
    [InlineData('A')]
    public void A_letter_ignores_its_case(char letter)
    {
        var chord = new Chord(Modifiers.Ctrl, ChordKey.ForCharacter(letter));
        Assert.Equal(new[] { D(LCtrl), D('A'), U('A'), U(LCtrl) }, ChordResolver.Resolve(chord, Us())!);
    }

    [Fact]
    public void A_shifted_symbol_adds_shift_on_us()
    {
        var chord = new Chord(Modifiers.Ctrl, ChordKey.ForCharacter('"'));
        Assert.Equal(new[] { D(LCtrl), D(LShift), D(0xDE), U(0xDE), U(LShift), U(LCtrl) }, ChordResolver.Resolve(chord, Us())!);
    }

    [Fact]
    public void The_same_symbol_uses_the_abnt2_key_and_still_adds_shift()
    {
        var chord = new Chord(Modifiers.Ctrl, ChordKey.ForCharacter('"'));
        Assert.Equal(new[] { D(LCtrl), D(LShift), D(0xC0), U(0xC0), U(LShift), U(LCtrl) }, ChordResolver.Resolve(chord, Abnt2())!);
    }

    [Fact]
    public void A_backquote_on_a_dead_key_level_adds_shift_on_abnt2()
    {
        var chord = new Chord(Modifiers.Ctrl, ChordKey.ForCharacter('`'));
        Assert.Equal(new[] { D(LCtrl), D(LShift), D(0xDB), U(0xDB), U(LShift), U(LCtrl) }, ChordResolver.Resolve(chord, Abnt2())!);
    }

    [Fact]
    public void An_altgr_character_adds_ctrl_and_alt()
    {
        var chord = new Chord(Modifiers.None, ChordKey.ForCharacter('€'));
        Assert.Equal(new[] { D(LCtrl), D(LAlt), D('E'), U('E'), U(LAlt), U(LCtrl) }, ChordResolver.Resolve(chord, Abnt2())!);
    }

    [Theory]
    [InlineData('ç')]
    [InlineData('Ç')]
    public void A_non_ascii_letter_resolves_on_its_own_key_without_shift(char letter)
    {
        var chord = new Chord(Modifiers.Ctrl, ChordKey.ForCharacter(letter));
        Assert.Equal(new[] { D(LCtrl), D(0xBA), U(0xBA), U(LCtrl) }, ChordResolver.Resolve(chord, Abnt2())!);
    }

    [Fact]
    public void Requested_and_required_shift_press_shift_once()
    {
        var chord = new Chord(Modifiers.Shift, ChordKey.ForCharacter('+'));
        Assert.Equal(new[] { D(LShift), D(0xBB), U(0xBB), U(LShift) }, ChordResolver.Resolve(chord, Us())!);
    }

    [Fact]
    public void A_character_the_layout_cannot_type_resolves_to_null()
    {
        Assert.Null(ChordResolver.Resolve(new Chord(Modifiers.Ctrl, ChordKey.ForCharacter('ç')), Us()));
    }

    [Fact]
    public void A_modifier_as_the_key_is_pressed_once()
    {
        var chord = new Chord(Modifiers.Ctrl | Modifiers.Shift, ChordKey.Named(LShift));
        Assert.Equal(new[] { D(LCtrl), D(LShift), U(LShift), U(LCtrl) }, ChordResolver.Resolve(chord, Us())!);
    }
}
