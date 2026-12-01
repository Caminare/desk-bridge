namespace DeskBridge.Agent.Core.Audio;

/// <summary>Format of the float samples a capture delivers.</summary>
/// <param name="SampleRate">Samples per second per channel. Listen only accepts <see cref="AudioPacketCodec.SampleRate"/>.</param>
/// <param name="Channels">Interleaved channel count.</param>
/// <param name="ChannelMask">WAVEFORMATEXTENSIBLE speaker mask, or 0 for the Windows default layout of <paramref name="Channels"/>.</param>
public readonly record struct AudioFormat(int SampleRate, int Channels, uint ChannelMask = 0);

/// <summary>Receives captured audio: interleaved float samples, nominally -1..1. The span is only valid during the call.</summary>
public delegate void AudioSamplesHandler(ReadOnlySpan<float> interleaved, AudioFormat format);

/// <summary>
/// Captures what the host plays on its default output device (WASAPI loopback on Windows), already converted to
/// float at 48 kHz. Delivers nothing while nothing plays. Start and Stop are called from one thread at a time.
/// </summary>
public interface IAudioCapture : IDisposable
{
    /// <summary>
    /// The default output device changed (raised on any thread, possibly a COM callback thread: handlers must only
    /// schedule work, never call back into the capture synchronously).
    /// </summary>
    event Action? DefaultDeviceChanged;

    /// <summary>
    /// Starts capturing the current default output device, replacing a running capture.
    /// <paramref name="onSamples"/> runs on the capture thread. <paramref name="onStopped"/> runs (on any thread) when
    /// the capture ends on its own, with the error if there was one; it is not called after <see cref="Stop"/>.
    /// </summary>
    /// <returns>A short description for the log (device name and mix format; no audio content).</returns>
    string Start(AudioSamplesHandler onSamples, Action<Exception?> onStopped);

    /// <summary>Stops capturing. No callbacks of the stopped capture follow once this returns. Safe to call when stopped.</summary>
    void Stop();
}
