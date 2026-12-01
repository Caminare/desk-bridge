using Concentus;

namespace DeskBridge.Agent.Core.Audio;

/// <summary>Decodes Talk packets (48 kHz mono) and conceals lost ones.</summary>
public interface ITalkDecoder : IDisposable
{
    /// <summary>Decodes one packet into <paramref name="pcm"/> (at least <see cref="OpusTalkDecoder.MaxFrameSamples"/>).</summary>
    /// <returns>Samples written.</returns>
    int Decode(ReadOnlySpan<byte> packet, Span<float> pcm);

    /// <summary>Writes <paramref name="samples"/> of packet loss concealment for a lost packet of that length.</summary>
    /// <returns>Samples written.</returns>
    int Conceal(Span<float> pcm, int samples);

    /// <summary>Forgets the previous packets (after a long gap).</summary>
    void Reset();
}

/// <summary>
/// Opus at 48 kHz mono through Concentus (managed, like <see cref="OpusAudioEncoder"/>; no native library probe).
/// </summary>
public sealed class OpusTalkDecoder : ITalkDecoder
{
    public const int SampleRate = 48000;

    /// <summary>The longest Opus packet (120 ms at 48 kHz).</summary>
    public const int MaxFrameSamples = 5760;

    private readonly IOpusDecoder _opus;

    public OpusTalkDecoder()
    {
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        _opus = OpusCodecFactory.CreateDecoder(SampleRate, 1, null);
    }

    public int Decode(ReadOnlySpan<byte> packet, Span<float> pcm)
    {
        if (packet.IsEmpty) throw new ArgumentException("An empty packet is not decodable; use Conceal.", nameof(packet));
        return _opus.Decode(packet, pcm, Math.Min(pcm.Length, MaxFrameSamples));
    }

    public int Conceal(Span<float> pcm, int samples)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(samples, Math.Min(pcm.Length, MaxFrameSamples));
        return _opus.Decode(ReadOnlySpan<byte>.Empty, pcm, samples);
    }

    public void Reset() => _opus.ResetState();

    public void Dispose() => (_opus as IDisposable)?.Dispose();
}
