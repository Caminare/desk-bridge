using System.Buffers;
using DeskBridge.Agent.Core.Video;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Video;

public class H264BitstreamTests
{
    internal static readonly byte[] Sps = [0x67, 0x42, 0xE0, 0x1F, 0xDA];
    internal static readonly byte[] Pps = [0x68, 0xCE, 0x38, 0x80];
    internal static readonly byte[] IdrSlice = [0x65, 0x88, 0x84, 0x21];
    internal static readonly byte[] DeltaSlice = [0x41, 0x9A, 0x02];

    internal static byte[] AnnexB(params byte[][] nals)
    {
        var bytes = new List<byte>();
        foreach (byte[] nal in nals)
        {
            bytes.AddRange([0, 0, 0, 1]);
            bytes.AddRange(nal);
        }
        return [.. bytes];
    }

    [Fact]
    public void Split_finds_nal_units_after_three_and_four_byte_start_codes()
    {
        byte[] data = [0, 0, 0, 1, 0x67, 0x42, 0xE0, 0x1F, 0, 0, 1, 0x68, 0xCE, 0, 0, 0, 1, 0x65, 0x88, 0x80];
        List<H264Bitstream.Nal> nals = H264Bitstream.Split(data);
        Assert.Equal(
            [new H264Bitstream.Nal(7, 4, 4), new H264Bitstream.Nal(8, 11, 2), new H264Bitstream.Nal(5, 17, 3)],
            nals);
    }

    [Fact]
    public void Split_ignores_bytes_before_the_first_start_code_and_streams_without_one()
    {
        byte[] data = [0x12, 0x34, 0, 0, 1, 0x41, 0x9A];
        Assert.Equal([new H264Bitstream.Nal(1, 5, 2)], H264Bitstream.Split(data));
        Assert.Empty(H264Bitstream.Split([0x65, 0x88, 0x84]));
        Assert.Empty(H264Bitstream.Split([]));
    }

    [Fact]
    public void IsIdr_looks_for_an_idr_slice()
    {
        Assert.True(H264Bitstream.IsIdr(AnnexB(Sps, Pps, IdrSlice)));
        Assert.True(H264Bitstream.IsIdr(AnnexB(IdrSlice)));
        Assert.False(H264Bitstream.IsIdr(AnnexB(DeltaSlice)));
        Assert.False(H264Bitstream.IsIdr(AnnexB(Sps, Pps)));
    }

    [Fact]
    public void Codec_string_comes_from_the_sps_profile_constraints_and_level()
    {
        Assert.Equal("avc1.42E01F", H264Bitstream.CodecString(Sps));
        Assert.Equal("avc1.640033", H264Bitstream.CodecString([0x67, 0x64, 0x00, 0x33]));
        Assert.Null(H264Bitstream.CodecString(Pps));
        Assert.Null(H264Bitstream.CodecString([0x67, 0x42]));
    }

    [Fact]
    public void Parameter_sets_are_put_in_front_of_an_idr_that_lacks_them()
    {
        var sets = new H264Bitstream.ParameterSets();
        var output = new ArrayBufferWriter<byte>();

        byte[] first = AnnexB(Sps, Pps, IdrSlice);
        Assert.True(sets.Write(first, output));
        Assert.Equal(first, output.WrittenSpan.ToArray());
        Assert.True(sets.HasBoth);
        Assert.Equal("avc1.42E01F", sets.Codec);

        output.ResetWrittenCount();
        byte[] delta = AnnexB(DeltaSlice);
        Assert.False(sets.Write(delta, output));
        Assert.Equal(delta, output.WrittenSpan.ToArray());

        output.ResetWrittenCount();
        byte[] bareIdr = AnnexB(IdrSlice);
        Assert.True(sets.Write(bareIdr, output));
        Assert.Equal(AnnexB(Sps, Pps, IdrSlice), output.WrittenSpan.ToArray());
    }

    [Fact]
    public void Parameter_sets_only_fill_in_what_the_idr_is_missing()
    {
        var sets = new H264Bitstream.ParameterSets();
        var output = new ArrayBufferWriter<byte>();
        sets.Write(AnnexB(Sps, Pps, IdrSlice), output);

        output.ResetWrittenCount();
        byte[] newSps = [0x67, 0x4D, 0x40, 0x28];
        Assert.True(sets.Write(AnnexB(newSps, IdrSlice), output));
        Assert.Equal(AnnexB(Pps, newSps, IdrSlice), output.WrittenSpan.ToArray());
        Assert.Equal("avc1.4D4028", sets.Codec);
    }

    [Fact]
    public void Reset_forgets_the_parameter_sets()
    {
        var sets = new H264Bitstream.ParameterSets();
        var output = new ArrayBufferWriter<byte>();
        sets.Write(AnnexB(Sps, Pps, IdrSlice), output);
        sets.Reset();
        Assert.False(sets.HasBoth);
        Assert.Null(sets.Codec);

        output.ResetWrittenCount();
        byte[] bareIdr = AnnexB(IdrSlice);
        sets.Write(bareIdr, output);
        Assert.Equal(bareIdr, output.WrittenSpan.ToArray());
    }
}
