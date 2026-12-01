using DeskBridge.Agent.Core.Input;
using DeskBridge.Agent.Windows.Input;
using Xunit;

namespace DeskBridge.Agent.Windows.Tests.Input;

public class InputMathTests
{
    // A monitor left of the primary: the virtual desktop origin is negative.
    private static readonly ScreenRect LeftMonitor = new(-1920, 0, 1920, 1080);
    private static readonly ScreenRect VirtualWithLeftMonitor = new(-1920, 0, 3840, 1080);
    private static readonly ScreenRect SingleMonitor = new(0, 0, 1920, 1080);

    [Fact]
    public void Normalized_corners_map_to_the_monitor_edges()
    {
        Assert.Equal((-1920, 0), InputMath.NormalizedToPixel(0, 0, LeftMonitor));
        Assert.Equal((-1, 1079), InputMath.NormalizedToPixel(1, 1, LeftMonitor));
    }

    [Fact]
    public void Normalized_centre_maps_inside_a_monitor_with_an_offset_origin()
    {
        var secondary = new ScreenRect(2560, 0, 2560, 1440);
        Assert.Equal((2560 + 1280, 360), InputMath.NormalizedToPixel(0.5, 0.25, secondary));
        Assert.Equal((-960, 540), InputMath.NormalizedToPixel(0.5, 0.5, LeftMonitor));
    }

    [Fact]
    public void Normalized_values_outside_the_unit_square_are_clamped_to_the_monitor()
    {
        Assert.Equal((-1920, 1079), InputMath.NormalizedToPixel(-0.5, 2, LeftMonitor));
    }

    [Fact]
    public void Virtual_desktop_corners_map_to_the_extremes_of_the_absolute_range()
    {
        Assert.Equal((0, 0), InputMath.PixelToAbsolute(-1920, 0, VirtualWithLeftMonitor));
        Assert.Equal((65535, 65535), InputMath.PixelToAbsolute(1919, 1079, VirtualWithLeftMonitor));
    }

    [Fact]
    public void Virtual_desktop_midpoint_lands_on_the_expected_absolute_coordinate()
    {
        // Pixel 0 is the primary monitor's left edge, 1920 pixels in from the virtual origin.
        (int ax, int ay) = InputMath.PixelToAbsolute(0, 540, VirtualWithLeftMonitor);

        Assert.InRange(ax, 1920 * 65535.0 / 3839 - 1, 1920 * 65535.0 / 3839 + 1);
        Assert.InRange(ay, 540 * 65535.0 / 1079 - 1, 540 * 65535.0 / 1079 + 1);
    }

    [Fact]
    public void Single_monitor_round_trip_hits_the_pixel_it_was_given()
    {
        (int ax, int ay) = InputMath.PixelToAbsolute(960, 540, SingleMonitor);
        // The OS maps the absolute value back to a pixel with the same scale. The error must stay under one pixel.
        Assert.InRange(ax * 1919.0 / 65535.0, 959.5, 960.5);
        Assert.InRange(ay * 1079.0 / 65535.0, 539.5, 540.5);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.5, 0.5)]
    [InlineData(0.999, 0.999)]
    public void Mixed_dpi_left_monitor_round_trip_lands_on_the_streamed_monitor(double nx, double ny)
    {
        // Laptop 2880x1800 at 150% is primary; an external 1920x1080 at 100% sits left of it and lower.
        // Per-monitor DPI aware, both are physical pixels, so the virtual desktop is their plain union.
        var external = new ScreenRect(-1920, 360, 1920, 1080);
        var virtualScreen = new ScreenRect(-1920, 0, 1920 + 2880, 1800);

        (int px, int py) = InputMath.NormalizedToPixel(nx, ny, external);
        (int ax, int ay) = InputMath.PixelToAbsolute(px, py, virtualScreen);
        double backX = virtualScreen.X + ax * (virtualScreen.Width - 1) / 65535.0;
        double backY = virtualScreen.Y + ay * (virtualScreen.Height - 1) / 65535.0;

        Assert.InRange(backX, px - 0.5, px + 0.5);
        Assert.InRange(backY, py - 0.5, py + 0.5);
        Assert.InRange(px, external.X, external.X + external.Width - 1);
        Assert.InRange(py, external.Y, external.Y + external.Height - 1);
    }

    [Fact]
    public void Pixels_left_of_the_virtual_desktop_clamp_to_zero()
    {
        Assert.Equal((0, 0), InputMath.PixelToAbsolute(-5000, -5000, VirtualWithLeftMonitor));
    }

    [Fact]
    public void Relative_move_adds_the_delta()
    {
        Assert.Equal((105, 97), InputMath.RelativeTarget(100, 100, 5, -3, SingleMonitor));
    }

    [Fact]
    public void Relative_move_clamps_to_the_active_monitor_edges()
    {
        Assert.Equal((1919, 1079), InputMath.RelativeTarget(1919, 1079, 50, 50, SingleMonitor));
        Assert.Equal((-1920, 500), InputMath.RelativeTarget(-1000, 500, -5000, 0, LeftMonitor));
    }

    [Fact]
    public void Relative_move_keeps_the_cursor_on_the_last_pixel_of_a_left_monitor()
    {
        // -1 is the rightmost pixel of the left monitor, so +1 must not leave it.
        Assert.Equal((-1, 0), InputMath.RelativeTarget(-1, 0, 1, 0, LeftMonitor));
    }

    [Fact]
    public void Vertical_wheel_is_inverted_relative_to_the_browser_delta()
    {
        Assert.Equal(-120, InputMath.WheelData(1, horizontal: false));
        Assert.Equal(240, InputMath.WheelData(-2, horizontal: false));
    }

    [Fact]
    public void Horizontal_wheel_keeps_the_browser_sign()
    {
        Assert.Equal(120, InputMath.WheelData(1, horizontal: true));
        Assert.Equal(60, InputMath.WheelData(0.5, horizontal: true));
    }

    [Fact]
    public void Zero_wheel_and_huge_wheel_values_stay_well_defined()
    {
        Assert.Equal(0, InputMath.WheelData(0, horizontal: false));
        Assert.Equal(int.MaxValue, InputMath.WheelData(1e300, horizontal: true));
    }

    [Fact]
    public void Plain_text_maps_one_unicode_step_per_character()
    {
        Assert.Equal(
            new[] { new TextStep(0, 'a'), new TextStep(0, 'b') },
            InputMath.PlanText("ab").ToArray());
    }

    [Fact]
    public void Line_feed_becomes_enter_and_carriage_return_is_dropped()
    {
        Assert.Equal(
            new[] { new TextStep(0, 'a'), new TextStep(0x0D, '\0'), new TextStep(0, 'b') },
            InputMath.PlanText("a\r\nb").ToArray());
    }

    [Fact]
    public void Tab_becomes_the_tab_key()
    {
        Assert.Equal(new[] { new TextStep(0x09, '\0') }, InputMath.PlanText("\t").ToArray());
    }

    [Fact]
    public void Emoji_is_sent_as_its_two_utf16_surrogate_halves()
    {
        // U+1F600 is 0xD83D 0xDE00 in UTF-16.
        Assert.Equal(
            new[] { new TextStep(0, '\uD83D'), new TextStep(0, '\uDE00') },
            InputMath.PlanText("\U0001F600").ToArray());
    }

    [Fact]
    public void Empty_text_plans_no_steps()
    {
        Assert.Empty(InputMath.PlanText(string.Empty));
    }

    [Theory]
    [InlineData(0x25, true)]
    [InlineData(0x2C, true)]
    [InlineData(0x2E, true)]
    [InlineData(0x5B, true)]
    [InlineData(0x6F, true)]
    [InlineData(0x90, true)]
    [InlineData(0x41, false)]
    [InlineData(0x10, false)]
    [InlineData(0x11, false)]
    [InlineData(0x12, false)]
    public void Only_the_navigation_and_win_keys_are_extended(ushort vk, bool extended)
    {
        Assert.Equal(extended, InputMath.IsExtendedKey(vk));
    }

    [Theory]
    [InlineData(0x0041, 0x41, Modifiers.None)]          // a on US
    [InlineData(0x0141, 0x41, Modifiers.Shift)]         // A
    [InlineData(0x01DE, 0xDE, Modifiers.Shift)]         // " on US (quote key + Shift)
    [InlineData(0x0645, 0x45, Modifiers.Ctrl | Modifiers.Alt)] // AltGr+E
    [InlineData(0x0745, 0x45, Modifiers.Ctrl | Modifiers.Alt | Modifiers.Shift)]
    [InlineData(0x0841, 0x41, Modifiers.None)]          // Hankaku bit ignored
    public void VkKeyScan_results_decode_to_key_and_required_modifiers(int result, int vk, Modifiers required)
    {
        Assert.True(InputMath.TryDecodeVkKeyScan((short)result, out ushort actualVk, out Modifiers actualRequired));
        Assert.Equal(vk, actualVk);
        Assert.Equal(required, actualRequired);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0x00FF)]
    [InlineData(0x0000)]
    public void VkKeyScan_failure_decodes_to_false(int result)
    {
        Assert.False(InputMath.TryDecodeVkKeyScan((short)result, out ushort vk, out Modifiers required));
        Assert.Equal(0, vk);
        Assert.Equal(Modifiers.None, required);
    }

    [Theory]
    [InlineData(0x41, 0x001Eu, 0x1E, false)]   // A
    [InlineData(0x25, 0xE04Bu, 0x4B, true)]    // Left arrow: E0 prefix
    [InlineData(0xA3, 0xE01Du, 0x1D, true)]    // Right Ctrl: E0 prefix, not in IsExtendedKey
    [InlineData(0x2E, 0x0053u, 0x53, true)]    // Delete: extended even if the map left out the prefix
    [InlineData(0x13, 0xE11Du, 0x45, false)]   // Pause: E1 sequence, sent as scancode 45
    [InlineData(0xE8, 0x0000u, 0x00, false)]   // Unassigned menu-mask key: no scancode
    public void Virtual_key_scancodes_come_from_the_layout_map(int vk, uint mapped, int scan, bool extended)
    {
        Assert.Equal(((ushort)scan, extended), InputMath.VirtualKeyScan((ushort)vk, mapped));
    }
}
