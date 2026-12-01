using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DeskBridge.Agent.Core.Audio;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DeskBridge.Agent.Windows.Audio;

/// <summary>
/// Talk playback: WASAPI shared mode into the first active render device whose name contains the cable match
/// (VB-CABLE's "CABLE Input (VB-Audio Virtual Cable)" by default), in the device's own mix format so Windows does no
/// conversion: 48 kHz mono is resampled with NAudio's WDL resampler when the mix rate differs and copied to every
/// channel. Meeting apps then pick the cable's other end ("CABLE Output") as their microphone.
/// <para>
/// COM objects are created on first use. Device additions, removals and state changes are reported through
/// <see cref="DevicesChanged"/>; this class never restarts itself.
/// </para>
/// </summary>
public sealed class WasapiTalkPlayback(string deviceMatch) : ITalkPlayback
{
    /// <summary>Requested WASAPI buffer, in ms. Small, because the jitter buffer already absorbs network jitter.</summary>
    public const int LatencyMs = 40;

    private readonly object _gate = new();
    private MMDeviceEnumerator? _enumerator;
    private DeviceListNotifications? _notifications;
    private Running? _running;
    private bool _disposed;

    public event Action? DevicesChanged;

    public bool DevicePresent()
    {
        try
        {
            lock (_gate)
            {
                if (_disposed) return false;
                using MMDevice? device = FindDevice(EnsureEnumerator());
                return device is not null;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public string Start(TalkSamplesSource source, Action<Exception?> onStopped)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopLocked();
            MMDevice device = FindDevice(EnsureEnumerator())
                ?? throw new InvalidOperationException($"No active playback device named like \"{deviceMatch}\" (is VB-CABLE installed?).");
            WasapiOut? output = null;
            try
            {
                WaveFormat mix;
                using (AudioClient client = device.AudioClient) mix = client.MixFormat;
                var converter = new TalkMixConverter(mix);
                output = new WasapiOut(device, AudioClientShareMode.Shared, true, LatencyMs);
                var running = new Running(device, output, converter, source, onStopped);
                output.Init(running.Provider);
                output.Play();
                _running = running;
                return $"\"{device.FriendlyName}\" ({mix.SampleRate} Hz, {mix.Channels} ch"
                       + (converter.Resampling ? ", resampled from 48 kHz)" : ")");
            }
            catch
            {
                output?.Dispose();
                device.Dispose();
                throw;
            }
        }
    }

    public void Stop()
    {
        lock (_gate) StopLocked();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopLocked();
            if (_enumerator is null) return;
            if (_notifications is not null)
            {
                try
                {
                    _enumerator.UnregisterEndpointNotificationCallback(_notifications);
                }
                catch (COMException)
                {
                    // Shutting down anyway.
                }
            }
            _enumerator.Dispose();
            _enumerator = null;
        }
    }

    private MMDevice? FindDevice(MMDeviceEnumerator enumerator)
    {
        MMDevice? found = null;
        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            bool match = false;
            if (found is null)
            {
                try
                {
                    match = device.FriendlyName.Contains(deviceMatch, StringComparison.OrdinalIgnoreCase);
                }
                catch (COMException)
                {
                    // A device going away while we look: skip it.
                }
            }
            if (match) found = device;
            else device.Dispose();
        }
        return found;
    }

    private MMDeviceEnumerator EnsureEnumerator()
    {
        if (_enumerator is not null) return _enumerator;
        var enumerator = new MMDeviceEnumerator();
        var notifications = new DeviceListNotifications(() => DevicesChanged?.Invoke());
        try
        {
            enumerator.RegisterEndpointNotificationCallback(notifications);
            _notifications = notifications;
        }
        catch (COMException)
        {
            // Playback still works; a cable installed later is noticed at the next register.
        }
        _enumerator = enumerator;
        return enumerator;
    }

    private void StopLocked()
    {
        Running? running = _running;
        _running = null;
        running?.Stop();
    }

    /// <summary>One started playback.</summary>
    private sealed class Running
    {
        private readonly MMDevice _device;
        private readonly WasapiOut _output;
        private readonly Action<Exception?> _onStopped;
        private volatile bool _stopped;

        public Running(MMDevice device, WasapiOut output, TalkMixConverter converter, TalkSamplesSource source, Action<Exception?> onStopped)
        {
            _device = device;
            _output = output;
            _onStopped = onStopped;
            Provider = new PullProvider(converter, source, () => _stopped);
            output.PlaybackStopped += OnPlaybackStopped;
        }

        public IWaveProvider Provider { get; }

        private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
        {
            if (_stopped) return;
            _stopped = true;
            _onStopped(e.Exception);
        }

        public void Stop()
        {
            _stopped = true;
            _output.PlaybackStopped -= OnPlaybackStopped;
            try
            {
                _output.Stop();
            }
            catch (COMException)
            {
                // The device may already be gone.
            }
            _output.Dispose();
            _device.Dispose();
        }
    }

    /// <summary>What WASAPI pulls from: the converter fed by the Talk source, silence once stopped.</summary>
    private sealed class PullProvider(TalkMixConverter converter, TalkSamplesSource source, Func<bool> stopped) : IWaveProvider
    {
        public WaveFormat WaveFormat => converter.WaveFormat;

        public int Read(byte[] buffer, int offset, int count)
        {
            if (stopped())
            {
                Array.Clear(buffer, offset, count);
                return count;
            }
            return converter.Fill(source, buffer.AsSpan(offset, count));
        }
    }
}

/// <summary>48 kHz mono float from a <see cref="TalkSamplesSource"/> to a device mix format (float or PCM, any rate and channel count).</summary>
internal sealed class TalkMixConverter
{
    private enum SampleKind { Float32, Pcm16, Pcm24, Pcm32 }

    private readonly SampleKind _kind;
    private readonly int _channels;
    private readonly int _bytesPerSample;
    private readonly WdlResamplingSampleProvider? _resampler;
    private readonly SourceSampleProvider? _pull;
    private float[] _mono = [];

    public TalkMixConverter(WaveFormat mix)
    {
        WaveFormat standard = mix is WaveFormatExtensible extensible ? extensible.ToStandardWaveFormat() : mix;
        int bits = standard.BitsPerSample;
        _kind = (standard.Encoding, bits) switch
        {
            (WaveFormatEncoding.IeeeFloat, 32) => SampleKind.Float32,
            (WaveFormatEncoding.Pcm, 16) => SampleKind.Pcm16,
            (WaveFormatEncoding.Pcm, 24) => SampleKind.Pcm24,
            (WaveFormatEncoding.Pcm, 32) => SampleKind.Pcm32,
            _ => throw new NotSupportedException($"Unsupported playback mix format: {standard.Encoding}, {bits}-bit."),
        };
        _channels = mix.Channels;
        _bytesPerSample = bits / 8;
        if (_channels <= 0 || mix.BlockAlign != _channels * _bytesPerSample)
            throw new NotSupportedException($"Unsupported playback layout: {_channels} ch, block {mix.BlockAlign}.");
        WaveFormat = mix;
        if (mix.SampleRate != OpusTalkDecoder.SampleRate)
        {
            _pull = new SourceSampleProvider();
            _resampler = new WdlResamplingSampleProvider(_pull, mix.SampleRate);
        }
    }

    /// <summary>The format WASAPI is given: exactly the device's mix format.</summary>
    public WaveFormat WaveFormat { get; }

    public bool Resampling => _resampler is not null;

    /// <summary>Fills whole frames of <paramref name="destination"/>; returns the bytes written (the rest is zeroed).</summary>
    public int Fill(TalkSamplesSource source, Span<byte> destination)
    {
        int frames = destination.Length / WaveFormat.BlockAlign;
        int bytes = frames * WaveFormat.BlockAlign;
        destination[bytes..].Clear();
        if (frames == 0) return destination.Length;
        if (_mono.Length < frames) _mono = new float[frames];
        Span<float> mono = _mono.AsSpan(0, frames);

        try
        {
            if (_resampler is null)
            {
                source(mono);
            }
            else
            {
                _pull!.Source = source;
                int done = 0;
                for (int guard = 0; done < frames && guard < 16; guard++)
                {
                    int n = _resampler.Read(_mono, done, frames - done);
                    if (n <= 0) break;
                    done += n;
                }
                mono[done..].Clear();
            }
        }
        catch (Exception)
        {
            // Never throw into the WASAPI thread; this stretch plays as silence.
            mono.Clear();
        }

        Span<byte> dst = destination[..bytes];
        switch (_kind)
        {
            case SampleKind.Float32:
            {
                Span<float> f = MemoryMarshal.Cast<byte, float>(dst);
                for (int i = 0, p = 0; i < frames; i++)
                {
                    float s = mono[i];
                    for (int c = 0; c < _channels; c++) f[p++] = s;
                }
                break;
            }
            case SampleKind.Pcm16:
                for (int i = 0, p = 0; i < frames; i++)
                {
                    short s = (short)Math.Clamp(MathF.Round(mono[i] * 32767f), short.MinValue, short.MaxValue);
                    for (int c = 0; c < _channels; c++, p += 2) BinaryPrimitives.WriteInt16LittleEndian(dst[p..], s);
                }
                break;
            case SampleKind.Pcm24:
                for (int i = 0, p = 0; i < frames; i++)
                {
                    int s = (int)Math.Clamp(MathF.Round(mono[i] * 8388607f), -8388608f, 8388607f);
                    for (int c = 0; c < _channels; c++, p += 3)
                    {
                        dst[p] = (byte)s;
                        dst[p + 1] = (byte)(s >> 8);
                        dst[p + 2] = (byte)(s >> 16);
                    }
                }
                break;
            case SampleKind.Pcm32:
                for (int i = 0, p = 0; i < frames; i++)
                {
                    int s = (int)Math.Clamp(Math.Round(mono[i] * 2147483647.0), int.MinValue, int.MaxValue);
                    for (int c = 0; c < _channels; c++, p += 4) BinaryPrimitives.WriteInt32LittleEndian(dst[p..], s);
                }
                break;
        }
        return destination.Length;
    }

    /// <summary>The resampler's input: pulls 48 kHz mono from the current source (which always fills).</summary>
    private sealed class SourceSampleProvider : ISampleProvider
    {
        public TalkSamplesSource? Source { get; set; }

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(OpusTalkDecoder.SampleRate, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            Span<float> span = buffer.AsSpan(offset, count);
            if (Source is { } source) source(span);
            else span.Clear();
            return count;
        }
    }
}

/// <summary>
/// Endpoint notifications for Talk: devices added, removed or changing state (COM callback threads). Public so the
/// COM callable wrapper exposes the interface.
/// </summary>
public sealed class DeviceListNotifications(Action onDevicesChanged) : IMMNotificationClient
{
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => onDevicesChanged();

    public void OnDeviceAdded(string pwstrDeviceId) => onDevicesChanged();

    public void OnDeviceRemoved(string deviceId) => onDevicesChanged();

    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
    }
}
