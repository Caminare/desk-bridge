using DeskBridge.Agent.Core.Audio;
using DeskBridge.Agent.Core.Direct;
using DeskBridge.Agent.Core.Displays;
using DeskBridge.Agent.Core.Enrollment;
using DeskBridge.Agent.Core.Hosting;
using DeskBridge.Agent.Core.Input;
using DeskBridge.Agent.Core.Relay;
using DeskBridge.Agent.Core.Status;
using DeskBridge.Agent.Core.Streaming;
using DeskBridge.Agent.Core.Video;
using DeskBridge.Agent.Windows.Audio;
using DeskBridge.Agent.Windows.Capture;
using DeskBridge.Agent.Windows.Direct;
using DeskBridge.Agent.Windows.Encoding;
using DeskBridge.Agent.Windows.Host;
using DeskBridge.Agent.Windows.Input;
using DeskBridge.Agent.Windows.Video;

namespace DeskBridge.Agent.App;

/// <summary>The Windows implementation of what <see cref="AgentSupervisor"/> drives: enrollment window and streaming.</summary>
internal sealed class AgentHost(
    AgentStateFile stateFile,
    IHostSecretStore secrets,
    EnrollmentClient enrollment,
    AgentStatusTracker status,
    SynchronizationContext ui,
    string? perfLogPath,
    Action<string> log) : IAgentHost
{
    public bool IsEnrolled => stateFile.Load(out _).IsEnrolled && secrets.Load() is not null;

    public async Task<bool> EnrollAsync(bool keepHostId, CancellationToken ct)
    {
        AgentState state = stateFile.Load(out _);
        log(keepHostId ? $"Re-enrolling {state.HostId}." : "This PC is not enrolled. Opening the enrollment window.");
        EnrollmentOutcome? outcome = await OnUiThread(
            () => EnrollmentForm.ShowAsync(enrollment, state.Name, keepHostId ? state.HostId : null, ct)).ConfigureAwait(false);
        if (outcome is null)
        {
            log("Enrollment cancelled.");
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
        // Audio: WASAPI loopback for Listen; the relay sends host:listen only to agents that advertise it.
        // Direct connection (T15): advertised only when datachannel.dll loads. DESKBRIDGE_DIRECT=off turns it off, to
        // compare against the relay path or work around a network that misbehaves with WebRTC.
        LibDataChannelPeerFactory? directFactory = DirectDisabled() ? null : LibDataChannelPeerFactory.TryCreate(log);
        // Talk (A2): plays a controller's microphone into VB-CABLE; advertised always, with whether the cable is there.
        TalkOptions talkOptions = TalkOptions.FromEnvironment(Environment.GetEnvironmentVariable, log);
        // H.264 (T13): advertised when Media Foundation has an encoder and DESKBRIDGE_VIDEO is not jpeg; the relay
        // turns it on per host only while every paired controller can decode it.
        VideoOptions videoOptions = VideoOptions.FromEnvironment(Environment.GetEnvironmentVariable, log);
        using MediaFoundationVideoEncoderFactory? videoFactory = videoOptions.Mode == VideoMode.Jpeg
            ? null
            : MediaFoundationVideoEncoderFactory.Create(videoOptions.Encoder, log);
        var options = new RelayOptions(state.RelayUri!, state.HostId, state.Name, state.GroupLabel)
        {
            Audio = true,
            Direct = directFactory is not null,
            Talk = true,
            H264 = videoFactory?.IsAvailable == true,
        };

        // Streams the primary monitor until the controller picks another; follows display changes.
        using var source = new SwitchableFrameSource(MonitorEnumerator.List, d => FrameSourceFactory.Create(d.Handle, log), log);
        using var encoder = new TurboJpegTileEncoder();
        log($"Capture: {source.Method} {DescribeMonitor(source.Active)}. Host id {state.HostId}. Relay {state.RelayUri}");

        var injector = new InputInjector(() =>
        {
            DisplayInfo d = source.Active;
            return (d.X, d.Y, d.Width, d.Height);
        }, log);
        // Stopping (sharing paused, re-enroll, exit) releases every key still held through key events.
        using var input = new InputWorker(injector, ex => log($"Input error: {ex.GetType().Name}"), onStop: new ReleaseAllKeys());

        var relay = new RelayClient(
            options,
            () =>
            {
                // Monitors may have changed while disconnected; a difference is sent as host:update right after.
                source.RequestRefresh();
                return source.Snapshot(Environment.OSVersion.VersionString);
            },
            secrets,
            new ClientWebSocketTransportFactory());
        source.DisplaysChanged += () =>
        {
            log($"Streaming {DescribeMonitor(source.Active)} ({source.Method}).");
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
                        // Applied by the capture thread; wake it so the switch shows promptly.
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
            perfLog is null ? null : new FramePerfOptions(perfLog, ThreadCycles.Current),
            videoFactory?.IsAvailable == true ? videoFactory : null,
            videoOptions);
        engineRef = engine;
        input.InputApplied += engine.NotifyInputApplied;
        engine.ConnectionEvent += status.Apply;
        // A controller leaving or the relay dropping can't send the ups for keys still held: release them on the
        // input thread, queued in order with the input that came before.
        var keyRelease = new KeyReleaseTrigger();
        engine.ConnectionEvent += ev =>
        {
            if (keyRelease.ShouldRelease(ev)) input.TryEnqueue(new ReleaseAllKeys());
        };

        // Direct connection (T15): signalling arrives through the engine; while the channel is open the relay client
        // sends frames, audio and cursor on it, and what the controller sends on it is handled like relay events.
        using DirectConnector? direct = directFactory is null
            ? null
            : new DirectConnector(directFactory, (name, payload) => relay.SendEventAsync(name, payload), log);
        if (direct is not null)
        {
            relay.DirectPath = direct;
            direct.PathChanged += on => relay.Post(new PathChangedEvent(on));
            direct.ControllerJson += json => relay.HandleDirectJson(json);
            direct.ControllerBinary += relay.HandleDirectBinary;
            engine.ConnectionEvent += direct.OnRelayEvent;
            engine.RtcSignal += direct.OnSignal;
        }

        // Listen: capture starts on host:listen on and stops on off, disconnect, pause and exit (disposal below
        // stops it). Packets go out through their own drop-don't-wait queue, outside the frame send window.
        var audioSender = new AudioPacketSender(relay.TrySendBinaryAsync);
        using var audioCapture = new WasapiLoopbackAudioCapture();
        using var listen = new ListenController(audioCapture, () => new OpusAudioEncoder(), audioSender.Post, log);
        engine.ListenRequested += listen.SetListening;

        // Talk: playback runs while host:talk is on; packets come from the relay or the direct connection (the relay
        // forwards only the talker's). The cable's presence goes in every host:register, and changes as host:update.
        using var talkPlayback = new WasapiTalkPlayback(talkOptions.DeviceMatch);
        using var talk = new TalkController(
            talkPlayback,
            () => new OpusTalkDecoder(),
            talkOptions,
            present => _ = SendTalkDeviceAsync(relay, present),
            log);
        relay.TalkDevicePresent = talk.DevicePresent;
        relay.ControllerAudio += talk.OnPacket;
        engine.TalkRequested += talk.SetTalking;
        using var audioStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task audioPump = audioSender.RunAsync(audioStop.Token);

        log("Running.");
        try
        {
            return await engine.RunAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            listen.SetListening(false);
            talk.SetTalking(false);
            await audioStop.CancelAsync().ConfigureAwait(false);
            await audioPump.ConfigureAwait(false);
        }
    }

    private Task<T> OnUiThread<T>(Func<Task<T>> action)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(async _ =>
        {
            try
            {
                done.TrySetResult(await action());
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        }, null);
        return done.Task;
    }

    private static bool DirectDisabled() =>
        string.Equals(Environment.GetEnvironmentVariable("DESKBRIDGE_DIRECT"), "off", StringComparison.OrdinalIgnoreCase);

    private static string DescribeMonitor(DisplayInfo d) =>
        $"{d.DeviceName} {d.Width}x{d.Height} at ({d.X},{d.Y}){(d.Primary ? " primary" : "")}";

    private async Task SendTalkDeviceAsync(RelayClient relay, bool present)
    {
        try
        {
            await relay.SendEventAsync("host:update", new { talkDevice = present }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Offline: the next host:register asks again.
            log($"host:update (talkDevice) not sent: {ex.GetType().Name}");
        }
    }

    private async Task SendHostUpdateAsync(RelayClient relay, HostUpdatePayload update)
    {
        try
        {
            await relay.SendEventAsync("host:update", update).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Offline: the next host:register carries the current monitors anyway.
            log($"host:update not sent: {ex.GetType().Name}");
        }
    }
}
