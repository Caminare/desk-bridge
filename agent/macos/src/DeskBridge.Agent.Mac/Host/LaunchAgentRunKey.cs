using System.Security;
using System.Text.RegularExpressions;
using DeskBridge.Agent.Core.Startup;

namespace DeskBridge.Agent.Mac.Host;

/// <summary>
/// "Start at login" on macOS: a per-user LaunchAgent (<c>~/Library/LaunchAgents/com.deskbridge.agent.plist</c>) that
/// runs the agent when the user logs in and restarts it if it crashes. No admin rights; the user sees it under Login
/// Items in System Settings. Stands in for the Windows Run key, so the shared <see cref="Autostart"/> works unchanged:
/// the value is the quoted path of the agent.
/// </summary>
public sealed partial class LaunchAgentRunKey(string plistPath) : IRunKey
{
    public const string Label = "com.deskbridge.agent";

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", Label + ".plist");

    public string? Get(string name)
    {
        if (!File.Exists(plistPath)) return null;
        Match m = ProgramPath().Match(File.ReadAllText(plistPath));
        return m.Success ? $"\"{Unescape(m.Groups[1].Value)}\"" : null;
    }

    public void Set(string name, string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(plistPath))!);
        File.WriteAllText(plistPath, Plist(value.Trim().Trim('"')));
    }

    public void Delete(string name)
    {
        if (File.Exists(plistPath)) File.Delete(plistPath);
    }

    /// <summary>The LaunchAgent for an agent at <paramref name="exePath"/>.</summary>
    public static string Plist(string exePath) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
          <key>Label</key>
          <string>{Label}</string>
          <key>ProgramArguments</key>
          <array>
            <string>{SecurityElement.Escape(exePath)}</string>
          </array>
          <key>RunAtLoad</key>
          <true/>
          <key>KeepAlive</key>
          <dict>
            <key>SuccessfulExit</key>
            <false/>
          </dict>
          <key>LimitLoadToSessionType</key>
          <string>Aqua</string>
          <key>ProcessType</key>
          <string>Interactive</string>
        </dict>
        </plist>

        """;

    private static string Unescape(string s) =>
        s.Replace("&lt;", "<", StringComparison.Ordinal).Replace("&gt;", ">", StringComparison.Ordinal)
         .Replace("&quot;", "\"", StringComparison.Ordinal).Replace("&apos;", "'", StringComparison.Ordinal)
         .Replace("&amp;", "&", StringComparison.Ordinal);

    [GeneratedRegex(@"<key>ProgramArguments</key>\s*<array>\s*<string>([^<]*)</string>")]
    private static partial Regex ProgramPath();
}
