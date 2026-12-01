using System.Collections.Concurrent;
using DeskBridge.Agent.Core.Audio;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Audio;

public class ListenControllerTests
{
    private const int N = StereoFramer.SamplesPerChannel;
    private static readonly AudioFormat Stereo48k = new(48000, 2);

    private sealed class FakeCapture : IAudioCapture
    {
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public int Disposals { get; private set; }
        public int FailNextStarts { get; set; }
        public AudioSamplesHandler? OnSamples { get; private set; }
        public Action<Exception?>? OnStopped { get; private set; }
        public bool Running => OnSamples is not null;

        public event Action? DefaultDeviceChanged;

        public string Start(AudioSamplesHandler onSamples, Action<Exception?> onStopped)
        {
            Starts++;
            if (FailNextStarts > 0)
            {
                FailNextStarts--;
                throw new InvalidOperationException("no output device");
            }
            OnSamples = onSamples;
            OnStopped = onStopped;
            return "Fake speakers";
        }

        public void Stop()
        {
            Stops++;
            OnSamples = null;
            OnStopped = null;
        }

        public void Deliver(float[] samples, AudioFormat? format = null) => OnSamples?.Invoke(samples, format ?? Stereo48k);

        public void RaiseDeviceChanged() => DefaultDeviceChanged?.Invoke();

        public bool HasDeviceChangeHandler => DefaultDeviceChanged is not null;

        public void Dispose() => Disposals++;
    }

    /// <summary>Writes [0xA0, frame count] and counts calls.</summary>
    private sealed class FakeAudioEncoder : IAudioEncoder
    {
        public int Encoded { get; private set; }
        public bool Disposed { get; private set; }

        public int Encode(ReadOnlySpan<float> stereoFrame, Span<byte> packet)
        {
            Assert.Equal(StereoFramer.FrameFloats, stereoFrame.Length);
            Encoded++;
            packet[0] = 0xA0;
            packet[1] = (byte)Encoded;
            return 2;
        }

        public void Dispose() => Disposed = true;
    }

    /// <summary>Delays that complete only when the test says so; cancellation is honoured.</summary>
    private sealed class ManualDelays
    {
        public List<(TimeSpan Delay, TaskCompletionSource Done, CancellationToken Token)> Pending { get; } = [];

        public Task Delay(TimeSpan delay, CancellationToken ct)
        {
            var done = new TaskCompletionSource();
            ct.Register(() => done.TrySetCanceled(ct));
            Pending.Add((delay, done, ct));
            return done.Task;
        }

        public (TimeSpan Delay, TaskCompletionSource Done, CancellationToken Token) Last => Pending[^1];
    }

    private sealed class Harness : IDisposable
    {
        public FakeCapture Capture { get; } = new();
        public List<FakeAudioEncoder> Encoders { get; } = [];
        public ConcurrentQueue<byte[]> Packets { get; } = new();
        public List<string> Log { get; } = [];
        public ManualDelays Delays { get; } = new();
        public ListenController Listen { get; }

        public Harness()
        {
            Listen = new ListenController(
                Capture,
                () =>
                {
                    var e = new FakeAudioEncoder();
                    Encoders.Add(e);
                    return e;
                },
                Packets.Enqueue,
                Log.Add,
                dispatch: a => a(),
                delay: Delays.Delay);
        }

        public void Dispose() => Listen.Dispose();
    }

    private static float[] Tone(int samplesPerChannel, float level = 0.25f) =>
        Enumerable.Range(0, samplesPerChannel * 2).Select(i => (i & 2) == 0 ? level : -level).ToArray();

    private static float[] Silence(int samplesPerChannel) => new float[samplesPerChannel * 2];

    private static List<ParsedAudioPacket> Parse(IEnumerable<byte[]> packets) => packets.Select(ParseOne).ToList();

    private static ParsedAudioPacket ParseOne(byte[] packet)
    {
        Assert.True(AudioPacketCodec.TryParse(packet, out ParsedAudioPacket? parsed));
        return parsed;
    }

    /// <summary>
    /// Completes a delay with its continuation run inline. xUnit gives test threads a synchronization context, and an
    /// awaited task completed under one queues its continuation to the thread pool instead, where a busy runner
    /// (other test classes run in parallel) could take longer than the wait below.
    /// </summary>
    private static void Complete(ManualDelays delays, Func<bool> then)
    {
        SynchronizationContext? context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            delays.Last.Done.SetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
        Assert.True(SpinWait.SpinUntil(then, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void On_starts_capture_and_sends_one_packet_per_20_ms_with_increasing_seq()
    {
        using var h = new Harness();
        h.Listen.SetListening(true);

        Assert.Equal(1, h.Capture.Starts);
        Assert.True(h.Listen.IsCapturing);
        Assert.Contains("Listen started: capturing Fake speakers.", h.Log);

        h.Capture.Deliver(Tone(N + 100));
        h.Capture.Deliver(Tone((2 * N) - 100));

        byte[][] sent = h.Packets.ToArray();
        List<ParsedAudioPacket> parsed = Parse(sent);
        Assert.Equal(new uint[] { 0, 1, 2 }, parsed.Select(p => p.Seq));
        Assert.All(parsed, p =>
        {
            Assert.Equal(48000.0, p.Header.Sr);
            Assert.Equal(2.0, p.Header.Ch);
            Assert.Equal(20.0, p.Header.Dur);
            Assert.Null(p.Header.HostId);
        });
        Assert.Equal(new byte[] { 0xA0, 3 }, sent[2][parsed[2].PayloadOffset..]);
    }

    [Fact]
    public void Repeated_on_is_idempotent_and_off_stops_once_with_one_log_line()
    {
        using var h = new Harness();
        h.Listen.SetListening(true);
        h.Listen.SetListening(true);
        Assert.Equal(1, h.Capture.Starts);

        h.Listen.SetListening(false);
        h.Listen.SetListening(false);
        Assert.Equal(1, h.Capture.Stops);
        Assert.False(h.Listen.IsCapturing);
        Assert.Single(h.Log, l => l == "Listen stopped.");
        Assert.True(h.Encoders[0].Disposed);
    }

    [Fact]
    public void Off_or_disconnect_without_listening_does_nothing()
    {
        using var h = new Harness();
        h.Listen.SetListening(false);
        Assert.Equal(0, h.Capture.Starts);
        Assert.Equal(0, h.Capture.Stops);
        Assert.Empty(h.Log);
    }

    [Fact]
    public void A_late_callback_from_a_stopped_capture_sends_nothing()
    {
        using var h = new Harness();
        h.Listen.SetListening(true);
        AudioSamplesHandler stale = h.Capture.OnSamples!;
        h.Listen.SetListening(false);

        stale(Tone(3 * N), Stereo48k);
        Assert.Empty(h.Packets);
    }

    [Fact]
    public void Silence_is_sent_for_the_hangover_then_suppressed_until_sound_returns()
    {
        using var h = new Harness();
        h.Listen.SetListening(true);

        h.Capture.Deliver(Tone(N));
        h.Capture.Deliver(Silence(20 * N));
        Assert.Equal(1 + ListenController.SilenceHangoverFrames, h.Packets.Count);
        Assert.Equal(1 + ListenController.SilenceHangoverFrames, h.Encoders[0].Encoded);

        h.Capture.Deliver(Tone(N));
        List<ParsedAudioPacket> parsed = Parse(h.Packets);
        Assert.Equal(2 + ListenController.SilenceHangoverFrames, parsed.Count);
        // Suppressed frames are not counted: seq has no gap, the controller sees a gap in time only.
        Assert.Equal(Enumerable.Range(0, parsed.Count).Select(i => (uint)i), parsed.Select(p => p.Seq));
    }

    [Fact]
    public void Audio_at_another_sample_rate_is_ignored_and_logged_once()
    {
        using var h = new Harness();
        h.Listen.SetListening(true);
        h.Capture.Deliver(Tone(2 * N), new AudioFormat(44100, 2));
        h.Capture.Deliver(Tone(2 * N), new AudioFormat(44100, 2));

        Assert.Empty(h.Packets);
        Assert.Single(h.Log, l => l.Contains("44100 Hz", StringComparison.Ordinal));
    }

    [Fact]
    public void Default_device_change_restarts_capture_once_after_the_burst_settles()
    {
        using var h = new Harness();
        h.Listen.SetListening(true);
        h.Capture.RaiseDeviceChanged();
        h.Capture.RaiseDeviceChanged();

        Assert.Equal(2, h.Delays.Pending.Count);
        Assert.All(h.Delays.Pending, d => Assert.Equal(ListenController.DeviceChangeSettle, d.Delay));
        Assert.True(h.Delays.Pending[0].Token.IsCancellationRequested);
        Assert.Equal(1, h.Capture.Starts);

        Complete(h.Delays, () => h.Listen.IsCapturing && h.Capture.Starts == 2);
        Assert.Equal(1, h.Capture.Stops);
        Assert.True(h.Listen.IsCapturing);
        Assert.Contains("Listen: default output changed, capturing Fake speakers.", h.Log);
    }

    [Fact]
    public void Device_change_while_not_listening_is_ignored()
    {
        using var h = new Harness();
        h.Capture.RaiseDeviceChanged();
        Assert.Empty(h.Delays.Pending);
        Assert.Equal(0, h.Capture.Starts);
    }

    [Fact]
    public void Off_cancels_a_pending_device_change_restart()
    {
        using var h = new Harness();
        h.Listen.SetListening(true);
        h.Capture.RaiseDeviceChanged();
        h.Listen.SetListening(false);

        Assert.True(h.Delays.Last.Token.IsCancellationRequested);
        Assert.Equal(1, h.Capture.Starts);
    }

    [Fact]
    public void Failed_start_retries_with_backoff_and_logs_once_per_streak()
    {
        using var h = new Harness();
        h.Capture.FailNextStarts = 2;
        h.Listen.SetListening(true);

        Assert.False(h.Listen.IsCapturing);
        Assert.Equal(ListenController.FirstRetryDelay, h.Delays.Last.Delay);
        Complete(h.Delays, () => h.Capture.Starts == 2 && h.Delays.Pending.Count == 2);
        Assert.Equal(ListenController.FirstRetryDelay * 2, h.Delays.Last.Delay);
        Assert.Single(h.Log, l => l.StartsWith("Listen: cannot capture audio", StringComparison.Ordinal));

        Complete(h.Delays, () => h.Listen.IsCapturing);
        Assert.Equal(3, h.Capture.Starts);
        Assert.Contains("Listen: capture recovered, capturing Fake speakers.", h.Log);
    }

    [Fact]
    public void Retry_delay_is_capped()
    {
        using var h = new Harness();
        h.Capture.FailNextStarts = 20;
        h.Listen.SetListening(true);
        for (int i = 1; i <= 10; i++)
        {
            int expected = i + 1;
            Complete(h.Delays, () => h.Delays.Pending.Count == expected);
        }
        Assert.Equal(ListenController.MaxRetryDelay, h.Delays.Last.Delay);
    }

    [Fact]
    public void Capture_that_dies_is_restarted_and_its_session_is_closed()
    {
        using var h = new Harness();
        h.Listen.SetListening(true);
        AudioSamplesHandler old = h.Capture.OnSamples!;
        h.Capture.OnStopped!(new InvalidOperationException("device invalidated"));

        Assert.False(h.Listen.IsCapturing);
        Assert.True(h.Encoders[0].Disposed);
        old(Tone(N), Stereo48k);
        Assert.Empty(h.Packets);

        Complete(h.Delays, () => h.Listen.IsCapturing);
        Assert.Equal(2, h.Capture.Starts);
        h.Capture.Deliver(Tone(N));
        Assert.Single(h.Packets);
    }

    [Fact]
    public void Dispose_while_listening_stops_capture_and_ignores_later_commands()
    {
        var h = new Harness();
        h.Listen.SetListening(true);
        h.Dispose();

        Assert.Equal(1, h.Capture.Stops);
        Assert.Single(h.Log, l => l == "Listen stopped.");
        Assert.False(h.Capture.HasDeviceChangeHandler);

        h.Listen.SetListening(true);
        Assert.Equal(1, h.Capture.Starts);
        Assert.Equal(0, h.Capture.Disposals); // the capture belongs to the caller
    }

    [Fact]
    public async Task Default_work_queue_applies_commands_in_order_off_the_caller_thread()
    {
        var capture = new FakeCapture();
        var log = new ConcurrentQueue<string>();
        var listen = new ListenController(capture, () => new FakeAudioEncoder(), _ => { }, log.Enqueue);
        listen.SetListening(true);
        listen.SetListening(false);
        listen.SetListening(true);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (capture.Starts < 2 && DateTime.UtcNow < deadline) await Task.Delay(5);
        Assert.Equal(2, capture.Starts);
        Assert.Equal(1, capture.Stops);

        listen.Dispose();
        Assert.Equal(2, capture.Stops);
        Assert.False(capture.Running);
        Assert.Equal(2, log.Count(l => l == "Listen stopped."));
    }
}
