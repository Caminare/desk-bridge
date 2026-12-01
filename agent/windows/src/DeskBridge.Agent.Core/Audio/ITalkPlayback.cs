namespace DeskBridge.Agent.Core.Audio;

/// <summary>
/// Called on the playback thread to fill the next stretch of 48 kHz mono samples. Must fill the whole span (silence
/// when there is nothing to play), be quick and not throw.
/// </summary>
public delegate void TalkSamplesSource(Span<float> mono48k);

/// <summary>
/// Plays Talk audio into the virtual cable's input (WASAPI shared mode on Windows), converting 48 kHz mono to the
/// device's format. Start and Stop are called from one thread at a time.
/// </summary>
public interface ITalkPlayback : IDisposable
{
    /// <summary>
    /// Audio devices were added, removed or changed state (raised on any thread, possibly a COM callback thread:
    /// handlers must only schedule work).
    /// </summary>
    event Action? DevicesChanged;

    /// <summary>Whether the cable's input device is present and active. Never throws.</summary>
    bool DevicePresent();

    /// <summary>
    /// Opens the cable's input and starts pulling samples from <paramref name="source"/>, replacing a running playback.
    /// <paramref name="onStopped"/> runs (on any thread) when playback ends on its own, with the error if there was
    /// one; it is not called after <see cref="Stop"/>.
    /// </summary>
    /// <returns>A short description for the log (device name and mix format).</returns>
    /// <exception cref="InvalidOperationException">The device is missing.</exception>
    string Start(TalkSamplesSource source, Action<Exception?> onStopped);

    /// <summary>Stops playback. No callbacks of the stopped playback follow once this returns. Safe when stopped.</summary>
    void Stop();
}
