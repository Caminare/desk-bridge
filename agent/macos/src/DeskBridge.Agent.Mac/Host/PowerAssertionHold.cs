using DeskBridge.Agent.Core.Power;
using DeskBridge.Agent.Mac.Native;

namespace DeskBridge.Agent.Mac.Host;

/// <summary>Keep-awake on macOS: an IOKit assertion that stops idle display sleep, and declared user activity for the idle lock.</summary>
public sealed class PowerAssertionHold(Action<string> log) : IPowerHold, IDisposable
{
    public void SetHeld(bool held)
    {
        if (ShimNative.db_power_hold(held ? 1 : 0) != 1) log("Could not hold the Mac awake (power assertion refused).");
    }

    public void NudgeIdleTimer() => ShimNative.db_user_activity();

    public void Dispose() => ShimNative.db_power_hold(0);
}
