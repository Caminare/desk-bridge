namespace DeskBridge.Agent.Core.Direct;

/// <summary>
/// Direct connection (T15) data channel framing, matching <c>src/lib/directFraming.ts</c>: every message is split
/// into chunks of at most <see cref="ChunkBytes"/>; byte 0 of each chunk is the message kind, with <see cref="Last"/>
/// set on the final chunk. Spec: <c>docs/specs/direct-connection.md</c>.
/// </summary>
public static class DirectFraming
{
    /// <summary>A binary DeskBridge message (v2 frame or audio packet), exactly as on the relay WebSocket.</summary>
    public const byte Binary = 1;
    /// <summary>A UTF-8 JSON <c>{ event, payload }</c>.</summary>
    public const byte Json = 2;
    public const byte Last = 0x80;
    /// <summary>Largest data channel message, header byte included (16 KiB, accepted by every WebRTC stack).</summary>
    public const int ChunkBytes = 16 * 1024;
    /// <summary>Largest reassembled message accepted, like the relay's WebSocket limit.</summary>
    public const int MaxMessageBytes = 8 * 1024 * 1024;

    /// <summary>Splits one message into chunks and passes each to <paramref name="send"/>; stops and returns false when it does.</summary>
    public static bool Chunk(byte kind, ReadOnlySpan<byte> data, Func<ReadOnlyMemory<byte>, bool> send, int chunkBytes = ChunkBytes)
    {
        int room = chunkBytes - 1;
        int offset = 0;
        byte[] chunk = new byte[Math.Min(chunkBytes, data.Length + 1)];
        do
        {
            int end = Math.Min(data.Length, offset + room);
            int length = 1 + end - offset;
            chunk[0] = (byte)(kind | (end == data.Length ? Last : 0));
            data[offset..end].CopyTo(chunk.AsSpan(1));
            if (!send(chunk.AsMemory(0, length))) return false;
            offset = end;
        }
        while (offset < data.Length);
        return true;
    }
}

public readonly record struct DirectMessage(byte Kind, byte[] Data);

/// <summary>Joins chunks back into messages. Throws <see cref="InvalidDataException"/> on a protocol error.</summary>
public sealed class DirectReassembler
{
    private readonly MemoryStream _parts = new();
    private byte _kind;

    /// <returns>The completed message when <paramref name="chunk"/> was its last chunk, otherwise null.</returns>
    public DirectMessage? Push(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty) throw new InvalidDataException("Empty chunk.");
        byte kind = (byte)(chunk[0] & ~DirectFraming.Last);
        if (kind is not (DirectFraming.Binary or DirectFraming.Json)) throw new InvalidDataException($"Unknown kind {kind}.");
        if (_kind != 0 && kind != _kind) throw new InvalidDataException("Kind changed mid-message.");
        if (_parts.Length + chunk.Length - 1 > DirectFraming.MaxMessageBytes) throw new InvalidDataException("Message too big.");
        _kind = kind;
        _parts.Write(chunk[1..]);
        if ((chunk[0] & DirectFraming.Last) == 0) return null;
        var message = new DirectMessage(kind, _parts.ToArray());
        _parts.SetLength(0);
        _kind = 0;
        return message;
    }
}
