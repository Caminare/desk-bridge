using DeskBridge.Agent.Core.Video;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Video;

public class VideoModePolicyTests
{
    private const int Total = 100;

    private static VideoModePolicy Policy(VideoMode mode = VideoMode.Auto) => new(new VideoOptions(Mode: mode));

    [Fact]
    public void Auto_starts_a_burst_after_three_motion_frames_within_a_second()
    {
        var p = Policy();
        Assert.False(p.OnChange(0, 10, Total, true, out bool started));
        Assert.False(started);
        Assert.False(p.OnChange(100, 10, Total, true, out started));
        Assert.True(p.OnChange(200, 10, Total, true, out started));
        Assert.True(started);
        Assert.True(p.InBurst);

        Assert.True(p.OnChange(300, 1, Total, true, out started));
        Assert.False(started);
    }

    [Fact]
    public void Small_changes_never_start_a_burst()
    {
        var p = Policy();
        for (int i = 0; i < 20; i++)
            Assert.False(p.OnChange(i * 50, 3, Total, true, out _)); // 3% < 4%
        Assert.False(p.InBurst);
    }

    [Fact]
    public void Motion_frames_older_than_the_window_do_not_count()
    {
        var p = Policy();
        Assert.False(p.OnChange(0, 10, Total, true, out _));
        Assert.False(p.OnChange(600, 10, Total, true, out _));
        Assert.False(p.OnChange(1700, 10, Total, true, out _));
        Assert.False(p.OnChange(1800, 10, Total, true, out _));
        Assert.True(p.OnChange(1900, 10, Total, true, out bool started));
        Assert.True(started);
    }

    [Fact]
    public void Auto_settles_after_the_screen_is_still_for_the_settle_time()
    {
        var p = Policy();
        for (int t = 0; t <= 200; t += 100) p.OnChange(t, 10, Total, true, out _);
        Assert.True(p.InBurst);
        p.OnChange(300, 1, Total, true, out _);

        Assert.False(p.SettleDue(799));
        Assert.True(p.SettleDue(800));
        Assert.False(p.InBurst);
        Assert.False(p.SettleDue(2000));

        // The next burst needs fresh motion.
        Assert.False(p.OnChange(2100, 10, Total, true, out _));
    }

    [Fact]
    public void Keyframes_are_idrs_only_during_a_burst_in_auto_mode()
    {
        var p = Policy();
        Assert.False(p.OnKeyframe(0, true));
        for (int t = 0; t <= 200; t += 100) p.OnChange(t, 10, Total, true, out _);
        Assert.True(p.OnKeyframe(700, true));
        Assert.False(p.SettleDue(1100)); // the keyframe counts as a change
        Assert.True(p.SettleDue(1200));
    }

    [Fact]
    public void H264_mode_uses_video_for_every_frame_and_never_settles()
    {
        var p = Policy(VideoMode.H264);
        Assert.True(p.OnChange(0, 1, Total, true, out bool started));
        Assert.True(started);
        Assert.True(p.OnChange(100, 1, Total, true, out started));
        Assert.False(started);
        Assert.False(p.SettleDue(60_000));
        Assert.True(p.OnKeyframe(60_000, true));
    }

    [Fact]
    public void H264_mode_keyframe_starts_the_burst()
    {
        var p = Policy(VideoMode.H264);
        Assert.True(p.OnKeyframe(0, true));
        Assert.True(p.InBurst);
        Assert.True(p.OnChange(10, 1, Total, true, out bool started));
        Assert.False(started);
    }

    [Fact]
    public void Jpeg_mode_never_uses_video()
    {
        var p = Policy(VideoMode.Jpeg);
        for (int t = 0; t < 1000; t += 100) Assert.False(p.OnChange(t, 100, Total, true, out _));
        Assert.False(p.OnKeyframe(1000, true));
        Assert.False(p.InBurst);
    }

    [Fact]
    public void Video_not_allowed_ends_the_burst_without_a_settle_frame()
    {
        var p = Policy();
        for (int t = 0; t <= 200; t += 100) p.OnChange(t, 10, Total, true, out _);
        Assert.True(p.InBurst);
        Assert.False(p.OnChange(300, 10, Total, false, out _));
        Assert.False(p.InBurst);
        Assert.False(p.SettleDue(5000));
        Assert.False(p.OnKeyframe(5000, false));

        // Motion seen before the switch does not count afterwards.
        Assert.False(p.OnChange(5100, 10, Total, true, out _));
    }

    [Fact]
    public void Reset_ends_the_burst()
    {
        var p = Policy(VideoMode.H264);
        p.OnChange(0, 1, Total, true, out _);
        p.Reset();
        Assert.False(p.InBurst);
        Assert.True(p.OnChange(10, 1, Total, true, out bool started));
        Assert.True(started);
    }
}
