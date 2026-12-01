using DeskBridge.Agent.Core.Logging;

namespace DeskBridge.Agent.Mac.App;

/// <summary>The agent's log: a rolling file under <c>~/Library/Logs/DeskBridge</c>, and the terminal. Never pass secrets.</summary>
internal static class AgentLog
{
    public const long MaxFileBytes = 1_000_000;

    private static RollingFileLog? s_file;

    public static string? FilePath => s_file?.FilePath;

    public static void Start(string logDir) => s_file = new RollingFileLog(Path.Combine(logDir, "agent.log"), MaxFileBytes);

    public static void Write(string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
        s_file?.WriteLine(line);
        try
        {
            Console.Out.WriteLine(line);
        }
        catch (IOException)
        {
            // No terminal (LaunchAgent with a closed stdout); the file still has the line.
        }
    }

    public static void Stop()
    {
        s_file?.Dispose();
        s_file = null;
    }
}
