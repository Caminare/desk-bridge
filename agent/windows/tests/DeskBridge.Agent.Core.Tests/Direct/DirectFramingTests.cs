using System.Text;
using DeskBridge.Agent.Core.Direct;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Direct;

public class DirectFramingTests
{
    private static List<byte[]> Chunks(byte kind, byte[] data, int chunkBytes = DirectFraming.ChunkBytes)
    {
        var chunks = new List<byte[]>();
        Assert.True(DirectFraming.Chunk(kind, data, c => { chunks.Add(c.ToArray()); return true; }, chunkBytes));
        return chunks;
    }

    [Fact]
    public void Chunks_match_the_controller_vector()
    {
        // Same vector as tests/directFraming.test.ts, so both sides frame identically.
        var chunks = Chunks(DirectFraming.Json, Encoding.ASCII.GetBytes("hello"), chunkBytes: 4);
        Assert.Equal(2, chunks.Count);
        Assert.Equal(new byte[] { 0x02, 0x68, 0x65, 0x6c }, chunks[0]);
        Assert.Equal(new byte[] { 0x82, 0x6c, 0x6f }, chunks[1]);
    }

    [Fact]
    public void Empty_message_is_one_header_only_chunk()
    {
        var chunk = Assert.Single(Chunks(DirectFraming.Binary, []));
        Assert.Equal(new byte[] { 0x81 }, chunk);
    }

    [Fact]
    public void Default_chunks_never_exceed_16_KiB_and_round_trip()
    {
        var data = new byte[100_000];
        new Random(7).NextBytes(data);
        var chunks = Chunks(DirectFraming.Binary, data);
        Assert.All(chunks, c => Assert.True(c.Length <= DirectFraming.ChunkBytes));
        Assert.Equal(7, chunks.Count);

        var r = new DirectReassembler();
        DirectMessage? done = null;
        foreach (var c in chunks)
        {
            Assert.Null(done);
            done = r.Push(c);
        }
        Assert.Equal(DirectFraming.Binary, done!.Value.Kind);
        Assert.Equal(data, done.Value.Data);
    }

    [Fact]
    public void Chunk_stops_when_a_send_fails()
    {
        int calls = 0;
        Assert.False(DirectFraming.Chunk(DirectFraming.Binary, new byte[50], _ => ++calls < 2, chunkBytes: 10));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Reassembler_rejects_protocol_errors()
    {
        Assert.Throws<InvalidDataException>(() => new DirectReassembler().Push([]));
        Assert.Throws<InvalidDataException>(() => new DirectReassembler().Push([0x83, 1]));
        var mixed = new DirectReassembler();
        Assert.Null(mixed.Push([0x01, 1]));
        Assert.Throws<InvalidDataException>(() => mixed.Push([0x82, 2]));
    }

    [Fact]
    public void Reassembler_rejects_messages_over_8_MiB()
    {
        var r = new DirectReassembler();
        var chunk = new byte[1 + 1024 * 1024];
        chunk[0] = DirectFraming.Binary;
        for (int i = 0; i < 8; i++) Assert.Null(r.Push(chunk));
        Assert.Throws<InvalidDataException>(() => r.Push(chunk));
    }
}
