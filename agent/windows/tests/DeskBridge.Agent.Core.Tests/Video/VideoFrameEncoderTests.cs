using DeskBridge.Agent.Core.Streaming;
using DeskBridge.Agent.Core.Video;
using Xunit;
using static DeskBridge.Agent.Core.Tests.Video.H264BitstreamTests;

namespace DeskBridge.Agent.Core.Tests.Video;

public class VideoFrameEncoderTests
{
    private sealed class FakeEncoder(string kind, int width, int height, int kbps) : IVideoEncoder
    {
        public string Kind { get; } = kind;
        public string Description => $"fake {Kind}";
        public int Width { get; } = width;
        public int Height { get; } = height;
        public int Kbps { get; private set; } = kbps;
        public List<bool> ForceKeys { get; } = [];
        public bool Disposed { get; private set; }

        public bool ParameterSetsOnEveryIdr { get; set; }
        public bool NoParameterSets { get; set; }
        public bool IgnoreForceKey { get; set; }
        public bool CanSetBitrate { get; set; } = true;
        public Exception? FailWith { get; set; }

        public byte[] Encode(ReadOnlySpan<byte> nv12, bool forceKey, long timestampMs)
        {
            Assert.Equal(Nv12Converter.BufferSize(Width, Height), nv12.Length);
            if (FailWith is not null) throw FailWith;
            bool first = ForceKeys.Count == 0;
            ForceKeys.Add(forceKey);
            bool idr = first || (forceKey && !IgnoreForceKey);
            if (!idr) return AnnexB(DeltaSlice);
            if (NoParameterSets || (!first && !ParameterSetsOnEveryIdr)) return AnnexB(IdrSlice);
            return AnnexB(Sps, Pps, IdrSlice);
        }

        public bool TrySetBitrate(int kbps)
        {
            if (!CanSetBitrate) return false;
            Kbps = kbps;
            return true;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeFactory : IVideoEncoderFactory
    {
        public List<FakeEncoder> Created { get; } = [];
        public List<string> Demoted { get; } = [];
        public string Kind { get; set; } = "hw";
        public bool SoftwareLeft { get; set; }
        public Action<FakeEncoder>? Setup { get; set; }
        public bool FailCreate { get; set; }

        public bool IsAvailable => true;

        public IVideoEncoder Create(int width, int height, int kbps)
        {
            if (FailCreate) throw new InvalidOperationException("no encoder for this size");
            var e = new FakeEncoder(Kind, width, height, kbps);
            Setup?.Invoke(e);
            Created.Add(e);
            return e;
        }

        public bool Demote(string kind)
        {
            Demoted.Add(kind);
            if (kind != "hw" || !SoftwareLeft) return false;
            SoftwareLeft = false;
            Kind = "sw";
            return true;
        }
    }

    private readonly FakeFactory _factory = new();
    private readonly List<string> _log = [];
    private readonly VideoFrameEncoder _encoder;

    public VideoFrameEncoderTests() =>
        _encoder = new VideoFrameEncoder(_factory, new VideoOptions(), new FrameAssembler(), _log.Add);

    private static FrameImage Image(int w = 16, int h = 16) => new(new byte[w * h * 4], w, h, w * 4);

    private static readonly int IdrWithSets = AnnexB(Sps, Pps, IdrSlice).Length;

    [Fact]
    public void First_frame_is_an_idr_with_codec_encoder_and_bitrate()
    {
        EncodedFrame? f = _encoder.Encode(Image(), false, 62, 0);
        Assert.NotNull(f);
        Assert.True(f.Key);
        Assert.Equal("avc1.42E01F", f.Codec);
        Assert.Equal("hw", f.EncoderKind);
        Assert.Equal(VideoOptions.MinKbps, f.TargetKbps);
        Assert.Equal(16, f.Width);
        Assert.Equal(16, f.Height);
        Assert.Equal(62, f.Quality);
        Assert.Equal(IdrWithSets, f.PayloadBytes);
        Assert.Equal(0, f.TileCount);
        Assert.Single(_factory.Created);
        Assert.Equal([true], _factory.Created[0].ForceKeys);
    }

    [Fact]
    public void Later_frames_are_deltas_from_the_same_encoder()
    {
        _encoder.Encode(Image(), false, 62, 0);
        EncodedFrame? f = _encoder.Encode(Image(), false, 62, 33);
        Assert.NotNull(f);
        Assert.False(f.Key);
        Assert.Equal("avc1.42E01F", f.Codec);
        Assert.Equal(AnnexB(DeltaSlice).Length, f.PayloadBytes);
        Assert.Single(_factory.Created);
    }

    [Fact]
    public void A_forced_idr_gets_the_parameter_sets_in_front()
    {
        _encoder.Encode(Image(), false, 62, 0);
        EncodedFrame? f = _encoder.Encode(Image(), true, 62, 33);
        Assert.NotNull(f);
        Assert.True(f.Key);
        Assert.Equal(IdrWithSets, f.PayloadBytes);
        Assert.Equal([true, true], _factory.Created[0].ForceKeys);
    }

    [Fact]
    public void A_size_change_makes_a_new_encoder_and_an_idr()
    {
        _encoder.Encode(Image(16, 16), false, 62, 0);
        _encoder.Encode(Image(16, 16), false, 62, 33);
        EncodedFrame? f = _encoder.Encode(Image(32, 16), false, 62, 66);
        Assert.NotNull(f);
        Assert.True(f.Key);
        Assert.Equal(32, f.Width);
        Assert.Equal(2, _factory.Created.Count);
        Assert.True(_factory.Created[0].Disposed);
        Assert.Equal(32, _factory.Created[1].Width);
    }

    [Fact]
    public void An_encoder_that_ignores_a_forced_idr_is_replaced()
    {
        _factory.Setup = e => e.IgnoreForceKey = true;
        _encoder.Encode(Image(), false, 62, 0);
        EncodedFrame? f = _encoder.Encode(Image(), true, 62, 33);
        Assert.NotNull(f);
        Assert.True(f.Key);
        Assert.Equal(2, _factory.Created.Count);
        Assert.True(_factory.Created[0].Disposed);
        Assert.Equal(IdrWithSets, f.PayloadBytes);
    }

    [Fact]
    public void Bitrate_follows_the_adaptive_quality_live_when_the_encoder_allows()
    {
        _encoder.Encode(Image(640, 480), false, 62, 0);
        Assert.Equal(737, _factory.Created[0].Kbps);

        EncodedFrame? same = _encoder.Encode(Image(640, 480), false, 66, 33); // within 10%: no change
        Assert.Equal(737, same!.TargetKbps);

        EncodedFrame? f = _encoder.Encode(Image(640, 480), false, 95, 66);
        Assert.NotNull(f);
        Assert.False(f.Key);
        Assert.Equal(1130, f.TargetKbps);
        Assert.Equal(1130, _factory.Created[0].Kbps);
        Assert.Single(_factory.Created);
    }

    [Fact]
    public void Bitrate_change_restarts_an_encoder_that_cannot_change_live()
    {
        _factory.Setup = e => e.CanSetBitrate = false;
        _encoder.Encode(Image(640, 480), false, 62, 0);
        EncodedFrame? f = _encoder.Encode(Image(640, 480), false, 95, 33);
        Assert.NotNull(f);
        Assert.True(f.Key);
        Assert.Equal(1130, f.TargetKbps);
        Assert.Equal(2, _factory.Created.Count);
        Assert.Equal(1130, _factory.Created[1].Kbps);
    }

    [Fact]
    public void A_failing_hardware_encoder_falls_back_to_software_with_an_idr()
    {
        _factory.SoftwareLeft = true;
        _encoder.Encode(Image(), false, 62, 0);
        _factory.Created[0].FailWith = new InvalidOperationException("device lost");

        EncodedFrame? f = _encoder.Encode(Image(), false, 62, 33);
        Assert.NotNull(f);
        Assert.True(f.Key);
        Assert.Equal("sw", f.EncoderKind);
        Assert.Equal(IdrWithSets, f.PayloadBytes);
        Assert.False(_encoder.Broken);
        Assert.Equal(["hw"], _factory.Demoted);
        Assert.True(_factory.Created[0].Disposed);
        Assert.Contains(_log, l => l.Contains("trying the next encoder", StringComparison.Ordinal));
    }

    [Fact]
    public void A_failure_with_nothing_left_turns_video_off_for_good()
    {
        _encoder.Encode(Image(), false, 62, 0);
        _factory.Created[0].FailWith = new InvalidOperationException("device lost");

        Assert.Null(_encoder.Encode(Image(), false, 62, 33));
        Assert.True(_encoder.Broken);
        Assert.Equal(["hw"], _factory.Demoted);
        Assert.True(_factory.Created[0].Disposed);

        Assert.Null(_encoder.Encode(Image(), true, 62, 66));
        Assert.Single(_factory.Created);
        Assert.Single(_log, l => l.Contains("until the agent restarts", StringComparison.Ordinal));
    }

    [Fact]
    public void The_software_encoder_failing_after_a_fallback_turns_video_off()
    {
        _factory.SoftwareLeft = true;
        _factory.Setup = e => { if (e.Kind == "sw") e.FailWith = new InvalidOperationException("broken too"); };
        _encoder.Encode(Image(), false, 62, 0);
        _factory.Created[0].FailWith = new InvalidOperationException("device lost");

        Assert.Null(_encoder.Encode(Image(), false, 62, 33));
        Assert.True(_encoder.Broken);
        Assert.Equal(2, _factory.Created.Count);
    }

    [Fact]
    public void An_idr_without_parameter_sets_turns_video_off()
    {
        _factory.Setup = e => e.NoParameterSets = true;
        Assert.Null(_encoder.Encode(Image(), false, 62, 0));
        Assert.True(_encoder.Broken);
    }

    [Fact]
    public void No_encoder_for_the_size_turns_video_off_without_demoting()
    {
        _factory.FailCreate = true;
        Assert.Null(_encoder.Encode(Image(), false, 62, 0));
        Assert.True(_encoder.Broken);
        Assert.Empty(_factory.Demoted);
    }

    [Fact]
    public void Reset_makes_the_next_frame_start_a_new_encoder_with_an_idr()
    {
        _encoder.Encode(Image(), false, 62, 0);
        _encoder.Reset();
        Assert.True(_factory.Created[0].Disposed);
        EncodedFrame? f = _encoder.Encode(Image(), false, 62, 33);
        Assert.True(f!.Key);
        Assert.Equal(2, _factory.Created.Count);
    }
}
