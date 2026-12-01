using System.Runtime.InteropServices;

namespace DeskBridge.Agent.Windows.Video;

/// <summary>
/// The Media Foundation calls the H.264 encoder uses (T13), written by hand so the agent needs no extra package. GUIDs,
/// constants and vtable slots are copied from the Windows SDK headers (<c>mfapi.h</c>, <c>mfidl.h</c>, <c>mfobjects.h</c>,
/// <c>mftransform.h</c>, <c>codecapi.h</c>, <c>strmif.h</c>); a slot is the method's position in the interface counting
/// the inherited ones (IUnknown 0..2, IMFAttributes 3..32). On x64 every calling convention is the same.
/// </summary>
internal static unsafe partial class MediaFoundationNative
{
    public const uint MF_VERSION = 0x00020070;
    public const uint MFSTARTUP_LITE = 1;

    public const uint MFT_ENUM_FLAG_SYNCMFT = 0x1;
    public const uint MFT_ENUM_FLAG_ASYNCMFT = 0x2;
    public const uint MFT_ENUM_FLAG_HARDWARE = 0x4;
    public const uint MFT_ENUM_FLAG_LOCALMFT = 0x10;
    public const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x40;

    public const uint MFT_OUTPUT_STREAM_PROVIDES_SAMPLES = 0x100;
    public const uint MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES = 0x200;

    // MFT_MESSAGE_TYPE
    public const int MFT_MESSAGE_COMMAND_DRAIN = 1;
    public const int MFT_MESSAGE_NOTIFY_BEGIN_STREAMING = 0x10000000;
    public const int MFT_MESSAGE_NOTIFY_END_STREAMING = 0x10000001;
    public const int MFT_MESSAGE_NOTIFY_END_OF_STREAM = 0x10000002;
    public const int MFT_MESSAGE_NOTIFY_START_OF_STREAM = 0x10000003;

    // HRESULTs
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
    public const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);
    public const int MF_E_TRANSFORM_STREAM_CHANGE = unchecked((int)0xC00D6D61);
    public const int MF_E_NOTACCEPTING = unchecked((int)0xC00D36B5);
    public const int MF_E_NO_EVENTS_AVAILABLE = unchecked((int)0xC00D3E80);
    public const int MF_E_SHUTDOWN = unchecked((int)0xC00D3E85);

    // MediaEventType
    public const uint MEError = 1;
    public const uint METransformNeedInput = 601;
    public const uint METransformHaveOutput = 602;
    public const uint METransformDrainComplete = 603;

    public const uint MF_EVENT_FLAG_NO_WAIT = 1;

    public const uint MFVideoInterlace_Progressive = 2;
    public const uint eAVEncH264VProfile_Base = 66;
    public const uint eAVEncCommonRateControlMode_CBR = 0;

    public const ushort VT_BOOL = 11;
    public const ushort VT_UI4 = 19;

    public const uint COINIT_MULTITHREADED = 0;

    public static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    public static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    public static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00AA00389B71");
    public static readonly Guid MFVideoFormat_NV12 = new("3231564E-0000-0010-8000-00AA00389B71");

    public static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid MF_MT_MPEG_SEQUENCE_HEADER = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");

    public static readonly Guid MF_TRANSFORM_ASYNC = new("f81a699a-649a-497d-8c73-29f8fed6ad7a");
    public static readonly Guid MF_TRANSFORM_ASYNC_UNLOCK = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    public static readonly Guid MF_LOW_LATENCY = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid MFT_FRIENDLY_NAME_Attribute = new("314ffbae-5b41-4c95-9c19-4e7d586face3");
    public static readonly Guid MFSampleExtension_CleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");

    public static readonly Guid CODECAPI_AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid CODECAPI_AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid CODECAPI_AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid CODECAPI_AVEncVideoForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");

    public static readonly Guid IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    public static readonly Guid IID_IMFMediaEventGenerator = new("2CD0BD52-BCD5-4B89-B62C-EADC0C031E7D");
    public static readonly Guid IID_IMFShutdown = new("97ec2ea4-0e42-4937-97ac-9d6d328824e1");
    public static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

    [StructLayout(LayoutKind.Sequential)]
    public struct MFT_REGISTER_TYPE_INFO
    {
        public Guid guidMajorType;
        public Guid guidSubtype;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MFT_OUTPUT_STREAM_INFO
    {
        public uint dwFlags;
        public uint cbSize;
        public uint cbAlignment;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MFT_OUTPUT_DATA_BUFFER
    {
        public uint dwStreamID;
        public void* pSample;
        public uint dwStatus;
        public void* pEvents;
    }

    [LibraryImport("mfplat.dll")]
    public static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll")]
    public static partial int MFShutdown();

    [LibraryImport("mfplat.dll")]
    public static partial int MFTEnumEx(Guid category, uint flags, MFT_REGISTER_TYPE_INFO* inputType, MFT_REGISTER_TYPE_INFO* outputType,
        void*** activates, uint* count);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateMediaType(void** mediaType);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateSample(void** sample);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateMemoryBuffer(uint maxLength, void** buffer);

    [LibraryImport("ole32.dll")]
    public static partial int CoInitializeEx(void* reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    public static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    public static partial void CoTaskMemFree(void* p);

    [ThreadStatic] private static bool t_comReady;

    /// <summary>Joins this thread to the multithreaded apartment once (enumerating and creating MFTs needs COM).</summary>
    public static void EnsureCom()
    {
        if (t_comReady) return;
        int hr = CoInitializeEx(null, COINIT_MULTITHREADED);
        // RPC_E_CHANGED_MODE: the thread is already in an apartment, which is fine for MF's free-threaded objects.
        if (hr < 0 && hr != RPC_E_CHANGED_MODE) Check(hr, "CoInitializeEx");
        t_comReady = true;
    }

    public static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"{what} failed (0x{hr:X8})", hr);
    }

    private static void* Slot(void* obj, int index) => (*(void***)obj)[index];

    // IUnknown
    public static int QueryInterface(void* obj, in Guid iid, void** result)
    {
        fixed (Guid* p = &iid) return ((delegate* unmanaged<void*, Guid*, void**, int>)Slot(obj, 0))(obj, p, result);
    }

    public static void Release(ref void* obj)
    {
        void* p = obj;
        obj = null;
        if (p is not null) ((delegate* unmanaged<void*, uint>)Slot(p, 2))(p);
    }

    // IMFAttributes (also IMFMediaType, IMFSample, IMFActivate, IMFMediaEvent)
    public static int GetUInt32(void* attrs, in Guid key, out uint value)
    {
        uint v = 0;
        int hr;
        fixed (Guid* k = &key) hr = ((delegate* unmanaged<void*, Guid*, uint*, int>)Slot(attrs, 7))(attrs, k, &v);
        value = v;
        return hr;
    }

    public static int GetAllocatedString(void* attrs, in Guid key, out string? value)
    {
        char* s = null;
        uint length = 0;
        int hr;
        fixed (Guid* k = &key) hr = ((delegate* unmanaged<void*, Guid*, char**, uint*, int>)Slot(attrs, 13))(attrs, k, &s, &length);
        value = hr >= 0 && s is not null ? new string(s, 0, (int)length) : null;
        if (s is not null) CoTaskMemFree(s);
        return hr;
    }

    public static int GetBlobSize(void* attrs, in Guid key, out uint size)
    {
        uint v = 0;
        int hr;
        fixed (Guid* k = &key) hr = ((delegate* unmanaged<void*, Guid*, uint*, int>)Slot(attrs, 14))(attrs, k, &v);
        size = v;
        return hr;
    }

    public static int GetBlob(void* attrs, in Guid key, byte* buffer, uint bufferSize, uint* written)
    {
        fixed (Guid* k = &key) return ((delegate* unmanaged<void*, Guid*, byte*, uint, uint*, int>)Slot(attrs, 15))(attrs, k, buffer, bufferSize, written);
    }

    public static int SetUInt32(void* attrs, in Guid key, uint value)
    {
        fixed (Guid* k = &key) return ((delegate* unmanaged<void*, Guid*, uint, int>)Slot(attrs, 21))(attrs, k, value);
    }

    public static int SetUInt64(void* attrs, in Guid key, ulong value)
    {
        fixed (Guid* k = &key) return ((delegate* unmanaged<void*, Guid*, ulong, int>)Slot(attrs, 22))(attrs, k, value);
    }

    public static int SetGuid(void* attrs, in Guid key, in Guid value)
    {
        fixed (Guid* k = &key)
        fixed (Guid* v = &value)
            return ((delegate* unmanaged<void*, Guid*, Guid*, int>)Slot(attrs, 24))(attrs, k, v);
    }

    public static int GetGuid(void* attrs, in Guid key, out Guid value)
    {
        Guid v;
        int hr;
        fixed (Guid* k = &key) hr = ((delegate* unmanaged<void*, Guid*, Guid*, int>)Slot(attrs, 10))(attrs, k, &v);
        value = v;
        return hr;
    }

    // IMFActivate
    public static int ActivateObject(void* activate, in Guid iid, void** result)
    {
        fixed (Guid* p = &iid) return ((delegate* unmanaged<void*, Guid*, void**, int>)Slot(activate, 33))(activate, p, result);
    }

    public static int ShutdownObject(void* activate) => ((delegate* unmanaged<void*, int>)Slot(activate, 34))(activate);

    // IMFTransform
    public static int GetOutputStreamInfo(void* mft, uint stream, MFT_OUTPUT_STREAM_INFO* info) =>
        ((delegate* unmanaged<void*, uint, MFT_OUTPUT_STREAM_INFO*, int>)Slot(mft, 7))(mft, stream, info);

    public static int GetAttributes(void* mft, void** attrs) => ((delegate* unmanaged<void*, void**, int>)Slot(mft, 8))(mft, attrs);

    public static int GetInputAvailableType(void* mft, uint stream, uint index, void** type) =>
        ((delegate* unmanaged<void*, uint, uint, void**, int>)Slot(mft, 13))(mft, stream, index, type);

    public static int GetOutputAvailableType(void* mft, uint stream, uint index, void** type) =>
        ((delegate* unmanaged<void*, uint, uint, void**, int>)Slot(mft, 14))(mft, stream, index, type);

    public static int SetInputType(void* mft, uint stream, void* type, uint flags) =>
        ((delegate* unmanaged<void*, uint, void*, uint, int>)Slot(mft, 15))(mft, stream, type, flags);

    public static int SetOutputType(void* mft, uint stream, void* type, uint flags) =>
        ((delegate* unmanaged<void*, uint, void*, uint, int>)Slot(mft, 16))(mft, stream, type, flags);

    public static int GetOutputCurrentType(void* mft, uint stream, void** type) =>
        ((delegate* unmanaged<void*, uint, void**, int>)Slot(mft, 18))(mft, stream, type);

    public static int ProcessMessage(void* mft, int message, nuint param) =>
        ((delegate* unmanaged<void*, int, nuint, int>)Slot(mft, 23))(mft, message, param);

    public static int ProcessInput(void* mft, uint stream, void* sample, uint flags) =>
        ((delegate* unmanaged<void*, uint, void*, uint, int>)Slot(mft, 24))(mft, stream, sample, flags);

    public static int ProcessOutput(void* mft, uint flags, uint count, MFT_OUTPUT_DATA_BUFFER* buffers, uint* status) =>
        ((delegate* unmanaged<void*, uint, uint, MFT_OUTPUT_DATA_BUFFER*, uint*, int>)Slot(mft, 25))(mft, flags, count, buffers, status);

    // IMFSample
    public static int SetSampleTime(void* sample, long time) => ((delegate* unmanaged<void*, long, int>)Slot(sample, 36))(sample, time);

    public static int SetSampleDuration(void* sample, long duration) => ((delegate* unmanaged<void*, long, int>)Slot(sample, 38))(sample, duration);

    public static int ConvertToContiguousBuffer(void* sample, void** buffer) => ((delegate* unmanaged<void*, void**, int>)Slot(sample, 41))(sample, buffer);

    public static int AddBuffer(void* sample, void* buffer) => ((delegate* unmanaged<void*, void*, int>)Slot(sample, 42))(sample, buffer);

    // IMFMediaBuffer
    public static int LockBuffer(void* buffer, byte** data, uint* maxLength, uint* currentLength) =>
        ((delegate* unmanaged<void*, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, data, maxLength, currentLength);

    public static int UnlockBuffer(void* buffer) => ((delegate* unmanaged<void*, int>)Slot(buffer, 4))(buffer);

    public static int SetCurrentLength(void* buffer, uint length) => ((delegate* unmanaged<void*, uint, int>)Slot(buffer, 6))(buffer, length);

    // IMFMediaEventGenerator
    public static int GetEvent(void* generator, uint flags, void** ev) => ((delegate* unmanaged<void*, uint, void**, int>)Slot(generator, 3))(generator, flags, ev);

    // IMFMediaEvent
    public static int GetEventType(void* ev, out uint type)
    {
        uint t = 0;
        int hr = ((delegate* unmanaged<void*, uint*, int>)Slot(ev, 33))(ev, &t);
        type = t;
        return hr;
    }

    public static int GetEventStatus(void* ev, out int status)
    {
        int s = 0;
        int hr = ((delegate* unmanaged<void*, int*, int>)Slot(ev, 35))(ev, &s);
        status = s;
        return hr;
    }

    // IMFShutdown
    public static int Shutdown(void* shutdown) => ((delegate* unmanaged<void*, int>)Slot(shutdown, 3))(shutdown);

    // ICodecAPI: VARIANT is 24 bytes on x64, vt at offset 0 and the value at offset 8.
    public static int SetCodecValue(void* codecApi, in Guid api, ushort vt, ulong value)
    {
        byte* variant = stackalloc byte[24];
        new Span<byte>(variant, 24).Clear();
        *(ushort*)variant = vt;
        if (vt == VT_BOOL) *(short*)(variant + 8) = value != 0 ? (short)-1 : (short)0;
        else *(uint*)(variant + 8) = (uint)value;
        fixed (Guid* p = &api) return ((delegate* unmanaged<void*, Guid*, byte*, int>)Slot(codecApi, 9))(codecApi, p, variant);
    }
}
