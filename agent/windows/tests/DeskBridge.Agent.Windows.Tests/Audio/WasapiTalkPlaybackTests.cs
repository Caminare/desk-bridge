using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DeskBridge.Agent.Core.Audio;
using DeskBridge.Agent.Windows.Audio;
using NAudio.Wave;
using Xunit;

namespace DeskBridge.Agent.Windows.Tests.Audio;

public sealed class WasapiTalkPlaybackTests
{
    private static TalkSamplesSource Constant(float value) => span => span.Fill(value);

    [Fact]
    public void Float_mix_at_48_kHz_copies_mono_to_every_channel()
    {
        var converter = new TalkMixConverter(new WaveFormatExtensible(48000, 32, 2));
        Assert.False(converter.Resampling);
        var buffer = new byte[480 * 8 + 3];
        Assert.Equal(buffer.Length, converter.Fill(Constant(0.25f), buffer));
        float[] samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, 480 * 8)).ToArray();
        Assert.All(samples, s => Assert.Equal(0.25f, s));
        Assert.All(buffer[^3..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void Pcm16_mix_with_six_channels_is_scaled_and_clipped()
    {
        var converter = new TalkMixConverter(new WaveFormat(48000, 16, 6));
        var buffer = new byte[100 * 12];
        converter.Fill(Constant(0.5f), buffer);
        Assert.Equal(16384, BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(10)));
        converter.Fill(Constant(2f), buffer);
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(0)));
        converter.Fill(Constant(-2f), buffer);
        Assert.Equal(short.MinValue, BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(1198)));
    }

    [Fact]
    public void A_44_1_kHz_mix_is_resampled_and_keeps_the_level()
    {
        var converter = new TalkMixConverter(new WaveFormatExtensible(44100, 32, 2));
        Assert.True(converter.Resampling);
        long pulled = 0;
        TalkSamplesSource source = span =>
        {
            pulled += span.Length;
            span.Fill(0.5f);
        };
        var buffer = new byte[441 * 8]; // 10 ms
        for (int i = 0; i < 20; i++) converter.Fill(source, buffer);
        float[] last = MemoryMarshal.Cast<byte, float>(buffer).ToArray();
        Assert.All(last, s => Assert.InRange(s, 0.49f, 0.51f));
        // 200 ms out at 44.1 kHz pulls about 200 ms at 48 kHz (plus the filter's look-ahead).
        Assert.InRange(pulled, 9000, 12000);
    }

    [Fact]
    public void A_throwing_source_plays_silence_and_odd_formats_are_refused()
    {
        var converter = new TalkMixConverter(WaveFormat.CreateIeeeFloatWaveFormat(48000, 1));
        var buffer = new byte[64];
        Array.Fill(buffer, (byte)0x7F);
        converter.Fill(_ => throw new InvalidOperationException("boom"), buffer);
        Assert.All(buffer, b => Assert.Equal(0, b));
        Assert.Throws<NotSupportedException>(() => new TalkMixConverter(new WaveFormat(48000, 8, 2)));
    }

    /// <summary>CI runners have no VB-CABLE: the probe says so and Start fails with a clear error instead of hanging.</summary>
    [Fact]
    public void Without_a_matching_device_the_probe_is_false_and_start_throws()
    {
        using var playback = new WasapiTalkPlayback("DeskBridge test device that does not exist");
        Assert.False(playback.DevicePresent());
        Exception ex = Assert.ThrowsAny<Exception>(() => playback.Start(Constant(0), _ => { }));
        Assert.True(ex is InvalidOperationException or COMException, ex.GetType().Name);
        playback.Stop();
        playback.Dispose();
        playback.Dispose();
        Assert.False(playback.DevicePresent());
    }
}
