using System.Buffers;
using DeskBridge.Agent.Core.Protocol;
using DeskBridge.Agent.Core.Streaming;
using DeskBridge.Agent.Core.Video;
using DeskBridge.Agent.Windows.Video;
using Xunit;
using Xunit.Abstractions;

namespace DeskBridge.Agent.Windows.Tests.Video;

/// <summary>
/// Drives Microsoft's software H.264 encoder through Media Foundation. A runner without Media Foundation (Windows N,
/// some Server images) or without the encoder passes after checking that the factory says so instead of throwing.
/// CI has no GPU, so the hardware path is not covered here.
/// </summary>
public sealed class MediaFoundationH264EncoderTests(ITestOutputHelper output)
{
    private const int W = 320, H = 240;

    private void Log(string line) => output.WriteLine(line);

    private static FrameImage Picture(int shift)
    {
        var pixels = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int p = (y * W + x) * 4;
                pixels[p] = (byte)((x + shift) * 255 / W);
                pixels[p + 1] = (byte)(y * 255 / H);
                pixels[p + 2] = (byte)(((x + shift) / 16 + y / 16) % 2 * 200);
                pixels[p + 3] = 255;
            }
        return new FrameImage(pixels, W, H, W * 4);
    }

    [Fact]
    public void Software_encoder_makes_an_idr_with_parameter_sets_then_deltas_and_a_forced_idr()
    {
        var log = new List<string>();
        using var factory = MediaFoundationVideoEncoderFactory.Create(VideoEncoderPreference.Software, l => { log.Add(l); Log(l); });
        if (!factory.IsAvailable)
        {
            Assert.Contains(log, l => l.StartsWith("H.264", StringComparison.Ordinal));
            return;
        }

        using var video = new VideoFrameEncoder(factory, new VideoOptions(Encoder: VideoEncoderPreference.Software), new FrameAssembler(), l => { log.Add(l); Log(l); });
        var frames = new List<EncodedFrame?>();
        for (int i = 0; i < 6; i++) frames.Add(video.Encode(Picture(i * 8), i == 4, 62, i * 33L));

        Assert.False(video.Broken, string.Join(Environment.NewLine, log));
        Assert.All(frames, f => Assert.NotNull(f));
        EncodedFrame first = frames[0]!;
        Assert.True(first.Key);
        Assert.Equal("sw", first.EncoderKind);
        Assert.Matches("^avc1\\.[0-9A-F]{6}$", first.Codec);
        Assert.False(frames[1]!.Key);
        Assert.True(frames[4]!.Key);

        // Every IDR goes out with its SPS and PPS.
        foreach (EncodedFrame f in frames.Where(f => f!.Key).Select(f => f!))
        {
            var output = new ArrayBufferWriter<byte>();
            new FrameAssembler().Write(f, 1, 0, null, output);
            Assert.True(FrameCodec.TryParse(output.WrittenSpan, out ParsedFrame? parsed));
            Assert.Equal(4, parsed.Version);
            var types = H264Bitstream.Split(output.WrittenSpan[parsed.PayloadOffset..]).Select(n => n.Type).ToList();
            Assert.Contains(H264Bitstream.NalSps, types);
            Assert.Contains(H264Bitstream.NalPps, types);
            Assert.Contains(H264Bitstream.NalIdr, types);
        }
        Log($"Encoded {frames.Count} frames: {string.Join(", ", frames.Select(f => $"{(f!.Key ? "IDR" : "P")} {f.PayloadBytes} B"))}, codec {first.Codec}.");
        foreach (EncodedFrame? f in frames) f!.Release();
    }

    [Fact]
    public void Hardware_only_without_a_gpu_encoder_reports_unavailable_or_works()
    {
        var log = new List<string>();
        using var factory = MediaFoundationVideoEncoderFactory.Create(VideoEncoderPreference.Hardware, l => { log.Add(l); Log(l); });
        Assert.NotEmpty(log);
        Assert.False(factory.Demote("hw")); // only auto mode falls back
        if (!factory.IsAvailable) return;
        using IVideoEncoder encoder = factory.Create(W, H, 1000);
        Assert.Equal("hw", encoder.Kind);
    }
}
