using System.Globalization;

namespace DeskBridge.Agent.Core.Audio;

/// <summary>
/// Talk (A2) settings that a latency measurement would tune (docs/specs/talk-audio.md), read from the agent's
/// environment: <c>DESKBRIDGE_TALK_TARGET_MS</c> (jitter buffer target, default 60), <c>DESKBRIDGE_TALK_MAX_MS</c>
/// (default 200, at least the target) and <c>DESKBRIDGE_TALK_DEVICE</c> (part of the cable input's name, default
/// <c>CABLE Input</c>). Out-of-range or unparsable values fall back to the default.
/// </summary>
public sealed record TalkOptions(int TargetMs = TalkOptions.DefaultTargetMs, int MaxMs = TalkOptions.DefaultMaxMs, string DeviceMatch = TalkOptions.DefaultDeviceMatch)
{
    public const int DefaultTargetMs = 60;
    public const int DefaultMaxMs = 200;
    public const string DefaultDeviceMatch = "CABLE Input";

    public const int MinTargetMs = 20;
    public const int MaxTargetMs = 1000;
    public const int MaxMaxMs = 2000;

    public int TargetSamples => TargetMs * OpusTalkDecoder.SampleRate / 1000;

    public int MaxSamples => MaxMs * OpusTalkDecoder.SampleRate / 1000;

    /// <param name="env">Environment lookup (tests pass a dictionary).</param>
    /// <param name="warn">Told about each value that was ignored.</param>
    public static TalkOptions FromEnvironment(Func<string, string?> env, Action<string>? warn = null)
    {
        int target = ReadMs(env, "DESKBRIDGE_TALK_TARGET_MS", DefaultTargetMs, MinTargetMs, MaxTargetMs, warn);
        int max = ReadMs(env, "DESKBRIDGE_TALK_MAX_MS", Math.Max(DefaultMaxMs, target), target, MaxMaxMs, warn);
        string? device = env("DESKBRIDGE_TALK_DEVICE")?.Trim();
        return new TalkOptions(target, max, string.IsNullOrEmpty(device) ? DefaultDeviceMatch : device);
    }

    private static int ReadMs(Func<string, string?> env, string name, int fallback, int min, int max, Action<string>? warn)
    {
        string? raw = env(name);
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value >= min && value <= max)
            return value;
        warn?.Invoke($"{name} must be a whole number of ms from {min} to {max}; using {fallback}.");
        return fallback;
    }
}
