using DeskBridge.Agent.Core.Video;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Video;

public class VideoOptionsTests
{
    private static VideoOptions Read(Dictionary<string, string> env, List<string>? warnings = null) =>
        VideoOptions.FromEnvironment(name => env.TryGetValue(name, out string? v) ? v : null, warnings is null ? null : warnings.Add);

    [Fact]
    public void Empty_environment_gives_the_defaults()
    {
        var warnings = new List<string>();
        VideoOptions o = Read(new(), warnings);
        Assert.Equal(new VideoOptions(), o);
        Assert.Equal(VideoMode.Auto, o.Mode);
        Assert.Equal(4, o.MotionPercent);
        Assert.Equal(500, o.SettleMs);
        Assert.Equal(8000, o.MaxKbps);
        Assert.Equal(VideoEncoderPreference.Auto, o.Encoder);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Valid_values_are_read_ignoring_case_and_spaces()
    {
        VideoOptions o = Read(new()
        {
            ["DESKBRIDGE_VIDEO"] = " H264 ",
            ["DESKBRIDGE_H264_ENCODER"] = "Software",
            ["DESKBRIDGE_H264_MOTION_PCT"] = "10",
            ["DESKBRIDGE_H264_SETTLE_MS"] = " 1000",
            ["DESKBRIDGE_H264_MAX_KBPS"] = "4000",
        });
        Assert.Equal(new VideoOptions(VideoMode.H264, 10, 1000, 4000, VideoEncoderPreference.Software), o);
        Assert.Equal(VideoMode.Jpeg, Read(new() { ["DESKBRIDGE_VIDEO"] = "jpeg" }).Mode);
        Assert.Equal(VideoEncoderPreference.Hardware, Read(new() { ["DESKBRIDGE_H264_ENCODER"] = "hardware" }).Encoder);
    }

    [Fact]
    public void Unknown_or_out_of_range_values_fall_back_with_a_warning()
    {
        var warnings = new List<string>();
        VideoOptions o = Read(new()
        {
            ["DESKBRIDGE_VIDEO"] = "fast",
            ["DESKBRIDGE_H264_ENCODER"] = "gpu",
            ["DESKBRIDGE_H264_MOTION_PCT"] = "0",
            ["DESKBRIDGE_H264_SETTLE_MS"] = "-5",
            ["DESKBRIDGE_H264_MAX_KBPS"] = "999999",
        }, warnings);
        Assert.Equal(new VideoOptions(), o);
        Assert.Equal(5, warnings.Count);
        Assert.Contains(warnings, w => w.StartsWith("DESKBRIDGE_VIDEO", StringComparison.Ordinal) && w.EndsWith("using auto.", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.StartsWith("DESKBRIDGE_H264_MAX_KBPS", StringComparison.Ordinal));
    }

    [Fact]
    public void Blank_values_count_as_unset()
    {
        var warnings = new List<string>();
        Assert.Equal(new VideoOptions(), Read(new() { ["DESKBRIDGE_VIDEO"] = "  ", ["DESKBRIDGE_H264_SETTLE_MS"] = "" }, warnings));
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData(1920, 1080, 62, 4977)]   // 0.08 bpp at 30 fps
    [InlineData(1920, 1080, 95, 7625)]   // higher adaptive quality, more bits
    [InlineData(1920, 1080, 10, 2408)]   // quality clamps at 30
    [InlineData(3840, 2160, 62, 8000)]   // capped
    [InlineData(320, 240, 62, 300)]      // floor
    public void Target_bitrate_scales_with_size_and_quality(int w, int h, int quality, int expected)
    {
        Assert.Equal(expected, new VideoOptions().TargetKbps(w, h, quality));
    }

    [Fact]
    public void Target_bitrate_never_goes_below_the_floor_even_with_a_lower_cap()
    {
        Assert.Equal(VideoOptions.MinKbps, new VideoOptions(MaxKbps: 100).TargetKbps(1920, 1080, 62));
        Assert.Equal(2000, new VideoOptions(MaxKbps: 2000).TargetKbps(1920, 1080, 62));
    }
}
