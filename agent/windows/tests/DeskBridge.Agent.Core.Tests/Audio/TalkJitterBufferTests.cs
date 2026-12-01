using DeskBridge.Agent.Core.Audio;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Audio;

public class TalkJitterBufferTests
{
    private static float[] Ramp(int start, int count) => Enumerable.Range(start, count).Select(i => (float)i).ToArray();

    [Fact]
    public void Waits_for_the_target_then_plays_in_order()
    {
        var b = new TalkJitterBuffer(targetSamples: 100, maxSamples: 300);
        var out1 = new float[40];
        b.Write(Ramp(1, 60));
        b.Read(out1);
        Assert.All(out1, s => Assert.Equal(0f, s));
        Assert.Equal(60, b.Count);

        b.Write(Ramp(61, 60));
        b.Read(out1);
        Assert.Equal(Ramp(1, 40), out1);
        b.Read(out1);
        Assert.Equal(Ramp(41, 40), out1);
        Assert.Equal(40, b.Count);
        Assert.Equal(0, b.Underruns);
    }

    [Fact]
    public void An_underrun_pads_with_silence_and_waits_for_the_target_again()
    {
        var b = new TalkJitterBuffer(100, 300);
        b.Write(Ramp(1, 120));
        var out1 = new float[100];
        b.Read(out1);
        var out2 = new float[50];
        b.Read(out2);
        Assert.Equal(Ramp(101, 20), out2[..20]);
        Assert.All(out2[20..], s => Assert.Equal(0f, s));
        Assert.Equal(1, b.Underruns);

        b.Write(Ramp(500, 50));
        b.Read(out2);
        Assert.All(out2, s => Assert.Equal(0f, s));
        Assert.Equal(1, b.Underruns);
        b.Write(Ramp(550, 50));
        b.Read(out2);
        Assert.Equal(Ramp(500, 50), out2);
    }

    [Fact]
    public void More_than_the_maximum_drops_the_oldest_down_to_the_target()
    {
        var b = new TalkJitterBuffer(100, 300);
        b.Write(Ramp(0, 250));
        b.Write(Ramp(250, 100));
        Assert.Equal(100, b.Count);
        Assert.Equal(250, b.DroppedSamples);
        var out1 = new float[100];
        b.Read(out1);
        Assert.Equal(Ramp(250, 100), out1);
    }

    [Fact]
    public void Wraps_around_the_ring_many_times()
    {
        var b = new TalkJitterBuffer(960, 9600);
        var out1 = new float[441];
        int written = 0, read = 0;
        for (int i = 0; i < 400; i++)
        {
            b.Write(Ramp(written, 960));
            written += 960;
            while (b.Count >= out1.Length + 960)
            {
                b.Read(out1);
                Assert.Equal(Ramp(read, out1.Length), out1);
                read += out1.Length;
            }
        }
        Assert.Equal(0, b.Underruns);
        Assert.Equal(0, b.DroppedSamples);
    }

    [Fact]
    public void Clear_empties_and_rebuffers_and_bad_sizes_are_refused()
    {
        var b = new TalkJitterBuffer(10, 20);
        b.Write(Ramp(1, 15));
        b.Clear();
        Assert.Equal(0, b.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => new TalkJitterBuffer(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TalkJitterBuffer(10, 5));
    }
}
