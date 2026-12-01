using System.Text.Json.Serialization;
using DeskBridge.Agent.Core.Audio;

namespace DeskBridge.Agent.Core.Protocol;

/// <summary>Source-generated (trim and AOT friendly) JSON metadata for the frame and audio packet headers.</summary>
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FrameHeader))]
[JsonSerializable(typeof(AudioPacketHeader))]
public sealed partial class FrameJsonContext : JsonSerializerContext
{
}
