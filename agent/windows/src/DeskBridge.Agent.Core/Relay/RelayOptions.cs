using System.Text;
using System.Text.Json.Serialization;

namespace DeskBridge.Agent.Core.Relay;

/// <summary>Static connection settings. The host secret lives in <see cref="IHostSecretStore"/>, never here.</summary>
public sealed record RelayOptions(
    Uri RelayUri,
    string HostId,
    string Name,
    string GroupLabel)
{
    public const string WindowsAgentType = "windows-native";
    public const string MacAgentType = "macos-native";

    /// <summary><c>agentType</c> in <c>host:register</c>: which native agent this is, so the controller can show its shortcuts.</summary>
    public string AgentType { get; init; } = WindowsAgentType;

    /// <summary>
    /// Advertise <c>cursor: true</c>: this agent can send its cursor shape and position separately (T10). An agent that
    /// can only draw the cursor into frames (macOS) leaves it off.
    /// </summary>
    public bool Cursor { get; init; } = true;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan AuthRejectedDelay { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Advertise <c>audio: true</c> in <c>host:register</c>: this agent can capture its audio for Listen.</summary>
    public bool Audio { get; init; }

    /// <summary>Advertise <c>direct: true</c> in <c>host:register</c>: this agent can answer a WebRTC data channel (T15).</summary>
    public bool Direct { get; init; }

    /// <summary>
    /// Advertise <c>talk: true</c> in <c>host:register</c>: this agent can play a controller's microphone into a virtual
    /// cable (Talk, A2). Whether the cable is present is asked at every register through <see cref="RelayClient.TalkDevicePresent"/>.
    /// </summary>
    public bool Talk { get; init; }

    /// <summary>Advertise <c>h264: true</c> in <c>host:register</c>: this agent has a working H.264 encoder (T13).</summary>
    public bool H264 { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("AgentType = ").Append(AgentType).Append(", RelayUri = ").Append(RelayUri).Append(", HostId = ").Append(HostId)
            .Append(", Name = ").Append(Name).Append(", GroupLabel = ").Append(GroupLabel)
            .Append(", Audio = ").Append(Audio).Append(", Direct = ").Append(Direct).Append(", Talk = ").Append(Talk).Append(", H264 = ").Append(H264).Append(", Cursor = ").Append(Cursor);
        return true;
    }
}

/// <summary>Monitor entry as accepted by the relay's sanitizeMonitors.</summary>
public sealed record MonitorModel(
    int Index,
    int X,
    int Y,
    int Width,
    int Height,
    bool Primary,
    string? Name = null);

/// <summary>What the caller knows about the screen at (re)connect time.</summary>
public sealed record RegistrationSnapshot(
    int ScreenWidth,
    int ScreenHeight,
    IReadOnlyList<MonitorModel> Monitors,
    int ActiveMonitor,
    string Os);

/// <summary>Payload of <c>host:update</c>, sent after a monitor switch or a display change.</summary>
public sealed record HostUpdatePayload(
    int ScreenWidth,
    int ScreenHeight,
    int ActiveMonitor,
    IReadOnlyList<MonitorModel> Monitors);
