using DeskBridge.Agent.Mac.Displays;
using DeskBridge.Agent.Mac.Input;

namespace DeskBridge.Agent.Mac.Tests;

public class MacInputMathTests
{
    // A Retina display left of the main one: 1440x900 points, 2880x1800 pixels.
    private static readonly MacDisplay Left = new(2, -1440, 0, 1440, 900, 2880, 1800, false);
    private static readonly MacDisplay Main = new(1, 0, 0, 1920, 1080, 1920, 1080, true);

    [Fact]
    public void Normalized_positions_map_onto_the_display_in_global_points()
    {
        Assert.Equal((-1440.0, 0.0), MacInputMath.NormalizedToPoint(0, 0, Left));
        Assert.Equal((-720.0, 450.0), MacInputMath.NormalizedToPoint(0.5, 0.5, Left));
        Assert.Equal((960.0, 540.0), MacInputMath.NormalizedToPoint(0.5, 0.5, Main));
    }

    [Fact]
    public void The_far_edge_lands_on_the_last_pixel_and_bad_values_clamp()
    {
        Assert.Equal((-0.5, 899.5), MacInputMath.NormalizedToPoint(1, 1, Left));
        Assert.Equal((1919.0, 0.0), MacInputMath.NormalizedToPoint(7, -3, Main));
        Assert.Equal((0.0, 0.0), MacInputMath.NormalizedToPoint(double.NaN, double.PositiveInfinity, Main));
    }

    [Fact]
    public void Relative_moves_are_pixels_divided_by_the_scale_and_stay_on_the_display()
    {
        Assert.Equal((-700.0, 455.0), MacInputMath.RelativeTarget(-720, 450, 40, 10, Left));
        Assert.Equal((-1440.0, 0.0), MacInputMath.RelativeTarget(-1430, 5, -100, -100, Left));
        Assert.Equal((1919.0, 1079.0), MacInputMath.RelativeTarget(1900, 1070, 500, 500, Main));
    }

    [Fact]
    public void Text_becomes_unicode_runs_with_return_and_tab_keys()
    {
        IReadOnlyList<TextStep> steps = MacInputMath.PlanText("ab\r\ncd\te");
        Assert.Equal(
        [
            new TextStep(0, "ab"),
            new TextStep(MacKeyCodes.Return, null),
            new TextStep(0, "cd"),
            new TextStep(MacKeyCodes.Tab, null),
            new TextStep(0, "e"),
        ], steps);
    }

    [Fact]
    public void Long_text_is_split_into_runs_of_twenty_without_breaking_surrogate_pairs()
    {
        string text = new string('x', 19) + "😀" + "yz";
        IReadOnlyList<TextStep> steps = MacInputMath.PlanText(text);
        Assert.Equal(2, steps.Count);
        Assert.Equal(new string('x', 19), steps[0].Text);
        Assert.Equal("😀yz", steps[1].Text);
        Assert.All(steps, s => Assert.True(s.Text!.Length <= MacInputMath.MaxUnicodeRun));
        Assert.Empty(MacInputMath.PlanText(""));
    }

    [Fact]
    public void Scrolling_turns_notches_into_lines_with_the_mac_sign_and_keeps_fractions()
    {
        var scroll = new ScrollAccumulator();
        Assert.Equal((-3, 0), scroll.Add(0, 1));   // down
        Assert.Equal((3, 0), scroll.Add(0, -1));   // up
        Assert.Equal((0, -6), scroll.Add(2, 0));   // right
        Assert.Equal((0, 0), scroll.Add(0, 0.2));  // 0.6 of a line
        Assert.Equal((-1, 0), scroll.Add(0, 0.2)); // 1.2 lines: one out, 0.2 kept
        Assert.Equal((0, 0), scroll.Add(double.NaN, double.NaN));
    }
}
