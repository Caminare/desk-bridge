namespace DeskBridge.Agent.Core.Video;

/// <summary>
/// One H.264 encoder for one picture size (T13). Used from the capture thread only. Every call produces exactly one
/// access unit for the frame it was given, or throws.
/// </summary>
public interface IVideoEncoder : IDisposable
{
    /// <summary>Short name for stats and logs: <c>hw</c> or <c>sw</c>.</summary>
    string Kind { get; }

    /// <summary>Human-readable encoder name for the log.</summary>
    string Description { get; }

    /// <summary>
    /// Encodes one NV12 picture (see <see cref="Nv12Converter"/>) and returns its access unit in Annex B format.
    /// <paramref name="forceKey"/> asks for an IDR; check the result, an encoder may ignore it.
    /// <paramref name="timestampMs"/> is a monotonic capture time, for the encoder's rate control.
    /// </summary>
    byte[] Encode(ReadOnlySpan<byte> nv12, bool forceKey, long timestampMs);

    /// <summary>Changes the target bitrate if the encoder allows it; false when it does not (create a new one instead).</summary>
    bool TrySetBitrate(int kbps);
}

/// <summary>Creates H.264 encoders (Media Foundation on Windows).</summary>
public interface IVideoEncoderFactory
{
    /// <summary>True when an encoder could be found at startup, so the agent may advertise <c>h264</c>.</summary>
    bool IsAvailable { get; }

    /// <summary>Creates an encoder for <paramref name="width"/> x <paramref name="height"/> (even) at <paramref name="kbps"/>.</summary>
    /// <exception cref="InvalidOperationException">No encoder could be set up for this size.</exception>
    IVideoEncoder Create(int width, int height, int kbps);

    /// <summary>
    /// An encoder of <paramref name="kind"/> failed while encoding: stop offering that kind. True when another kind is
    /// left to try (a hardware encoder failed and the software one is allowed).
    /// </summary>
    bool Demote(string kind);
}
