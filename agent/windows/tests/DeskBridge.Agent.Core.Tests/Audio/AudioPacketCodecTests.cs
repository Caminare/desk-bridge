using System.Text;
using System.Text.Json;
using DeskBridge.Agent.Core.Audio;
using DeskBridge.Agent.Core.Protocol;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Audio;

public class AudioPacketCodecTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "fixtures", "frames");

    /// <summary>The shared golden vector, built from the spec: 44 03 00 24, the JSON header, then FC FF FE.</summary>
    private static byte[] GoldenBytes()
    {
        byte[] json = Encoding.UTF8.GetBytes("""{"seq":7,"sr":48000,"ch":2,"dur":20}""");
        Assert.Equal(0x24, json.Length);
        return [0x44, 0x03, 0x00, (byte)json.Length, .. json, 0xFC, 0xFF, 0xFE];
    }

    [Fact]
    public void Encode_matches_the_golden_vector_bytes()
    {
        Assert.Equal(GoldenBytes(), AudioPacketCodec.Encode(7, [0xFC, 0xFF, 0xFE]));
    }

    [Fact]
    public void Encode_matches_the_shared_fixture_file_when_present()
    {
        string file = Path.Combine(FixtureDir, "a3_audio_packet.bin");
        if (!File.Exists(file)) return;
        Assert.Equal(File.ReadAllBytes(file), AudioPacketCodec.Encode(7, [0xFC, 0xFF, 0xFE]));
    }

    /// <summary>
    /// The TypeScript vectors live in cases.json under a top-level "audio" list (kept out of "cases", which
    /// FrameCodecGoldenTests runs through the frame codec). Accept entries carry header, payload (hex) and file;
    /// reject entries carry bytes (hex) and a reason.
    /// </summary>
    [Fact]
    public void Codec_agrees_with_the_typescript_audio_vectors()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDir, "cases.json")));
        if (!doc.RootElement.TryGetProperty("audio", out JsonElement cases)) return;

        int accepted = 0;
        foreach (JsonElement c in cases.EnumerateArray())
        {
            string name = c.GetProperty("name").GetString()!;
            if (c.GetProperty("expect").GetString() == "accept")
            {
                byte[] expected = File.ReadAllBytes(Path.Combine(FixtureDir, c.GetProperty("file").GetString()!));
                AudioPacketHeader header = JsonSerializer.Deserialize(c.GetProperty("header"), FrameJsonContext.Default.AudioPacketHeader)!;
                byte[] payload = Convert.FromHexString(c.GetProperty("payload").GetString()!);

                Assert.Equal(expected, AudioPacketCodec.Encode(header, payload));
                Assert.True(AudioPacketCodec.TryParse(expected, out ParsedAudioPacket? parsed), name);
                Assert.Equal((uint)header.Seq!.Value, parsed.Seq);
                Assert.Equal(payload, expected[parsed.PayloadOffset..]);
                accepted++;
            }
            else
            {
                byte[] bytes = Convert.FromHexString(c.GetProperty("bytes").GetString()!);
                Assert.False(AudioPacketCodec.TryParse(bytes, out ParsedAudioPacket? parsed), $"{name}: {c.GetProperty("reason").GetString()}");
                Assert.Null(parsed);
            }
        }
        Assert.True(accepted > 0, "the audio list has no accept vector");
    }

    [Fact]
    public void Seq_is_written_as_a_uint32_and_parses_back_at_the_wrap_point()
    {
        byte[] packet = AudioPacketCodec.Encode(uint.MaxValue, [1]);
        Assert.Contains("\"seq\":4294967295,", Encoding.UTF8.GetString(packet));
        Assert.True(AudioPacketCodec.TryParse(packet, out ParsedAudioPacket? parsed));
        Assert.Equal(uint.MaxValue, parsed.Seq);

        Assert.True(AudioPacketCodec.TryParse(AudioPacketCodec.Encode(unchecked(uint.MaxValue + 1u), [1]), out parsed));
        Assert.Equal(0u, parsed.Seq);
    }

    [Fact]
    public void Parse_round_trips_header_and_payload_and_carries_an_optional_host_id()
    {
        byte[] opus = [9, 8, 7, 6, 5];
        byte[] packet = AudioPacketCodec.Encode(new AudioPacketHeader { HostId = "win-1", Seq = 42, Sr = 48000, Ch = 2, Dur = 20 }, opus);
        Assert.StartsWith("""{"hostId":"win-1","seq":42,""", Encoding.UTF8.GetString(packet, 4, packet[3]));

        Assert.True(AudioPacketCodec.TryParse(packet, out ParsedAudioPacket? parsed));
        Assert.Equal("win-1", parsed.Header.HostId);
        Assert.Equal(42u, parsed.Seq);
        Assert.Equal(48000.0, parsed.Header.Sr);
        Assert.Equal(2.0, parsed.Header.Ch);
        Assert.Equal(20.0, parsed.Header.Dur);
        Assert.Equal(opus.Length, parsed.PayloadLength);
        Assert.Equal(opus, packet[parsed.PayloadOffset..]);
    }

    [Fact]
    public void Encode_rejects_an_empty_payload()
    {
        Assert.Throws<ArgumentException>(() => AudioPacketCodec.Encode(1, ReadOnlySpan<byte>.Empty));
    }

    [Theory]
    [InlineData("""{"seq":1,"sr":44100,"ch":2,"dur":20}""")]
    [InlineData("""{"seq":1,"sr":48000,"ch":3,"dur":20}""")]
    [InlineData("""{"seq":1.5,"sr":48000,"ch":2,"dur":20}""")]
    [InlineData("""{"seq":"1","sr":48000,"ch":2,"dur":20}""")]
    [InlineData("""{"seq":4294967296,"sr":48000,"ch":2,"dur":20}""")]
    [InlineData("""{"sr":48000,"ch":2,"dur":20}""")]
    [InlineData("""{"seq":1,"sr":48000,"ch":2,"dur":0}""")]
    [InlineData("""[1]""")]
    [InlineData("""null""")]
    public void Parse_rejects_bad_headers(string json)
    {
        byte[] head = Encoding.UTF8.GetBytes(json);
        byte[] packet = [0x44, 0x03, (byte)(head.Length >> 8), (byte)head.Length, .. head, 0xFC];
        Assert.False(AudioPacketCodec.TryParse(packet, out _));
    }

    [Fact]
    public void Audio_packets_and_frames_do_not_parse_as_each_other()
    {
        byte[] audio = GoldenBytes();
        Assert.False(FrameCodec.TryParse(audio.AsSpan(), out _));

        byte[] frame = FrameCodec.EncodeV1(new FrameHeader { Seq = 1 }, [0xFF, 0xD8, 0xFF, 0xD9]);
        Assert.False(AudioPacketCodec.TryParse(frame, out _));
    }
}
