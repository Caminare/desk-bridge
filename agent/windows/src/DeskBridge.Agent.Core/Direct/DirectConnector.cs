using DeskBridge.Agent.Core.Relay;

namespace DeskBridge.Agent.Core.Direct;

/// <summary>
/// Direct connection (T15), agent side: answers one controller's WebRTC offer at a time (only while exactly one
/// controller is paired), and while its data channel is open carries frames, audio and cursor messages on it.
/// Signalling goes through the relay (<c>host:rtc</c>); <c>host:direct</c> tells the relay when the channel is open.
/// Spec: <c>docs/specs/direct-connection.md</c>.
/// </summary>
public sealed class DirectConnector : IDirectPath, IDisposable
{
    public static readonly TimeSpan DefaultOpenTimeout = TimeSpan.FromSeconds(15);

    private readonly IDirectPeerFactory _factory;
    private readonly Func<string, object, Task> _sendEvent;
    private readonly Action<string> _log;
    private readonly TimeSpan _openTimeout;
    private readonly object _gate = new();
    private IReadOnlyList<IceServer> _iceServers = [];
    private int _controllers;
    private Session? _session;
    private volatile Session? _open;

    /// <param name="sendEvent">Sends a JSON event to the relay WebSocket (<see cref="RelayClient.SendEventAsync"/>).</param>
    public DirectConnector(IDirectPeerFactory factory, Func<string, object, Task> sendEvent, Action<string> log, TimeSpan? openTimeout = null)
    {
        _factory = factory;
        _sendEvent = sendEvent;
        _log = log;
        _openTimeout = openTimeout ?? DefaultOpenTimeout;
    }

    /// <summary>The channel opened (true) or closed (false). Raised outside the connector's lock, on any thread.</summary>
    public event Action<bool>? PathChanged;

    /// <summary>A UTF-8 JSON message the controller sent on the channel (<c>host:frame_ack</c>, <c>host:keyframe_request</c>, <c>client:input</c>).</summary>
    public event Action<byte[]>? ControllerJson;

    /// <summary>A binary message the controller sent on the channel (a Talk audio packet).</summary>
    public event Action<byte[]>? ControllerBinary;

    public bool IsOpen => _open is not null;

    public bool TrySend(byte kind, ReadOnlySpan<byte> data)
    {
        Session? s = _open;
        if (s is null) return false;
        bool ok;
        // One message at a time, so chunks of two messages never interleave.
        lock (s.SendGate) ok = DirectFraming.Chunk(kind, data, chunk => s.Peer.Send(chunk.Span));
        if (!ok) Close(s, "send failed", tellController: true);
        return ok;
    }

    // ---- Relay connection events ----

    /// <summary>Feed every connection-level relay event here (registered, controller count, disconnected).</summary>
    public void OnRelayEvent(RelayEvent ev)
    {
        switch (ev)
        {
            case RegisteredEvent r:
                OnRegistered(r.IceServers);
                OnControllerCount(r.ControllerCount);
                break;
            case ControllerCountEvent c:
                OnControllerCount(c.Count);
                break;
            case DisconnectedEvent:
                OnDisconnected();
                break;
        }
    }

    public void OnRegistered(IReadOnlyList<IceServer>? iceServers)
    {
        lock (_gate) _iceServers = iceServers ?? [];
    }

    public void OnControllerCount(int count)
    {
        Session? stale;
        lock (_gate)
        {
            _controllers = count;
            stale = count == 1 ? null : _session;
        }
        // Two controllers would race for one channel, and none needs one.
        if (stale is not null) Close(stale, count == 0 ? "controller left" : "another controller paired", tellController: count > 0);
    }

    public void OnDisconnected()
    {
        Session? stale;
        lock (_gate)
        {
            _controllers = 0;
            stale = _session;
        }
        // The relay is gone: no one to tell, and the controller drops its side when it loses the relay.
        if (stale is not null) Close(stale, "relay disconnected", tellController: false, tellRelay: false);
    }

    public void OnSignal(RtcSignalEvent signal)
    {
        switch (signal.Kind)
        {
            case "offer" when signal.Sdp is { Length: > 0 } sdp:
                Answer(signal.From, signal.Id, sdp);
                break;
            case "candidate" when signal.Candidate is { Length: > 0 } candidate:
                if (Current(signal.From, signal.Id) is { } s) s.Peer.AddRemoteCandidate(candidate, signal.Mid);
                break;
            case "close":
                if (Current(signal.From, signal.Id) is { } closing) Close(closing, "controller closed", tellController: false);
                break;
        }
    }

    private Session? Current(string from, string id)
    {
        lock (_gate) return _session is { } s && s.From == from && s.Id == id ? s : null;
    }

    private void Answer(string from, string id, string sdp)
    {
        Session? previous;
        Session session;
        lock (_gate)
        {
            if (_controllers != 1)
            {
                Decline(from, id);
                return;
            }
            previous = _session;
            IDirectPeer peer;
            try
            {
                peer = _factory.Create(_iceServers);
            }
            catch (Exception ex)
            {
                _log($"Direct connection unavailable: {ex.GetType().Name}");
                Decline(from, id);
                return;
            }
            session = new Session(peer, from, id);
            _session = session;
        }
        if (previous is not null) Close(previous, "replaced by a new attempt", tellController: true);

        IDirectPeer p = session.Peer;
        p.LocalAnswer += answer => Send(session, "answer", "sdp", answer);
        p.LocalCandidate += (candidate, mid) => Send(session, "candidate", "candidate", candidate, mid);
        p.Opened += () => OnOpened(session);
        p.Closed += reason => Close(session, reason, tellController: true);
        p.Message += chunk => OnMessage(session, chunk);
        _ = TimeOutAsync(session);
        try
        {
            p.SetRemoteOffer(sdp);
        }
        catch (Exception ex)
        {
            Close(session, $"bad offer ({ex.GetType().Name})", tellController: true);
        }
    }

    private void Decline(string from, string id) => Fire("host:rtc", Signal(from, id, "close"));

    private void Send(Session s, string kind, string field, string value, string? mid = null)
    {
        if (s.Closed) return;
        var payload = Signal(s.From, s.Id, kind);
        payload[field] = value;
        if (mid is not null) payload["mid"] = mid;
        Fire("host:rtc", payload);
    }

    private static Dictionary<string, string> Signal(string to, string id, string kind) =>
        new() { ["to"] = to, ["id"] = id, ["kind"] = kind };

    private void OnOpened(Session s)
    {
        lock (_gate)
        {
            if (s.Closed || _session != s || s.Opened) return;
            s.Opened = true;
            _open = s;
        }
        _log("Direct connection open: frames and input skip the relay.");
        Fire("host:direct", new { on = true });
        PathChanged?.Invoke(true);
    }

    private void OnMessage(Session s, byte[] chunk)
    {
        if (!s.Opened || s.Closed) return;
        DirectMessage? msg;
        try
        {
            lock (s.Reassembler) msg = s.Reassembler.Push(chunk);
        }
        catch (InvalidDataException)
        {
            Close(s, "protocol error", tellController: true);
            return;
        }
        if (msg is { Kind: DirectFraming.Json } m) ControllerJson?.Invoke(m.Data);
        else if (msg is { Kind: DirectFraming.Binary } b) ControllerBinary?.Invoke(b.Data);
    }

    private async Task TimeOutAsync(Session s)
    {
        await Task.Delay(_openTimeout).ConfigureAwait(false);
        if (!s.Opened && !s.Closed) Close(s, "timed out", tellController: true);
    }

    private void Close(Session s, string reason, bool tellController, bool tellRelay = true)
    {
        bool wasOpen;
        lock (_gate)
        {
            if (s.Closed) return;
            s.Closed = true;
            wasOpen = s.Opened;
            if (_session == s) _session = null;
            if (_open == s) _open = null;
        }
        if (tellController && tellRelay) Fire("host:rtc", Signal(s.From, s.Id, "close"));
        // Never dispose from inside a native callback: the library may be holding the peer's lock.
        _ = Task.Run(() =>
        {
            try { s.Peer.Dispose(); } catch { /* best effort */ }
        });
        if (!wasOpen) return;
        _log($"Direct connection closed ({reason}); back on the relay.");
        if (tellRelay) Fire("host:direct", new { on = false });
        PathChanged?.Invoke(false);
    }

    private void Fire(string eventName, object payload)
    {
        _ = SendQuietly();

        async Task SendQuietly()
        {
            try
            {
                await _sendEvent(eventName, payload).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Not connected: the relay forgets signalling and direct state when the agent re-registers.
            }
        }
    }

    public void Dispose()
    {
        Session? s;
        lock (_gate) s = _session;
        if (s is not null) Close(s, "stopped", tellController: true);
    }

    private sealed class Session(IDirectPeer peer, string from, string id)
    {
        public IDirectPeer Peer { get; } = peer;
        public string From { get; } = from;
        public string Id { get; } = id;
        public DirectReassembler Reassembler { get; } = new();
        public object SendGate { get; } = new();
        public volatile bool Opened;
        public volatile bool Closed;
    }
}
