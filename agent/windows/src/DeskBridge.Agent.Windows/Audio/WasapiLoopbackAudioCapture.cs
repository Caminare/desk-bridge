using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DeskBridge.Agent.Core.Audio;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DeskBridge.Agent.Windows.Audio;

/// <summary>
/// Listen capture: WASAPI loopback of the default render device (role Multimedia) through NAudio, converted to float
/// and, when the device's mix rate is not 48 kHz, resampled with NAudio's WDL resampler. The channel count is kept;
/// <see cref="StereoFramer"/> downmixes. Loopback delivers nothing while nothing plays.
/// <para>
/// COM objects are created on first <see cref="Start"/>, not in the constructor, so an agent that never listens
/// touches no audio API. Default-device changes are reported through <see cref="DefaultDeviceChanged"/> (the
/// listener restarts the capture); this class never restarts itself.
/// </para>
/// </summary>
public sealed class WasapiLoopbackAudioCapture : IAudioCapture
{
    private readonly object _gate = new();
    private MMDeviceEnumerator? _enumerator;
    private DefaultRenderDeviceNotifications? _notifications;
    private Running? _running;
    private bool _disposed;

    public event Action? DefaultDeviceChanged;

    public string Start(AudioSamplesHandler onSamples, Action<Exception?> onStopped)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopLocked();
            MMDeviceEnumerator enumerator = EnsureEnumerator();
            MMDevice device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            WasapiLoopbackCapture? capture = null;
            try
            {
                capture = new WasapiLoopbackCapture(device);
                var running = new Running(device, capture, onSamples, onStopped);
                capture.StartRecording();
                _running = running;
                return running.Description;
            }
            catch
            {
                capture?.Dispose();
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

    private MMDeviceEnumerator EnsureEnumerator()
    {
        if (_enumerator is not null) return _enumerator;
        var enumerator = new MMDeviceEnumerator();
        var notifications = new DefaultRenderDeviceNotifications(() => DefaultDeviceChanged?.Invoke());
        try
        {
            enumerator.RegisterEndpointNotificationCallback(notifications);
            _notifications = notifications;
        }
        catch (COMException)
        {
            // Capture still works; it just won't follow a device switch until the next start.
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

    /// <summary>One started capture and its conversion state.</summary>
    private sealed class Running
    {
        private readonly MMDevice _device;
        private readonly WasapiLoopbackCapture _capture;
        private readonly LoopbackConverter _converter;
        private readonly AudioSamplesHandler _onSamples;
        private readonly Action<Exception?> _onStopped;
        private volatile bool _stopped;

        public Running(MMDevice device, WasapiLoopbackCapture capture, AudioSamplesHandler onSamples, Action<Exception?> onStopped)
        {
            _device = device;
            _capture = capture;
            _onSamples = onSamples;
            _onStopped = onStopped;
            WaveFormat format = capture.WaveFormat;
            _converter = new LoopbackConverter(format);
            Description = $"\"{device.FriendlyName}\" ({format.SampleRate} Hz, {format.Channels} ch, {format.BitsPerSample}-bit"
                          + (_converter.Resampling ? ", resampled to 48 kHz)" : ")");
            capture.DataAvailable += OnData;
            capture.RecordingStopped += OnRecordingStopped;
        }

        public string Description { get; }

        private void OnData(object? sender, WaveInEventArgs e)
        {
            if (_stopped || e.BytesRecorded <= 0) return;
            _converter.Process(e.Buffer, e.BytesRecorded, _onSamples);
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            if (_stopped) return;
            _stopped = true;
            _onStopped(e.Exception);
        }

        public void Stop()
        {
            _stopped = true;
            _capture.DataAvailable -= OnData;
            _capture.RecordingStopped -= OnRecordingStopped;
            try
            {
                _capture.StopRecording();
            }
            catch (COMException)
            {
                // The device may already be gone.
            }
            // Waits for the capture thread to finish, so no callback follows.
            _capture.Dispose();
            _device.Dispose();
        }
    }

    /// <summary>Mix-format bytes to interleaved float at 48 kHz (same channel count).</summary>
    private sealed class LoopbackConverter
    {
        private enum SampleKind { Float32, Pcm16, Pcm24, Pcm32 }

        private readonly SampleKind _kind;
        private readonly int _channels;
        private readonly int _blockAlign;
        private readonly AudioFormat _outFormat;
        private readonly FloatQueueSampleProvider? _queue;
        private readonly WdlResamplingSampleProvider? _resampler;
        private readonly float[] _resampled = [];
        private float[] _converted = [];

        public LoopbackConverter(WaveFormat format)
        {
            WaveFormat standard = format is WaveFormatExtensible extensible ? extensible.ToStandardWaveFormat() : format;
            int bits = standard.BitsPerSample;
            _kind = (standard.Encoding, bits) switch
            {
                (WaveFormatEncoding.IeeeFloat, 32) => SampleKind.Float32,
                (WaveFormatEncoding.Pcm, 16) => SampleKind.Pcm16,
                (WaveFormatEncoding.Pcm, 24) => SampleKind.Pcm24,
                (WaveFormatEncoding.Pcm, 32) => SampleKind.Pcm32,
                _ => throw new NotSupportedException($"Unsupported loopback mix format: {standard.Encoding}, {bits}-bit."),
            };
            _channels = format.Channels;
            _blockAlign = format.BlockAlign;
            if (_channels <= 0 || _blockAlign != _channels * (bits / 8))
                throw new NotSupportedException($"Unsupported loopback layout: {_channels} ch, block {_blockAlign}.");
            _outFormat = new AudioFormat(AudioPacketCodec.SampleRate, _channels);
            if (format.SampleRate != AudioPacketCodec.SampleRate)
            {
                _queue = new FloatQueueSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, _channels));
                _resampler = new WdlResamplingSampleProvider(_queue, AudioPacketCodec.SampleRate);
                _resampled = new float[AudioPacketCodec.SampleRate / 10 * _channels]; // 100 ms per read
            }
        }

        public bool Resampling => _resampler is not null;

        public void Process(byte[] buffer, int bytes, AudioSamplesHandler onSamples)
        {
            int frames = bytes / _blockAlign;
            int count = frames * _channels;
            if (count == 0) return;
            if (_converted.Length < count) _converted = new float[count];
            Span<float> dst = _converted.AsSpan(0, count);
            ReadOnlySpan<byte> src = buffer.AsSpan(0, frames * _blockAlign);
            switch (_kind)
            {
                case SampleKind.Float32:
                    MemoryMarshal.Cast<byte, float>(src).CopyTo(dst);
                    break;
                case SampleKind.Pcm16:
                    for (int i = 0; i < count; i++) dst[i] = BinaryPrimitives.ReadInt16LittleEndian(src[(i * 2)..]) / 32768f;
                    break;
                case SampleKind.Pcm24:
                    for (int i = 0, p = 0; i < count; i++, p += 3)
                        dst[i] = (src[p] | (src[p + 1] << 8) | ((sbyte)src[p + 2] << 16)) / 8388608f;
                    break;
                case SampleKind.Pcm32:
                    for (int i = 0; i < count; i++) dst[i] = BinaryPrimitives.ReadInt32LittleEndian(src[(i * 4)..]) / 2147483648f;
                    break;
            }

            if (_resampler is null)
            {
                onSamples(dst, _outFormat);
                return;
            }
            _queue!.Write(dst);
            // The resampler pulls what the queue holds and keeps its own filter tail; stop when it has nothing more.
            for (int guard = 0; guard < 64; guard++)
            {
                int n = _resampler.Read(_resampled, 0, _resampled.Length);
                if (n <= 0) break;
                onSamples(_resampled.AsSpan(0, n), _outFormat);
            }
        }
    }

    /// <summary>A sample provider fed by the capture callback; returns only what it holds (never pads with silence).</summary>
    private sealed class FloatQueueSampleProvider : ISampleProvider
    {
        private readonly int _channels;
        private readonly int _maxSamples;
        private float[] _buffer;
        private int _start;
        private int _count;

        public FloatQueueSampleProvider(WaveFormat format)
        {
            WaveFormat = format;
            _channels = format.Channels;
            _maxSamples = format.SampleRate * format.Channels; // 1 s
            _buffer = new float[_maxSamples / 4];
        }

        public WaveFormat WaveFormat { get; }

        public void Write(ReadOnlySpan<float> samples)
        {
            if (_count + samples.Length > _maxSamples)
            {
                // The resampler drains every write, so this only happens if it stalls: drop the backlog.
                _start = 0;
                _count = 0;
            }
            if (_start > 0)
            {
                Array.Copy(_buffer, _start, _buffer, 0, _count);
                _start = 0;
            }
            if (_count + samples.Length > _buffer.Length)
                Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _count + samples.Length));
            samples.CopyTo(_buffer.AsSpan(_count));
            _count += samples.Length;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, _count);
            n -= n % _channels;
            if (n <= 0) return 0;
            Array.Copy(_buffer, _start, buffer, offset, n);
            _start += n;
            _count -= n;
            if (_count == 0) _start = 0;
            return n;
        }
    }
}

/// <summary>
/// Endpoint notifications from the Windows audio service (COM callback threads). Public so the COM callable wrapper
/// exposes the interface without relying on non-public type visibility rules.
/// </summary>
public sealed class DefaultRenderDeviceNotifications(Action onDefaultRenderDeviceChanged) : IMMNotificationClient
{
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        // One notification per role; the Multimedia one is the device loopback capture follows.
        if (flow == DataFlow.Render && role == Role.Multimedia) onDefaultRenderDeviceChanged();
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState)
    {
    }

    public void OnDeviceAdded(string pwstrDeviceId)
    {
    }

    public void OnDeviceRemoved(string deviceId)
    {
    }

    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
    }
}
