using System.Threading.Channels;

namespace DeskBridge.Agent.Core.Audio;

/// <summary>
/// Listen (A1) on the agent: captures the default output device while the relay says a controller listens
/// (<c>host:listen</c>), cuts 20 ms stereo frames, encodes Opus and hands each packet to <c>sendPacket</c>.
/// <para>
/// State changes (on/off, device change, capture errors, retries) run one at a time on a private work queue, so
/// <see cref="SetListening"/> never blocks the relay event loop and the capture is never started and stopped
/// concurrently. Samples are framed and encoded on the capture's own thread, inside a per-capture session that is
/// closed before the capture stops, so a late callback of an old capture cannot reach the encoder of a new one.
/// </para>
/// <para>
/// Silence: a capture that delivers nothing sends nothing. Digitally silent frames (an app holding a silent stream
/// open) are sent for <see cref="SilenceHangoverFrames"/> frames, so the controller's decoder settles on silence in
/// step with the encoder, and then suppressed (not encoded) until sound returns.
/// </para>
/// </summary>
public sealed class ListenController : IDisposable
{
    /// <summary>Default-device notifications come in bursts (one per role); restart once they settle.</summary>
    public static readonly TimeSpan DeviceChangeSettle = TimeSpan.FromMilliseconds(300);

    public static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>Silent frames still sent after sound stops (100 ms).</summary>
    public const int SilenceHangoverFrames = 5;

    /// <summary>A frame whose samples are all within this of zero (below -96 dBFS) counts as silent.</summary>
    public const float SilenceThreshold = 1f / 65536;

    private readonly IAudioCapture _capture;
    private readonly Func<IAudioEncoder> _encoderFactory;
    private readonly Action<byte[]> _sendPacket;
    private readonly Action<string> _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action<Action> _dispatch;
    private readonly Channel<Action>? _queue;
    private readonly Task? _worker;

    // Owned by the work queue.
    private bool _wanted;
    private bool _disposed;
    private Session? _session;
    private CancellationTokenSource? _pending;
    private int _failures;

    private int _nextSeq = -1;
    private int _disposeStarted;

    /// <param name="sendPacket">Called on the capture thread with each encoded audio packet; must not block.</param>
    /// <param name="dispatch">Tests: runs state changes inline instead of on the private work queue.</param>
    /// <param name="delay">Tests: replaces Task.Delay for retries and the device-change settle time.</param>
    public ListenController(
        IAudioCapture capture,
        Func<IAudioEncoder> encoderFactory,
        Action<byte[]> sendPacket,
        Action<string> log,
        Action<Action>? dispatch = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _capture = capture;
        _encoderFactory = encoderFactory;
        _sendPacket = sendPacket;
        _log = log;
        _delay = delay ?? Task.Delay;
        if (dispatch is null)
        {
            var queue = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
            _queue = queue;
            _dispatch = a => queue.Writer.TryWrite(a);
            _worker = Task.Run(WorkLoopAsync);
        }
        else
        {
            _dispatch = dispatch;
        }
        _capture.DefaultDeviceChanged += OnDefaultDeviceChanged;
    }

    /// <summary>True while a capture is running (read from any thread; for diagnostics and tests).</summary>
    public bool IsCapturing => Volatile.Read(ref _session) is not null;

    /// <summary>
    /// Applies the relay's <c>host:listen</c> state, or <c>false</c> when the relay connection drops. Idempotent and
    /// non-blocking; safe from any thread.
    /// </summary>
    public void SetListening(bool on) => _dispatch(() => Apply(on));

    private void OnDefaultDeviceChanged() => _dispatch(() =>
    {
        if (_disposed || !_wanted) return;
        Schedule(DeviceChangeSettle, RestartForNewDevice);
    });

    private async Task WorkLoopAsync()
    {
        await foreach (Action work in _queue!.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                _log($"Listen error: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void Apply(bool on)
    {
        if (_disposed) return;
        if (on == _wanted)
        {
            // Repeated on (e.g. after a re-register): try now if nothing runs and no retry is due.
            if (on && _session is null && _pending is null) TryStart(StartKind.Fresh);
            return;
        }
        _wanted = on;
        if (on)
        {
            _failures = 0;
            TryStart(StartKind.Fresh);
        }
        else
        {
            CancelPending();
            StopSession();
            _log("Listen stopped.");
        }
    }

    private enum StartKind { Fresh, Retry, DeviceChange }

    private void TryStart(StartKind kind)
    {
        CancelPending();
        StopSession();
        Session session;
        try
        {
            session = new Session(this, _encoderFactory());
        }
        catch (Exception ex)
        {
            _wanted = false;
            _log($"Listen unavailable: Opus encoder failed ({ex.GetType().Name}: {ex.Message}).");
            return;
        }

        string description;
        try
        {
            description = _capture.Start(session.OnSamples, ex => _dispatch(() => OnCaptureStopped(session, ex)));
        }
        catch (Exception ex)
        {
            session.Close();
            OnCaptureFailed(ex);
            return;
        }

        Volatile.Write(ref _session, session);
        string message = kind switch
        {
            StartKind.DeviceChange => $"Listen: default output changed, capturing {description}.",
            _ when _failures > 0 => $"Listen: capture recovered, capturing {description}.",
            _ => $"Listen started: capturing {description}.",
        };
        _log(message);
    }

    private void RestartForNewDevice()
    {
        _failures = 0;
        TryStart(StartKind.DeviceChange);
    }

    private void OnCaptureStopped(Session session, Exception? error)
    {
        if (_disposed || !ReferenceEquals(session, _session)) return;
        StopSession();
        if (!_wanted) return;
        if (session.DeliveredAudio) _failures = 0;
        OnCaptureFailed(error ?? new InvalidOperationException("capture ended"));
    }

    private void OnCaptureFailed(Exception error)
    {
        _failures++;
        TimeSpan delay = TimeSpan.FromTicks(Math.Min(
            MaxRetryDelay.Ticks,
            FirstRetryDelay.Ticks << Math.Min(_failures - 1, 10)));
        // Once per failure streak: a missing device must not fill the log.
        if (_failures == 1) _log($"Listen: cannot capture audio ({error.GetType().Name}: {error.Message}). Retrying.");
        Schedule(delay, () =>
        {
            if (_wanted && _session is null) TryStart(StartKind.Retry);
        });
    }

    private void Schedule(TimeSpan delay, Action action)
    {
        CancelPending();
        var cts = new CancellationTokenSource();
        _pending = cts;
        _ = RunLaterAsync();

        async Task RunLaterAsync()
        {
            try
            {
                await _delay(delay, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            _dispatch(() =>
            {
                if (_disposed || !ReferenceEquals(_pending, cts)) return;
                _pending = null;
                action();
            });
        }
    }

    private void CancelPending()
    {
        CancellationTokenSource? pending = _pending;
        _pending = null;
        pending?.Cancel();
    }

    private void StopSession()
    {
        Session? session = _session;
        if (session is null) return;
        Volatile.Write(ref _session, null);
        session.Close();
        try
        {
            _capture.Stop();
        }
        catch (Exception ex)
        {
            _log($"Listen: stopping capture failed ({ex.GetType().Name}: {ex.Message}).");
        }
    }

    private uint NextSeq() => unchecked((uint)Interlocked.Increment(ref _nextSeq));

    /// <summary>Stops capturing (logging "Listen stopped." if it was on) and stops reacting to anything.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0) return;
        _capture.DefaultDeviceChanged -= OnDefaultDeviceChanged;
        _dispatch(() =>
        {
            bool wasOn = _wanted;
            _wanted = false;
            CancelPending();
            StopSession();
            _disposed = true;
            if (wasOn) _log("Listen stopped.");
        });
        if (_queue is not null)
        {
            _queue.Writer.TryComplete();
            _worker!.Wait(TimeSpan.FromSeconds(3));
        }
    }

    /// <summary>One capture run: framer, encoder and silence state, touched only by that capture's thread.</summary>
    private sealed class Session(ListenController owner, IAudioEncoder encoder)
    {
        private readonly object _gate = new();
        private readonly StereoFramer _framer = new();
        private readonly byte[] _opus = new byte[OpusAudioEncoder.MaxPacketBytes];
        private bool _closed;
        private bool _reportedError;
        private int _silentRun;

        /// <summary>The capture produced at least one frame (so a later failure starts a new retry streak).</summary>
        public bool DeliveredAudio { get; private set; }

        public void OnSamples(ReadOnlySpan<float> interleaved, AudioFormat format)
        {
            lock (_gate)
            {
                if (_closed) return;
                try
                {
                    if (format.SampleRate != AudioPacketCodec.SampleRate)
                    {
                        ReportOnce($"Listen: ignoring {format.SampleRate} Hz audio (expected {AudioPacketCodec.SampleRate} Hz).");
                        return;
                    }
                    _framer.Push(interleaved, format, EncodeFrame);
                }
                catch (Exception ex)
                {
                    // Never throw into the capture thread.
                    ReportOnce($"Listen: encoding failed ({ex.GetType().Name}: {ex.Message}).");
                }
            }
        }

        private void EncodeFrame(ReadOnlySpan<float> frame)
        {
            DeliveredAudio = true;
            if (IsSilent(frame))
            {
                if (_silentRun >= SilenceHangoverFrames) return;
                _silentRun++;
            }
            else
            {
                _silentRun = 0;
            }
            int n = encoder.Encode(frame, _opus);
            if (n <= 0) return;
            owner._sendPacket(AudioPacketCodec.Encode(owner.NextSeq(), _opus.AsSpan(0, n)));
        }

        private static bool IsSilent(ReadOnlySpan<float> frame)
        {
            foreach (float s in frame)
            {
                if (s > SilenceThreshold || s < -SilenceThreshold) return false;
            }
            return true;
        }

        private void ReportOnce(string message)
        {
            if (_reportedError) return;
            _reportedError = true;
            owner._log(message);
        }

        public void Close()
        {
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                encoder.Dispose();
            }
        }
    }
}
