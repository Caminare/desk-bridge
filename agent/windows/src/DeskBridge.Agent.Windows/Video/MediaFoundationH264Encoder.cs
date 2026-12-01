using DeskBridge.Agent.Core.Video;
using static DeskBridge.Agent.Windows.Video.MediaFoundationNative;

namespace DeskBridge.Agent.Windows.Video;

/// <summary>
/// One Media Foundation H.264 encoder MFT for one picture size (T13): Constrained Baseline, constant bitrate, no
/// B-frames, low latency, IDR on demand. A synchronous MFT (Microsoft's software encoder) is driven directly; an
/// asynchronous one (hardware) through its event queue, read on a pump thread. Capture thread only, apart from the pump.
/// </summary>
internal sealed unsafe class MediaFoundationH264Encoder : IVideoEncoder
{
    private const long FrameDuration100ns = 333_333; // 30 frames per second
    private static readonly TimeSpan AsyncTimeout = TimeSpan.FromSeconds(2);

    private readonly int _width;
    private readonly int _height;
    private readonly Action<string> _log;
    private void* _activate;
    private void* _transform;
    private void* _codecApi;
    private void* _shutdown;
    private void* _events;
    private readonly bool _async;
    private bool _providesSamples;
    private uint _outputSize;
    private byte[]? _sequenceHeader;
    private bool _drainLogged;
    private bool _disposed;

    // Async MFTs: the pump thread turns NeedInput / HaveOutput events into credits the capture thread waits on.
    private readonly SemaphoreSlim _needInput = new(0);
    private readonly SemaphoreSlim _haveOutput = new(0);
    private Thread? _pump;
    private volatile string? _asyncError;

    private MediaFoundationH264Encoder(void* activate, void* transform, bool async, bool hardware, string name, int width, int height,
        Action<string> log)
    {
        _activate = activate;
        _transform = transform;
        _async = async;
        Kind = hardware ? "hw" : "sw";
        Description = $"{name} ({(hardware ? "hardware" : "software")})";
        _width = width;
        _height = height;
        _log = log;
    }

    public string Kind { get; }

    public string Description { get; }

    /// <summary>
    /// Activates <paramref name="activate"/> (taking over its reference) and sets it up for <paramref name="width"/> x
    /// <paramref name="height"/> at <paramref name="kbps"/>. Throws, with everything released, when the MFT refuses.
    /// </summary>
    public static MediaFoundationH264Encoder Create(void* activate, bool hardware, string name, int width, int height, int kbps, Action<string> log)
    {
        void* transform = null;
        int hr = ActivateObject(activate, IID_IMFTransform, &transform);
        if (hr < 0)
        {
            ShutdownObject(activate);
            Release(ref activate);
            Check(hr, "IMFActivate.ActivateObject");
        }

        bool async = false;
        void* attrs = null;
        if (GetAttributes(transform, &attrs) >= 0 && attrs is not null)
        {
            async = GetUInt32(attrs, MF_TRANSFORM_ASYNC, out uint isAsync) >= 0 && isAsync != 0;
            if (async) SetUInt32(attrs, MF_TRANSFORM_ASYNC_UNLOCK, 1);
            SetUInt32(attrs, MF_LOW_LATENCY, 1);
            Release(ref attrs);
        }

        var encoder = new MediaFoundationH264Encoder(activate, transform, async, hardware, name, width, height, log);
        try
        {
            encoder.Configure(kbps);
            return encoder;
        }
        catch
        {
            encoder.Dispose();
            throw;
        }
    }

    public byte[] Encode(ReadOnlySpan<byte> nv12, bool forceKey, long timestampMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (nv12.Length < _width * _height * 3 / 2) throw new ArgumentException("NV12 buffer too small", nameof(nv12));
        if (forceKey && _codecApi is not null) SetCodecValue(_codecApi, CODECAPI_AVEncVideoForceKeyFrame, VT_UI4, 1);

        void* sample = CreateInputSample(nv12, timestampMs);
        try
        {
            byte[]? au = _async ? EncodeAsync(sample) : EncodeSync(sample);
            if (au is null || au.Length == 0) throw new InvalidOperationException("the encoder produced no output for a frame");
            return WithSequenceHeader(au);
        }
        finally
        {
            Release(ref sample);
        }
    }

    public bool TrySetBitrate(int kbps)
    {
        if (_codecApi is null) return false;
        return SetCodecValue(_codecApi, CODECAPI_AVEncCommonMeanBitRate, VT_UI4, (ulong)kbps * 1000) >= 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_transform is not null)
        {
            ProcessMessage(_transform, MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
            ProcessMessage(_transform, MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
        }
        // An async MFT's event queue ends with IMFShutdown; the pump sees MF_E_SHUTDOWN and exits.
        if (_shutdown is not null) Shutdown(_shutdown);
        if (_pump is not null && !_pump.Join(TimeSpan.FromSeconds(2))) _log("H.264 encoder event thread did not stop.");
        Release(ref _events);
        Release(ref _shutdown);
        Release(ref _codecApi);
        Release(ref _transform);
        if (_activate is not null) ShutdownObject(_activate);
        Release(ref _activate);
        _needInput.Dispose();
        _haveOutput.Dispose();
    }

    private void Configure(int kbps)
    {
        void* codecApi = null;
        if (QueryInterface(_transform, IID_ICodecAPI, &codecApi) >= 0) _codecApi = codecApi;
        if (_codecApi is not null)
        {
            // Not every encoder supports every setting; the ones that matter most come first and failures are ignored.
            SetCodecValue(_codecApi, CODECAPI_AVLowLatencyMode, VT_BOOL, 1);
            SetCodecValue(_codecApi, CODECAPI_AVEncCommonRateControlMode, VT_UI4, eAVEncCommonRateControlMode_CBR);
            SetCodecValue(_codecApi, CODECAPI_AVEncCommonMeanBitRate, VT_UI4, (ulong)kbps * 1000);
            SetCodecValue(_codecApi, CODECAPI_AVEncMPVDefaultBPictureCount, VT_UI4, 0);
            // A long GOP: IDRs come on request (a burst starts, a keyframe request), not on a timer.
            SetCodecValue(_codecApi, CODECAPI_AVEncMPVGOPSize, VT_UI4, 3600);
        }

        // An encoder takes its output type first, then the input type.
        void* output = null;
        Check(MFCreateMediaType(&output), "MFCreateMediaType");
        try
        {
            SetGuid(output, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            SetGuid(output, MF_MT_SUBTYPE, MFVideoFormat_H264);
            SetUInt32(output, MF_MT_AVG_BITRATE, (uint)kbps * 1000);
            SetVideoShape(output);
            SetUInt32(output, MF_MT_MPEG2_PROFILE, eAVEncH264VProfile_Base);
            Check(SetOutputType(_transform, 0, output, 0), "IMFTransform.SetOutputType");
        }
        finally
        {
            Release(ref output);
        }

        SetNv12Input();

        MFT_OUTPUT_STREAM_INFO info;
        Check(GetOutputStreamInfo(_transform, 0, &info), "IMFTransform.GetOutputStreamInfo");
        _providesSamples = (info.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
        _outputSize = Math.Max(info.cbSize, (uint)(_width * _height * 3 / 2));
        ReadSequenceHeader();

        if (_async)
        {
            void* events = null;
            Check(QueryInterface(_transform, IID_IMFMediaEventGenerator, &events), "QueryInterface(IMFMediaEventGenerator)");
            _events = events;
            void* shutdown = null;
            if (QueryInterface(_transform, IID_IMFShutdown, &shutdown) >= 0) _shutdown = shutdown;
            _pump = new Thread(PumpEvents) { IsBackground = true, Name = "H.264 encoder events" };
            _pump.Start();
        }

        Check(ProcessMessage(_transform, MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0), "ProcessMessage(BEGIN_STREAMING)");
        Check(ProcessMessage(_transform, MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0), "ProcessMessage(START_OF_STREAM)");
    }

    private void SetVideoShape(void* type)
    {
        SetUInt64(type, MF_MT_FRAME_SIZE, ((ulong)(uint)_width << 32) | (uint)_height);
        SetUInt64(type, MF_MT_FRAME_RATE, (30UL << 32) | 1);
        SetUInt64(type, MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1);
        SetUInt32(type, MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    }

    private void SetNv12Input()
    {
        void* input = null;
        Check(MFCreateMediaType(&input), "MFCreateMediaType");
        int hr;
        try
        {
            SetGuid(input, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            SetGuid(input, MF_MT_SUBTYPE, MFVideoFormat_NV12);
            SetVideoShape(input);
            hr = SetInputType(_transform, 0, input, 0);
        }
        finally
        {
            Release(ref input);
        }
        if (hr >= 0) return;

        // Some encoders only take one of the input types they offer: find their NV12 one and give it our size.
        for (uint i = 0; ; i++)
        {
            void* offered = null;
            if (GetInputAvailableType(_transform, 0, i, &offered) < 0) break;
            try
            {
                if (GetGuid(offered, MF_MT_SUBTYPE, out Guid subtype) < 0 || subtype != MFVideoFormat_NV12) continue;
                SetVideoShape(offered);
                hr = SetInputType(_transform, 0, offered, 0);
                if (hr >= 0) return;
            }
            finally
            {
                Release(ref offered);
            }
        }
        Check(hr, "IMFTransform.SetInputType(NV12)");
    }

    private void ReadSequenceHeader()
    {
        void* current = null;
        if (GetOutputCurrentType(_transform, 0, &current) < 0 || current is null) return;
        try
        {
            if (GetBlobSize(current, MF_MT_MPEG_SEQUENCE_HEADER, out uint size) < 0 || size == 0 || size > 4096) return;
            var blob = new byte[size];
            uint written;
            fixed (byte* p = blob)
            {
                if (GetBlob(current, MF_MT_MPEG_SEQUENCE_HEADER, p, size, &written) < 0) return;
            }
            _sequenceHeader = blob.AsSpan(0, (int)Math.Min(written, size)).ToArray();
        }
        finally
        {
            Release(ref current);
        }
    }

    /// <summary>Puts the stream's SPS and PPS in front of an IDR that came without them (some encoders send them only in the media type).</summary>
    private byte[] WithSequenceHeader(byte[] au)
    {
        if (_sequenceHeader is null || !H264Bitstream.IsIdr(au)) return au;
        foreach (H264Bitstream.Nal nal in H264Bitstream.Split(au))
            if (nal.Type == H264Bitstream.NalSps) return au;
        if (H264Bitstream.Split(_sequenceHeader).Count == 0) return au;
        var result = new byte[_sequenceHeader.Length + au.Length];
        _sequenceHeader.CopyTo(result, 0);
        au.CopyTo(result, _sequenceHeader.Length);
        return result;
    }

    private void* CreateInputSample(ReadOnlySpan<byte> nv12, long timestampMs)
    {
        int length = _width * _height * 3 / 2;
        void* buffer = null;
        void* sample = null;
        try
        {
            Check(MFCreateMemoryBuffer((uint)length, &buffer), "MFCreateMemoryBuffer");
            byte* data;
            Check(LockBuffer(buffer, &data, null, null), "IMFMediaBuffer.Lock");
            nv12[..length].CopyTo(new Span<byte>(data, length));
            UnlockBuffer(buffer);
            Check(SetCurrentLength(buffer, (uint)length), "IMFMediaBuffer.SetCurrentLength");
            Check(MFCreateSample(&sample), "MFCreateSample");
            Check(AddBuffer(sample, buffer), "IMFSample.AddBuffer");
            SetSampleTime(sample, timestampMs * 10_000);
            SetSampleDuration(sample, FrameDuration100ns);
            void* result = sample;
            sample = null;
            return result;
        }
        finally
        {
            Release(ref buffer);
            Release(ref sample);
        }
    }

    private byte[]? EncodeSync(void* sample)
    {
        int hr = ProcessInput(_transform, 0, sample, 0);
        if (hr == MF_E_NOTACCEPTING)
        {
            // Output from an earlier frame is still waiting: collect it (it belongs to the stream) and try again.
            byte[]? earlier = CollectSync();
            hr = ProcessInput(_transform, 0, sample, 0);
            Check(hr, "IMFTransform.ProcessInput");
            byte[]? now = CollectSync();
            return Concat(earlier, now);
        }
        Check(hr, "IMFTransform.ProcessInput");
        byte[]? au = CollectSync();
        if (au is not null) return au;

        // The encoder holds frames back (low latency mode not honoured): drain so this frame comes out now.
        if (!_drainLogged)
        {
            _drainLogged = true;
            _log($"H.264 encoder {Description} holds frames back; draining after each frame.");
        }
        Check(ProcessMessage(_transform, MFT_MESSAGE_COMMAND_DRAIN, 0), "ProcessMessage(DRAIN)");
        return CollectSync();
    }

    /// <summary>Reads every access unit the MFT has ready (normally one); null when it needs more input first.</summary>
    private byte[]? CollectSync()
    {
        byte[]? result = null;
        for (int i = 0; i < 8; i++)
        {
            byte[]? au = ProcessOutputOnce(out bool needMoreInput);
            if (needMoreInput) break;
            result = Concat(result, au);
        }
        return result;
    }

    private byte[]? EncodeAsync(void* sample)
    {
        WaitFor(_needInput, "input request");
        Check(ProcessInput(_transform, 0, sample, 0), "IMFTransform.ProcessInput");
        WaitFor(_haveOutput, "output");
        byte[]? au = ProcessOutputOnce(out bool needMoreInput);
        if (needMoreInput) throw new InvalidOperationException("the encoder signalled output but had none");
        return au;
    }

    private void WaitFor(SemaphoreSlim signal, string what)
    {
        if (!signal.Wait(AsyncTimeout)) throw new TimeoutException($"the encoder sent no {what}");
        if (_asyncError is { } error) throw new InvalidOperationException(error);
    }

    /// <summary>One ProcessOutput call. Handles a format change by taking the encoder's new output type.</summary>
    private byte[]? ProcessOutputOnce(out bool needMoreInput)
    {
        needMoreInput = false;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            MFT_OUTPUT_DATA_BUFFER buffer = default;
            void* own = null;
            if (!_providesSamples) own = CreateOutputSample();
            buffer.pSample = own;
            uint status = 0;
            int hr = ProcessOutput(_transform, 0, 1, &buffer, &status);
            void* events = buffer.pEvents;
            Release(ref events);
            void* produced = buffer.pSample;
            try
            {
                if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT)
                {
                    needMoreInput = true;
                    return null;
                }
                if (hr == MF_E_TRANSFORM_STREAM_CHANGE)
                {
                    TakeNewOutputType();
                    continue;
                }
                Check(hr, "IMFTransform.ProcessOutput");
                if (produced is null) throw new InvalidOperationException("the encoder returned no sample");
                return ReadSample(produced);
            }
            finally
            {
                // Our own sample comes back in pSample; an MFT-provided one is ours to release too. Release it once.
                if (produced is not null && produced != own) Release(ref produced);
                Release(ref own);
            }
        }
        throw new InvalidOperationException("the encoder kept changing its output format");
    }

    private void TakeNewOutputType()
    {
        void* type = null;
        Check(GetOutputAvailableType(_transform, 0, 0, &type), "IMFTransform.GetOutputAvailableType");
        try
        {
            Check(SetOutputType(_transform, 0, type, 0), "IMFTransform.SetOutputType");
        }
        finally
        {
            Release(ref type);
        }
        MFT_OUTPUT_STREAM_INFO info;
        if (GetOutputStreamInfo(_transform, 0, &info) >= 0)
        {
            _providesSamples = (info.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
            _outputSize = Math.Max(info.cbSize, (uint)(_width * _height * 3 / 2));
        }
        ReadSequenceHeader();
    }

    private void* CreateOutputSample()
    {
        void* buffer = null;
        void* sample = null;
        try
        {
            Check(MFCreateMemoryBuffer(_outputSize, &buffer), "MFCreateMemoryBuffer");
            Check(MFCreateSample(&sample), "MFCreateSample");
            Check(AddBuffer(sample, buffer), "IMFSample.AddBuffer");
            void* result = sample;
            sample = null;
            return result;
        }
        finally
        {
            Release(ref buffer);
            Release(ref sample);
        }
    }

    private static byte[] ReadSample(void* sample)
    {
        void* buffer = null;
        Check(ConvertToContiguousBuffer(sample, &buffer), "IMFSample.ConvertToContiguousBuffer");
        try
        {
            byte* data;
            uint length;
            Check(LockBuffer(buffer, &data, null, &length), "IMFMediaBuffer.Lock");
            try
            {
                return new ReadOnlySpan<byte>(data, (int)length).ToArray();
            }
            finally
            {
                UnlockBuffer(buffer);
            }
        }
        finally
        {
            Release(ref buffer);
        }
    }

    private void PumpEvents()
    {
        int com = CoInitializeEx(null, COINIT_MULTITHREADED);
        try
        {
            while (!_disposed)
            {
                void* ev = null;
                int hr = GetEvent(_events, 0, &ev);
                if (hr < 0)
                {
                    if (hr != MF_E_SHUTDOWN && !_disposed) Fail($"event queue failed (0x{hr:X8})");
                    return;
                }
                try
                {
                    GetEventType(ev, out uint type);
                    if (type == METransformNeedInput) _needInput.Release();
                    else if (type == METransformHaveOutput) _haveOutput.Release();
                    else if (type == MEError)
                    {
                        GetEventStatus(ev, out int status);
                        Fail($"encoder error (0x{status:X8})");
                        return;
                    }
                }
                finally
                {
                    Release(ref ev);
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // Disposed while an event arrived.
        }
        finally
        {
            if (com >= 0) CoUninitialize();
        }
    }

    private void Fail(string error)
    {
        _asyncError = error;
        try
        {
            _needInput.Release();
            _haveOutput.Release();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static byte[]? Concat(byte[]? a, byte[]? b)
    {
        if (a is null || a.Length == 0) return b;
        if (b is null || b.Length == 0) return a;
        var result = new byte[a.Length + b.Length];
        a.CopyTo(result, 0);
        b.CopyTo(result, a.Length);
        return result;
    }
}
