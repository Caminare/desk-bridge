using System.Text.Json;
using DeskBridge.Agent.Core.Input;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Input;

public class InputParserTests
{
    private static InputCommand? Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return InputParser.Parse(doc.RootElement.Clone());
    }

    [Fact]
    public void MouseMove_absolute_reads_normalized_coordinates()
    {
        Assert.Equal(new MouseMoveAbsolute(0.25, 0.75), Parse("""{"type":"mousemove","x":0.25,"y":0.75}"""));
    }

    [Fact]
    public void MouseMove_relative_rounds_deltas_to_whole_pixels()
    {
        Assert.Equal(new MouseMoveRelative(-3, 5), Parse("""{"type":"mousemove","relative":true,"dx":-3,"dy":4.6}"""));
    }

    [Fact]
    public void MouseMove_relative_requires_string_or_bool_true_only()
    {
        // The PowerShell agent compares relative with -eq $true, so a string "true" is absolute.
        Assert.Equal(new MouseMoveAbsolute(0.1, 0.2), Parse("""{"type":"mousemove","relative":"true","x":0.1,"y":0.2}"""));
    }

    [Theory]
    [InlineData("""{"type":"mousemove","x":0.5}""")]
    [InlineData("""{"type":"mousemove"}""")]
    [InlineData("""{"type":"mousemove","x":"0.5","y":0.5}""")]
    [InlineData("""{"type":"mousemove","x":null,"y":0.5}""")]
    [InlineData("""{"type":"mousemove","relative":true,"dx":1}""")]
    [InlineData("""{"type":"mousemove","relative":true,"dx":1e300,"dy":0}""")]
    public void MouseMove_malformed_returns_null(string json)
    {
        Assert.Null(Parse(json));
    }

    [Fact]
    public void Click_defaults_to_left_single_without_move()
    {
        Assert.Equal(new MouseClick(MouseButton.Left, false, null), Parse("""{"type":"click"}"""));
    }

    [Fact]
    public void Click_reads_button_double_and_position()
    {
        Assert.Equal(
            new MouseClick(MouseButton.Right, true, new MouseMoveAbsolute(0.1, 0.2)),
            Parse("""{"type":"click","button":"right","double":true,"x":0.1,"y":0.2}"""));
    }

    [Fact]
    public void Click_accepts_middle_and_ignores_null_button()
    {
        Assert.Equal(new MouseClick(MouseButton.Middle, false, null), Parse("""{"type":"click","button":"middle"}"""));
        Assert.Equal(new MouseClick(MouseButton.Left, false, null), Parse("""{"type":"click","button":null}"""));
    }

    [Fact]
    public void Click_with_only_one_coordinate_clicks_without_moving()
    {
        Assert.Equal(new MouseClick(MouseButton.Left, false, null), Parse("""{"type":"click","x":0.5}"""));
    }

    [Theory]
    [InlineData("""{"type":"click","button":"back"}""")]
    [InlineData("""{"type":"click","button":3}""")]
    [InlineData("""{"type":"click","x":"0.5","y":0.5}""")]
    public void Click_malformed_returns_null(string json)
    {
        Assert.Null(Parse(json));
    }

    [Theory]
    [InlineData("left", true)]
    [InlineData("right", false)]
    public void MouseDownUp_map_left_and_right(string button, bool down)
    {
        string type = down ? "mousedown" : "mouseup";
        var expected = new MouseButtonState(button == "left" ? MouseButton.Left : MouseButton.Right, down);
        Assert.Equal(expected, Parse($$"""{"type":"{{type}}","button":"{{button}}"}"""));
    }

    [Theory]
    [InlineData("""{"type":"mousedown","button":"middle"}""")]
    [InlineData("""{"type":"mouseup"}""")]
    public void MouseDownUp_rejects_other_buttons_and_missing_button(string json)
    {
        Assert.Null(Parse(json));
    }

    [Fact]
    public void Scroll_reads_both_axes_and_defaults_the_missing_one_to_zero()
    {
        Assert.Equal(new Scroll(0, -1.5), Parse("""{"type":"scroll","deltaX":0,"deltaY":-1.5}"""));
        Assert.Equal(new Scroll(2, 0), Parse("""{"type":"scroll","deltaX":2}"""));
    }

    [Theory]
    [InlineData("""{"type":"scroll"}""")]
    [InlineData("""{"type":"scroll","deltaY":"1"}""")]
    [InlineData("""{"type":"scroll","deltaY":1e400}""")]
    public void Scroll_malformed_returns_null(string json)
    {
        Assert.Null(Parse(json));
    }

    [Fact]
    public void Text_keeps_text_exactly_including_newlines_and_emoji()
    {
        Assert.Equal(new TypeText("héllo \U0001F600\n"), Parse("""{"type":"text","text":"héllo 😀\n"}"""));
    }

    [Fact]
    public void Text_allows_empty_text()
    {
        Assert.Equal(new TypeText(string.Empty), Parse("""{"type":"text","text":""}"""));
    }

    [Theory]
    [InlineData("""{"type":"text"}""")]
    [InlineData("""{"type":"text","text":42}""")]
    [InlineData("""{"type":"text","text":null}""")]
    public void Text_malformed_returns_null(string json)
    {
        Assert.Null(Parse(json));
    }

    [Theory]
    [InlineData("""{"type":"type","text":"hi"}""")]
    [InlineData("""{"type":"hotkey","combo":"Ctrl+C"}""")]
    [InlineData("""{"type":"key","key":"Enter"}""")]
    [InlineData("""{"type":"key","key":"T","modifiers":["ctrl"]}""")]
    public void Removed_keyboard_messages_return_null(string json)
    {
        Assert.Null(Parse(json));
    }

    [Fact]
    public void Key_event_resolves_the_code_to_its_scancode()
    {
        Assert.Equal(new KeyEvent("KeyA", new PhysicalKey(0x1E, false), true), Parse("""{"type":"key","code":"KeyA","down":true}"""));
        Assert.Equal(new KeyEvent("Quote", new PhysicalKey(0x28, false), false), Parse("""{"type":"key","code":"Quote","down":false}"""));
    }

    [Fact]
    public void Key_event_keeps_the_extended_flag()
    {
        Assert.Equal(
            new KeyEvent("NumpadEnter", new PhysicalKey(0x1C, true), true),
            Parse("""{"type":"key","code":"NumpadEnter","down":true}"""));
        Assert.Equal(
            new KeyEvent("AltRight", new PhysicalKey(0x38, true), false),
            Parse("""{"type":"key","code":"AltRight","down":false}"""));
    }

    [Theory]
    [InlineData("""{"type":"key","code":"KeyA"}""")]
    [InlineData("""{"type":"key","down":true}""")]
    [InlineData("""{"type":"key","code":"KeyA","down":"true"}""")]
    [InlineData("""{"type":"key","code":"KeyA","down":1}""")]
    [InlineData("""{"type":"key","code":"KeyA","down":null}""")]
    [InlineData("""{"type":"key","code":7,"down":true}""")]
    [InlineData("""{"type":"key","code":null,"down":true}""")]
    [InlineData("""{"type":"key","code":"","down":true}""")]
    [InlineData("""{"type":"key","code":"NoSuchKey","down":true}""")]
    [InlineData("""{"type":"key","code":"keya","down":true}""")]
    [InlineData("""{"type":"key","code":"Power","down":true}""")]
    public void Key_event_malformed_or_unknown_returns_null(string json)
    {
        Assert.Null(Parse(json));
    }

    [Fact]
    public void Chord_with_a_named_key_and_no_modifiers()
    {
        Assert.Equal(new Chord(Modifiers.None, ChordKey.Named(0x0D)), Parse("""{"type":"chord","key":"Enter"}"""));
        Assert.Equal(new Chord(Modifiers.None, ChordKey.Named(0x08)), Parse("""{"type":"chord","modifiers":[],"key":"Backspace"}"""));
        Assert.Equal(new Chord(Modifiers.None, ChordKey.Named(0x1B)), Parse("""{"type":"chord","modifiers":null,"key":"Escape"}"""));
    }

    [Fact]
    public void Chord_maps_modifier_names_and_aliases_to_flags()
    {
        Assert.Equal(
            new Chord(Modifiers.Ctrl | Modifiers.Shift, ChordKey.ForCharacter('t')),
            Parse("""{"type":"chord","modifiers":["ctrl","shift"],"key":"t"}"""));
        Assert.Equal(
            new Chord(Modifiers.Win | Modifiers.Alt, ChordKey.ForCharacter('e')),
            Parse("""{"type":"chord","modifiers":["Meta","ALT"],"key":"e"}"""));
        Assert.Equal(
            new Chord(Modifiers.Ctrl, ChordKey.Named(0x74)),
            Parse("""{"type":"chord","modifiers":["control"],"key":"F5"}"""));
        Assert.Equal(
            new Chord(Modifiers.Win, ChordKey.ForCharacter('d')),
            Parse("""{"type":"chord","modifiers":["win","win"],"key":"d"}"""));
    }

    [Theory]
    [InlineData("a", 'a')]
    [InlineData("A", 'A')]
    [InlineData("\"", '"')]
    [InlineData("`", '`')]
    [InlineData("+", '+')]
    [InlineData("ç", 'ç')]
    [InlineData("'", '\'')]
    public void Chord_keeps_a_single_character_for_the_host_layout(string key, char expected)
    {
        string json = JsonSerializer.Serialize(new { type = "chord", modifiers = new[] { "ctrl" }, key });
        Assert.Equal(new Chord(Modifiers.Ctrl, ChordKey.ForCharacter(expected)), Parse(json));
    }

    [Theory]
    [InlineData("Esc", 0x1B)]
    [InlineData("esc", 0x1B)]
    [InlineData("Del", 0x2E)]
    [InlineData("PgUp", 0x21)]
    [InlineData("pgdn", 0x22)]
    [InlineData("Up", 0x26)]
    [InlineData("left", 0x25)]
    [InlineData("Return", 0x0D)]
    [InlineData("Apps", 0x5D)]
    [InlineData("Menu", 0x5D)]
    [InlineData("ARROWRIGHT", 0x27)]
    [InlineData(" ", 0x20)]
    [InlineData("Space", 0x20)]
    [InlineData("\n", 0x0D)]
    [InlineData("\t", 0x09)]
    public void Chord_accepts_legacy_aliases_case_insensitively(string key, int vk)
    {
        string json = JsonSerializer.Serialize(new { type = "chord", key });
        Assert.Equal(new Chord(Modifiers.None, ChordKey.Named((ushort)vk)), Parse(json));
    }

    [Theory]
    [InlineData("""{"type":"chord","modifiers":["win"],"key":"l"}""")]
    [InlineData("""{"type":"chord","modifiers":["win"],"key":"L"}""")]
    [InlineData("""{"type":"chord","modifiers":["meta","shift"],"key":"l"}""")]
    public void Chord_win_l_locks_the_workstation(string json)
    {
        Assert.Equal(new LockWorkstation(), Parse(json));
    }

    [Theory]
    [InlineData("""{"type":"chord","modifiers":["ctrl","shift"],"key":"Escape"}""")]
    [InlineData("""{"type":"chord","modifiers":["shift","control"],"key":"Esc"}""")]
    public void Chord_ctrl_shift_esc_opens_task_manager(string json)
    {
        Assert.Equal(new OpenTaskManager(), Parse(json));
    }

    [Fact]
    public void Chord_near_misses_of_the_special_cases_stay_chords()
    {
        Assert.Equal(new Chord(Modifiers.Ctrl, ChordKey.ForCharacter('l')), Parse("""{"type":"chord","modifiers":["ctrl"],"key":"l"}"""));
        Assert.Equal(new Chord(Modifiers.Ctrl, ChordKey.Named(0x1B)), Parse("""{"type":"chord","modifiers":["ctrl"],"key":"Escape"}"""));
    }

    [Theory]
    [InlineData("""{"type":"chord"}""")]
    [InlineData("""{"type":"chord","modifiers":["ctrl"]}""")]
    [InlineData("""{"type":"chord","key":""}""")]
    [InlineData("""{"type":"chord","key":null}""")]
    [InlineData("""{"type":"chord","key":5}""")]
    [InlineData("""{"type":"chord","key":"NoSuchKey"}""")]
    [InlineData("""{"type":"chord","key":"ab"}""")]
    [InlineData("""{"type":"chord","key":"😀"}""")]
    [InlineData("""{"type":"chord","key":"\u0007"}""")]
    [InlineData("""{"type":"chord","key":"a","modifiers":"ctrl"}""")]
    [InlineData("""{"type":"chord","key":"a","modifiers":["hyper"]}""")]
    [InlineData("""{"type":"chord","key":"a","modifiers":[1]}""")]
    [InlineData("""{"type":"chord","key":"a","modifiers":{"ctrl":true}}""")]
    public void Chord_malformed_or_unknown_returns_null(string json)
    {
        Assert.Null(Parse(json));
    }

    [Fact]
    public void Monitor_selects_by_index()
    {
        Assert.Equal(new SelectMonitor(2), Parse("""{"type":"monitor","index":2}"""));
    }

    [Theory]
    [InlineData("""{"type":"monitor"}""")]
    [InlineData("""{"type":"monitor","index":"1"}""")]
    [InlineData("""{"type":"monitor","index":1.5}""")]
    [InlineData("""{"type":"monitor","index":-1}""")]
    public void Monitor_without_a_non_negative_integer_index_returns_null(string json)
    {
        Assert.Null(Parse(json));
    }

    [Theory]
    [InlineData("""{"type":"launch","target":"notepad"}""")]
    [InlineData("""{"type":"shell","command":"dir"}""")]
    [InlineData("""{"type":"quality","maxWidth":800,"jpegQuality":50}""")]
    [InlineData("""{"type":"MouseMove","x":0,"y":0}""")]
    public void Unsupported_or_unknown_types_return_null(string json)
    {
        Assert.Null(Parse(json));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"type":null}""")]
    [InlineData("""{"type":7}""")]
    [InlineData("""[{"type":"click"}]""")]
    [InlineData("""null""")]
    [InlineData("\"click\"")]
    [InlineData("""42""")]
    public void Non_object_or_missing_type_returns_null(string json)
    {
        Assert.Null(Parse(json));
    }

    [Fact]
    public void Default_element_never_throws()
    {
        Assert.Null(InputParser.Parse(default));
    }
}
