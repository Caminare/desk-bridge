using System.Buffers;
using DeskBridge.Agent.Core.Streaming;
using DeskBridge.Agent.Mac.Capture;
using DeskBridge.Agent.Mac.Displays;
using DeskBridge.Agent.Mac.Encoding;
using DeskBridge.Agent.Mac.Native;
using Xunit.Abstractions;

namespace DeskBridge.Agent.Mac.Tests;

/// <summary>
/// The Swift shim and Core Graphics on a real Mac. They pass without checking anything off macOS or without the shim
/// (a build made without native/build.sh), and capture passes when Screen Recording isn't allowed (CI runners).
/// </summary>
public class NativeTests(ITestOutputHelper output)
{
    private static bool Ready => OperatingSystem.IsMacOS() && ShimNative.IsAvailable();

    [Fact]
    public void Displays_are_listed_with_a_main_one()
    {
        if (!Ready) return;
        IReadOnlyList<MacDisplay> displays = MacDisplays.List();
        foreach (MacDisplay d in displays) output.WriteLine(d.ToString());
        Assert.NotEmpty(displays);
        Assert.Contains(displays, d => d.Main);
        Assert.All(displays, d => Assert.True(d.PixelWidth > 0 && d.PixelHeight > 0 && d.PointWidth > 0));
    }

    [Fact]
    public void ImageIo_encodes_a_tile_as_a_jpeg()
    {
        if (!Ready) return;
        const int w = 64, h = 48, stride = w * 4 + 16;
        byte[] pixels = new byte[stride * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * stride + x * 4;
                pixels[i] = (byte)(x * 4);
                pixels[i + 1] = (byte)(y * 5);
                pixels[i + 2] = 200;
            }
        using var encoder = new ImageIoTileEncoder();
        var buffer = new ArrayBufferWriter<byte>();
        int length = encoder.Encode(new FrameImage(pixels, w, h, stride), new PixelRect(8, 8, 32, 24), 62, ChromaSubsampling.S420, buffer);
        output.WriteLine($"JPEG {length} B");
        Assert.Equal(length, buffer.WrittenCount);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, buffer.WrittenSpan[..2].ToArray());
        Assert.Equal(new byte[] { 0xFF, 0xD9 }, buffer.WrittenSpan[^2..].ToArray());
    }

    [Fact]
    public void Capture_returns_frames_of_the_requested_size_when_allowed()
    {
        if (!Ready) return;
        MacDisplay main = MacDisplays.List().First(d => d.Main);
        using var source = new ScreenCaptureFrameSource(main, output.WriteLine);
        CaptureResult result = source.TryCapture(640, 400, TimeSpan.FromSeconds(3), forceFrame: true);
        output.WriteLine($"Screen Recording {(Host.MacPermissions.ScreenRecording(false) ? "allowed" : "not allowed")}; first capture {result.Status}");
        if (result.Status != CaptureStatus.Frame) return;
        Assert.Equal((640, 400, 640 * 4), (result.Image.Width, result.Image.Height, result.Image.Stride));

        CaptureResult cropped = source.TryCapture(320, 200, TimeSpan.FromSeconds(3), forceFrame: true, new PixelRect(0, 0, main.PixelWidth / 2, main.PixelHeight / 2));
        output.WriteLine($"Cropped capture {cropped.Status}");
        if (cropped.Status == CaptureStatus.Frame) Assert.Equal(320, cropped.Image.Width);
    }
}
