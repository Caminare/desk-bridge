using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using DeskBridge.Agent.Core.Protocol;

namespace DeskBridge.Agent.Core.Audio;

/// <summary>A parsed Listen audio packet. <see cref="PayloadOffset"/> is relative to the start of the message.</summary>
public sealed record ParsedAudioPacket(AudioPacketHeader Header, uint Seq, int PayloadOffset, int PayloadLength);

/// <summary>
/// Listen audio packets (docs/specs/listen-audio.md), in the same envelope as frames:
/// <code>
/// byte 0     0x44 ('D')
/// byte 1     0x03 (audio packet)
/// bytes 2-3  big-endian uint16 header length N
/// bytes 4..  N bytes of UTF-8 JSON header: { hostId?, seq, sr: 48000, ch: 2, dur: 20 }
/// rest       one Opus packet (non-empty)
/// </code>
/// The header is written with the same <c>JSON.stringify</c>-compatible writer as frame headers, so the bytes
/// match the TypeScript side (golden vector tests/fixtures/frames/a3_audio_packet.bin).
/// </summary>
public static class AudioPacketCodec
{
    public const byte Version = 0x03;
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int FrameMs = 20;

    private const int MaxHeaderLength = 0xFFFF;

    [ThreadStatic]
    private static ArrayBufferWriter<byte>? s_headerScratch;

    /// <summary>Encodes a packet as the agent sends it: <c>{"seq":…,"sr":48000,"ch":2,"dur":20}</c>, no hostId.</summary>
    /// <exception cref="ArgumentException"><paramref name="opus"/> is empty.</exception>
    public static byte[] Encode(uint seq, ReadOnlySpan<byte> opus) =>
        Encode(new AudioPacketHeader { Seq = seq, Sr = SampleRate, Ch = Channels, Dur = FrameMs }, opus);

    /// <summary>Encodes a packet with an arbitrary header (fields written in declaration order, nulls omitted).</summary>
    /// <exception cref="ArgumentException"><paramref name="opus"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">The JSON header exceeds 65535 bytes.</exception>
    public static byte[] Encode(AudioPacketHeader header, ReadOnlySpan<byte> opus)
    {
        if (opus.IsEmpty) throw new ArgumentException("An audio packet needs a non-empty Opus payload.", nameof(opus));
        ArrayBufferWriter<byte> head = s_headerScratch ??= new ArrayBufferWriter<byte>(64);
        head.ResetWrittenCount();
        var j = new JsJson(head);
        j.BeginObject();
        j.Str("hostId"u8, header.HostId);
        j.Num("seq"u8, header.Seq);
        j.Num("sr"u8, header.Sr);
        j.Num("ch"u8, header.Ch);
        j.Num("dur"u8, header.Dur);
        j.EndObject();
        int n = head.WrittenCount;
        if (n > MaxHeaderLength) throw new InvalidOperationException("audio header too large");

        byte[] result = new byte[4 + n + opus.Length];
        result[0] = FrameCodec.Magic;
        result[1] = Version;
        result[2] = (byte)(n >> 8);
        result[3] = (byte)n;
        head.WrittenSpan.CopyTo(result.AsSpan(4));
        opus.CopyTo(result.AsSpan(4 + n));
        return result;
    }

    /// <summary>
    /// Parses an audio packet with the same rules as <c>parseAudioPacket</c> in src/lib/audioProtocol.ts. Returns false
    /// for anything malformed: bad magic or version, header past the buffer, header that is not a JSON object,
    /// <c>seq</c> missing or not an integer in 0..2^32-1, <c>sr</c> other than 48000, <c>ch</c> other than 1 or 2,
    /// <c>dur</c> missing or not a positive number, or an empty payload. As with frames, a field of the wrong JSON
    /// type (for example <c>"seq":"1"</c>) is rejected because the header is deserialized into typed fields.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> buf, [NotNullWhen(true)] out ParsedAudioPacket? packet)
    {
        packet = null;
        if (buf.Length < 5 || buf[0] != FrameCodec.Magic || buf[1] != Version) return false;
        int headerLen = (buf[2] << 8) | buf[3];
        int payloadOffset = 4 + headerLen;
        if (buf.Length <= payloadOffset) return false;

        AudioPacketHeader? header;
        try
        {
            header = JsonSerializer.Deserialize(buf[4..payloadOffset], FrameJsonContext.Default.AudioPacketHeader);
        }
        catch (JsonException)
        {
            return false;
        }
        if (header is null) return false;
        if (header.Seq is not { } seq || !IsInteger(seq) || seq < 0 || seq > uint.MaxValue) return false;
        if (header.Sr != SampleRate) return false;
        if (header.Ch is not (1.0 or 2.0)) return false;
        if (header.Dur is not { } dur || !double.IsFinite(dur) || dur <= 0) return false;

        packet = new ParsedAudioPacket(header, (uint)seq, payloadOffset, buf.Length - payloadOffset);
        return true;
    }

    private static bool IsInteger(double d) => double.IsFinite(d) && Math.Floor(d) == d;
}
