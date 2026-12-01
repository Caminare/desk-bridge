namespace DeskBridge.Agent.Core.Video;

/// <summary>
/// Decides, frame by frame, whether the capture loop encodes H.264 or JPEG tiles (docs/specs/h264-video.md). A run of
/// H.264 frames is a burst: it starts on motion (auto) or as soon as H.264 is allowed (h264 mode), and in auto mode ends
/// when the screen has been still for the settle time, with one sharp JPEG keyframe. Not thread safe: capture thread only.
/// </summary>
public sealed class VideoModePolicy
{
    private readonly VideoOptions _options;
    private readonly Queue<long> _motion = new();
    private long _lastChangeMs;

    public VideoModePolicy(VideoOptions options) => _options = options;

    /// <summary>True while H.264 frames are being sent.</summary>
    public bool InBurst { get; private set; }

    /// <summary>Ends the burst without a settle frame (H.264 turned off, encoder failed, stream restarted).</summary>
    public void Reset()
    {
        InBurst = false;
        _motion.Clear();
    }

    /// <summary>
    /// A captured frame differs from the last one in <paramref name="changedTiles"/> of <paramref name="totalTiles"/>
    /// tiles. Returns true when it should be encoded as H.264; <paramref name="started"/> is true when this frame starts
    /// a burst (it must be an IDR).
    /// </summary>
    public bool OnChange(long nowMs, int changedTiles, int totalTiles, bool allowed, out bool started)
    {
        started = false;
        if (!allowed || _options.Mode == VideoMode.Jpeg)
        {
            Reset();
            return false;
        }
        _lastChangeMs = nowMs;
        if (InBurst) return true;
        if (_options.Mode == VideoMode.H264)
        {
            InBurst = started = true;
            return true;
        }
        while (_motion.Count > 0 && nowMs - _motion.Peek() > VideoOptions.MotionWindowMs) _motion.Dequeue();
        if (totalTiles > 0 && changedTiles * 100 >= _options.MotionPercent * totalTiles) _motion.Enqueue(nowMs);
        if (_motion.Count < VideoOptions.MotionFrames) return false;
        _motion.Clear();
        InBurst = started = true;
        return true;
    }

    /// <summary>
    /// A keyframe is due (requested, or no reference). Returns true when it should be an H.264 IDR: during a burst, or
    /// always in h264 mode. Otherwise it is a JPEG keyframe.
    /// </summary>
    public bool OnKeyframe(long nowMs, bool allowed)
    {
        if (!allowed || _options.Mode == VideoMode.Jpeg)
        {
            Reset();
            return false;
        }
        if (_options.Mode == VideoMode.H264) InBurst = true;
        if (InBurst) _lastChangeMs = nowMs;
        return InBurst;
    }

    /// <summary>
    /// Asked before each capture. In auto mode, true once the screen has been still for the settle time during a burst:
    /// the burst ends here, and the caller sends a JPEG keyframe of the current picture.
    /// </summary>
    public bool SettleDue(long nowMs)
    {
        if (!InBurst || _options.Mode != VideoMode.Auto || nowMs - _lastChangeMs < _options.SettleMs) return false;
        Reset();
        return true;
    }
}
