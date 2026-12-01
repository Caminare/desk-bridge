using DeskBridge.Agent.Core.Audio;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Audio;

public class TalkControllerTests
{
    private const int Frame = 960;

    private sealed class FakePlayback : ITalkPlayback
    {
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public int FailNextStarts { get; set; }
        public bool Present { get; set; } = true;
        public bool ThrowOnProbe { get; set; }
        public TalkSamplesSource? Source { get; private set; }
        public Action<Exception?>? OnStopped { get; private set; }

        public event Action? DevicesChanged;

        private int _probes;

        public int Probes => Volatile.Read(ref _probes);

        public bool DevicePresent()
        {
            Interlocked.Increment(ref _probes);
            return ThrowOnProbe ? throw new InvalidOperationException("audio service down") : Present;
        }

        public string Start(TalkSamplesSource source, Action<Exception?> onStopped)
        {
            Starts++;
            if (FailNextStarts > 0)
            {
                FailNextStarts--;
                throw new InvalidOperationException("no cable");
            }
            Source = source;
            OnStopped = onStopped;
            return "\"CABLE Input\" (48000 Hz, 2 ch)";
        }

        public void Stop()
        {
            Stops++;
            Source = null;
            OnStopped = null;
        }

        public float[] Pull(int samples)
        {
            var buf = new float[samples];
            Source!(buf);
            return buf;
        }

        public void RaiseDevicesChanged() => DevicesChanged?.Invoke();

        public void Dispose()
        {
        }
    }

    /// <summary>"Decodes" a packet whose payload is one byte v into 960 samples of value v; concealment gives -1.</summary>
    private sealed class FakeDecoder : ITalkDecoder
    {
        public int Resets { get; private set; }
        public int Concealed { get; private set; }
        public bool Disposed { get; private set; }

        public int Decode(ReadOnlySpan<byte> packet, Span<float> pcm)
        {
            if (packet[0] == 0xFF) throw new InvalidOperationException("corrupt");
            pcm[..Frame].Fill(packet[0]);
            return Frame;
        }

        public int Conceal(Span<float> pcm, int samples)
        {
            Concealed++;
            pcm[..samples].Fill(-1);
            return samples;
        }

        public void Reset() => Resets++;

        public void Dispose() => Disposed = true;
    }

    /// <summary>Delays the test completes. A continuation may run on another thread, so tests wait with <see cref="Complete"/>.</summary>
    private sealed class ManualDelays
    {
        private readonly List<(TimeSpan Delay, TaskCompletionSource Done)> _pending = [];

        public Task Delay(TimeSpan delay, CancellationToken ct)
        {
            var done = new TaskCompletionSource();
            ct.Register(() => done.TrySetCanceled(ct));
            lock (_pending) _pending.Add((delay, done));
            return done.Task;
        }

        public int Count
        {
            get
            {
                lock (_pending) return _pending.Count;
            }
        }

        public TimeSpan LastDelay
        {
            get
            {
                lock (_pending) return _pending[^1].Delay;
            }
        }

        /// <summary>Completes the latest delay and waits until <paramref name="then"/> holds.</summary>
        public void Complete(Func<bool> then)
        {
            TaskCompletionSource done;
            lock (_pending) done = _pending[^1].Done;
            done.SetResult();
            Assert.True(SpinWait.SpinUntil(then, TimeSpan.FromSeconds(5)));
        }
    }

    private sealed class Harness : IDisposable
    {
        public FakePlayback Playback { get; } = new();
        public List<FakeDecoder> Decoders { get; } = [];
        public List<bool> DeviceReports { get; } = [];

        public int ReportCount
        {
            get
            {
                lock (DeviceReports) return DeviceReports.Count;
            }
        }
        public List<string> Log { get; } = [];
        public ManualDelays Delays { get; } = new();
        public TalkController Talk { get; }

        private readonly object _dispatchGate = new();

        public Harness(TalkOptions? options = null)
        {
            Talk = new TalkController(
                Playback,
                () =>
                {
                    var d = new FakeDecoder();
                    Decoders.Add(d);
                    return d;
                },
                options ?? new TalkOptions(TargetMs: 40, MaxMs: 200),
                present =>
                {
                    lock (DeviceReports) DeviceReports.Add(present);
                },
                line =>
                {
                    lock (Log) Log.Add(line);
                },
                dispatch: a =>
                {
                    // Inline, but one at a time: a delay's continuation may run on another thread.
                    lock (_dispatchGate) a();
                },
                delay: Delays.Delay);
        }

        public void Dispose() => Talk.Dispose();
    }

    private static byte[] Packet(uint seq, byte value, int ch = 1) =>
        AudioPacketCodec.Encode(new AudioPacketHeader { HostId = "h", Seq = seq, Sr = 48000, Ch = ch, Dur = 20 }, [value]);

    [Fact]
    public void Plays_decoded_packets_after_the_target_is_queued_and_stops_on_off()
    {
        using var h = new Harness();
        h.Talk.OnPacket(Packet(0, 5));
        Assert.Equal(0, h.Playback.Starts);

        h.Talk.SetTalking(true);
        Assert.True(h.Talk.IsPlaying);
        Assert.Contains(h.Log, l => l.StartsWith("Talk started", StringComparison.Ordinal));

        h.Talk.OnPacket(Packet(1, 5));
        Assert.All(h.Playback.Pull(480), s => Assert.Equal(0f, s)); // 20 of 40 ms queued
        h.Talk.OnPacket(Packet(2, 7));
        Assert.All(h.Playback.Pull(960), s => Assert.Equal(5f, s));
        Assert.All(h.Playback.Pull(960), s => Assert.Equal(7f, s));

        h.Talk.SetTalking(false);
        Assert.False(h.Talk.IsPlaying);
        Assert.Equal(1, h.Playback.Stops);
        Assert.True(h.Decoders[0].Disposed);
        Assert.Contains(h.Log, l => l.StartsWith("Talk stopped (2 packets", StringComparison.Ordinal));
        h.Talk.OnPacket(Packet(3, 9)); // dropped, no session
    }

    [Fact]
    public void Short_gaps_are_concealed_long_gaps_reset_and_late_or_bad_packets_are_dropped()
    {
        using var h = new Harness(new TalkOptions(TargetMs: 20, MaxMs: 1000));
        h.Talk.SetTalking(true);
        FakeDecoder d = h.Decoders[0];

        h.Talk.OnPacket(Packet(uint.MaxValue, 1));
        h.Talk.OnPacket(Packet(2, 2)); // seq wrapped: 0 and 1 lost
        Assert.Equal(2, d.Concealed);
        h.Talk.OnPacket(Packet(1, 9)); // late
        h.Talk.OnPacket(Packet(2, 9)); // repeated
        h.Talk.OnPacket(Packet(3, 3, ch: 2)); // stereo is not Talk
        h.Talk.OnPacket([0x44, 0x03, 0, 1]); // malformed
        h.Talk.OnPacket(Packet(10, 4)); // 7 lost: reset, no concealment
        Assert.Equal(2, d.Concealed);
        Assert.Equal(1, d.Resets);
        h.Talk.OnPacket(Packet(11, 0xFF)); // decoder throws: logged once, not thrown
        h.Talk.OnPacket(Packet(12, 0xFF));
        Assert.Single(h.Log, l => l.StartsWith("Talk: decoding failed", StringComparison.Ordinal));

        float[] played = h.Playback.Pull(960 * 5);
        float[] expected = [.. Enumerable.Repeat(1f, 960), .. Enumerable.Repeat(-1f, 1920), .. Enumerable.Repeat(2f, 960), .. Enumerable.Repeat(4f, 960)];
        Assert.Equal(expected, played);
    }

    [Fact]
    public void A_failed_start_retries_with_backoff_and_a_playback_that_stops_retries_too()
    {
        using var h = new Harness();
        h.Playback.FailNextStarts = 2;
        h.Talk.SetTalking(true);
        Assert.False(h.Talk.IsPlaying);
        Assert.Equal(TimeSpan.FromSeconds(1), h.Delays.LastDelay);
        h.Delays.Complete(() => h.Delays.Count == 2);
        Assert.Equal(TimeSpan.FromSeconds(2), h.Delays.LastDelay);
        h.Delays.Complete(() => h.Talk.IsPlaying);
        Assert.Single(h.Log, l => l.StartsWith("Talk: cannot play", StringComparison.Ordinal));
        Assert.Contains(h.Log, l => l.StartsWith("Talk: playback recovered", StringComparison.Ordinal));

        h.Playback.OnStopped!(new InvalidOperationException("device removed"));
        Assert.False(h.Talk.IsPlaying);
        h.Delays.Complete(() => h.Talk.IsPlaying);
        Assert.Equal(4, h.Playback.Starts);

        h.Talk.SetTalking(false);
        h.Talk.SetTalking(false);
        Assert.False(h.Talk.IsPlaying);
    }

    [Fact]
    public void Device_changes_are_reported_only_when_they_differ_from_what_the_relay_was_told()
    {
        using var h = new Harness();
        h.Playback.Present = false;
        Assert.False(h.Talk.DevicePresent());

        h.Playback.RaiseDevicesChanged();
        h.Playback.RaiseDevicesChanged(); // a burst: only the last settle counts
        Assert.Equal(TalkController.DeviceChangeSettle, h.Delays.LastDelay);
        int probes = h.Playback.Probes;
        h.Delays.Complete(() => h.Playback.Probes > probes);
        Assert.Equal(0, h.ReportCount); // still absent

        h.Playback.Present = true;
        h.Playback.RaiseDevicesChanged();
        h.Delays.Complete(() => h.ReportCount == 1);
        Assert.Equal(new List<bool> { true }, h.DeviceReports);

        h.Playback.ThrowOnProbe = true;
        Assert.False(h.Talk.DevicePresent());
    }

    [Fact]
    public void The_cable_coming_back_restarts_a_wanted_talk_without_waiting_for_the_retry()
    {
        using var h = new Harness();
        Assert.True(h.Talk.DevicePresent());
        h.Playback.Present = false;
        h.Playback.FailNextStarts = 1;
        h.Talk.SetTalking(true);
        Assert.False(h.Talk.IsPlaying);

        h.Playback.RaiseDevicesChanged();
        h.Delays.Complete(() => h.ReportCount == 1);
        Assert.Equal(new List<bool> { false }, h.DeviceReports);

        h.Playback.Present = true;
        h.Playback.RaiseDevicesChanged();
        h.Delays.Complete(() => h.Talk.IsPlaying);
        Assert.Equal(new List<bool> { false, true }, h.DeviceReports);
    }

    [Fact]
    public void Dispose_stops_playback_and_ignores_later_calls()
    {
        var h = new Harness();
        h.Talk.SetTalking(true);
        h.Dispose();
        Assert.Equal(1, h.Playback.Stops);
        Assert.Contains(h.Log, l => l.StartsWith("Talk stopped", StringComparison.Ordinal));
        h.Talk.SetTalking(true);
        h.Talk.OnPacket(Packet(0, 1));
        Assert.Equal(1, h.Playback.Starts);
    }
}
