using DeskBridge.Agent.Core.Audio;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Audio;

public class StereoFramerTests
{
    private const int N = StereoFramer.SamplesPerChannel;

    private static AudioFormat Format(int channels, uint mask = 0) => new(48000, channels, mask);

    [Fact]
    public void Frames_are_20_ms_of_48_kHz_stereo()
    {
        Assert.Equal(960, StereoFramer.SamplesPerChannel);
        Assert.Equal(1920, StereoFramer.FrameFloats);
    }

    [Fact]
    public void Stereo_passes_through_and_the_remainder_carries_across_calls()
    {
        var framer = new StereoFramer();
        var frames = new List<float[]>();
        float[] input = new float[(N + 40) * 2];
        for (int i = 0; i < input.Length; i++) input[i] = (i % 200) / 1000f;

        // Odd-sized chunks, including one that splits a sample frame boundary at a channel multiple.
        int[] chunks = [7 * 2, 500 * 2, 1 * 2, 452 * 2, 40 * 2];
        int p = 0;
        foreach (int c in chunks)
        {
            framer.Push(input.AsSpan(p, c), Format(2), f => frames.Add(f.ToArray()));
            p += c;
        }

        float[] frame = Assert.Single(frames);
        Assert.Equal(input[..StereoFramer.FrameFloats], frame);
        Assert.Equal(40, framer.PendingSamples);
    }

    [Fact]
    public void One_sample_short_of_a_frame_emits_nothing_until_the_last_sample_arrives()
    {
        var framer = new StereoFramer();
        int count = 0;
        framer.Push(new float[(N - 1) * 2], Format(2), _ => count++);
        Assert.Equal(0, count);
        framer.Push(new float[2], Format(2), _ => count++);
        Assert.Equal(1, count);
        Assert.Equal(0, framer.PendingSamples);
    }

    [Fact]
    public void Mono_is_duplicated_to_both_sides()
    {
        var framer = new StereoFramer();
        float[]? frame = null;
        float[] mono = Enumerable.Range(0, N).Select(i => i / (float)N).ToArray();
        framer.Push(mono, Format(1), f => frame = f.ToArray());

        Assert.NotNull(frame);
        for (int i = 0; i < N; i++)
        {
            Assert.Equal(mono[i], frame[2 * i]);
            Assert.Equal(mono[i], frame[(2 * i) + 1]);
        }
    }

    [Fact]
    public void Default_5_1_downmix_keeps_the_centre_and_surrounds_and_drops_lfe()
    {
        // FL FR FC LFE BL BR
        float[] one = [0.1f, 0.2f, 0.3f, 0.9f, 0.4f, 0.5f];
        float[] input = Enumerable.Repeat(one, N).SelectMany(x => x).ToArray();
        float[]? frame = null;
        new StereoFramer().Push(input, Format(6), f => frame = f.ToArray());

        Assert.NotNull(frame);
        const float k = 0.70710678f;
        Assert.Equal(0.1f + (0.3f * k) + (0.4f * k), frame[0], 5);
        Assert.Equal(0.2f + (0.3f * k) + (0.5f * k), frame[1], 5);
    }

    [Fact]
    public void Explicit_mask_places_channels_in_speaker_bit_order()
    {
        // 7.1 surround: FL FR FC LFE BL BR SL SR; only the side-left channel carries signal.
        float[] one = [0, 0, 0, 0, 0, 0, 0.5f, 0];
        float[] input = Enumerable.Repeat(one, N).SelectMany(x => x).ToArray();
        float[]? frame = null;
        new StereoFramer().Push(input, Format(8, 0x63F), f => frame = f.ToArray());

        Assert.NotNull(frame);
        Assert.Equal(0.5f * 0.70710678f, frame[0], 5);
        Assert.Equal(0f, frame[1]);
    }

    [Fact]
    public void Unknown_layout_takes_the_first_two_channels()
    {
        (float[] left, float[] right) = StereoFramer.DownmixGains(10, 0);
        Assert.Equal(1f, left[0]);
        Assert.Equal(1f, right[1]);
        Assert.Equal(1f, left.Sum());
        Assert.Equal(1f, right.Sum());
    }

    [Fact]
    public void Output_is_clamped_and_nan_becomes_zero()
    {
        var input = new float[N * 2];
        input[0] = 3f;
        input[1] = float.NaN;
        input[2] = -2f;
        float[]? frame = null;
        new StereoFramer().Push(input, Format(2), f => frame = f.ToArray());

        Assert.NotNull(frame);
        Assert.Equal(1f, frame[0]);
        Assert.Equal(0f, frame[1]);
        Assert.Equal(-1f, frame[2]);
    }

    [Fact]
    public void Reset_drops_the_partial_frame()
    {
        var framer = new StereoFramer();
        framer.Push(new float[100 * 2], Format(2), _ => { });
        Assert.Equal(100, framer.PendingSamples);
        framer.Reset();
        Assert.Equal(0, framer.PendingSamples);
    }

    [Fact]
    public void A_trailing_partial_sample_frame_is_ignored()
    {
        var framer = new StereoFramer();
        framer.Push(new float[7], Format(2), _ => { });
        Assert.Equal(3, framer.PendingSamples);
    }

    [Fact]
    public void Zero_channels_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StereoFramer().Push(new float[4], Format(0), _ => { }));
    }
}
