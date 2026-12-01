using System.Text.Json.Serialization;

namespace DeskBridge.Agent.Core.Audio;

/// <summary>
/// JSON header of a binary Listen audio packet (version byte <c>0x03</c>), see docs/specs/listen-audio.md.
/// Numbers are doubles, like <see cref="Protocol.FrameHeader"/>, so the parser can see (and reject) fractions.
/// Property declaration order is the order <see cref="AudioPacketCodec"/> writes them in.
/// </summary>
public sealed class AudioPacketHeader
{
    /// <summary>Filled in by the relay for controllers; the agent leaves it out.</summary>
    [JsonPropertyName("hostId")] public string? HostId { get; init; }

    /// <summary>uint32 packet counter that wraps; a gap means lost or skipped packets.</summary>
    [JsonPropertyName("seq")] public double? Seq { get; init; }

    /// <summary>Sample rate in Hz (always 48000).</summary>
    [JsonPropertyName("sr")] public double? Sr { get; init; }

    /// <summary>Channel count (always 2).</summary>
    [JsonPropertyName("ch")] public double? Ch { get; init; }

    /// <summary>Packet duration in ms (always 20).</summary>
    [JsonPropertyName("dur")] public double? Dur { get; init; }
}
