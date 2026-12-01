using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using DeskBridge.Agent.Core.Direct;
using DeskBridge.Agent.Core.Relay;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Direct;

public class DirectConnectorTests
{
    private sealed class FakePeer : IDirectPeer
    {
        public IReadOnlyList<IceServer> IceServers { get; init; } = [];
        public string? Offer { get; private set; }
        public List<(string Candidate, string? Mid)> Candidates { get; } = [];
        public ConcurrentQueue<byte[]> Sent { get; } = new();
        public bool Accept { get; set; } = true;
        public volatile bool Disposed;

        public event Action<string>? LocalAnswer;
        public event Action<string, string?>? LocalCandidate;
        public event Action? Opened;
        public event Action<string>? Closed;
        public event Action<byte[]>? Message;

        public void SetRemoteOffer(string sdp)
        {
            Offer = sdp;
            LocalAnswer?.Invoke("answer-sdp");
            LocalCandidate?.Invoke("candidate:1 1 udp 2122260223 192.168.1.5 50000 typ host", "0");
        }

        public void AddRemoteCandidate(string candidate, string? mid) => Candidates.Add((candidate, mid));

        public bool Send(ReadOnlySpan<byte> message)
        {
            if (!Accept) return false;
            Sent.Enqueue(message.ToArray());
            return true;
        }

        public void Open() => Opened?.Invoke();
        public void Fail(string reason) => Closed?.Invoke(reason);
        public void Receive(byte[] chunk) => Message?.Invoke(chunk);
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeFactory : IDirectPeerFactory
    {
        public List<FakePeer> Peers { get; } = [];
        public bool Throw { get; set; }

        public IDirectPeer Create(IReadOnlyList<IceServer> iceServers)
        {
            if (Throw) throw new DllNotFoundException("datachannel");
            var p = new FakePeer { IceServers = iceServers };
            Peers.Add(p);
            return p;
        }
    }

    private sealed class Harness
    {
        public FakeFactory Factory { get; } = new();
        public ConcurrentQueue<(string Event, string Json)> Sent { get; } = new();
        public List<bool> Paths { get; } = [];
        public List<string> Json { get; } = [];
        public List<byte[]> Binary { get; } = [];
        public DirectConnector Connector { get; }

        public Harness(TimeSpan? timeout = null)
        {
            Connector = new DirectConnector(Factory, (ev, payload) =>
            {
                Sent.Enqueue((ev, JsonSerializer.Serialize(payload)));
                return Task.CompletedTask;
            }, _ => { }, timeout ?? TimeSpan.FromSeconds(30));
            Connector.PathChanged += on => { lock (Paths) Paths.Add(on); };
            Connector.ControllerJson += b => { lock (Json) Json.Add(Encoding.UTF8.GetString(b)); };
            Connector.ControllerBinary += b => { lock (Binary) Binary.Add(b); };
        }

        public void Registered(int controllers, params IceServer[] ice) =>
            Connector.OnRelayEvent(new RegisteredEvent("h", "1", "u", controllers, false, ice));

        public void Offer(string from = "p1", string id = "a1") =>
            Connector.OnSignal(new RtcSignalEvent(from, id, "offer", "offer-sdp", null, null));

        public JsonElement[] Signals() =>
            Sent.Where(s => s.Event == "host:rtc").Select(s => JsonDocument.Parse(s.Json).RootElement).ToArray();

        public bool[] DirectFlags() =>
            Sent.Where(s => s.Event == "host:direct").Select(s => JsonDocument.Parse(s.Json).RootElement.GetProperty("on").GetBoolean()).ToArray();
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met");
            await Task.Delay(5);
        }
    }

    [Fact]
    public void Offer_with_one_controller_is_answered_with_the_relay_ice_servers()
    {
        var h = new Harness();
        h.Registered(1, new IceServer("stun:stun.example:3478"));
        h.Offer();

        var peer = Assert.Single(h.Factory.Peers);
        Assert.Equal("offer-sdp", peer.Offer);
        Assert.Equal("stun:stun.example:3478", Assert.Single(peer.IceServers).Urls);
        var signals = h.Signals();
        Assert.Equal(2, signals.Length);
        Assert.Equal("p1", signals[0].GetProperty("to").GetString());
        Assert.Equal("a1", signals[0].GetProperty("id").GetString());
        Assert.Equal("answer", signals[0].GetProperty("kind").GetString());
        Assert.Equal("answer-sdp", signals[0].GetProperty("sdp").GetString());
        Assert.Equal("candidate", signals[1].GetProperty("kind").GetString());
        Assert.Equal("0", signals[1].GetProperty("mid").GetString());
        Assert.False(h.Connector.IsOpen);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Offer_is_declined_unless_exactly_one_controller_is_paired(int controllers)
    {
        var h = new Harness();
        h.Registered(controllers);
        h.Offer();

        Assert.Empty(h.Factory.Peers);
        var close = Assert.Single(h.Signals());
        Assert.Equal("close", close.GetProperty("kind").GetString());
        Assert.Equal("p1", close.GetProperty("to").GetString());
    }

    [Fact]
    public void Offer_is_declined_when_the_library_cannot_load()
    {
        var h = new Harness();
        h.Factory.Throw = true;
        h.Registered(1);
        h.Offer();
        Assert.Equal("close", Assert.Single(h.Signals()).GetProperty("kind").GetString());
    }

    [Fact]
    public void Remote_candidates_reach_only_the_current_attempt()
    {
        var h = new Harness();
        h.Registered(1);
        h.Offer();
        h.Connector.OnSignal(new RtcSignalEvent("p1", "other", "candidate", null, "candidate:x", "0"));
        h.Connector.OnSignal(new RtcSignalEvent("p2", "a1", "candidate", null, "candidate:y", "0"));
        h.Connector.OnSignal(new RtcSignalEvent("p1", "a1", "candidate", null, "candidate:z", null));
        Assert.Equal(("candidate:z", (string?)null), Assert.Single(h.Factory.Peers[0].Candidates));
    }

    [Fact]
    public async Task Open_channel_switches_the_path_and_chunks_messages()
    {
        var h = new Harness();
        h.Registered(1);
        h.Offer();
        var peer = h.Factory.Peers[0];
        peer.Open();
        peer.Open();

        Assert.True(h.Connector.IsOpen);
        Assert.Equal(new[] { true }, h.Paths);
        Assert.Equal(new[] { true }, h.DirectFlags());

        Assert.True(h.Connector.TrySend(DirectFraming.Binary, new byte[40_000]));
        var chunks = peer.Sent.ToArray();
        Assert.Equal(3, chunks.Length);
        Assert.Equal(DirectFraming.Binary, chunks[0][0]);
        Assert.Equal(DirectFraming.Binary | DirectFraming.Last, chunks[2][0]);

        // A failed send drops the channel, so the caller falls back to the relay.
        peer.Accept = false;
        Assert.False(h.Connector.TrySend(DirectFraming.Binary, new byte[10]));
        Assert.False(h.Connector.IsOpen);
        Assert.Equal(new[] { true, false }, h.Paths);
        Assert.Equal(new[] { true, false }, h.DirectFlags());
        await WaitUntil(() => peer.Disposed);
    }

    [Fact]
    public void Controller_json_is_reassembled_and_a_bad_chunk_closes_the_channel()
    {
        var h = new Harness();
        h.Registered(1);
        h.Offer();
        var peer = h.Factory.Peers[0];

        // Ignored before the channel opens.
        peer.Receive([0x82, (byte)'{', (byte)'}']);
        peer.Open();
        var msg = Encoding.UTF8.GetBytes("""{"event":"host:frame_ack","payload":{"seq":3}}""");
        DirectFraming.Chunk(DirectFraming.Json, msg, c => { peer.Receive(c.ToArray()); return true; }, chunkBytes: 8);
        Assert.Equal("""{"event":"host:frame_ack","payload":{"seq":3}}""", Assert.Single(h.Json));

        peer.Receive([0x05]);
        Assert.False(h.Connector.IsOpen);
        Assert.Equal("close", h.Signals().Last().GetProperty("kind").GetString());
    }

    [Fact]
    public void Controller_binary_is_reassembled_and_raised_separately()
    {
        var h = new Harness();
        h.Registered(1);
        h.Offer();
        var peer = h.Factory.Peers[0];
        peer.Open();
        byte[] packet = [0x44, 0x03, 0x00, 0x02, (byte)'{', (byte)'}', 9, 8, 7];
        DirectFraming.Chunk(DirectFraming.Binary, packet, c => { peer.Receive(c.ToArray()); return true; }, chunkBytes: 4);
        Assert.Equal(packet, Assert.Single(h.Binary));
        Assert.Empty(h.Json);
        Assert.True(h.Connector.IsOpen);
    }

    [Fact]
    public void Second_controller_closes_the_open_channel()
    {
        var h = new Harness();
        h.Registered(1);
        h.Offer();
        h.Factory.Peers[0].Open();

        h.Connector.OnRelayEvent(new ControllerCountEvent(2));

        Assert.False(h.Connector.IsOpen);
        Assert.Equal(new[] { true, false }, h.Paths);
        Assert.Equal("close", h.Signals().Last().GetProperty("kind").GetString());
    }

    [Fact]
    public void Relay_disconnect_closes_without_sending_anything()
    {
        var h = new Harness();
        h.Registered(1);
        h.Offer();
        h.Factory.Peers[0].Open();
        int sent = h.Sent.Count;

        h.Connector.OnRelayEvent(new DisconnectedEvent("drop", 1006, false, false, TimeSpan.FromSeconds(4)));

        Assert.False(h.Connector.IsOpen);
        Assert.Equal(new[] { true, false }, h.Paths);
        Assert.Equal(sent, h.Sent.Count);
    }

    [Fact]
    public void Controller_close_and_peer_failure_end_the_attempt_once()
    {
        var h = new Harness();
        h.Registered(1);
        h.Offer();
        h.Factory.Peers[0].Open();
        h.Connector.OnSignal(new RtcSignalEvent("p1", "a1", "close", null, null, null));
        h.Factory.Peers[0].Fail("late");

        Assert.Equal(new[] { true, false }, h.Paths);
        // The controller closed it, so no close goes back; only host:direct off.
        Assert.Equal(2, h.Signals().Length);
        Assert.Equal(new[] { true, false }, h.DirectFlags());
    }

    [Fact]
    public void New_offer_replaces_the_previous_attempt()
    {
        var h = new Harness();
        h.Registered(1);
        h.Offer(id: "a1");
        h.Offer(id: "a2");

        Assert.Equal(2, h.Factory.Peers.Count);
        Assert.Contains(h.Signals(), s => s.GetProperty("id").GetString() == "a1" && s.GetProperty("kind").GetString() == "close");
        h.Factory.Peers[0].Open();
        Assert.False(h.Connector.IsOpen);
        h.Factory.Peers[1].Open();
        Assert.True(h.Connector.IsOpen);
    }

    [Fact]
    public async Task Attempt_that_does_not_open_in_time_is_closed()
    {
        var h = new Harness(TimeSpan.FromMilliseconds(30));
        h.Registered(1);
        h.Offer();
        await WaitUntil(() => h.Signals().Any(s => s.GetProperty("kind").GetString() == "close"));
        await WaitUntil(() => h.Factory.Peers[0].Disposed);
        Assert.Empty(h.Paths);
        Assert.Empty(h.DirectFlags());
    }
}
