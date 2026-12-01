using Concentus;
using DeskBridge.Agent.Core.Audio;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Audio;

public class OpusAudioEncoderTests
{
    private const int N = StereoFramer.SamplesPerChannel;

    private static float[] SineFrame(int frameIndex, double hz = 1000, float amplitude = 0.5f)
    {
        var frame = new float[StereoFramer.FrameFloats];
        for (int i = 0; i < N; i++)
        {
            double t = ((frameIndex * N) + i) / 48000.0;
            float s = (float)(amplitude * Math.Sin(2 * Math.PI * hz * t));
            frame[2 * i] = s;
            frame[(2 * i) + 1] = s;
        }
        return frame;
    }

    [Fact]
    public void A_1_kHz_sine_encodes_to_plausible_64_kbps_packets_that_decode_back_to_the_same_level()
    {
        using var encoder = new OpusAudioEncoder();
        IOpusDecoder decoder = OpusCodecFactory.CreateDecoder(48000, 2, null);
        var packet = new byte[OpusAudioEncoder.MaxPacketBytes];
        var decoded = new float[StereoFramer.FrameFloats];
        var sizes = new List<int>();
        double sumSquares = 0;
        int measured = 0;

        for (int f = 0; f < 100; f++)
        {
            int n = encoder.Encode(SineFrame(f), packet);
            Assert.InRange(n, 1, OpusAudioEncoder.MaxPacketBytes);
            sizes.Add(n);

            int samples = decoder.Decode(packet.AsSpan(0, n), decoded, N, false);
            Assert.Equal(N, samples);
            if (f >= 50)
            {
                foreach (float s in decoded) sumSquares += s * s;
                measured += decoded.Length;
            }
        }

        // 64 kbps at 50 packets/s is 160 bytes a packet on average; VBR spends less on a pure tone.
        double average = sizes.Average();
        Assert.InRange(average, 40, 400);
        double rms = Math.Sqrt(sumSquares / measured);
        Assert.InRange(rms, 0.5 / Math.Sqrt(2) * 0.7, 0.5 / Math.Sqrt(2) * 1.3);
    }

    [Fact]
    public void Silence_encodes_to_tiny_packets()
    {
        using var encoder = new OpusAudioEncoder();
        var packet = new byte[OpusAudioEncoder.MaxPacketBytes];
        var silence = new float[StereoFramer.FrameFloats];
        var sizes = new List<int>();
        for (int f = 0; f < 20; f++) sizes.Add(encoder.Encode(silence, packet));

        Assert.All(sizes, n => Assert.InRange(n, 1, OpusAudioEncoder.MaxPacketBytes));
        Assert.True(sizes.Skip(5).Average() < 20, $"silent packets average {sizes.Skip(5).Average()} bytes");
    }

    [Fact]
    public void Only_whole_20_ms_stereo_frames_are_accepted()
    {
        using var encoder = new OpusAudioEncoder();
        Assert.Throws<ArgumentException>(() => encoder.Encode(new float[N], new byte[OpusAudioEncoder.MaxPacketBytes]));
    }
}
