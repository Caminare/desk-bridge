using DeskBridge.Agent.Core.Streaming;
using DeskBridge.Agent.Core.Video;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Video;

public class Nv12ConverterTests
{
    private static FrameImage Solid(int w, int h, byte b, byte g, byte r, int stride = 0)
    {
        if (stride == 0) stride = w * 4;
        var pixels = new byte[stride * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = y * stride + x * 4;
                pixels[p] = b;
                pixels[p + 1] = g;
                pixels[p + 2] = r;
                pixels[p + 3] = 255;
            }
        return new FrameImage(pixels, w, h, stride);
    }

    private static (byte[] Y, byte[] Uv) Convert(FrameImage image)
    {
        var buffer = new byte[Nv12Converter.BufferSize(image.Width, image.Height)];
        Nv12Converter.Convert(image, buffer);
        int ySize = image.Width * image.Height;
        return (buffer[..ySize], buffer[ySize..]);
    }

    [Fact]
    public void Buffer_holds_a_full_luma_plane_and_a_quarter_size_chroma_plane()
    {
        Assert.Equal(1920 * 1080 * 3 / 2, Nv12Converter.BufferSize(1920, 1080));
    }

    [Theory]
    [InlineData(255, 255, 255, 235, 128, 128)] // white
    [InlineData(0, 0, 0, 16, 128, 128)]        // black
    [InlineData(0, 0, 255, 82, 90, 240)]       // red (BGRA order: b, g, r)
    [InlineData(255, 0, 0, 41, 240, 110)]      // blue
    public void Colours_map_to_bt601_limited_range(int b, int g, int r, int y, int u, int v)
    {
        var (lumas, chroma) = Convert(Solid(4, 2, (byte)b, (byte)g, (byte)r));
        Assert.All(lumas, l => Assert.Equal(y, l));
        Assert.Equal(new[] { (byte)u, (byte)v, (byte)u, (byte)v }, chroma);
    }

    [Fact]
    public void Chroma_is_the_average_of_each_two_by_two_block()
    {
        // Left 2x2 block: two white and two black pixels; right block: all white.
        FrameImage image = Solid(4, 2, 255, 255, 255);
        byte[] px = image.Pixels.ToArray();
        for (int i = 0; i < 4; i++) px[i] = 0;          // (0,0) black
        for (int i = 16; i < 20; i++) px[i] = 0;        // (0,1) black
        var (lumas, chroma) = Convert(new FrameImage(px, 4, 2, 16));
        Assert.Equal(new byte[] { 16, 235, 235, 235, 16, 235, 235, 235 }, lumas);
        Assert.Equal(new byte[] { 128, 128, 128, 128 }, chroma);
    }

    [Fact]
    public void Row_padding_in_the_source_is_skipped()
    {
        var (lumas, chroma) = Convert(Solid(2, 2, 255, 255, 255, stride: 32));
        Assert.Equal(new byte[] { 235, 235, 235, 235 }, lumas);
        Assert.Equal(new byte[] { 128, 128 }, chroma);
    }

    [Theory]
    [InlineData(3, 2)]
    [InlineData(2, 3)]
    [InlineData(0, 2)]
    public void Odd_or_empty_sizes_are_refused(int w, int h)
    {
        var image = new FrameImage(new byte[Math.Max(1, w * h * 4)], w, h, w * 4);
        Assert.Throws<ArgumentException>(() => Nv12Converter.Convert(image, new byte[64]));
    }

    [Fact]
    public void A_small_destination_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Nv12Converter.Convert(Solid(4, 4, 0, 0, 0), new byte[23]));
    }
}
