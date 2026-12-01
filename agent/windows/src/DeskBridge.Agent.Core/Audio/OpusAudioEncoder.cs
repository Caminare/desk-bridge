using Concentus;
using Concentus.Enums;

namespace DeskBridge.Agent.Core.Audio;

/// <summary>Encodes one 20 ms stereo frame into one packet.</summary>
public interface IAudioEncoder : IDisposable
{
    /// <param name="stereoFrame"><see cref="StereoFramer.FrameFloats"/> interleaved floats.</param>
    /// <param name="packet">Destination; <see cref="OpusAudioEncoder.MaxPacketBytes"/> is always enough.</param>
    /// <returns>Bytes written (a valid Opus packet is at least 1 byte).</returns>
    int Encode(ReadOnlySpan<float> stereoFrame, Span<byte> packet);
}

/// <summary>
/// Opus at 48 kHz stereo, application <c>audio</c>, about 64 kbps VBR, 20 ms frames, using Concentus (a managed
/// port of libopus, so it runs and is tested on any OS). The native-library probe is turned off: the agent never
/// loads an <c>opus.dll</c> from the search path.
/// </summary>
public sealed class OpusAudioEncoder : IAudioEncoder
{
    public const int DefaultBitrate = 64_000;

    /// <summary>The largest Opus packet.</summary>
    public const int MaxPacketBytes = 1275;

    /// <summary>0..10; 5 keeps the managed encoder cheap (well under 1 ms per frame on a desktop CPU).</summary>
    public const int DefaultComplexity = 5;

    private readonly IOpusEncoder _opus;

    public OpusAudioEncoder(int bitrate = DefaultBitrate, int complexity = DefaultComplexity)
    {
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        _opus = OpusCodecFactory.CreateEncoder(
            AudioPacketCodec.SampleRate, AudioPacketCodec.Channels, OpusApplication.OPUS_APPLICATION_AUDIO, null);
        _opus.Bitrate = bitrate;
        _opus.Complexity = complexity;
        _opus.UseVBR = true;
    }

    public int Encode(ReadOnlySpan<float> stereoFrame, Span<byte> packet)
    {
        if (stereoFrame.Length != StereoFramer.FrameFloats)
            throw new ArgumentException($"Expected {StereoFramer.FrameFloats} interleaved samples.", nameof(stereoFrame));
        return _opus.Encode(stereoFrame, StereoFramer.SamplesPerChannel, packet, Math.Min(packet.Length, MaxPacketBytes));
    }

    public void Dispose()
    {
        // The managed encoder holds no native state; a native-backed one (never chosen here) would be disposable.
        (_opus as IDisposable)?.Dispose();
    }
}
