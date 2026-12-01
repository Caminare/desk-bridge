using DeskBridge.Agent.Core.Streaming;

namespace DeskBridge.Agent.Core.Video;

/// <summary>
/// Converts the captured BGRA picture to NV12 for the H.264 encoder: BT.601 coefficients, limited range (16-235),
/// chroma averaged over each 2x2 block. Width and height must be even.
/// </summary>
public static class Nv12Converter
{
    /// <summary>Bytes an NV12 picture of this size needs (Y plane, then interleaved UV at half size).</summary>
    public static int BufferSize(int width, int height) => width * height * 3 / 2;

    /// <exception cref="ArgumentException">Odd size, or <paramref name="destination"/> too small.</exception>
    public static void Convert(in FrameImage image, Span<byte> destination)
    {
        int w = image.Width, h = image.Height;
        if (w <= 0 || h <= 0 || (w & 1) != 0 || (h & 1) != 0) throw new ArgumentException("NV12 needs an even, non-empty size.", nameof(image));
        if (destination.Length < BufferSize(w, h)) throw new ArgumentException("Destination too small.", nameof(destination));
        ReadOnlySpan<byte> src = image.Pixels.Span;
        int stride = image.Stride;
        Span<byte> yPlane = destination[..(w * h)];
        Span<byte> uvPlane = destination.Slice(w * h, w * h / 2);
        for (int y = 0; y < h; y += 2)
        {
            ReadOnlySpan<byte> row0 = src.Slice(y * stride, w * 4);
            ReadOnlySpan<byte> row1 = src.Slice((y + 1) * stride, w * 4);
            Span<byte> y0 = yPlane.Slice(y * w, w);
            Span<byte> y1 = yPlane.Slice((y + 1) * w, w);
            Span<byte> uv = uvPlane.Slice(y / 2 * w, w);
            for (int x = 0; x < w; x += 2)
            {
                int p = x * 4;
                int b00 = row0[p], g00 = row0[p + 1], r00 = row0[p + 2];
                int b01 = row0[p + 4], g01 = row0[p + 5], r01 = row0[p + 6];
                int b10 = row1[p], g10 = row1[p + 1], r10 = row1[p + 2];
                int b11 = row1[p + 4], g11 = row1[p + 5], r11 = row1[p + 6];
                y0[x] = Luma(r00, g00, b00);
                y0[x + 1] = Luma(r01, g01, b01);
                y1[x] = Luma(r10, g10, b10);
                y1[x + 1] = Luma(r11, g11, b11);
                int r = r00 + r01 + r10 + r11, g = g00 + g01 + g10 + g11, b = b00 + b01 + b10 + b11;
                // Sums of four pixels: the extra >> 2 averages them.
                uv[x] = (byte)(((-38 * r - 74 * g + 112 * b + 512) >> 10) + 128);
                uv[x + 1] = (byte)(((112 * r - 94 * g - 18 * b + 512) >> 10) + 128);
            }
        }
    }

    private static byte Luma(int r, int g, int b) => (byte)(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16);
}
