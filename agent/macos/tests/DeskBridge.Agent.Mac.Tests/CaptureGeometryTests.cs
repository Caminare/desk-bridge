using DeskBridge.Agent.Core.Streaming;
using DeskBridge.Agent.Mac.Capture;
using DeskBridge.Agent.Mac.Displays;

namespace DeskBridge.Agent.Mac.Tests;

public class CaptureGeometryTests
{
    private static readonly MacDisplay Retina = new(1, 0, 0, 1440, 900, 2880, 1800, true);

    [Fact]
    public void No_rect_or_a_rect_covering_the_display_captures_all_of_it()
    {
        Assert.False(CaptureGeometry.For(Retina, 1152, 720, null, true).HasSource);
        Assert.False(CaptureGeometry.For(Retina, 1152, 720, new PixelRect(0, 0, 2880, 1800), true).HasSource);
        Assert.False(CaptureGeometry.For(Retina, 1152, 720, new PixelRect(0, 0, 0, 10), true).HasSource);
    }

    [Fact]
    public void A_crop_in_pixels_becomes_points()
    {
        CaptureConfig c = CaptureGeometry.For(Retina, 800, 500, new PixelRect(400, 200, 1600, 1000), false);
        Assert.True(c.HasSource);
        Assert.Equal(new CaptureConfig(800, 500, 200, 100, 800, 500, false), c);
    }

    [Fact]
    public void A_crop_past_the_edge_is_clamped_to_the_display()
    {
        CaptureConfig c = CaptureGeometry.For(Retina, 800, 500, new PixelRect(2000, 1000, 2000, 2000), true);
        Assert.Equal(new CaptureConfig(800, 500, 1000, 500, 440, 400, true), c);
    }

    [Fact]
    public void A_frame_of_another_size_is_cropped_or_padded_to_the_requested_size()
    {
        // 3x2 source with stride 16 (padding), into 2x3.
        byte[] source = new byte[16 * 2];
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 3; x++)
                source[y * 16 + x * 4] = (byte)(10 * (y + 1) + x);
        byte[] dest = Enumerable.Repeat((byte)0xEE, 2 * 3 * 4).ToArray();

        CaptureGeometry.CopyFrame(source, 3, 2, 16, dest, 2, 3);

        Assert.Equal(10, dest[0]);
        Assert.Equal(11, dest[4]);
        Assert.Equal(20, dest[8]);
        Assert.Equal(21, dest[12]);
        Assert.All(dest[16..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void A_narrower_frame_has_its_rows_padded_with_black()
    {
        byte[] source = [1, 2, 3, 4];
        byte[] dest = Enumerable.Repeat((byte)0xEE, 8).ToArray();
        CaptureGeometry.CopyFrame(source, 1, 1, 4, dest, 2, 1);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 0, 0, 0, 0 }, dest);
    }
}
