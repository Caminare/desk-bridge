using System.Threading.Channels;

namespace DeskBridge.Agent.Core.Audio;

/// <summary>
/// Talk (A2) on the agent: while the relay says a controller talks (<c>host:talk</c>), plays the controller's
/// microphone into the virtual cable's input, so meeting apps can use the cable's output as a microphone.
/// <para>
/// Like <see cref="ListenController"/>, state changes (on/off, device changes, playback errors, retries) run one at a
/// time on a private work queue, so <see cref="SetTalking"/> never blocks the relay event loop. Packets arrive on the
/// receiving thread (<see cref="OnPacket"/>) and are decoded there into the current session's jitter buffer; the
/// playback thread reads from it. A session is closed before its playback stops, so a late packet cannot reach a new
/// session's decoder.
/// </para>
/// <para>
/// Loss: a gap of up to <see cref="MaxConcealedPackets"/> packets is filled with Opus packet loss concealment; a
/// longer gap resets the decoder (the jitter buffer has run dry by then anyway). Late or repeated packets are dropped.
/// </para>
/// </summary>
public sealed class TalkController : IDisposable
{
    public const int MaxConcealedPackets = 3;

    /// <summary>Device notifications come in bursts; look again once they settle.</summary>
    public static readonly TimeSpan DeviceChangeSettle = TimeSpan.FromMilliseconds(500);

    public static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly ITalkPlayback _playback;
    private readonly Func<ITalkDecoder> _decoderFactory;
    private readonly TalkOptions _options;
    private readonly Action<bool> _deviceChanged;
    private readonly Action<string> _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action<Action> _dispatch;
    private readonly Channel<Action>? _queue;
    private readonly Task? _worker;

    // Owned by the work queue.
    private bool _wanted;
    private bool _disposed;
    private CancellationTokenSource? _pending;
    private CancellationTokenSource? _devicePending;
    private int _failures;

    private Session? _session;
    private int _lastDevice = -1;
    private int _disposeStarted;

    /// <param name="deviceChanged">Called on the work queue when the cable appears (<c>true</c>) or goes away, after
    /// <see cref="DevicePresent"/> reported the other value; the host sends <c>host:update { talkDevice }</c>.</param>
    /// <param name="dispatch">Tests: runs state changes inline instead of on the private work queue.</param>
    /// <param name="delay">Tests: replaces Task.Delay for retries and the device-change settle time.</param>
    public TalkController(
        ITalkPlayback playback,
        Func<ITalkDecoder> decoderFactory,
        TalkOptions options,
        Action<bool> deviceChanged,
        Action<string> log,
        Action<Action>? dispatch = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _playback = playback;
        _decoderFactory = decoderFactory;
        _options = options;
        _deviceChanged = deviceChanged;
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
        _playback.DevicesChanged += OnDevicesChanged;
    }

    /// <summary>True while playback runs (any thread; diagnostics and tests).</summary>
    public bool IsPlaying => Volatile.Read(ref _session) is not null;

    /// <summary>
    /// Whether the cable is present, for <c>host:register</c> (any thread, never throws). Remembers the answer, so a
    /// later device change is reported through <c>deviceChanged</c> only when it differs from what the relay was told.
    /// </summary>
    public bool DevicePresent()
    {
        bool present = SafeDevicePresent();
        Volatile.Write(ref _lastDevice, present ? 1 : 0);
        return present;
    }

    /// <summary>Applies <c>host:talk</c>, or <c>false</c> when the relay connection drops. Non-blocking, any thread.</summary>
    public void SetTalking(bool on) => _dispatch(() => Apply(on));

    /// <summary>
    /// A binary message from a controller (relay or direct connection), on the receiving thread. Dropped unless Talk
    /// is playing and it is a valid mono audio packet. Never throws.
    /// </summary>
    public void OnPacket(byte[] message) => Volatile.Read(ref _session)?.OnPacket(message);

    private void OnDevicesChanged() => _dispatch(() =>
    {
        if (_disposed) return;
        CancellationTokenSource? old = _devicePending;
        old?.Cancel();
        var cts = new CancellationTokenSource();
        _devicePending = cts;
        _ = RunLaterAsync(cts, DeviceChangeSettle, () =>
        {
            if (!ReferenceEquals(_devicePending, cts)) return;
            _devicePending = null;
            CheckDevice();
        });
    });

    private void CheckDevice()
    {
        bool present = SafeDevicePresent();
        int now = present ? 1 : 0;
        int before = Interlocked.Exchange(ref _lastDevice, now);
        if (before == now) return;
        _log(present ? "Talk: the virtual cable is now available." : "Talk: the virtual cable went away.");
        try
        {
            _deviceChanged(present);
        }
        catch (Exception ex)
        {
            _log($"Talk: reporting the cable failed ({ex.GetType().Name}: {ex.Message}).");
        }
        // A wanted Talk waiting on a retry tries again now that the cable is back.
        if (present && _wanted && _session is null)
        {
            _failures = 0;
            TryStart();
        }
    }

    private bool SafeDevicePresent()
    {
        try
        {
            return _playback.DevicePresent();
        }
        catch (Exception)
        {
            return false;
        }
    }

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
                _log($"Talk error: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void Apply(bool on)
    {
        if (_disposed) return;
        if (on == _wanted)
        {
            if (on && _session is null && _pending is null) TryStart();
            return;
        }
        _wanted = on;
        if (on)
        {
            _failures = 0;
            TryStart();
        }
        else
        {
            CancelPending();
            StopSession(log: true);
        }
    }

    private void TryStart()
    {
        CancelPending();
        StopSession(log: false);
        Session session;
        try
        {
            session = new Session(this, _decoderFactory(), new TalkJitterBuffer(_options.TargetSamples, _options.MaxSamples));
        }
        catch (Exception ex)
        {
            _wanted = false;
            _log($"Talk unavailable: Opus decoder failed ({ex.GetType().Name}: {ex.Message}).");
            return;
        }

        string description;
        try
        {
            description = _playback.Start(session.Fill, ex => _dispatch(() => OnPlaybackStopped(session, ex)));
        }
        catch (Exception ex)
        {
            session.Close();
            OnPlaybackFailed(ex);
            return;
        }

        Volatile.Write(ref _session, session);
        _log(_failures > 0
            ? $"Talk: playback recovered, playing into {description}."
            : $"Talk started: playing into {description} (buffer {_options.TargetMs}-{_options.MaxMs} ms).");
    }

    private void OnPlaybackStopped(Session session, Exception? error)
    {
        if (_disposed || !ReferenceEquals(session, _session)) return;
        StopSession(log: false);
        if (!_wanted) return;
        OnPlaybackFailed(error ?? new InvalidOperationException("playback ended"));
    }

    private void OnPlaybackFailed(Exception error)
    {
        _failures++;
        TimeSpan delay = TimeSpan.FromTicks(Math.Min(
            MaxRetryDelay.Ticks,
            FirstRetryDelay.Ticks << Math.Min(_failures - 1, 10)));
        if (_failures == 1) _log($"Talk: cannot play into the virtual cable ({error.GetType().Name}: {error.Message}). Retrying.");
        CancelPending();
        var cts = new CancellationTokenSource();
        _pending = cts;
        _ = RunLaterAsync(cts, delay, () =>
        {
            if (!ReferenceEquals(_pending, cts)) return;
            _pending = null;
            if (_wanted && _session is null) TryStart();
        });
    }

    private async Task RunLaterAsync(CancellationTokenSource cts, TimeSpan delay, Action action)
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
            if (!_disposed) action();
        });
    }

    private void CancelPending()
    {
        CancellationTokenSource? pending = _pending;
        _pending = null;
        pending?.Cancel();
    }

    private void StopSession(bool log)
    {
        Session? session = _session;
        if (session is null)
        {
            if (log) _log("Talk stopped.");
            return;
        }
        Volatile.Write(ref _session, null);
        session.Close();
        try
        {
            _playback.Stop();
        }
        catch (Exception ex)
        {
            _log($"Talk: stopping playback failed ({ex.GetType().Name}: {ex.Message}).");
        }
        if (log) _log($"Talk stopped ({session.Summary()}).");
    }

    /// <summary>Stops playback and stops reacting to anything.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0) return;
        _playback.DevicesChanged -= OnDevicesChanged;
        _dispatch(() =>
        {
            bool wasOn = _wanted;
            _wanted = false;
            CancelPending();
            _devicePending?.Cancel();
            _devicePending = null;
            StopSession(log: wasOn);
            _disposed = true;
        });
        if (_queue is not null)
        {
            _queue.Writer.TryComplete();
            _worker!.Wait(TimeSpan.FromSeconds(3));
        }
    }

    /// <summary>One playback run: decoder and jitter buffer, fed by the receiving thread, read by the playback thread.</summary>
    private sealed class Session(TalkController owner, ITalkDecoder decoder, TalkJitterBuffer buffer)
    {
        private readonly object _gate = new();
        private readonly float[] _pcm = new float[OpusTalkDecoder.MaxFrameSamples];
        private bool _closed;
        private bool _reportedError;
        private uint? _lastSeq;
        private long _decoded;
        private long _concealed;
        private long _rejected;

        public void OnPacket(byte[] message)
        {
            lock (_gate)
            {
                if (_closed) return;
                try
                {
                    if (!AudioPacketCodec.TryParse(message, out ParsedAudioPacket? packet) || packet.Header.Ch != 1.0)
                    {
                        _rejected++;
                        return;
                    }
                    if (_lastSeq is { } last)
                    {
                        uint gap = unchecked(packet.Seq - last);
                        // Repeated, or older than the last one played (wrapped distance over half the range).
                        if (gap == 0 || gap > int.MaxValue) return;
                        uint lost = gap - 1;
                        int frame = (int)Math.Round(packet.Header.Dur!.Value * OpusTalkDecoder.SampleRate / 1000);
                        if (lost > 0)
                        {
                            if (lost <= MaxConcealedPackets && frame is >= 120 and <= OpusTalkDecoder.MaxFrameSamples)
                            {
                                for (uint i = 0; i < lost; i++)
                                {
                                    int n = decoder.Conceal(_pcm, frame);
                                    if (n > 0) buffer.Write(_pcm.AsSpan(0, n));
                                    _concealed++;
                                }
                            }
                            else
                            {
                                decoder.Reset();
                            }
                        }
                    }
                    _lastSeq = packet.Seq;
                    int samples = decoder.Decode(message.AsSpan(packet.PayloadOffset, packet.PayloadLength), _pcm);
                    if (samples > 0) buffer.Write(_pcm.AsSpan(0, samples));
                    _decoded++;
                }
                catch (Exception ex)
                {
                    // A corrupt packet must not reach the receive loop; the next one is decoded as usual.
                    _rejected++;
                    if (!_reportedError)
                    {
                        _reportedError = true;
                        owner._log($"Talk: decoding failed ({ex.GetType().Name}: {ex.Message}).");
                    }
                }
            }
        }

        public void Fill(Span<float> mono48k) => buffer.Read(mono48k);

        public string Summary()
        {
            lock (_gate)
            {
                return $"{_decoded} packets, {_concealed} concealed, {_rejected} rejected, "
                       + $"{buffer.Underruns} underruns, {buffer.DroppedSamples * 1000 / OpusTalkDecoder.SampleRate} ms dropped";
            }
        }

        public void Close()
        {
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                decoder.Dispose();
                buffer.Clear();
            }
        }
    }
}
