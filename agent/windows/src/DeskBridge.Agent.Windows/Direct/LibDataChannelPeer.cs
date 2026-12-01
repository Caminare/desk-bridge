using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DeskBridge.Agent.Core.Direct;
using static DeskBridge.Agent.Windows.Direct.LibDataChannelNative;

namespace DeskBridge.Agent.Windows.Direct;

/// <summary>
/// One answering WebRTC peer connection on libdatachannel, accepting the controller's <c>deskbridge</c> data channel
/// (T15). Native callbacks run on libdatachannel threads and are routed by id; the peer is never disposed from one.
/// </summary>
internal sealed unsafe class LibDataChannelPeer : IDirectPeer
{
    /// <summary>Data channel label the controller opens.</summary>
    public const string Label = "deskbridge";

    /// <summary>
    /// A send that would leave more than this queued in the library fails, so the connector drops the channel and the
    /// stream falls back to the relay rather than piling up behind a stalled link. Frames are already limited by the
    /// send window; this only catches a link that stopped draining.
    /// </summary>
    public const int MaxBufferedBytes = 16 * 1024 * 1024;

    private static readonly ConcurrentDictionary<int, LibDataChannelPeer> ByPeerConnection = new();
    private static readonly ConcurrentDictionary<int, LibDataChannelPeer> ByChannel = new();

    private readonly int _pc;
    private int _dc = -1;
    private int _opened;
    private int _closed;
    private int _disposed;

    public event Action<string>? LocalAnswer;
    public event Action<string, string?>? LocalCandidate;
    public event Action? Opened;
    public event Action<string>? Closed;
    public event Action<byte[]>? Message;

    public LibDataChannelPeer(IReadOnlyList<IceServer> iceServers)
    {
        var urls = new byte*[Math.Max(1, iceServers.Count)];
        try
        {
            for (int i = 0; i < iceServers.Count; i++) urls[i] = Utf8(IceUrl(iceServers[i]));
            fixed (byte** list = urls)
            {
                var config = new RtcConfiguration
                {
                    IceServers = iceServers.Count > 0 ? list : null,
                    IceServersCount = iceServers.Count,
                };
                _pc = rtcCreatePeerConnection(&config);
            }
        }
        finally
        {
            for (int i = 0; i < urls.Length; i++) NativeMemory.Free(urls[i]);
        }
        if (_pc < 0) throw new InvalidOperationException($"rtcCreatePeerConnection failed ({_pc}).");
        ByPeerConnection[_pc] = this;
        Check(rtcSetLocalDescriptionCallback(_pc, &OnLocalDescription), "local description callback");
        Check(rtcSetLocalCandidateCallback(_pc, &OnLocalCandidate), "local candidate callback");
        Check(rtcSetStateChangeCallback(_pc, &OnStateChange), "state callback");
        Check(rtcSetDataChannelCallback(_pc, &OnDataChannel), "data channel callback");
    }

    /// <summary>
    /// libdatachannel takes one URL string per server: <c>stun:host:port</c>, or for TURN
    /// <c>turn:user:password@host:port</c> (and <c>turns:</c>) with the credentials percent-encoded.
    /// </summary>
    internal static string IceUrl(IceServer server)
    {
        if (server.Username is null && server.Credential is null) return server.Urls;
        int colon = server.Urls.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0) return server.Urls;
        string scheme = server.Urls[..colon];
        if (scheme is not ("turn" or "turns")) return server.Urls;
        string user = Uri.EscapeDataString(server.Username ?? "");
        string pass = Uri.EscapeDataString(server.Credential ?? "");
        return $"{scheme}:{user}:{pass}@{server.Urls[(colon + 1)..]}";
    }

    public void SetRemoteOffer(string sdp)
    {
        byte* s = Utf8(sdp);
        byte* t = Utf8("offer");
        try
        {
            Check(rtcSetRemoteDescription(_pc, s, t), "remote description");
        }
        finally
        {
            NativeMemory.Free(s);
            NativeMemory.Free(t);
        }
    }

    public void AddRemoteCandidate(string candidate, string? mid)
    {
        byte* c = Utf8(candidate);
        byte* m = Utf8(mid);
        try
        {
            // A candidate the library cannot use is not fatal: others may still connect.
            _ = rtcAddRemoteCandidate(_pc, c, m);
        }
        finally
        {
            NativeMemory.Free(c);
            NativeMemory.Free(m);
        }
    }

    public bool Send(ReadOnlySpan<byte> message)
    {
        int dc = Volatile.Read(ref _dc);
        if (dc < 0 || Volatile.Read(ref _closed) != 0) return false;
        if (rtcGetBufferedAmount(dc) > MaxBufferedBytes) return false;
        fixed (byte* p = message) return rtcSendMessage(dc, p, message.Length) >= 0;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _closed, 1);
        int dc = Interlocked.Exchange(ref _dc, -1);
        // Unroute first, so callbacks that fire during teardown find no peer.
        ByPeerConnection.TryRemove(_pc, out _);
        if (dc >= 0)
        {
            ByChannel.TryRemove(dc, out _);
            _ = rtcDeleteDataChannel(dc);
        }
        _ = rtcDeletePeerConnection(_pc);
    }

    private void Accept(int dc)
    {
        if (!IsOurLabel(dc) || Interlocked.CompareExchange(ref _dc, dc, -1) != -1)
        {
            // Not ours, or a second channel: leave it unrouted; it goes away with the peer connection.
            return;
        }
        ByChannel[dc] = this;
        _ = rtcSetOpenCallback(dc, &OnOpen);
        _ = rtcSetClosedCallback(dc, &OnClosed);
        _ = rtcSetErrorCallback(dc, &OnError);
        _ = rtcSetMessageCallback(dc, &OnMessage);
        // An incoming channel may already be open when the library hands it over.
        if (rtcIsOpen(dc)) RaiseOpened();
    }

    private static bool IsOurLabel(int dc)
    {
        byte* buffer = stackalloc byte[64];
        int n = rtcGetDataChannelLabel(dc, buffer, 64);
        return n > 0 && FromUtf8(buffer) == Label;
    }

    private void RaiseOpened()
    {
        if (Volatile.Read(ref _closed) != 0 || Interlocked.Exchange(ref _opened, 1) != 0) return;
        Opened?.Invoke();
    }

    private void RaiseClosed(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        Closed?.Invoke(reason);
    }

    private static void Check(int result, string what)
    {
        if (result < RTC_ERR_SUCCESS) throw new InvalidOperationException($"libdatachannel {what} failed ({result}).");
    }

    // ---- Native callbacks: never let an exception reach native code ----

    private static void Route(ConcurrentDictionary<int, LibDataChannelPeer> map, int id, Action<LibDataChannelPeer> action)
    {
        try
        {
            if (map.TryGetValue(id, out var peer) && Volatile.Read(ref peer._disposed) == 0) action(peer);
        }
        catch (Exception)
        {
            // A handler failed; the connector's timeout and close paths still clean up.
        }
    }

    [UnmanagedCallersOnly]
    private static void OnLocalDescription(int pc, byte* sdp, byte* type, nint user)
    {
        string? s = FromUtf8(sdp);
        string? t = FromUtf8(type);
        if (s is null || t != "answer") return;
        Route(ByPeerConnection, pc, p => p.LocalAnswer?.Invoke(s));
    }

    [UnmanagedCallersOnly]
    private static void OnLocalCandidate(int pc, byte* candidate, byte* mid, nint user)
    {
        string? c = FromUtf8(candidate);
        string? m = FromUtf8(mid);
        if (string.IsNullOrEmpty(c)) return;
        Route(ByPeerConnection, pc, p => p.LocalCandidate?.Invoke(c, m));
    }

    [UnmanagedCallersOnly]
    private static void OnStateChange(int pc, int state, nint user)
    {
        if (state is RTC_FAILED or RTC_CLOSED)
            Route(ByPeerConnection, pc, p => p.RaiseClosed(state == RTC_FAILED ? "connection failed" : "connection closed"));
    }

    [UnmanagedCallersOnly]
    private static void OnDataChannel(int pc, int dc, nint user) => Route(ByPeerConnection, pc, p => p.Accept(dc));

    [UnmanagedCallersOnly]
    private static void OnOpen(int dc, nint user) => Route(ByChannel, dc, p => p.RaiseOpened());

    [UnmanagedCallersOnly]
    private static void OnClosed(int dc, nint user) => Route(ByChannel, dc, p => p.RaiseClosed("channel closed"));

    [UnmanagedCallersOnly]
    private static void OnError(int dc, byte* error, nint user) => Route(ByChannel, dc, p => p.RaiseClosed("channel error"));

    [UnmanagedCallersOnly]
    private static void OnMessage(int dc, byte* message, int size, nint user)
    {
        // A negative size is a text message; the protocol only uses binary, so that drops the channel.
        if (size < 0)
        {
            Route(ByChannel, dc, p => p.RaiseClosed("text message"));
            return;
        }
        var data = new ReadOnlySpan<byte>(message, size).ToArray();
        Route(ByChannel, dc, p => p.Message?.Invoke(data));
    }
}

/// <summary>Creates <see cref="LibDataChannelPeer"/>s once <c>datachannel.dll</c> has loaded.</summary>
public sealed unsafe class LibDataChannelPeerFactory : IDirectPeerFactory
{
    private static Action<string>? s_log;

    private LibDataChannelPeerFactory()
    {
    }

    /// <summary>
    /// Loads <c>datachannel.dll</c> and routes its warnings to <paramref name="log"/>; returns null when the library is
    /// missing or broken, in which case the agent does not advertise <c>direct</c>.
    /// </summary>
    public static LibDataChannelPeerFactory? TryCreate(Action<string> log)
    {
        try
        {
            if (!NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, "datachannel.dll"), out _)) return null;
            s_log = log;
            rtcInitLogger(RTC_LOG_WARNING, &OnLog);
            return new LibDataChannelPeerFactory();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            log($"Direct connections unavailable: {ex.GetType().Name}.");
            return null;
        }
    }

    public IDirectPeer Create(IReadOnlyList<IceServer> iceServers) => new LibDataChannelPeer(iceServers);

    [UnmanagedCallersOnly]
    private static void OnLog(int level, byte* message)
    {
        try
        {
            if (LibDataChannelNative.FromUtf8(message) is { } m) s_log?.Invoke($"libdatachannel: {m}");
        }
        catch (Exception)
        {
            // Logging must never fail into native code.
        }
    }
}
