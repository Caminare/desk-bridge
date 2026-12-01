using Concentus;
using Concentus.Enums;
using DeskBridge.Agent.Core.Audio;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Audio;

public class OpusTalkDecoderTests
{
    private const int Frame = 960;

    [Fact]
    public void Decodes_mono_voip_packets_like_the_browser_sends_and_conceals_a_lost_one()
    {
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        IOpusEncoder encoder = OpusCodecFactory.CreateEncoder(48000, 1, OpusApplication.OPUS_APPLICATION_VOIP, null);
        encoder.Bitrate = 32_000;
        using var decoder = new OpusTalkDecoder();
        var pcm = new float[OpusTalkDecoder.MaxFrameSamples];
        var packet = new byte[1275];
        var input = new float[Frame];
        double sumSquares = 0;
        int measured = 0;

        for (int f = 0; f < 50; f++)
        {
            for (int i = 0; i < Frame; i++) input[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * ((f * Frame) + i) / 48000.0));
            int n = encoder.Encode(input, Frame, packet, packet.Length);
            int samples = decoder.Decode(packet.AsSpan(0, n), pcm);
            Assert.Equal(Frame, samples);
            if (f < 10) continue;
            for (int i = 0; i < samples; i++) sumSquares += pcm[i] * pcm[i];
            measured += samples;
        }
        double rms = Math.Sqrt(sumSquares / measured);
        Assert.InRange(rms, 0.25, 0.45); // a 0.5 sine has an RMS of 0.354

        Assert.Equal(Frame, decoder.Conceal(pcm, Frame));
        decoder.Reset();
        Assert.Throws<ArgumentException>(() => decoder.Decode(ReadOnlySpan<byte>.Empty, pcm));
        Assert.Throws<ArgumentOutOfRangeException>(() => decoder.Conceal(pcm, OpusTalkDecoder.MaxFrameSamples + 1));
    }
}
