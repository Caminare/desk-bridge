using DeskBridge.Agent.Core.Startup;
using DeskBridge.Agent.Mac.Displays;
using DeskBridge.Agent.Mac.Host;

namespace DeskBridge.Agent.Mac.Tests;

public sealed class HostTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deskbridge-mac-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void The_launch_agent_turns_start_at_login_on_and_off_for_this_agent_only()
    {
        string plist = Path.Combine(_dir, "LaunchAgents", LaunchAgentRunKey.Label + ".plist");
        const string exe = "/Applications/Desk Bridge & Co/DeskBridge.Agent";
        var autostart = new Autostart(new LaunchAgentRunKey(plist), exe);
        Assert.False(autostart.IsEnabled);

        autostart.SetEnabled(true);
        Assert.True(autostart.IsEnabled);
        string text = File.ReadAllText(plist);
        Assert.Contains("<string>/Applications/Desk Bridge &amp; Co/DeskBridge.Agent</string>", text, StringComparison.Ordinal);
        Assert.Contains("<string>com.deskbridge.agent</string>", text, StringComparison.Ordinal);
        Assert.Contains("<key>RunAtLoad</key>", text, StringComparison.Ordinal);

        // A moved agent shows as off until it is turned on again.
        Assert.False(new Autostart(new LaunchAgentRunKey(plist), "/tmp/other/DeskBridge.Agent").IsEnabled);

        autostart.SetEnabled(false);
        Assert.False(File.Exists(plist));
        Assert.False(autostart.IsEnabled);
    }

    [Fact]
    public void The_secret_file_round_trips_and_only_the_user_can_read_it()
    {
        var store = new FileHostSecretStore(Path.Combine(_dir, "state", "host-secret"));
        Assert.Null(store.Load());
        store.Save("s3cret");
        Assert.Equal("s3cret", store.Load());
        store.Save("rotated");
        Assert.Equal("rotated", store.Load());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_dir, "state", "host-secret")));
        }
        store.Clear();
        Assert.Null(store.Load());
    }

    [Fact]
    public void A_display_is_listed_in_pixels_at_its_point_origin_with_a_stable_name()
    {
        var display = new MacDisplay(69733378, -1440, -200.4, 1440, 900, 2880, 1800, false);
        Assert.Equal(2, display.ScaleX);
        var info = display.ToDisplayInfo();
        Assert.Equal((nint)69733378, info.Handle);
        Assert.Equal("Display 69733378", info.DeviceName);
        Assert.Equal((-1440, -200, 2880, 1800, false), (info.X, info.Y, info.Width, info.Height, info.Primary));
    }
}
