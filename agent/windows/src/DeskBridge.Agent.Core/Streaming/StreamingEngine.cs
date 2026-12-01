using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using DeskBridge.Agent.Core.Cursor;
using DeskBridge.Agent.Core.Relay;
using DeskBridge.Agent.Core.Video;

namespace DeskBridge.Agent.Core.Streaming;

/// <summary>Stream settings that the relay's adaptive <c>quality</c> input can change.</summary>
public sealed record StreamSettings(int MaxWidth = 1152, int JpegQuality = 62, int IdleIntervalMs = 100);

/// <summary>Per-frame timing output (<c>--perf-log</c>). <paramref name="ThreadCycles"/> reads the calling thread's cycle counter, or returns 0.</summary>
public sealed record FramePerfOptions(IFramePerfSink Sink, Func<ulong> ThreadCycles);

/// <summary>
/// Wires capture, diff, encode, mailbox and pacing to a <see cref="RelayClient"/>, following the PowerShell
/// agent's pipeline: a dedicated capture thread produces frames into a single-slot mailbox; a sender loop takes
/// the freshest frame when the delay-based window allows; relay events (acks, keyframe requests, controller
/// count, input) are handled on their own loop so input never waits for capture or send.
/// </summary>
public sealed class StreamingEngine : IDisposable
{
    private readonly RelayClient _relay;
    private readonly IFrameSource _source;
    private readonly ITileEncoder _encoder;
    private readonly Action<JsonElement> _onInput;
    private readonly Action<string> _log;
    private readonly FramePerfOptions? _perf;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TileDiffer _differ = new();
    private readonly RegionMerger _merger = new();
    private readonly KeyframePolicy _keys = new();
    private readonly FrameAssembler _assembler = new();
    private readonly FrameMailbox _mailbox;
    private readonly SendWindow _window = new();
    private readonly CaptureScheduler _scheduler;
    private readonly StatsCollector _stats = new();
    private readonly DirtyTracker _dirty = new();
    private readonly CursorPublisher _cursor = new();

    // H.264 (T13). _video is null when this agent has no encoder; both are used on the capture thread only.
    private readonly VideoModePolicy _videoPolicy;
    private readonly VideoFrameEncoder? _video;
    /// <summary>The relay's latest <c>host:video</c>: every paired controller can decode H.264.</summary>
    private volatile bool _h264Allowed;
    /// <summary>A video frame was lost (replaced, stale, never sent): the next one must be an IDR.</summary>
    private volatile bool _forceIdr;

    private readonly AutoResetEvent _captureWake = new(false);
    private readonly SemaphoreSlim _sendWake = new(0, int.MaxValue);
    private readonly SemaphoreSlim _cursorWake = new(0, int.MaxValue);
    private readonly object _windowGate = new();

    private volatile StreamSettings _settings;
    private volatile bool _streaming;
    private volatile bool _stopping;
    /// <summary>The relay confirmed its controllers draw the cursor: send cursor messages, keep it out of frames.</summary>
    private volatile bool _clientCursor;
    /// <summary>Zoom-aware streaming (T12): the relay's latest <c>host:region</c>; null = whole monitor. Boxed so it can be volatile.</summary>
    private volatile StrongBox<NormalizedRect>? _region;
    private Thread? _captureThread;

    public StreamingEngine(RelayClient relay, IFrameSource source, ITileEncoder encoder, StreamSettings settings,
        Action<JsonElement> onInput, Action<string> log, FramePerfOptions? perf = null,
        IVideoEncoderFactory? videoFactory = null, VideoOptions? videoOptions = null)
    {
        videoOptions ??= new VideoOptions();
        _videoPolicy = new VideoModePolicy(videoOptions);
        if (videoFactory is { IsAvailable: true } && videoOptions.Mode != VideoMode.Jpeg)
            _video = new VideoFrameEncoder(videoFactory, videoOptions, _assembler, log);
        _perf = perf;
        _relay = relay;
        _source = source;
        _encoder = encoder;
        _settings = settings;
        _onInput = onInput;
        _log = log;
        _mailbox = new FrameMailbox(_differ);
        _scheduler = new CaptureScheduler(settings.IdleIntervalMs);
        // One permit is enough to wake the loop; piling up more would only make it spin later.
        _cursor.Pending += () =>
        {
            if (_cursorWake.CurrentCount == 0) _cursorWake.Release();
        };
    }

    private long Now => _clock.ElapsedMilliseconds;

    /// <summary>
    /// Connection-level relay events (registered, controller count, disconnected), for the tray status. Raised on the
    /// event loop; handlers must be quick and must not throw.
    /// </summary>
    public event Action<RelayEvent>? ConnectionEvent;

    /// <summary>
    /// Listen (A1): the relay's <c>host:listen</c> state, and <c>false</c> whenever the connection drops (the relay sends
    /// <c>on</c> again after the agent re-registers if controllers still listen). Raised on the event loop; handlers
    /// must be quick and must not throw.
    /// </summary>
    public event Action<bool>? ListenRequested;

    /// <summary>
    /// Talk (A2): the relay's <c>host:talk</c> state, and <c>false</c> whenever the connection drops (the relay sends
    /// <c>on</c> again after the agent re-registers if a controller still talks). Raised on the event loop; handlers
    /// must be quick and must not throw.
    /// </summary>
    public event Action<bool>? TalkRequested;

    /// <summary>
    /// Direct connection (T15) signalling from a controller (<c>host:rtc</c>), for the direct connector. Raised on the
    /// event loop; handlers must be quick and must not throw.
    /// </summary>
    public event Action<RtcSignalEvent>? RtcSignal;

    /// <summary>Call after each applied input: captures at the fast rate and soon, so the result shows quickly.</summary>
    public void NotifyInputApplied()
    {
        _scheduler.NotifyInput(Now);
        _captureWake.Set();
    }

    /// <summary>
    /// Runs the relay connection, the event loop, the capture thread and the sender until cancelled,
    /// or until the relay revokes this host, which stops everything else too.
    /// </summary>
    public async Task<RelayStopReason> RunAsync(CancellationToken ct)
    {
        _captureThread = new Thread(CaptureLoop) { IsBackground = true, Name = "DeskBridge capture" };
        _captureThread.Start();
        using var loops = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reason = RelayStopReason.Cancelled;
        try
        {
            var relayRun = RunRelayAsync();
            await Task.WhenAll(relayRun, EventLoopAsync(loops.Token), SendLoopAsync(loops.Token), CursorLoopAsync(loops.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (loops.IsCancellationRequested)
        {
        }
        finally
        {
            _stopping = true;
            _captureWake.Set();
            _captureThread.Join(TimeSpan.FromSeconds(2));
        }
        return reason;

        async Task RunRelayAsync()
        {
            reason = await _relay.RunAsync(ct).ConfigureAwait(false);
            // Revoked: the relay loop has ended for good, so the sender must not wait for ct.
            await loops.CancelAsync().ConfigureAwait(false);
        }
    }

    // ---- Relay events ----

    private async Task EventLoopAsync(CancellationToken ct)
    {
        await foreach (RelayEvent ev in _relay.Events.ReadAllAsync(ct).ConfigureAwait(false))
        {
            if (ev is RegisteredEvent or ControllerCountEvent or DisconnectedEvent) ConnectionEvent?.Invoke(ev);
            switch (ev)
            {
                case RegisteredEvent r:
                    // The pairing code is shown in the tray, not logged: the log is a file on disk.
                    _log($"Online as {r.HostId}." + (r.ClientCursor ? " Controllers draw the cursor." : ""));
                    ApplyClientCursor(r.ClientCursor);
                    break;
                case ControllerCountEvent c:
                    SetStreaming(c.Count > 0);
                    _log(c.Count > 0 ? $"{c.Count} controller(s) connected, streaming." : "No controllers, capture paused.");
                    break;
                case FrameAckEvent a:
                    HandleAck(a);
                    _sendWake.Release();
                    break;
                case KeyframeRequestEvent:
                    _stats.RecordKeyRequest();
                    RequestKeyframe();
                    break;
                case InputEvent i:
                    HandleInput(i.Payload);
                    break;
                case ListenEvent l:
                    ListenRequested?.Invoke(l.On);
                    break;
                case TalkEvent t:
                    TalkRequested?.Invoke(t.On);
                    break;
                case RegionEvent r:
                    SetRegion(r.Rect);
                    break;
                case VideoEvent v:
                    SetVideo(v.H264);
                    break;
                case RtcSignalEvent rtc:
                    RtcSignal?.Invoke(rtc);
                    break;
                case PathChangedEvent path:
                    // A new path starts clean: fresh send window, a keyframe first, and the cursor again.
                    if (_streaming) SetStreaming(true);
                    _cursor.Reset();
                    _log(path.Direct ? "Streaming over the direct connection." : "Streaming through the relay.");
                    break;
                case AuthErrorEvent e:
                    _log($"Relay rejected this agent: {e.Message}");
                    break;
                case DisconnectedEvent { Revoked: true }:
                    SetStreaming(false);
                    _h264Allowed = false;
                    ListenRequested?.Invoke(false);
                    TalkRequested?.Invoke(false);
                    SetRegion(null);
                    _log("The relay no longer knows this PC (removed from the fleet?). Credentials cleared.");
                    break;
                case DisconnectedEvent d:
                    SetStreaming(false);
                    // The relay sends host:video again after we re-register.
                    _h264Allowed = false;
                    ListenRequested?.Invoke(false);
                    TalkRequested?.Invoke(false);
                    // The relay sends the region again after we re-register.
                    SetRegion(null);
                    _log($"Disconnected ({d.Reason}{(d.CloseCode is { } code ? $", {code}" : "")}). Retrying in {d.RetryIn.TotalSeconds:0}s."
                         + (d.Replaced ? " Another agent registered with this host id." : ""));
                    break;
            }
        }
    }

    private void SetStreaming(bool on)
    {
        lock (_windowGate) _window.Reset();
        _mailbox.Clear()?.Release();
        _streaming = on;
        if (on)
        {
            _stats.ResetWindow(Now);
            RequestKeyframe();
        }
        _captureWake.Set();
        _sendWake.Release();
    }

    private void SetRegion(NormalizedRect? rect)
    {
        _region = rect is { } r ? new StrongBox<NormalizedRect>(r) : null;
        // The capture loop sees the new crop on its next pass; a crop change resets the reference (keyframe).
        _scheduler.RequestImmediate(Now);
        _captureWake.Set();
    }

    private void SetVideo(bool h264)
    {
        bool on = h264 && _video is not null;
        if (on == _h264Allowed) return;
        _h264Allowed = on;
        _log(on ? "Controllers decode H.264: video for motion." : "H.264 off: JPEG tiles only.");
        // The codec may change on the next frame: start it from a keyframe either way.
        RequestKeyframe();
    }

    private void ApplyClientCursor(bool on)
    {
        bool changed = _clientCursor != on;
        _clientCursor = on;
        _source.DrawCursor = !on;
        // A new relay connection has no cached cursor: send the current one again.
        _cursor.Reset();
        // The reference may still show (or lack) a drawn cursor.
        if (changed) RequestKeyframe();
    }

    private void HandleAck(FrameAckEvent a)
    {
        long now = Now;
        AckPerfSample? perf = null;
        lock (_windowGate)
        {
            if (_window.OnAck(a.Seq, a.IsRelayAck, now) is { } s && _perf is not null)
                perf = new AckPerfSample(now, s.Seq, s.Bytes, s.SampleMs, _window.RttMs, _window.BaselineRttMs, _window.WindowBytes, s.InFlightBytesAtSend);
        }
        if (perf is { } p) _perf!.Sink.RecordAck(p);
    }

    private void RequestKeyframe()
    {
        _keys.RequestKeyframe();
        _scheduler.RequestImmediate(Now);
        _captureWake.Set();
    }

    private void HandleInput(JsonElement payload)
    {
        if (payload.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String &&
            type.GetString() == "quality")
        {
            StreamSettings s = _settings;
            int mw = payload.TryGetProperty("maxWidth", out JsonElement m) && m.TryGetInt32(out int mwv) ? mwv : s.MaxWidth;
            int q = payload.TryGetProperty("jpegQuality", out JsonElement j) && j.TryGetInt32(out int qv) ? qv : s.JpegQuality;
            _settings = s with { MaxWidth = Math.Clamp(mw, StreamSizer.MinWidth, 3840), JpegQuality = Math.Clamp(q, 30, 95) };
            _perf?.Sink.RecordQuality(new QualityPerfSample(Now, _settings.MaxWidth, _settings.JpegQuality));
            return;
        }
        _onInput(payload);
    }

    // ---- Sender ----

    private async Task SendLoopAsync(CancellationToken ct)
    {
        var buffer = new ArrayBufferWriter<byte>(256 * 1024);
        long seq = 0;
        while (!ct.IsCancellationRequested)
        {
            // Woken by new frames and acks; the timeout covers the stall escape and the stats window.
            await _sendWake.WaitAsync(50, ct).ConfigureAwait(false);
            long now = Now;
            _stats.RecordLoop();
            _stats.Update(now);
            if (!_streaming) continue;

            EncodedFrame? frame;
            double age;
            int pendingBytes = _mailbox.PendingBytes;
            lock (_windowGate)
            {
                if (!_window.CanSend(now, pendingBytes)) continue;
            }
            if (!_mailbox.TryTake(now, out frame, out age) || frame is null) continue;
            // During an H.264 burst the capture thread waits for the slot to empty (it never replaces a video frame).
            if (frame.Codec is not null) _captureWake.Set();

            try
            {
                _dirty.Committed(frame.CaptureId);
                if (frame.Key) _keys.MarkSatisfied(frame.KeyToken);
                seq++;
                buffer.ResetWrittenCount();
                lock (_windowGate)
                {
                    var stats = _stats.BuildFrameStats(frame, _window, _source.Method, age, _keys.LastReason);
                    _assembler.Write(frame, seq, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), stats, buffer);
                    _window.OnSent(seq, buffer.WrittenCount, now);
                }
                _stats.RecordSent(buffer.WrittenCount);
                long t0 = Now;
                await _relay.SendBinaryAsync(buffer.WrittenMemory, ct).ConfigureAwait(false);
                _stats.RecordSendDuration(Now - t0);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Connection dropped mid-send; the relay client reconnects and resets streaming.
                _log($"Send failed: {ex.GetType().Name}");
                if (frame.Codec is not null) _forceIdr = true;
            }
            finally
            {
                frame.Release();
            }
            // More may be ready (window still open, frame posted meanwhile).
            if (_mailbox.HasPending) _sendWake.Release();
        }
    }

    // ---- Cursor ----

    private async Task CursorLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            int delay = _cursor.DelayUntilDue(Now);
            if (delay != 0) await _cursorWake.WaitAsync(delay == Timeout.Infinite ? 1000 : delay, ct).ConfigureAwait(false);
            if (!_cursor.TryTake(Now, out CursorShapeData? shape, out CursorPositionMessage? position) || !_clientCursor) continue;
            try
            {
                if (shape is not null)
                {
                    await _relay.SendEventAsync("host:cursor_shape", new
                    {
                        id = shape.Id,
                        w = shape.Width,
                        h = shape.Height,
                        hotX = shape.HotX,
                        hotY = shape.HotY,
                        rgba = Convert.ToBase64String(shape.Rgba),
                    }, ct).ConfigureAwait(false);
                }
                if (position is not null) await _relay.SendEventAsync("host:cursor", position, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Not connected (or dropped mid-send): resend everything once the cursor is next seen.
                _cursor.Reset();
            }
        }
    }

    // ---- Capture thread ----

    private void RecordPerf(EncodedFrame frame, IReadOnlyList<PixelRect> regions, in FrameImage image, int quality, ulong cycles0)
    {
        ulong cycles1 = _perf!.ThreadCycles();
        long pixels = 0;
        if (frame.Key || frame.Codec is not null) pixels = (long)image.Width * image.Height;
        else foreach (PixelRect r in regions) pixels += (long)r.Width * r.Height;
        _perf.Sink.Record(new FramePerfSample(
            Now, frame.CaptureId, frame.Key, frame.TileCount, pixels, frame.PayloadBytes,
            frame.CaptureMs, frame.DiffMs, frame.EncodeMs,
            cycles0 == 0 || cycles1 < cycles0 ? 0 : cycles1 - cycles0,
            Thread.GetCurrentProcessorId(),
            image.Width, image.Height, quality));
    }

    private void CaptureLoop()
    {
        long captureId = 0;
        (int W, int H) lastSize = (0, 0);
        PixelRect? lastCrop = null;
        while (!_stopping)
        {
            if (!_streaming)
            {
                // Hardware encoder sessions are scarce: give it back while nobody watches.
                _video?.Reset();
                _videoPolicy.Reset();
                _captureWake.WaitOne(500);
                continue;
            }
            if (_videoPolicy.InBurst && _mailbox.HasPending)
            {
                // A video frame is never replaced: wait for the sender to take it (it wakes us).
                _captureWake.WaitOne(100);
                continue;
            }
            long now = Now;
            long due = _scheduler.NextDue(now);
            if (now < due)
            {
                _captureWake.WaitOne((int)Math.Min(due - now, 500));
                continue;
            }
            _scheduler.OnCaptureStarted(now);
            try
            {
                CaptureOnce(++captureId, ref lastSize, ref lastCrop);
            }
            catch (Exception ex)
            {
                _log($"Capture error: {ex.GetType().Name}: {ex.Message}");
                _differ.Invalidate();
                _dirty.Reset();
                _captureWake.WaitOne(200);
            }
            _stats.RecordTick(Now - now);
        }
        _video?.Dispose();
    }

    private void CaptureOnce(long captureId, ref (int W, int H) lastSize, ref PixelRect? lastCrop)
    {
        StreamSettings settings = _settings;
        _stats.RecordCapture();
        var (sw, sh) = _source.SourceSize;
        PixelRect? crop = RegionCrop.Compute(_region?.Value, sw, sh, settings.MaxWidth);
        var (tw, th) = crop is { } c ? StreamSizer.Compute(settings.MaxWidth, c.Width, c.Height) : StreamSizer.Compute(settings.MaxWidth, sw, sh);
        // H.264 needs an even size; JPEG frames use the same one so the picture keeps its size when the codec changes.
        if (_video is not null) (tw, th) = (Math.Max(2, tw & ~1), Math.Max(2, th & ~1));
        if ((tw, th) != lastSize || crop != lastCrop)
        {
            // A new size or crop shows different pixels: no delta against the old reference.
            lastSize = (tw, th);
            lastCrop = crop;
            _differ.Invalidate();
            _dirty.Reset();
        }

        KeyframeReason reason = _keys.Evaluate(_differ.HasReference);
        // The screen settled after an H.264 burst: one sharp JPEG keyframe replaces the video picture.
        if (_videoPolicy.SettleDue(Now) && reason == KeyframeReason.None) reason = KeyframeReason.Settle;
        int token = _keys.RequestToken;
        CaptureResult res = _source.TryCapture(tw, th, TimeSpan.Zero, forceFrame: reason != KeyframeReason.None, crop);
        if (res.Status == CaptureStatus.Lost)
        {
            _differ.Invalidate();
            _dirty.Reset();
            return;
        }
        if (_clientCursor)
        {
            var (cw, ch) = _source.SourceSize;
            // A moving cursor no longer changes the picture, but it means the user is active: keep capturing
            // (and so sampling the cursor) at the fast rate instead of the idle one.
            if (_cursor.Update(_source.Cursor, cw, ch)) _scheduler.NotifyScreenChange(Now);
        }
        if (res.Status == CaptureStatus.NoChange)
        {
            _stats.RecordUnchanged();
            return;
        }

        _dirty.Record(captureId, res.DirtyRects);
        long t0 = Now;
        DiffResult diff = _differ.Diff(res.Image, _dirty.HintSinceReference(), compare: reason == KeyframeReason.None);
        double diffMs = Now - t0;

        bool allowed = _h264Allowed && _video is { Broken: false };
        bool useVideo;
        bool idr = false;
        if (reason == KeyframeReason.None)
        {
            if (diff.ChangedCount == 0)
            {
                // Back to what the reference shows: a pending delta against it is obsolete (never a video frame: the
                // burst waits for the slot to empty before capturing).
                _stats.RecordUnchanged();
                if (!_videoPolicy.InBurst) _mailbox.DiscardPendingDelta(diff.Generation)?.Release();
                return;
            }
            _scheduler.NotifyScreenChange(Now);
            useVideo = _videoPolicy.OnChange(Now, diff.ChangedCount, diff.TotalTiles, allowed, out bool started);
            idr = started;
            // One full JPEG beats many tiles; H.264 handles a big change in a normal frame.
            if (!useVideo) reason = KeyframePolicy.EvaluateAfterDiff(diff.ChangedCount, diff.TotalTiles);
        }
        else
        {
            useVideo = reason != KeyframeReason.Settle && _videoPolicy.OnKeyframe(Now, allowed);
            idr = useVideo;
        }

        EncodedFrame frame;
        ulong cycles0 = _perf?.ThreadCycles() ?? 0;
        EncodedFrame? video = null;
        if (useVideo)
        {
            video = _video!.Encode(res.Image, idr || _forceIdr, settings.JpegQuality, Now);
            if (video is null)
            {
                // The encoder failed (logged, H.264 off for good): send this picture as a JPEG keyframe instead.
                _videoPolicy.Reset();
                if (reason == KeyframeReason.None) reason = KeyframeReason.Init;
            }
            else
            {
                if (video.Key) _forceIdr = false;
                if (reason == KeyframeReason.None && video.Key) reason = KeyframeReason.Init;
            }
        }

        bool key = video?.Key ?? reason != KeyframeReason.None;
        IReadOnlyList<PixelRect> regions = key || video is not null ? [] : _merger.Merge(diff.Changed, diff.TilesX, diff.TilesY, res.Image.Width, res.Image.Height);
        try
        {
            frame = video ?? _assembler.Encode(res.Image, regions, key, _encoder, settings.JpegQuality);
        }
        catch
        {
            diff.Snapshot?.Release();
            throw;
        }
        frame.KeyReason = reason;
        frame.KeyToken = token;
        frame.ChangedTiles = key ? diff.TotalTiles : diff.ChangedCount;
        frame.TotalTiles = diff.TotalTiles;
        frame.CaptureMs = res.CaptureMs;
        frame.DiffMs = diffMs;
        frame.Generation = diff.Generation;
        frame.Snapshot = diff.Snapshot;
        frame.CaptureId = captureId;
        frame.Region = crop;
        frame.RegionSource = (sw, sh);
        if (_perf is not null) RecordPerf(frame, regions, res.Image, settings.JpegQuality, cycles0);

        if (!_mailbox.Post(frame, Now, out EncodedFrame? replaced))
        {
            // Diffed against a reference the sender has replaced meanwhile: capture again right away.
            _stats.RecordRediff();
            if (frame.Codec is not null) _forceIdr = true;
            frame.Release();
            _scheduler.RequestImmediate(Now);
            return;
        }
        if (replaced is not null)
        {
            if (replaced.Codec is not null) _forceIdr = true;
            _stats.RecordDropped();
            replaced.Release();
        }
        _stats.RecordProduced();
        if (key)
        {
            _keys.NoteKeyframe(reason);
            _stats.RecordKeyframe();
        }
        _sendWake.Release();
    }

    public void Dispose()
    {
        _captureWake.Dispose();
        _sendWake.Dispose();
        _cursorWake.Dispose();
    }
}
