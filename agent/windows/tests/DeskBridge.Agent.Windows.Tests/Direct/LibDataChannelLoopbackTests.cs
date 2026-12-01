using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using DeskBridge.Agent.Core.Direct;
using DeskBridge.Agent.Windows.Direct;
using Xunit;
using static DeskBridge.Agent.Windows.Direct.LibDataChannelNative;

namespace DeskBridge.Agent.Windows.Tests.Direct;

/// <summary>
/// End to end on the real library: a raw libdatachannel offerer (standing in for the browser) connects to
/// <see cref="LibDataChannelPeer"/> over host candidates, and framed messages cross both ways.
/// </summary>
public sealed class LibDataChannelLoopbackTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static bool LibraryAvailable() =>
        NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, "datachannel.dll"), out _);

    [Fact]
    public async Task Peer_answers_a_real_offer_and_framed_messages_cross_both_ways()
    {
        if (!LibraryAvailable())
        {
            // CI always builds the DLL (.github/actions/libdatachannel); a local build may not have it.
            if (Environment.GetEnvironmentVariable("CI") is not null) Assert.Fail("datachannel.dll is missing from the test output.");
            return;
        }

        using var offerer = new Offerer();
        using var answerer = new LibDataChannelPeer([]);
        var answererOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answererReceived = Channel.CreateUnbounded<byte[]>();
        answerer.Opened += () => answererOpen.TrySetResult();
        answerer.Message += chunk => answererReceived.Writer.TryWrite(chunk);

        // The answer must reach the offerer before the answerer's candidates do: apply them in order, off the callback thread.
        var toOfferer = Channel.CreateUnbounded<Action>();
        answerer.LocalAnswer += sdp => toOfferer.Writer.TryWrite(() => offerer.SetAnswer(sdp));
        answerer.LocalCandidate += (c, m) => toOfferer.Writer.TryWrite(() => offerer.AddCandidate(c, m));
        using var stop = new CancellationTokenSource(Timeout);
        var applyToOfferer = Task.Run(async () =>
        {
            await foreach (var apply in toOfferer.Reader.ReadAllAsync(stop.Token)) apply();
        });

        answerer.SetRemoteOffer(await offerer.Offer.Task.WaitAsync(Timeout));
        var applyToAnswerer = Task.Run(async () =>
        {
            await foreach (var (c, m) in offerer.Candidates.Reader.ReadAllAsync(stop.Token)) answerer.AddRemoteCandidate(c, m);
        });

        await answererOpen.Task.WaitAsync(Timeout);
        await offerer.Open.Task.WaitAsync(Timeout);

        // Agent to controller: a 100 KB "frame", chunked and reassembled exactly as the controller does.
        var frame = new byte[100_000];
        new Random(15).NextBytes(frame);
        Assert.True(DirectFraming.Chunk(DirectFraming.Binary, frame, c => answerer.Send(c.Span)));
        var reassembler = new DirectReassembler();
        DirectMessage? got = null;
        while (got is null) got = reassembler.Push(await offerer.Received.Reader.ReadAsync(stop.Token));
        Assert.Equal(DirectFraming.Binary, got.Value.Kind);
        Assert.Equal(frame, got.Value.Data);

        // Controller to agent: one JSON chunk.
        byte[] json = """{"event":"host:frame_ack","payload":{"seq":1}}"""u8.ToArray();
        var ack = new byte[json.Length + 1];
        ack[0] = (byte)(DirectFraming.Json | DirectFraming.Last);
        json.CopyTo(ack.AsSpan(1));
        Assert.True(offerer.Send(ack));
        Assert.Equal(ack, await answererReceived.Reader.ReadAsync(stop.Token));

        await stop.CancelAsync();
        await Task.WhenAll(applyToOfferer, applyToAnswerer).ContinueWith(_ => { }, TaskScheduler.Default);
    }
}

/// <summary>The offering side, driven through raw P/Invoke as a browser would drive its own stack.</summary>
internal sealed unsafe class Offerer : IDisposable
{
    private static readonly ConcurrentDictionary<int, Offerer> Offerers = new();

    public int Pc { get; }
    public int Dc { get; }
    public TaskCompletionSource<string> Offer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Channel<(string Candidate, string? Mid)> Candidates { get; } = Channel.CreateUnbounded<(string, string?)>();
    public TaskCompletionSource Open { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Channel<byte[]> Received { get; } = Channel.CreateUnbounded<byte[]>();

    public Offerer()
    {
        var config = new RtcConfiguration();
        Pc = rtcCreatePeerConnection(&config);
        Assert.True(Pc >= 0);
        Offerers[Pc] = this;
        Assert.True(rtcSetLocalDescriptionCallback(Pc, &OnDescription) >= 0);
        Assert.True(rtcSetLocalCandidateCallback(Pc, &OnCandidate) >= 0);
        byte* label = Utf8(LibDataChannelPeer.Label);
        try
        {
            Dc = rtcCreateDataChannel(Pc, label);
        }
        finally
        {
            NativeMemory.Free(label);
        }
        Assert.True(Dc >= 0);
        Offerers[Dc] = this;
        Assert.True(rtcSetOpenCallback(Dc, &OnOpen) >= 0);
        Assert.True(rtcSetMessageCallback(Dc, &OnMessage) >= 0);
    }

    public void SetAnswer(string sdp)
    {
        byte* s = Utf8(sdp);
        byte* t = Utf8("answer");
        try
        {
            Assert.True(rtcSetRemoteDescription(Pc, s, t) >= 0);
        }
        finally
        {
            NativeMemory.Free(s);
            NativeMemory.Free(t);
        }
    }

    public void AddCandidate(string candidate, string? mid)
    {
        byte* c = Utf8(candidate);
        byte* m = Utf8(mid);
        try
        {
            _ = rtcAddRemoteCandidate(Pc, c, m);
        }
        finally
        {
            NativeMemory.Free(c);
            NativeMemory.Free(m);
        }
    }

    public bool Send(ReadOnlySpan<byte> data)
    {
        fixed (byte* p = data) return rtcSendMessage(Dc, p, data.Length) >= 0;
    }

    public void Dispose()
    {
        Offerers.TryRemove(Pc, out _);
        Offerers.TryRemove(Dc, out _);
        _ = rtcDeleteDataChannel(Dc);
        _ = rtcDeletePeerConnection(Pc);
    }

    private static Offerer? Find(int id) => Offerers.TryGetValue(id, out var o) ? o : null;

    [UnmanagedCallersOnly]
    private static void OnDescription(int pc, byte* sdp, byte* type, nint user)
    {
        if (FromUtf8(type) == "offer" && FromUtf8(sdp) is { } s) Find(pc)?.Offer.TrySetResult(s);
    }

    [UnmanagedCallersOnly]
    private static void OnCandidate(int pc, byte* candidate, byte* mid, nint user)
    {
        if (FromUtf8(candidate) is { Length: > 0 } c) Find(pc)?.Candidates.Writer.TryWrite((c, FromUtf8(mid)));
    }

    [UnmanagedCallersOnly]
    private static void OnOpen(int dc, nint user) => Find(dc)?.Open.TrySetResult();

    [UnmanagedCallersOnly]
    private static void OnMessage(int dc, byte* message, int size, nint user)
    {
        if (size >= 0) Find(dc)?.Received.Writer.TryWrite(new ReadOnlySpan<byte>(message, size).ToArray());
    }
}
