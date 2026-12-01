namespace DeskBridge.Agent.Core.Direct;

/// <summary>An ICE server from the relay's <c>iceServers</c> (<c>DESKBRIDGE_ICE_SERVERS</c>).</summary>
public sealed record IceServer(string Urls, string? Username = null, string? Credential = null)
{
    // Keep the TURN credential out of logs and exception messages.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Urls = ").Append(Urls).Append(", Username = ").Append(Username)
            .Append(", Credential = ").Append(Credential is null ? "null" : "***");
        return true;
    }
}

/// <summary>Creates the answering side of one direct connection attempt (libdatachannel on Windows).</summary>
public interface IDirectPeerFactory
{
    IDirectPeer Create(IReadOnlyList<IceServer> iceServers);
}

/// <summary>
/// One WebRTC peer connection that answers a controller's offer and accepts its <c>deskbridge</c> data channel.
/// Events may be raised on any thread, including native library threads; handlers must be quick and must not
/// dispose the peer synchronously.
/// </summary>
public interface IDirectPeer : IDisposable
{
    /// <summary>The local answer SDP, after <see cref="SetRemoteOffer"/>.</summary>
    event Action<string>? LocalAnswer;
    /// <summary>A local ICE candidate and its media id.</summary>
    event Action<string, string?>? LocalCandidate;
    /// <summary>The <c>deskbridge</c> data channel is open.</summary>
    event Action? Opened;
    /// <summary>The channel or connection closed or failed; raised at most once.</summary>
    event Action<string>? Closed;
    /// <summary>One binary data channel message (a chunk; see <see cref="DirectFraming"/>).</summary>
    event Action<byte[]>? Message;

    void SetRemoteOffer(string sdp);
    void AddRemoteCandidate(string candidate, string? mid);
    /// <summary>Sends one binary data channel message; false when the channel is not open or the send failed.</summary>
    bool Send(ReadOnlySpan<byte> message);
}

/// <summary>What <see cref="Relay.RelayClient"/> needs to route frames, audio and cursor messages onto the channel.</summary>
public interface IDirectPath
{
    bool IsOpen { get; }
    /// <summary>Sends one message (chunked); false when the channel is not open or the send failed.</summary>
    bool TrySend(byte kind, ReadOnlySpan<byte> data);
}
