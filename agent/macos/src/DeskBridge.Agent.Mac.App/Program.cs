using System.Reflection;
using System.Runtime.InteropServices;
using DeskBridge.Agent.Core.Enrollment;
using DeskBridge.Agent.Core.Hosting;
using DeskBridge.Agent.Core.Power;
using DeskBridge.Agent.Core.Startup;
using DeskBridge.Agent.Core.Status;
using DeskBridge.Agent.Mac.Host;

namespace DeskBridge.Agent.Mac.App;

/// <summary>
/// The macOS agent: a command-line program. Run it in Terminal once to enroll (<c>--enroll &lt;link&gt;</c>) and to
/// grant Screen Recording and Accessibility, then let it start at login (<c>--autostart on</c>, a LaunchAgent).
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.Out.WriteLine(Usage);
            return 0;
        }
        if (args.Contains("--version"))
        {
            Console.Out.WriteLine(AgentVersion());
            return 0;
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string configPath = ArgValue(args, "--config") ?? Path.Combine(home, "Library", "Application Support", "DeskBridge", "agent.json");
        string stateDir = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
        AgentLog.Start(Path.Combine(home, "Library", "Logs", "DeskBridge"));
        try
        {
            return await RunAsync(args, configPath, stateDir).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log($"Fatal: {ex}");
            throw;
        }
        finally
        {
            AgentLog.Stop();
        }
    }

    private static async Task<int> RunAsync(string[] args, string configPath, string stateDir)
    {
        Log($"DeskBridge agent {AgentVersion()} for macOS ({RuntimeInformation.OSArchitecture})");
        if (!OperatingSystem.IsMacOS())
        {
            Log("This build is for macOS.");
            return 2;
        }

        var stateFile = new AgentStateFile(configPath);
        string exePath = Environment.ProcessPath!;
        var autostart = new Autostart(new LaunchAgentRunKey(LaunchAgentRunKey.DefaultPath), exePath);

        // Settings, saved before the single-instance check so they also work while an agent is running.
        if (args.Contains("--keep-awake"))
        {
            bool? on = OnOff(ArgValue(args, "--keep-awake"));
            if (on is null) return UsageError("--keep-awake on|off");
            AgentState saved = stateFile.Load(out _);
            saved.KeepAwake = on.Value;
            stateFile.Save(saved);
            Log($"Keep-awake {(on.Value ? "on" : "off")} saved to {stateFile.Path}.");
        }
        if (args.Contains("--autostart"))
        {
            bool? on = OnOff(ArgValue(args, "--autostart"));
            if (on is null) return UsageError("--autostart on|off");
            autostart.SetEnabled(on.Value);
            Log(on.Value
                ? $"Start at login on: {LaunchAgentRunKey.DefaultPath}. It takes effect at the next login."
                : "Start at login off.");
            return 0;
        }

        if (!MacPermissions.ShimAvailable())
        {
            Log("libdeskbridge_mac.dylib is missing next to the agent. Build it with agent/macos/native/build.sh.");
            return 2;
        }
        bool screen = MacPermissions.ScreenRecording(request: true);
        bool accessibility = MacPermissions.Accessibility(prompt: true);
        Log($"Permissions: Screen Recording {(screen ? "allowed" : "not allowed")}, Accessibility {(accessibility ? "allowed" : "not allowed")}.");
        if (!screen) Log("Allow DeskBridge under System Settings > Privacy & Security > Screen Recording, then restart the agent.");
        if (!accessibility) Log("Allow DeskBridge under System Settings > Privacy & Security > Accessibility, or the phone can watch but not control.");
        if (args.Contains("--check")) return screen && accessibility ? 0 : 1;

        // One agent per user: a second one would fight over the host id.
        Directory.CreateDirectory(stateDir);
        FileStream? instance = TryLock(Path.Combine(stateDir, "agent.lock"));
        if (instance is null)
        {
            Log("DeskBridge agent is already running for this user. Stop it first (launchctl, or Ctrl+C in its Terminal).");
            return 3;
        }

        using (instance)
        {
            var secrets = new FileHostSecretStore(Path.Combine(stateDir, "host-secret"));
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var status = new AgentStatusTracker();
            status.Changed += s => Log($"Status: {s.Summary}");
            var host = new MacAgentHost(stateFile, secrets, new EnrollmentClient(http), status,
                ArgValue(args, "--enroll"), ArgValue(args, "--name"), ArgValue(args, "--perf-log"), Log);
            var supervisor = new AgentSupervisor(host, status, Log);

            using var powerHold = new PowerAssertionHold(Log);
            using var keepAwake = new KeepAwakeController(powerHold, stateFile.Load(out _).KeepAwake, Environment.TickCount64);
            using var nudgeTimer = new Timer(_ => keepAwake.Tick(Environment.TickCount64), null, 10_000, 10_000);
            if (keepAwake.Enabled) Log("Keep-awake on: the Mac and its display stay awake while the agent runs.");
            Log(autostart.IsEnabled ? "Starts at login." : "Doesn't start at login (--autostart on to change).");

            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                supervisor.Stop();
            };
            // launchd stops the agent with SIGTERM at logout.
            using PosixSignalRegistration term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
            {
                ctx.Cancel = true;
                supervisor.Stop();
            });

            SupervisorExit exit = await supervisor.RunAsync(reenrollFirst: args.Contains("--reenroll")).ConfigureAwait(false);
            Log("Stopped.");
            // Not enrolled under launchd: exit 0, so KeepAlive doesn't restart it every few seconds.
            return exit == SupervisorExit.EnrollmentCancelled && !Console.IsInputRedirected ? 1 : 0;
        }
    }

    private const string Usage = """
        DeskBridge agent for macOS

          DeskBridge.Agent --enroll <link> [--name <name>]   enroll this Mac (link from the Host tab's "Add a PC")
          DeskBridge.Agent                                    run (asks for a link in Terminal if not enrolled)
          DeskBridge.Agent --reenroll                         enroll again, keeping this Mac's host id
          DeskBridge.Agent --autostart on|off                 start at login (a LaunchAgent)
          DeskBridge.Agent --keep-awake on|off                keep the Mac and display awake while it runs
          DeskBridge.Agent --check                            show whether Screen Recording and Accessibility are allowed
          DeskBridge.Agent --perf-log <file>                  write per-frame timings
          DeskBridge.Agent --version                          show the agent's version
        """;

    private static string AgentVersion() =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private static int UsageError(string usage)
    {
        Log("Usage: " + usage);
        return 2;
    }

    private static bool? OnOff(string? value) => value switch { "on" => true, "off" => false, _ => null };

    private static FileStream? TryLock(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void Log(string message) => AgentLog.Write(message);

    private static string? ArgValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
