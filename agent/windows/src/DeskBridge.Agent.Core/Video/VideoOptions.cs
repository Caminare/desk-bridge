using System.Globalization;

namespace DeskBridge.Agent.Core.Video;

/// <summary>When the agent streams H.264 (T13, docs/specs/h264-video.md).</summary>
public enum VideoMode
{
    /// <summary>JPEG tiles for small changes, H.264 for motion, a sharp JPEG keyframe when the screen settles.</summary>
    Auto,
    /// <summary>H.264 for every frame while the controllers can decode it.</summary>
    H264,
    /// <summary>Never H.264.</summary>
    Jpeg,
}

/// <summary>Which H.264 encoder to use.</summary>
public enum VideoEncoderPreference
{
    /// <summary>The hardware encoder, falling back to the software one.</summary>
    Auto,
    Hardware,
    Software,
}

/// <summary>
/// H.264 settings that a measurement would tune (docs/specs/h264-video.md), read from the agent's environment:
/// <c>DESKBRIDGE_VIDEO</c> (auto, h264, jpeg), <c>DESKBRIDGE_H264_MOTION_PCT</c> (share of tiles a frame must change to
/// count as motion, default 4), <c>DESKBRIDGE_H264_SETTLE_MS</c> (still time before the sharp JPEG keyframe, default 500),
/// <c>DESKBRIDGE_H264_MAX_KBPS</c> (bitrate cap, default 8000) and <c>DESKBRIDGE_H264_ENCODER</c> (auto, hardware,
/// software). Out-of-range or unknown values fall back to the default.
/// </summary>
public sealed record VideoOptions(
    VideoMode Mode = VideoMode.Auto,
    int MotionPercent = VideoOptions.DefaultMotionPercent,
    int SettleMs = VideoOptions.DefaultSettleMs,
    int MaxKbps = VideoOptions.DefaultMaxKbps,
    VideoEncoderPreference Encoder = VideoEncoderPreference.Auto)
{
    public const int DefaultMotionPercent = 4;
    public const int DefaultSettleMs = 500;
    public const int DefaultMaxKbps = 8000;
    public const int MinKbps = 300;

    /// <summary>Changed frames within <see cref="MotionWindowMs"/> that start H.264 in auto mode.</summary>
    public const int MotionFrames = 3;
    public const int MotionWindowMs = 1000;

    /// <param name="env">Environment lookup (tests pass a dictionary).</param>
    /// <param name="warn">Told about each value that was ignored.</param>
    public static VideoOptions FromEnvironment(Func<string, string?> env, Action<string>? warn = null)
    {
        VideoMode mode = ReadEnum(env, "DESKBRIDGE_VIDEO", VideoMode.Auto,
            new() { ["auto"] = VideoMode.Auto, ["h264"] = VideoMode.H264, ["jpeg"] = VideoMode.Jpeg }, warn);
        VideoEncoderPreference encoder = ReadEnum(env, "DESKBRIDGE_H264_ENCODER", VideoEncoderPreference.Auto,
            new() { ["auto"] = VideoEncoderPreference.Auto, ["hardware"] = VideoEncoderPreference.Hardware, ["software"] = VideoEncoderPreference.Software }, warn);
        int motion = ReadInt(env, "DESKBRIDGE_H264_MOTION_PCT", DefaultMotionPercent, 1, 100, warn);
        int settle = ReadInt(env, "DESKBRIDGE_H264_SETTLE_MS", DefaultSettleMs, 100, 10_000, warn);
        int maxKbps = ReadInt(env, "DESKBRIDGE_H264_MAX_KBPS", DefaultMaxKbps, MinKbps, 50_000, warn);
        return new VideoOptions(mode, motion, settle, maxKbps, encoder);
    }

    /// <summary>
    /// Target bitrate for a stream: about 0.08 bits per pixel at 30 fps, scaled by the relay's adaptive JPEG quality
    /// (62 is 1.0), between <see cref="MinKbps"/> and <see cref="MaxKbps"/>.
    /// </summary>
    public int TargetKbps(int width, int height, int jpegQuality)
    {
        double kbps = width * (double)height * 30 * 0.08 / 1000 * (Math.Clamp(jpegQuality, 30, 95) / 62.0);
        return (int)Math.Clamp(Math.Round(kbps), MinKbps, Math.Max(MinKbps, MaxKbps));
    }

    private static T ReadEnum<T>(Func<string, string?> env, string name, T fallback, Dictionary<string, T> values, Action<string>? warn)
    {
        string? raw = env(name)?.Trim();
        if (string.IsNullOrEmpty(raw)) return fallback;
        if (values.TryGetValue(raw.ToLowerInvariant(), out T? value)) return value;
        warn?.Invoke($"{name} must be one of {string.Join(", ", values.Keys)}; using {values.First(kv => EqualityComparer<T>.Default.Equals(kv.Value, fallback)).Key}.");
        return fallback;
    }

    private static int ReadInt(Func<string, string?> env, string name, int fallback, int min, int max, Action<string>? warn)
    {
        string? raw = env(name);
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value >= min && value <= max)
            return value;
        warn?.Invoke($"{name} must be a whole number from {min} to {max}; using {fallback}.");
        return fallback;
    }
}
