using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using DeskBridge.Agent.Core.Direct;
using DeskBridge.Agent.Core.Relay;
using DeskBridge.Agent.Core.Streaming;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Relay;

public class RelayClientTests
{
    private const string Secret = "host-secret-abc";

    private sealed class FakeTransport : IRelayTransport
    {
        private readonly Channel<(TransportReceiveResult Result, byte[] Data)> _incoming =
            Channel.CreateUnbounded<(TransportReceiveResult, byte[])>();
        private int _inSend;

        public ConcurrentQueue<(bool Binary, byte[] Data)> Sent { get; } = new();
        public int MaxConcurrentSends { get; private set; }
        public bool SendDelay { get; set; }
        public bool Connected { get; private set; }

        /// <summary>While set and not completed, sends wait for it (so a test can hold the send lock).</summary>
        public TaskCompletionSource? SendGate { get; set; }
        public int InSend => Volatile.Read(ref _inSend);

        public Task ConnectAsync(Uri uri, CancellationToken ct)
        {
            Connected = true;
            return Task.CompletedTask;
        }

        public async ValueTask SendAsync(ReadOnlyMemory<byte> data, bool binary, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref _inSend);
            MaxConcurrentSends = Math.Max(MaxConcurrentSends, now);
            if (SendDelay) await Task.Delay(15, ct);
            if (SendGate is { } gate) await gate.Task.WaitAsync(ct);
            Sent.Enqueue((binary, data.ToArray()));
            Interlocked.Decrement(ref _inSend);
        }

        public async ValueTask<TransportReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken ct)
        {
            var (result, data) = await _incoming.Reader.ReadAsync(ct);
            data.CopyTo(buffer);
            return result with { Count = data.Length };
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public void PushText(string json, int fragments = 1)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            var size = (int)Math.Ceiling(bytes.Length / (double)fragments);
            for (var i = 0; i < bytes.Length; i += size)
            {
                var chunk = bytes[i..Math.Min(bytes.Length, i + size)];
                _incoming.Writer.TryWrite((new TransportReceiveResult(0, i + size >= bytes.Length, RelayMessageKind.Text), chunk));
            }
        }

        public void PushBinary(byte[] data) =>
            _incoming.Writer.TryWrite((new TransportReceiveResult(0, true, RelayMessageKind.Binary), data));

        public void PushClose(int? code, string desc = "") =>
            _incoming.Writer.TryWrite((new TransportReceiveResult(0, true, RelayMessageKind.Close, code, desc), []));

        public JsonElement RegisterPayload() =>
            JsonDocument.Parse(Sent.First(s => !s.Binary).Data).RootElement.GetProperty("payload");
    }

    private sealed class FakeFactory : IRelayTransportFactory
    {
        public List<FakeTransport> Created { get; } = [];
        public bool SendDelay { get; set; }

        public IRelayTransport Create()
        {
            var t = new FakeTransport { SendDelay = SendDelay };
            lock (Created) Created.Add(t);
            return t;
        }

        public FakeTransport this[int i] => Created[i];
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(20));
        private readonly Task<RelayStopReason> _run;
        public FakeFactory Factory { get; } = new();
        public InMemoryHostSecretStore Secrets { get; }
        public List<TimeSpan> Delays { get; } = [];
        public RelayClient Client { get; }

        public Harness(string? storedSecret = null, bool audio = false, bool direct = false, bool talk = false, Func<bool>? talkDevice = null, bool h264 = false, bool mac = false)
        {
            Secrets = new InMemoryHostSecretStore(storedSecret);
            var options = new RelayOptions(new Uri("wss://relay.example/ws"), "win-1234", "Desk", "Lab") { Audio = audio, Direct = direct, Talk = talk, H264 = h264 };
            if (mac) options = options with { AgentType = RelayOptions.MacAgentType, Cursor = false };
            Client = new RelayClient(
                options,
                () => new RegistrationSnapshot(
                    2560, 1440,
                    [new MonitorModel(0, 0, 0, 2560, 1440, true, "Main"), new MonitorModel(1, 2560, 0, 1920, 1080, false)],
                    1, "Windows 11"),
                Secrets,
                Factory,
                (d, _) =>
                {
                    lock (Delays) Delays.Add(d);
                    return Task.CompletedTask;
                });
            Client.TalkDevicePresent = talkDevice;
            _run = Client.RunAsync(_cts.Token);
        }

        public async Task<FakeTransport> Transport(int i)
        {
            await WaitUntil(() => { lock (Factory.Created) return Factory.Created.Count > i && Factory[i].Sent.Count > 0; });
            return Factory[i];
        }

        public async Task<T> Next<T>() where T : RelayEvent
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var ev = await Client.Events.ReadAsync(timeout.Token);
                if (ev is T t) return t;
            }
        }

        public Task<RelayStopReason> Run => _run;

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            await _run;
        }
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
    public async Task Register_payload_has_all_fields_and_omits_secret_when_none_stored()
    {
        await using var h = new Harness();
        var p = (await h.Transport(0)).RegisterPayload();

        Assert.Equal("win-1234", p.GetProperty("hostId").GetString());
        Assert.Equal("Desk", p.GetProperty("name").GetString());
        Assert.Equal("Lab", p.GetProperty("groupLabel").GetString());
        Assert.Equal("Windows 11", p.GetProperty("os").GetString());
        Assert.Equal(2560, p.GetProperty("screenWidth").GetInt32());
        Assert.Equal(1440, p.GetProperty("screenHeight").GetInt32());
        Assert.Equal(1, p.GetProperty("activeMonitor").GetInt32());
        Assert.Equal("windows-native", p.GetProperty("agentType").GetString());
        Assert.False(p.TryGetProperty("enrollKey", out _));
        Assert.False(p.TryGetProperty("hostSecret", out _));
        Assert.True(p.GetProperty("cursor").GetBoolean());
        Assert.False(p.TryGetProperty("audio", out _));
        Assert.False(p.TryGetProperty("direct", out _));
        Assert.True(p.GetProperty("region").GetBoolean());

        var monitors = p.GetProperty("monitors");
        Assert.Equal(2, monitors.GetArrayLength());
        Assert.Equal(2560, monitors[1].GetProperty("x").GetInt32());
        Assert.True(monitors[0].GetProperty("primary").GetBoolean());
        Assert.Equal("Main", monitors[0].GetProperty("name").GetString());
        Assert.False(monitors[1].TryGetProperty("name", out _));
    }

    [Fact]
    public async Task Register_payload_advertises_audio_when_enabled()
    {
        await using var h = new Harness(audio: true);
        var p = (await h.Transport(0)).RegisterPayload();
        Assert.True(p.GetProperty("audio").GetBoolean());
    }

    [Fact]
    public async Task Host_listen_maps_to_listen_events()
    {
        await using var h = new Harness(audio: true);
        var t = await h.Transport(0);
        t.PushText("""{"event":"host:listen","payload":{"on":true}}""");
        t.PushText("""{"event":"host:listen","payload":{"on":false}}""");
        t.PushText("""{"event":"host:listen","payload":{"on":true}}""");
        t.PushText("""{"event":"host:listen","payload":{}}""");

        Assert.Equal(new ListenEvent(true), await h.Next<ListenEvent>());
        Assert.Equal(new ListenEvent(false), await h.Next<ListenEvent>());
        Assert.Equal(new ListenEvent(true), await h.Next<ListenEvent>());
        Assert.Equal(new ListenEvent(false), await h.Next<ListenEvent>());
    }

    [Fact]
    public async Task Register_payload_advertises_talk_and_asks_for_the_cable_each_time()
    {
        var present = false;
        await using var h = new Harness(talk: true, talkDevice: () => Volatile.Read(ref present));
        var t0 = await h.Transport(0);
        var p = t0.RegisterPayload();
        Assert.True(p.GetProperty("talk").GetBoolean());
        Assert.False(p.GetProperty("talkDevice").GetBoolean());

        Volatile.Write(ref present, true);
        t0.PushClose(1006);
        var t1 = await h.Transport(1);
        Assert.True(t1.RegisterPayload().GetProperty("talkDevice").GetBoolean());
    }

    [Fact]
    public async Task Register_payload_reports_no_cable_when_the_probe_throws_and_omits_talk_when_disabled()
    {
        await using (var h = new Harness(talk: true, talkDevice: () => throw new InvalidOperationException("no audio")))
        {
            Assert.False((await h.Transport(0)).RegisterPayload().GetProperty("talkDevice").GetBoolean());
        }

        await using var plain = new Harness();
        var p = (await plain.Transport(0)).RegisterPayload();
        Assert.False(p.TryGetProperty("talk", out _));
        Assert.False(p.TryGetProperty("talkDevice", out _));
    }

    [Fact]
    public async Task Host_talk_maps_to_talk_events_and_binary_messages_reach_controller_audio()
    {
        await using var h = new Harness(talk: true, talkDevice: () => true);
        var received = new ConcurrentQueue<byte[]>();
        h.Client.ControllerAudio += received.Enqueue;
        var t = await h.Transport(0);
        t.PushText("""{"event":"host:talk","payload":{"on":true}}""");
        t.PushText("""{"event":"host:talk","payload":{}}""");
        Assert.Equal(new TalkEvent(true), await h.Next<TalkEvent>());
        Assert.Equal(new TalkEvent(false), await h.Next<TalkEvent>());

        t.PushBinary([0x44, 0x03, 1, 2, 3]);
        await WaitUntil(() => !received.IsEmpty);
        Assert.Equal(new byte[] { 0x44, 0x03, 1, 2, 3 }, Assert.Single(received));

        h.Client.HandleDirectBinary([9]);
        Assert.Equal(2, received.Count);
    }

    [Fact]
    public async Task TrySendBinary_returns_false_instead_of_throwing_when_not_connected()
    {
        var client = new RelayClient(
            new RelayOptions(new Uri("wss://r/ws"), "id", "n", "g"),
            () => new RegistrationSnapshot(1, 1, [], 0, "os"),
            new InMemoryHostSecretStore(),
            new FakeFactory());
        Assert.False(await client.TrySendBinaryAsync(new byte[] { 1 }, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task TrySendBinary_sends_when_free_and_gives_up_while_another_send_holds_the_socket()
    {
        await using var h = new Harness();
        var t = await h.Transport(0);
        Assert.True(await h.Client.TrySendBinaryAsync(new byte[] { 0x44, 0x03 }, TimeSpan.FromSeconds(1)));
        Assert.Contains(t.Sent, s => s.Binary && s.Data.SequenceEqual(new byte[] { 0x44, 0x03 }));

        // A frame send in progress holds the send lock: the audio packet is not queued behind it.
        t.SendGate = new TaskCompletionSource();
        var frame = h.Client.SendBinaryAsync(new byte[] { 0x44, 0x02 });
        await WaitUntil(() => t.InSend == 1);
        Assert.False(await h.Client.TrySendBinaryAsync(new byte[] { 0x44, 0x03, 0xFF }, TimeSpan.FromMilliseconds(30)));
        t.SendGate.SetResult();
        await frame;

        Assert.DoesNotContain(t.Sent, s => s.Data.Length == 3);
        Assert.Equal(1, t.MaxConcurrentSends);
    }

    [Fact]
    public async Task Register_payload_includes_stored_secret()
    {
        await using var h = new Harness(Secret);
        var p = (await h.Transport(0)).RegisterPayload();
        Assert.Equal(Secret, p.GetProperty("hostSecret").GetString());
    }

    [Fact]
    public async Task Registered_with_secret_saves_it_and_without_does_not_overwrite()
    {
        await using var h = new Harness();
        var t = await h.Transport(0);
        t.PushText("""{"event":"host:registered","payload":{"hostId":"win-1234","pairingCode":"123456","pairingUrl":"https://x/?pair=123456","controllerCount":2,"hostSecret":"new-secret"}}""");
        var reg = await h.Next<RegisteredEvent>();
        Assert.Equal(new RegisteredEvent("win-1234", "123456", "https://x/?pair=123456", 2), reg);
        Assert.Equal("new-secret", h.Secrets.Load());

        t.PushText("""{"event":"host:registered","payload":{"hostId":"win-1234","pairingCode":"123456","pairingUrl":"u","controllerCount":0}}""");
        await h.Next<RegisteredEvent>();
        Assert.Equal("new-secret", h.Secrets.Load());
    }

    [Fact]
    public async Task Registered_reports_whether_the_relay_draws_the_cursor_on_controllers()
    {
        await using var h = new Harness(Secret);
        var t = await h.Transport(0);
        t.PushText("""{"event":"host:registered","payload":{"hostId":"win-1234","pairingCode":"1","pairingUrl":"u","controllerCount":0}}""");
        Assert.False((await h.Next<RegisteredEvent>()).ClientCursor);
        t.PushText("""{"event":"host:registered","payload":{"hostId":"win-1234","pairingCode":"1","pairingUrl":"u","controllerCount":0,"clientCursor":true}}""");
        Assert.True((await h.Next<RegisteredEvent>()).ClientCursor);
    }

    [Fact]
    public async Task Register_payload_advertises_h264_only_when_enabled()
    {
        await using (var h = new Harness(h264: true))
        {
            Assert.True((await h.Transport(0)).RegisterPayload().GetProperty("h264").GetBoolean());
        }

        await using var plain = new Harness();
        Assert.False((await plain.Transport(0)).RegisterPayload().TryGetProperty("h264", out _));
    }

    [Fact]
    public async Task Register_payload_names_the_agent_type_and_leaves_cursor_out_for_the_mac_agent()
    {
        await using (var h = new Harness())
        {
            var payload = (await h.Transport(0)).RegisterPayload();
            Assert.Equal("windows-native", payload.GetProperty("agentType").GetString());
            Assert.True(payload.GetProperty("cursor").GetBoolean());
        }

        await using var mac = new Harness(mac: true);
        var macPayload = (await mac.Transport(0)).RegisterPayload();
        Assert.Equal("macos-native", macPayload.GetProperty("agentType").GetString());
        Assert.False(macPayload.TryGetProperty("cursor", out _));
    }

    [Fact]
    public async Task Host_video_maps_to_video_events()
    {
        await using var h = new Harness(h264: true);
        var t = await h.Transport(0);
        t.PushText("""{"event":"host:video","payload":{"h264":true}}""");
        t.PushText("""{"event":"host:video","payload":{"h264":false}}""");
        t.PushText("""{"event":"host:video","payload":{"h264":"yes"}}""");
        t.PushText("""{"event":"host:video","payload":{}}""");

        Assert.True((await h.Next<VideoEvent>()).H264);
        for (int i = 0; i < 3; i++) Assert.False((await h.Next<VideoEvent>()).H264);
    }

    [Fact]
    public async Task Region_events_carry_the_rect_or_null_for_the_whole_monitor()
    {
        await using var h = new Harness();
        var t = await h.Transport(0);
        t.PushText("""{"event":"host:region","payload":{"rect":[0.25,0.5,0.5,0.25]}}""");
        t.PushText("""{"event":"host:region","payload":{"rect":null}}""");
        t.PushText("""{"event":"host:region","payload":{"rect":[0.1,0.1,0,0.5]}}""");
        t.PushText("""{"event":"host:region","payload":{"rect":["0",0,1,1]}}""");
        t.PushText("""{"event":"host:region","payload":{}}""");

        Assert.Equal(new NormalizedRect(0.25, 0.5, 0.5, 0.25), (await h.Next<RegionEvent>()).Rect);
        for (int i = 0; i < 4; i++) Assert.Null((await h.Next<RegionEvent>()).Rect);
    }

    [Fact]
    public async Task Incoming_events_map_to_records()
    {
        await using var h = new Harness();
        var t = await h.Transport(0);
        t.PushText("""{"event":"host:controller_count","payload":{"count":3}}""");
        t.PushText("""{"event":"host:frame_ack","payload":{"seq":7}}""");
        t.PushText("""{"event":"host:frame_ack","payload":{"seq":8,"relay":true}}""");
        t.PushText("""{"event":"host:keyframe_request","payload":{}}""");
        t.PushText("""{"event":"client:input","payload":{"type":"click","x":0.5}}""");
        t.PushText("""{"event":"host:something_new","payload":{}}""");
        t.PushText("""{"event":"host:auth_error","payload":{"error":"nope"}}""");

        Assert.Equal(new ControllerCountEvent(3), await h.Next<ControllerCountEvent>());
        Assert.Equal(new FrameAckEvent(7, false), await h.Next<FrameAckEvent>());
        Assert.Equal(new FrameAckEvent(8, true), await h.Next<FrameAckEvent>());
        Assert.IsType<KeyframeRequestEvent>(await h.Next<KeyframeRequestEvent>());
        var input = await h.Next<InputEvent>();
        Assert.Equal("click", input.Payload.GetProperty("type").GetString());
        Assert.Equal(new AuthErrorEvent("nope"), await h.Next<AuthErrorEvent>());
    }

    [Fact]
    public async Task Fragmented_message_is_reassembled_and_malformed_json_is_ignored()
    {
        await using var h = new Harness();
        var t = await h.Transport(0);
        t.PushText("{not json");
        t.PushText("""{"event":"host:controller_count","payload":{"count":5}}""", fragments: 4);

        Assert.Equal(new ControllerCountEvent(5), await h.Next<ControllerCountEvent>());
    }

    [Fact]
    public async Task Normal_drop_reconnects_after_4_seconds_and_reregisters_with_saved_secret()
    {
        await using var h = new Harness();
        var t0 = await h.Transport(0);
        t0.PushText("""{"event":"host:registered","payload":{"hostId":"win-1234","pairingCode":"1","pairingUrl":"u","controllerCount":0,"hostSecret":"issued"}}""");
        await h.Next<RegisteredEvent>();
        t0.PushClose(1001);

        var dc = await h.Next<DisconnectedEvent>();
        Assert.Equal(TimeSpan.FromSeconds(4), dc.RetryIn);
        Assert.False(dc.AuthRejected);
        var p = (await h.Transport(1)).RegisterPayload();
        Assert.Equal("issued", p.GetProperty("hostSecret").GetString());
        Assert.Equal(TimeSpan.FromSeconds(4), h.Delays[0]);
    }

    [Theory]
    [InlineData(4401, false)]
    [InlineData(4409, true)]
    public async Task Auth_close_codes_wait_60_seconds(int code, bool replaced)
    {
        await using var h = new Harness();
        var t0 = await h.Transport(0);
        t0.PushClose(code, "x");

        var dc = await h.Next<DisconnectedEvent>();
        Assert.Equal(code, dc.CloseCode);
        Assert.Equal(replaced, dc.Replaced);
        Assert.Equal(TimeSpan.FromSeconds(60), dc.RetryIn);
        await h.Transport(1);
        Assert.Equal(TimeSpan.FromSeconds(60), h.Delays[0]);
    }

    [Fact]
    public async Task Auth_error_event_then_close_waits_60_seconds()
    {
        await using var h = new Harness();
        var t0 = await h.Transport(0);
        t0.PushText("""{"event":"host:auth_error","payload":{"error":"bad"}}""");
        t0.PushClose(1000);

        var dc = await h.Next<DisconnectedEvent>();
        Assert.True(dc.AuthRejected);
        Assert.Equal(TimeSpan.FromSeconds(60), dc.RetryIn);
    }

    [Fact]
    public async Task Sends_are_serialized()
    {
        await using var h = new Harness();
        h.Factory.SendDelay = true;
        // Created lazily on first connect, so SendDelay applies to transport 0 before it is created.
        await WaitUntil(() => { lock (h.Factory.Created) return h.Factory.Created.Count > 0; });
        var t = h.Factory[0];
        t.SendDelay = true;
        await h.Transport(0);

        var sends = Enumerable.Range(0, 8)
            .Select(i => i % 2 == 0
                ? h.Client.SendBinaryAsync(new byte[] { 1, 2, 3 })
                : h.Client.SendEventAsync("host:update", new { screenWidth = 100 }))
            .ToArray();
        await Task.WhenAll(sends);

        Assert.Equal(1, t.MaxConcurrentSends);
        Assert.Equal(9, t.Sent.Count); // register + 8
    }

    [Fact]
    public async Task Secrets_are_not_exposed_by_ToString()
    {
        await using var h = new Harness(Secret);
        var options = new RelayOptions(new Uri("wss://r/ws"), "id", "n", "g");
        Assert.DoesNotContain(Secret, options.ToString());
        Assert.DoesNotContain(Secret, h.Client.ToString());
        Assert.DoesNotContain(Secret, h.Secrets.ToString());
    }

    [Fact]
    public async Task Send_before_connect_throws_without_leaking_secrets()
    {
        var client = new RelayClient(
            new RelayOptions(new Uri("wss://r/ws"), "id", "n", "g"),
            () => new RegistrationSnapshot(1, 1, [], 0, "os"),
            new InMemoryHostSecretStore(Secret),
            new FakeFactory());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendBinaryAsync(new byte[1]));
        Assert.DoesNotContain(Secret, ex.Message);
    }

    [Fact]
    public async Task Close_4403_clears_the_secret_reports_revoked_and_stops_retrying()
    {
        await using var h = new Harness(Secret);
        var t0 = await h.Transport(0);
        t0.PushClose(4403, "Host unknown or revoked");

        var dc = await h.Next<DisconnectedEvent>();
        Assert.True(dc.Revoked);
        Assert.Equal(4403, dc.CloseCode);
        Assert.Null(h.Secrets.Load());
        Assert.Equal(RelayStopReason.Revoked, await h.Run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Single(h.Factory.Created);
        Assert.Empty(h.Delays);
        await WaitUntil(() => h.Client.Events.Completion.IsCompleted);
    }

    [Fact]
    public async Task Close_4401_keeps_the_secret()
    {
        await using var h = new Harness(Secret);
        var t0 = await h.Transport(0);
        t0.PushClose(4401, "bad");
        var dc = await h.Next<DisconnectedEvent>();
        Assert.False(dc.Revoked);
        Assert.Equal(Secret, h.Secrets.Load());
    }

    [Fact]
    public async Task Cancellation_stops_run_and_completes_events()
    {
        var h = new Harness();
        await h.Transport(0);
        await h.DisposeAsync();
        Assert.Equal(RelayStopReason.Cancelled, await h.Run);
        await WaitUntil(() => h.Client.Events.Completion.IsCompleted);
    }

    // ---- Direct connection (T15) ----

    private sealed class FakeDirectPath : IDirectPath
    {
        public bool IsOpen { get; set; } = true;
        public bool Accept { get; set; } = true;
        public ConcurrentQueue<(byte Kind, byte[] Data)> Sent { get; } = new();

        public bool TrySend(byte kind, ReadOnlySpan<byte> data)
        {
            if (!Accept) return false;
            Sent.Enqueue((kind, data.ToArray()));
            return true;
        }
    }

    [Fact]
    public async Task Register_payload_advertises_direct_when_enabled()
    {
        await using var h = new Harness(direct: true);
        var p = (await h.Transport(0)).RegisterPayload();
        Assert.True(p.GetProperty("direct").GetBoolean());
    }

    [Fact]
    public async Task Registered_ice_servers_are_parsed_and_invalid_entries_skipped()
    {
        await using var h = new Harness(direct: true);
        var t = await h.Transport(0);
        t.PushText("""{"event":"host:registered","payload":{"hostId":"win-1234","pairingCode":"1","pairingUrl":"u","controllerCount":0,"iceServers":[{"urls":"stun:stun.example:3478"},{"username":"x"},{"urls":"turn:turn.example:3478","username":"u","credential":"c"}]}}""");
        var r = await h.Next<RegisteredEvent>();
        Assert.Equal(new[] { new IceServer("stun:stun.example:3478"), new IceServer("turn:turn.example:3478", "u", "c") }, r.IceServers!);
        Assert.DoesNotContain("s3cret", new IceServer("turn:x", "u", "s3cret").ToString());
    }

    [Fact]
    public async Task Host_rtc_maps_to_signal_events_and_needs_from_id_and_kind()
    {
        await using var h = new Harness(direct: true);
        var t = await h.Transport(0);
        t.PushText("""{"event":"host:rtc","payload":{"id":"a1","kind":"offer","sdp":"v=0"}}""");
        t.PushText("""{"event":"host:rtc","payload":{"from":"p1","id":"a1","kind":"offer","sdp":"v=0"}}""");
        t.PushText("""{"event":"host:rtc","payload":{"from":"p1","id":"a1","kind":"candidate","candidate":"candidate:1 1 udp 1 10.0.0.2 5000 typ host","mid":"0"}}""");

        Assert.Equal(new RtcSignalEvent("p1", "a1", "offer", "v=0", null, null), await h.Next<RtcSignalEvent>());
        Assert.Equal(new RtcSignalEvent("p1", "a1", "candidate", null, "candidate:1 1 udp 1 10.0.0.2 5000 typ host", "0"), await h.Next<RtcSignalEvent>());
    }

    [Fact]
    public async Task Open_direct_path_carries_frames_audio_and_cursor_but_not_other_events()
    {
        await using var h = new Harness(direct: true);
        var t = await h.Transport(0);
        var path = new FakeDirectPath();
        h.Client.DirectPath = path;
        int before = t.Sent.Count;

        await h.Client.SendBinaryAsync(new byte[] { 0x44, 0x02, 9 });
        Assert.True(await h.Client.TrySendBinaryAsync(new byte[] { 0x44, 0x03 }, TimeSpan.FromSeconds(1)));
        await h.Client.SendEventAsync("host:cursor", new { x = 0.5, y = 0.25 });
        await h.Client.SendEventAsync("host:update", new { activeMonitor = 0 });

        var sent = path.Sent.ToArray();
        Assert.Equal(3, sent.Length);
        Assert.Equal(DirectFraming.Binary, sent[0].Kind);
        Assert.Equal(new byte[] { 0x44, 0x02, 9 }, sent[0].Data);
        Assert.Equal(DirectFraming.Binary, sent[1].Kind);
        Assert.Equal(DirectFraming.Json, sent[2].Kind);
        var cursor = JsonDocument.Parse(sent[2].Data).RootElement;
        Assert.Equal("host:cursor", cursor.GetProperty("event").GetString());
        Assert.Equal(0.25, cursor.GetProperty("payload").GetProperty("y").GetDouble());
        // Only host:update reached the relay socket.
        Assert.Equal(before + 1, t.Sent.Count);
        Assert.Contains("host:update", Encoding.UTF8.GetString(t.Sent.Last().Data));
    }

    [Fact]
    public async Task Closed_or_failing_direct_path_falls_back_to_the_relay()
    {
        await using var h = new Harness(direct: true);
        var t = await h.Transport(0);
        var path = new FakeDirectPath { IsOpen = false };
        h.Client.DirectPath = path;

        await h.Client.SendBinaryAsync(new byte[] { 0x44, 0x02, 1 });
        path.IsOpen = true;
        path.Accept = false;
        await h.Client.SendBinaryAsync(new byte[] { 0x44, 0x02, 2 });

        Assert.Empty(path.Sent);
        Assert.Contains(t.Sent, s => s.Binary && s.Data.SequenceEqual(new byte[] { 0x44, 0x02, 1 }));
        Assert.Contains(t.Sent, s => s.Binary && s.Data.SequenceEqual(new byte[] { 0x44, 0x02, 2 }));
    }

    [Fact]
    public async Task Direct_json_accepts_only_acks_keyframe_requests_and_input()
    {
        await using var h = new Harness(direct: true);
        await h.Transport(0);
        void Push(string json) => h.Client.HandleDirectJson(Encoding.UTF8.GetBytes(json));

        Push("""{"event":"host:registered","payload":{"hostId":"evil","pairingCode":"1","pairingUrl":"u","controllerCount":9}}""");
        Push("""{"event":"host:listen","payload":{"on":true}}""");
        Push("{not json");
        Push("""{"event":"host:frame_ack","payload":{"seq":12,"relay":true}}""");
        Push("""{"event":"host:keyframe_request","payload":{}}""");
        Push("""{"event":"client:input","payload":{"type":"click","x":0.5}}""");

        var events = new List<RelayEvent>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (events.Count < 3) events.Add(await h.Client.Events.ReadAsync(timeout.Token));
        Assert.Equal(new FrameAckEvent(12, false), events[0]);
        Assert.IsType<KeyframeRequestEvent>(events[1]);
        Assert.Equal("click", Assert.IsType<InputEvent>(events[2]).Payload.GetProperty("type").GetString());
        Assert.False(h.Client.Events.TryRead(out _));
    }
}
