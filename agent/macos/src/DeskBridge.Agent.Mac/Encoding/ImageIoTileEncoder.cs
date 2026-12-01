using System.Buffers;
using DeskBridge.Agent.Core.Streaming;
using DeskBridge.Agent.Mac.Native;

namespace DeskBridge.Agent.Mac.Encoding;

/// <summary>
/// JPEG-encodes rectangles of a BGRA frame with Apple's ImageIO (through the Swift shim), so the Mac agent needs no
/// bundled JPEG library. ImageIO doesn't let callers choose chroma subsampling, so both settings encode the same way.
/// </summary>
public sealed unsafe class ImageIoTileEncoder : ITileEncoder
{
    private bool _disposed;

    public int Encode(in FrameImage image, PixelRect rect, int quality, ChromaSubsampling subsampling, IBufferWriter<byte> output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(output);
        if (rect.Width <= 0 || rect.Height <= 0
            || rect.X < 0 || rect.Y < 0
            || rect.X + rect.Width > image.Width || rect.Y + rect.Height > image.Height)
            throw new ArgumentOutOfRangeException(nameof(rect), $"{rect} is outside the {image.Width}x{image.Height} image.");
        if (image.Stride < image.Width * 4 || image.Pixels.Length < (long)image.Stride * (image.Height - 1) + image.Width * 4)
            throw new ArgumentException("The pixel buffer is smaller than Stride x Height.", nameof(image));

        double q = Math.Clamp(quality, 1, 100) / 100.0;
        byte* jpeg = null;
        int length;
        fixed (byte* pixels = image.Pixels.Span)
        {
            byte* src = pixels + (long)rect.Y * image.Stride + (long)rect.X * 4;
            length = ShimNative.db_jpeg_encode(src, rect.Width, rect.Height, image.Stride, q, &jpeg);
        }
        if (length <= 0 || jpeg is null) throw new InvalidOperationException("ImageIO could not encode " + rect);
        try
        {
            new ReadOnlySpan<byte>(jpeg, length).CopyTo(output.GetSpan(length));
            output.Advance(length);
            return length;
        }
        finally
        {
            ShimNative.db_free(jpeg);
        }
    }

    public void Dispose() => _disposed = true;
}
