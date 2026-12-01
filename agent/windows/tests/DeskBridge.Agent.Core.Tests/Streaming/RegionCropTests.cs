using System.Text.Json;
using DeskBridge.Agent.Core.Streaming;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Streaming;

public class RegionCropTests
{
    // 2560x1440 at the default 1152 budget streams at 1152x648, so a crop adds detail.
    private const int Sw = 2560, Sh = 1440, Budget = 1152;

    [Fact]
    public void No_request_streams_the_whole_monitor()
    {
        Assert.Null(RegionCrop.Compute(null, Sw, Sh, Budget));
    }

    [Fact]
    public void Request_maps_to_monitor_pixels_rounded_outward()
    {
        PixelRect? crop = RegionCrop.Compute(new NormalizedRect(0.25, 0.25, 0.5, 0.5), Sw, Sh, Budget);
        Assert.Equal(new PixelRect(640, 360, 1280, 720), crop);

        crop = RegionCrop.Compute(new NormalizedRect(0.1001, 0.2001, 0.3, 0.3), Sw, Sh, Budget);
        Assert.Equal(new PixelRect(256, 288, 769, 433), crop);
    }

    [Fact]
    public void Request_outside_the_monitor_is_clamped()
    {
        PixelRect? crop = RegionCrop.Compute(new NormalizedRect(0.8, -0.2, 0.5, 0.5), Sw, Sh, Budget);
        Assert.Equal(new PixelRect(2048, 0, 512, 432), crop);
    }

    [Fact]
    public void Tiny_requests_grow_to_the_minimum_size_inside_the_monitor()
    {
        PixelRect? crop = RegionCrop.Compute(new NormalizedRect(0.5, 0.5, 0.001, 0.001), Sw, Sh, Budget);
        Assert.Equal(new PixelRect(1249, 689, RegionCrop.MinSize, RegionCrop.MinSize), crop);

        crop = RegionCrop.Compute(new NormalizedRect(0.9999, 0.9999, 0.0001, 0.0001), Sw, Sh, Budget);
        Assert.Equal(new PixelRect(Sw - RegionCrop.MinSize, Sh - RegionCrop.MinSize, RegionCrop.MinSize, RegionCrop.MinSize), crop);
    }

    [Fact]
    public void Requests_covering_most_of_the_monitor_stream_it_whole()
    {
        Assert.Null(RegionCrop.Compute(new NormalizedRect(0, 0, 0.9, 0.9), Sw, Sh, Budget)); // 81%
        Assert.NotNull(RegionCrop.Compute(new NormalizedRect(0, 0, 0.89, 0.89), Sw, Sh, Budget)); // 79%
    }

    [Fact]
    public void Monitor_that_already_streams_unscaled_is_never_cropped()
    {
        // 1280x720 streams at 1152 wide, so it is scaled and a crop helps.
        Assert.NotNull(RegionCrop.Compute(new NormalizedRect(0.25, 0.25, 0.5, 0.5), 1280, 720, Budget));
        // 1024x576 fits within the 1152x648 pixel budget unscaled: nothing to gain.
        Assert.Null(RegionCrop.Compute(new NormalizedRect(0.25, 0.25, 0.5, 0.5), 1024, 576, Budget));
    }

    [Fact]
    public void Crop_stream_size_uses_the_same_budget_and_never_upscales()
    {
        PixelRect crop = RegionCrop.Compute(new NormalizedRect(0.25, 0.25, 0.5, 0.5), Sw, Sh, Budget)!.Value;
        Assert.Equal((1152, 648), StreamSizer.Compute(Budget, crop.Width, crop.Height));

        PixelRect small = RegionCrop.Compute(new NormalizedRect(0.4, 0.4, 0.1, 0.1), Sw, Sh, Budget)!.Value;
        Assert.Equal((small.Width, small.Height), StreamSizer.Compute(Budget, small.Width, small.Height));
    }

    [Theory]
    [InlineData("[0.1,0.2,0.3,0.4]", true)]
    [InlineData("null", false)]
    [InlineData("[0.1,0.2,0.3]", false)]
    [InlineData("[0.1,0.2,0.3,0.4,0.5]", false)]
    [InlineData("[0.1,0.2,0,0.4]", false)]
    [InlineData("[0.1,0.2,0.3,-1]", false)]
    [InlineData("[\"0.1\",0.2,0.3,0.4]", false)]
    [InlineData("{\"x\":0}", false)]
    public void Rect_json_is_read_strictly(string json, bool valid)
    {
        using var doc = JsonDocument.Parse(json);
        NormalizedRect? r = NormalizedRect.FromJson(doc.RootElement);
        Assert.Equal(valid, r is not null);
        if (valid) Assert.Equal(new NormalizedRect(0.1, 0.2, 0.3, 0.4), r);
    }
}
