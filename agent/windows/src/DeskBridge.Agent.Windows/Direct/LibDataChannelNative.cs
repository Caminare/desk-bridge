using System.Runtime.InteropServices;

namespace DeskBridge.Agent.Windows.Direct;

/// <summary>
/// libdatachannel C API (<c>rtc/rtc.h</c>, vendored next to <c>datachannel.dll</c> in
/// <c>third_party/libdatachannel</c>). Only the data channel calls the agent uses. On x64 every calling convention
/// is the same, so the callbacks are plain unmanaged function pointers.
/// </summary>
internal static unsafe partial class LibDataChannelNative
{
    public const string Lib = "datachannel";

    public const int RTC_ERR_SUCCESS = 0;

    // rtcState
    public const int RTC_NEW = 0;
    public const int RTC_CONNECTING = 1;
    public const int RTC_CONNECTED = 2;
    public const int RTC_DISCONNECTED = 3;
    public const int RTC_FAILED = 4;
    public const int RTC_CLOSED = 5;

    // rtcLogLevel
    public const int RTC_LOG_NONE = 0;
    public const int RTC_LOG_ERROR = 2;
    public const int RTC_LOG_WARNING = 3;

    /// <summary><c>rtcConfiguration</c>. Booleans are C <c>bool</c> (one byte); the layout is checked by a test against <c>layout.c</c>'s output.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RtcConfiguration
    {
        public byte** IceServers;
        public int IceServersCount;
        public byte* ProxyServer;
        public byte* BindAddress;
        public int CertificateType;
        public int IceTransportPolicy;
        public byte EnableIceTcp;
        public byte EnableIceUdpMux;
        public byte DisableAutoNegotiation;
        public byte ForceMediaTransport;
        public ushort PortRangeBegin;
        public ushort PortRangeEnd;
        public int Mtu;
        public int MaxMessageSize;
    }

    [LibraryImport(Lib)]
    public static partial void rtcInitLogger(int level, delegate* unmanaged<int, byte*, void> cb);

    [LibraryImport(Lib)]
    public static partial int rtcCreatePeerConnection(RtcConfiguration* config);

    [LibraryImport(Lib)]
    public static partial int rtcDeletePeerConnection(int pc);

    [LibraryImport(Lib)]
    public static partial int rtcSetLocalDescriptionCallback(int pc, delegate* unmanaged<int, byte*, byte*, nint, void> cb);

    [LibraryImport(Lib)]
    public static partial int rtcSetLocalCandidateCallback(int pc, delegate* unmanaged<int, byte*, byte*, nint, void> cb);

    [LibraryImport(Lib)]
    public static partial int rtcSetStateChangeCallback(int pc, delegate* unmanaged<int, int, nint, void> cb);

    [LibraryImport(Lib)]
    public static partial int rtcSetDataChannelCallback(int pc, delegate* unmanaged<int, int, nint, void> cb);

    [LibraryImport(Lib)]
    public static partial int rtcSetRemoteDescription(int pc, byte* sdp, byte* type);

    [LibraryImport(Lib)]
    public static partial int rtcAddRemoteCandidate(int pc, byte* cand, byte* mid);

    [LibraryImport(Lib)]
    public static partial int rtcCreateDataChannel(int pc, byte* label);

    [LibraryImport(Lib)]
    public static partial int rtcGetDataChannelLabel(int dc, byte* buffer, int size);

    [LibraryImport(Lib)]
    public static partial int rtcDeleteDataChannel(int dc);

    [LibraryImport(Lib)]
    public static partial int rtcSetOpenCallback(int id, delegate* unmanaged<int, nint, void> cb);

    [LibraryImport(Lib)]
    public static partial int rtcSetClosedCallback(int id, delegate* unmanaged<int, nint, void> cb);

    [LibraryImport(Lib)]
    public static partial int rtcSetErrorCallback(int id, delegate* unmanaged<int, byte*, nint, void> cb);

    [LibraryImport(Lib)]
    public static partial int rtcSetMessageCallback(int id, delegate* unmanaged<int, byte*, int, nint, void> cb);

    [LibraryImport(Lib)]
    public static partial int rtcSendMessage(int id, byte* data, int size);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool rtcIsOpen(int id);

    [LibraryImport(Lib)]
    public static partial int rtcGetBufferedAmount(int id);

    /// <summary>A NUL-terminated UTF-8 copy for one native call; free with <see cref="NativeMemory.Free"/>.</summary>
    public static byte* Utf8(string? s)
    {
        if (s is null) return null;
        int n = System.Text.Encoding.UTF8.GetByteCount(s);
        byte* p = (byte*)NativeMemory.Alloc((nuint)n + 1);
        fixed (char* c = s) System.Text.Encoding.UTF8.GetBytes(c, s.Length, p, n);
        p[n] = 0;
        return p;
    }

    public static string? FromUtf8(byte* p) => p is null ? null : Marshal.PtrToStringUTF8((nint)p);
}
