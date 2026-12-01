using DeskBridge.Agent.Core.Relay;

namespace DeskBridge.Agent.Core.Input;

/// <summary>
/// Decides from connection events when held keys must be released (<see cref="ReleaseAllKeys"/>): when the relay
/// connection drops and whenever the controller count goes down. A controller that leaves cannot send the ups for
/// keys it still holds; releasing on any drop (not only to zero) may also release a key another controller holds,
/// which is far less harmful than a key stuck down. Sharing being paused or the agent stopping is handled by the
/// input worker's final release. Not thread-safe: feed it from the event loop that raises the events.
/// </summary>
public sealed class KeyReleaseTrigger
{
    private int _controllers;

    public bool ShouldRelease(RelayEvent ev)
    {
        switch (ev)
        {
            case RegisteredEvent r:
                _controllers = r.ControllerCount;
                return false;
            case ControllerCountEvent c:
                bool dropped = c.Count < _controllers;
                _controllers = c.Count;
                return dropped;
            case DisconnectedEvent:
                _controllers = 0;
                return true;
            default:
                return false;
        }
    }
}
