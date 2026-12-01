using System.Buffers;
using System.Diagnostics;
using DeskBridge.Agent.Core.Streaming;

namespace DeskBridge.Agent.Core.Video;

/// <summary>
/// Turns captured pictures into H.264 video frames for the capture loop (T13): keeps one encoder for the current size
/// and bitrate, converts to NV12, makes sure an IDR really is one and carries its SPS and PPS, and turns H.264 off for
/// good (logged once) when the encoder fails. Capture thread only.
/// </summary>
public sealed class VideoFrameEncoder : IDisposable
{
    private readonly IVideoEncoderFactory _factory;
    private readonly VideoOptions _options;
    private readonly FrameAssembler _assembler;
    private readonly Action<string> _log;
    private readonly H264Bitstream.ParameterSets _parameterSets = new();
    private readonly ArrayBufferWriter<byte> _accessUnit = new(256 * 1024);
    private IVideoEncoder? _encoder;
    private (int Width, int Height) _size;
    private int _kbps;
    private byte[] _nv12 = [];

    public VideoFrameEncoder(IVideoEncoderFactory factory, VideoOptions options, FrameAssembler assembler, Action<string> log)
    {
        _factory = factory;
        _options = options;
        _assembler = assembler;
        _log = log;
    }

    /// <summary>True once an encoder failed: H.264 stays off until the agent restarts.</summary>
    public bool Broken { get; private set; }

    /// <summary>
    /// Encodes <paramref name="image"/> (even size) as one video frame; <paramref name="forceIdr"/> makes it an IDR.
    /// Returns null when the encoder failed (then <see cref="Broken"/> is true and the caller sends a JPEG keyframe).
    /// </summary>
    public EncodedFrame? Encode(in FrameImage image, bool forceIdr, int jpegQuality, long nowMs) =>
        Encode(image, forceIdr, jpegQuality, nowMs, mayDemote: true);

    private EncodedFrame? Encode(in FrameImage image, bool forceIdr, int jpegQuality, long nowMs, bool mayDemote)
    {
        if (Broken) return null;
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            int kbps = _options.TargetKbps(image.Width, image.Height, jpegQuality);
            if (_encoder is null || _size != (image.Width, image.Height))
            {
                Recreate(image.Width, image.Height, kbps);
                forceIdr = true;
            }
            else if (Math.Abs(kbps - _kbps) * 10 > _kbps)
            {
                // Follow the relay's adaptive quality; an encoder that cannot change its bitrate live starts over.
                if (_encoder.TrySetBitrate(kbps))
                {
                    _kbps = kbps;
                }
                else
                {
                    Recreate(image.Width, image.Height, kbps);
                    forceIdr = true;
                }
            }

            int size = Nv12Converter.BufferSize(image.Width, image.Height);
            if (_nv12.Length < size) _nv12 = new byte[size];
            Nv12Converter.Convert(image, _nv12);

            bool idr = EncodeOnce(forceIdr, nowMs);
            if (forceIdr && !idr)
            {
                // The encoder ignored the request: a fresh encoder always starts with an IDR.
                Recreate(image.Width, image.Height, _kbps);
                idr = EncodeOnce(true, nowMs);
                if (!idr) throw new InvalidOperationException("the encoder does not start with an IDR");
            }
            if (idr && (!_parameterSets.HasBoth || _parameterSets.Codec is null))
                throw new InvalidOperationException("the encoder sent no SPS or PPS");

            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            return _assembler.WrapVideo(_accessUnit.WrittenSpan, image.Width, image.Height, idr, _parameterSets.Codec!,
                _encoder!.Kind, _kbps, jpegQuality, ms);
        }
        catch (Exception ex)
        {
            string? kind = _encoder?.Kind;
            DisposeEncoder();
            if (mayDemote && kind is not null && _factory.Demote(kind))
            {
                // A hardware encoder failed: start over with the software one, beginning with an IDR.
                _log($"H.264 {kind} encoder failed ({ex.GetType().Name}: {ex.Message}); trying the next encoder.");
                return Encode(image, true, jpegQuality, nowMs, mayDemote: false);
            }
            Broken = true;
            _log($"H.264 encoder failed ({ex.GetType().Name}: {ex.Message}); streaming JPEG tiles until the agent restarts.");
            DisposeEncoder();
            return null;
        }
    }

    /// <summary>Frees the encoder (streaming stopped). The next frame creates a new one, starting with an IDR.</summary>
    public void Reset() => DisposeEncoder();

    public void Dispose() => DisposeEncoder();

    private bool EncodeOnce(bool forceIdr, long nowMs)
    {
        byte[] au = _encoder!.Encode(_nv12.AsSpan(0, Nv12Converter.BufferSize(_size.Width, _size.Height)), forceIdr, nowMs);
        if (au.Length == 0) throw new InvalidOperationException("the encoder returned an empty frame");
        _accessUnit.ResetWrittenCount();
        return _parameterSets.Write(au, _accessUnit);
    }

    private void Recreate(int width, int height, int kbps)
    {
        DisposeEncoder();
        _encoder = _factory.Create(width, height, kbps);
        _size = (width, height);
        _kbps = kbps;
        _log($"H.264 encoder ready: {_encoder.Description}, {width}x{height}, {kbps} kbit/s.");
    }

    private void DisposeEncoder()
    {
        IVideoEncoder? e = _encoder;
        _encoder = null;
        _parameterSets.Reset();
        try
        {
            e?.Dispose();
        }
        catch (Exception ex)
        {
            _log($"H.264 encoder cleanup failed: {ex.GetType().Name}");
        }
    }
}
