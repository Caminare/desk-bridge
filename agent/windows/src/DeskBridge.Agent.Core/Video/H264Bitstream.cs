using System.Buffers;

namespace DeskBridge.Agent.Core.Video;

/// <summary>Reads H.264 Annex B byte streams: NAL units, IDR detection, parameter sets and the WebCodecs codec string.</summary>
public static class H264Bitstream
{
    public const int NalIdr = 5;
    public const int NalSps = 7;
    public const int NalPps = 8;

    /// <summary>One NAL unit: its type and where its bytes (header byte included, start code excluded) are.</summary>
    public readonly record struct Nal(int Type, int Offset, int Length);

    /// <summary>Splits an Annex B stream at its 3- and 4-byte start codes. Bytes before the first start code are ignored.</summary>
    public static List<Nal> Split(ReadOnlySpan<byte> data)
    {
        var nals = new List<Nal>();
        int start = -1;
        int i = 0;
        while (i + 2 < data.Length)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                if (start >= 0) Add(nals, data, start, TrimZeros(data, start, i));
                i += 3;
                start = i;
                continue;
            }
            i++;
        }
        if (start >= 0) Add(nals, data, start, data.Length);
        return nals;
    }

    // A 4-byte start code is a zero byte before a 3-byte one: it belongs to no NAL (trailing_zero_8bits).
    private static int TrimZeros(ReadOnlySpan<byte> data, int start, int end)
    {
        while (end > start && data[end - 1] == 0) end--;
        return end;
    }

    private static void Add(List<Nal> nals, ReadOnlySpan<byte> data, int start, int end)
    {
        if (end <= start) return;
        nals.Add(new Nal(data[start] & 0x1F, start, end - start));
    }

    /// <summary>True when the access unit holds an IDR slice.</summary>
    public static bool IsIdr(ReadOnlySpan<byte> accessUnit)
    {
        foreach (Nal n in Split(accessUnit)) if (n.Type == NalIdr) return true;
        return false;
    }

    /// <summary>
    /// WebCodecs codec string <c>avc1.PPCCLL</c> (profile_idc, constraint flags, level_idc) from an SPS NAL unit,
    /// header byte included; null when it is too short or not an SPS.
    /// </summary>
    public static string? CodecString(ReadOnlySpan<byte> sps)
    {
        if (sps.Length < 4 || (sps[0] & 0x1F) != NalSps) return null;
        return $"avc1.{sps[1]:X2}{sps[2]:X2}{sps[3]:X2}";
    }

    /// <summary>
    /// Remembers the latest SPS and PPS seen in encoder output and puts them in front of an IDR access unit that lacks
    /// them, so a decoder can start from any IDR. Also gives the codec string of the current SPS.
    /// </summary>
    public sealed class ParameterSets
    {
        private static readonly byte[] StartCode = [0, 0, 0, 1];
        private byte[]? _sps;
        private byte[]? _pps;

        public string? Codec { get; private set; }

        public bool HasBoth => _sps is not null && _pps is not null;

        /// <summary>Notes the parameter sets in <paramref name="accessUnit"/>; returns whether it holds an IDR slice.</summary>
        public bool Observe(ReadOnlySpan<byte> accessUnit, out bool hasSps, out bool hasPps)
        {
            bool idr = false;
            hasSps = hasPps = false;
            foreach (Nal n in Split(accessUnit))
            {
                ReadOnlySpan<byte> bytes = accessUnit.Slice(n.Offset, n.Length);
                switch (n.Type)
                {
                    case NalSps:
                        _sps = bytes.ToArray();
                        Codec = CodecString(bytes) ?? Codec;
                        hasSps = true;
                        break;
                    case NalPps:
                        _pps = bytes.ToArray();
                        hasPps = true;
                        break;
                    case NalIdr:
                        idr = true;
                        break;
                }
            }
            return idr;
        }

        /// <summary>
        /// Writes <paramref name="accessUnit"/> to <paramref name="output"/>, with the remembered SPS and PPS in front when
        /// it is an IDR without its own. Returns whether it is an IDR.
        /// </summary>
        public bool Write(ReadOnlySpan<byte> accessUnit, IBufferWriter<byte> output)
        {
            bool idr = Observe(accessUnit, out bool hasSps, out bool hasPps);
            if (idr && !hasSps && _sps is not null) WriteNal(_sps, output);
            if (idr && !hasPps && _pps is not null) WriteNal(_pps, output);
            output.Write(accessUnit);
            return idr;
        }

        public void Reset()
        {
            _sps = _pps = null;
            Codec = null;
        }

        private static void WriteNal(byte[] nal, IBufferWriter<byte> output)
        {
            output.Write(StartCode);
            output.Write(nal);
        }
    }
}
