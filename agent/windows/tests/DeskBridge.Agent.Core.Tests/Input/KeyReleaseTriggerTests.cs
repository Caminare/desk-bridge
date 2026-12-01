using DeskBridge.Agent.Core.Input;
using DeskBridge.Agent.Core.Relay;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Input;

public class KeyReleaseTriggerTests
{
    private static RegisteredEvent Registered(int controllers) => new("win-1", "123456", "https://x/?pair=123456", controllers);

    private static DisconnectedEvent Disconnected() => new("closed", 1006, false, false, TimeSpan.FromSeconds(1));

    [Fact]
    public void Releases_when_the_last_controller_leaves()
    {
        var trigger = new KeyReleaseTrigger();
        Assert.False(trigger.ShouldRelease(Registered(0)));
        Assert.False(trigger.ShouldRelease(new ControllerCountEvent(1)));
        Assert.True(trigger.ShouldRelease(new ControllerCountEvent(0)));
    }

    [Fact]
    public void Releases_whenever_the_controller_count_drops()
    {
        var trigger = new KeyReleaseTrigger();
        trigger.ShouldRelease(Registered(2));
        Assert.True(trigger.ShouldRelease(new ControllerCountEvent(1)));
        Assert.False(trigger.ShouldRelease(new ControllerCountEvent(1)));
        Assert.False(trigger.ShouldRelease(new ControllerCountEvent(3)));
    }

    [Fact]
    public void Releases_when_the_relay_connection_drops()
    {
        var trigger = new KeyReleaseTrigger();
        trigger.ShouldRelease(Registered(1));
        Assert.True(trigger.ShouldRelease(Disconnected()));
        // After reconnecting with no controllers there is nothing more to release.
        Assert.False(trigger.ShouldRelease(Registered(0)));
        Assert.False(trigger.ShouldRelease(new ControllerCountEvent(0)));
    }

    [Fact]
    public void Other_events_never_release()
    {
        var trigger = new KeyReleaseTrigger();
        trigger.ShouldRelease(Registered(1));
        Assert.False(trigger.ShouldRelease(new KeyframeRequestEvent()));
        Assert.False(trigger.ShouldRelease(new FrameAckEvent(1, false)));
    }
}
