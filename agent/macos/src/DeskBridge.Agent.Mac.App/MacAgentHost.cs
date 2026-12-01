using DeskBridge.Agent.Core.Displays;
using DeskBridge.Agent.Core.Enrollment;
using DeskBridge.Agent.Core.Hosting;
using DeskBridge.Agent.Core.Input;
using DeskBridge.Agent.Core.Relay;
using DeskBridge.Agent.Core.Status;
using DeskBridge.Agent.Core.Streaming;
using DeskBridge.Agent.Mac.Capture;
using DeskBridge.Agent.Mac.Displays;
using DeskBridge.Agent.Mac.Encoding;
using DeskBridge.Agent.Mac.Input;

namespace DeskBridge.Agent.Mac.App;

/// <summary>
/// The macOS implementation of what <see cref="AgentSupervisor"/> drives: enrollment in the terminal and streaming.
/// The same engine as Windows; the Mac parts are capture (ScreenCaptureKit), JPEG (ImageIO) and input (Core
/// Graphics events). Listen, Talk, direct connection and separate cursor messages are Windows-only for now, so this
/// agent doesn't advertise them.
/// </summary>
internal sealed class MacAgentHost(
    AgentStateFile stateFile,
    IHostSecretStore secrets,
    EnrollmentClient enrollment,
    AgentStatusTracker status,
    string? enrollLink,
    string? enrollName,
    string? perfLogPath,
    Action<string> log) : IAgentHost
{
    private string? _enrollLink = enrollLink;

    public bool IsEnrolled => stateFile.Load(out _).IsEnrolled && secrets.Load() is not null;

    public async Task<bool> EnrollAsync(bool keepHostId, CancellationToken ct)
    {
        AgentState state = stateFile.Load(out _);
        log(keepHostId ? $"Re-enrolling {state.HostId}." : "This Mac is not enrolled.");
        string? link = Interlocked.Exchange(ref _enrollLink, null);
        EnrollmentOutcome? outcome = await ConsoleEnrollment.RunAsync(
            enrollment, link, enrollName, state.Name, keepHostId ? state.HostId : null, log, ct).ConfigureAwait(false);
        if (outcome is null)
        {
            log("Not enrolled. Run the agent in Terminal with --enroll and the link from the Host tab's \"Add a PC\".");
            return false;
        }

        secrets.Save(outcome.Credentials.HostSecret);
        state = stateFile.Load(out _);
        state.RelayUrl = outcome.Target.WebSocketUri.ToString();
        state.HostId = outcome.Credentials.HostId;
        state.Name = outcome.Name;
        stateFile.Save(state);
        log($"Enrolled as {state.HostId} on {outcome.Target.RelayBase}.");
        return true;
    }

    public void ForgetEnrollment() => stateFile.ForgetEnrollment();

    public async Task<RelayStopReason> RunAsync(CancellationToken ct)
    {
        AgentState state = stateFile.Load(out string? stateError);
        if (stateError is not null) log(stateError);
        var options = new RelayOptions(state.RelayUri!, state.HostId, state.Name, state.GroupLabel)
        {
            AgentType = RelayOptions.MacAgentType,
            Cursor = false,
        };

        // Streams the main display until the controller picks another; follows display changes.
        using var source = new SwitchableFrameSource(
            MacDisplays.ListInfos,
            d => new ScreenCaptureFrameSource(MacDisplays.Describe((uint)d.Handle), log),
            log);
        using var encoder = new ImageIoTileEncoder();
        log($"Capture: {source.Method} {Describe(source.Active)}. Host id {state.HostId}. Relay {state.RelayUri}");

        using var injector = new MacInputInjector(() => MacDisplays.Find((uint)source.Active.Handle) ?? MacDisplays.Describe((uint)source.Active.Handle), log);
        // Stopping (re-enroll, exit) releases every key and button still held.
        using var input = new InputWorker(injector, ex => log($"Input error: {ex.GetType().Name}"), onStop: new ReleaseAllKeys());

        var relay = new RelayClient(
            options,
            () =>
            {
                source.RequestRefresh();
                return source.Snapshot(OsDescription());
            },
            secrets,
            new ClientWebSocketTransportFactory());
        source.DisplaysChanged += () =>
        {
            log($"Streaming {Describe(source.Active)} ({source.Method}).");
            _ = SendHostUpdateAsync(relay, source.Update());
        };

        var ignoredInput = new IgnoredInputLog(log);
        using CsvPerfLog? perfLog = perfLogPath is null ? null : CsvPerfLog.Create(perfLogPath);
        if (perfLog is not null) log($"Writing per-frame timing to {Path.GetFullPath(perfLogPath!)}");

        var settings = new StreamSettings(state.MaxWidth, state.JpegQuality);
        StreamingEngine? engineRef = null;
        using var engine = new StreamingEngine(relay, source, encoder, settings,
            payload =>
            {
                switch (InputParser.Parse(payload))
                {
                    case SelectMonitor m:
                        source.RequestMonitor(m.Index);
                        engineRef?.NotifyInputApplied();
                        break;
                    case { } command:
                        input.TryEnqueue(command);
                        break;
                    default:
                        ignoredInput.Report(payload);
                        break;
                }
            },
            log,
            perfLog is null ? null : new FramePerfOptions(perfLog, () => 0UL));
        engineRef = engine;
        input.InputApplied += engine.NotifyInputApplied;
        var keyRelease = new KeyReleaseTrigger();
        engine.ConnectionEvent += ev =>
        {
            if (keyRelease.ShouldRelease(ev)) input.TryEnqueue(new ReleaseAllKeys());
        };
        engine.ConnectionEvent += status.Apply;

        log("Running.");
        return await engine.RunAsync(ct).ConfigureAwait(false);
    }

    internal static string OsDescription() => $"macOS {Environment.OSVersion.Version}";

    private static string Describe(DisplayInfo d) =>
        $"{d.DeviceName} {d.Width}x{d.Height}{(d.Primary ? " main" : "")}";

    private async Task SendHostUpdateAsync(RelayClient relay, HostUpdatePayload update)
    {
        try
        {
            await relay.SendEventAsync("host:update", update).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Offline: the next host:register carries the current displays anyway.
            log($"host:update not sent: {ex.GetType().Name}");
        }
    }
}
