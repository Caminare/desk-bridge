using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DeskBridge.Agent.Core.Direct;
using DeskBridge.Agent.Windows.Direct;
using Xunit;
using static DeskBridge.Agent.Windows.Direct.LibDataChannelNative;

namespace DeskBridge.Agent.Windows.Tests.Direct;

public class LibDataChannelNativeTests
{
    [Fact]
    public void Configuration_layout_matches_the_C_struct()
    {
        // Same numbers as agent/windows/eng/libdatachannel/layout.expected.txt, which build.ps1 checks against rtc.h.
        Assert.Equal(56, Unsafe.SizeOf<RtcConfiguration>());
        (string Field, int Offset)[] expected =
        [
            (nameof(RtcConfiguration.IceServers), 0),
            (nameof(RtcConfiguration.IceServersCount), 8),
            (nameof(RtcConfiguration.ProxyServer), 16),
            (nameof(RtcConfiguration.BindAddress), 24),
            (nameof(RtcConfiguration.CertificateType), 32),
            (nameof(RtcConfiguration.IceTransportPolicy), 36),
            (nameof(RtcConfiguration.EnableIceTcp), 40),
            (nameof(RtcConfiguration.EnableIceUdpMux), 41),
            (nameof(RtcConfiguration.DisableAutoNegotiation), 42),
            (nameof(RtcConfiguration.ForceMediaTransport), 43),
            (nameof(RtcConfiguration.PortRangeBegin), 44),
            (nameof(RtcConfiguration.PortRangeEnd), 46),
            (nameof(RtcConfiguration.Mtu), 48),
            (nameof(RtcConfiguration.MaxMessageSize), 52),
        ];
        foreach (var (field, offset) in expected)
            Assert.Equal(offset, (int)Marshal.OffsetOf<RtcConfiguration>(field));
    }

    [Theory]
    [InlineData("stun:stun.example:3478", null, null, "stun:stun.example:3478")]
    [InlineData("turn:turn.example:3478", "user", "pass", "turn:user:pass@turn.example:3478")]
    [InlineData("turns:turn.example:5349?transport=tcp", "a@b", "p:w/d", "turns:a%40b:p%3Aw%2Fd@turn.example:5349?transport=tcp")]
    [InlineData("stun:stun.example", "ignored", "ignored", "stun:stun.example")]
    public void Ice_urls_carry_percent_encoded_turn_credentials(string urls, string? user, string? credential, string expected)
    {
        Assert.Equal(expected, LibDataChannelPeer.IceUrl(new IceServer(urls, user, credential)));
    }
}
