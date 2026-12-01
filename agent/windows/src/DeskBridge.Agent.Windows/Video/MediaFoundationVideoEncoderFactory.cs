using DeskBridge.Agent.Core.Video;
using static DeskBridge.Agent.Windows.Video.MediaFoundationNative;

namespace DeskBridge.Agent.Windows.Video;

/// <summary>
/// Finds Media Foundation H.264 encoders (T13): hardware ones first (asynchronous MFTs from the GPU vendor), then
/// Microsoft's software encoder, as <see cref="VideoEncoderPreference"/> allows. Starts Media Foundation for the
/// agent's run and shuts it down on dispose, after every encoder it made is gone.
/// </summary>
public sealed unsafe class MediaFoundationVideoEncoderFactory : IVideoEncoderFactory, IDisposable
{
    private readonly VideoEncoderPreference _preference;
    private readonly Action<string> _log;
    private bool _hardwareDemoted;
    private bool _started;

    private MediaFoundationVideoEncoderFactory(VideoEncoderPreference preference, Action<string> log)
    {
        _preference = preference;
        _log = log;
    }

    public bool IsAvailable { get; private set; }

    /// <summary>Names of the encoders found at startup, for the log.</summary>
    public IReadOnlyList<string> Found { get; private set; } = [];

    /// <summary>
    /// Starts Media Foundation and looks for an encoder. Never throws: without Media Foundation (Windows N editions,
    /// some servers) or an encoder, the factory is returned with <see cref="IsAvailable"/> false.
    /// </summary>
    public static MediaFoundationVideoEncoderFactory Create(VideoEncoderPreference preference, Action<string> log)
    {
        var factory = new MediaFoundationVideoEncoderFactory(preference, log);
        try
        {
            EnsureCom();
            int hr = MFStartup(MF_VERSION, MFSTARTUP_LITE);
            if (hr < 0)
            {
                log($"H.264: Media Foundation is not available (0x{hr:X8}); streaming JPEG tiles.");
                return factory;
            }
            factory._started = true;
            var found = new List<string>();
            foreach (var (hardware, name) in factory.Discover())
                found.Add($"{name} ({(hardware ? "hardware" : "software")})");
            factory.Found = found;
            factory.IsAvailable = found.Count > 0;
            log(found.Count > 0
                ? $"H.264 encoders: {string.Join(", ", found)}."
                : "H.264: no encoder found; streaming JPEG tiles.");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or System.Runtime.InteropServices.COMException)
        {
            log($"H.264: Media Foundation is not available ({ex.GetType().Name}); streaming JPEG tiles.");
        }
        return factory;
    }

    public IVideoEncoder Create(int width, int height, int kbps)
    {
        if (!IsAvailable) throw new InvalidOperationException("no H.264 encoder");
        EnsureCom();
        var errors = new List<string>();
        foreach (bool hardware in Order())
        {
            void** activates = null;
            uint count = 0;
            try
            {
                if (Enumerate(hardware, &activates, &count) < 0) continue;
                for (uint i = 0; i < count; i++)
                {
                    void* activate = activates[i];
                    activates[i] = null;
                    string name = NameOf(activate);
                    try
                    {
                        // Create takes over the activation object, also when it throws.
                        return MediaFoundationH264Encoder.Create(activate, hardware, name, width, height, kbps, _log);
                    }
                    catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
                    {
                        errors.Add($"{name}: {ex.Message}");
                    }
                }
            }
            finally
            {
                ReleaseAll(activates, count);
            }
        }
        throw new InvalidOperationException(errors.Count == 0 ? "no H.264 encoder could be created" : string.Join("; ", errors));
    }

    public bool Demote(string kind)
    {
        if (kind != "hw" || _hardwareDemoted || _preference != VideoEncoderPreference.Auto) return false;
        _hardwareDemoted = true;
        bool softwareThere = false;
        foreach (var (hardware, _) in Discover())
            softwareThere |= !hardware;
        if (softwareThere) _log("H.264: the hardware encoder failed; using the software encoder from now on.");
        return softwareThere;
    }

    public void Dispose()
    {
        if (!_started) return;
        _started = false;
        IsAvailable = false;
        MFShutdown();
    }

    private List<bool> Order()
    {
        var order = new List<bool>(2);
        if (_preference != VideoEncoderPreference.Software && !_hardwareDemoted) order.Add(true);
        if (_preference != VideoEncoderPreference.Hardware) order.Add(false);
        return order;
    }

    private List<(bool Hardware, string Name)> Discover()
    {
        var result = new List<(bool, string)>();
        foreach (bool hardware in Order())
        {
            void** activates = null;
            uint count = 0;
            if (Enumerate(hardware, &activates, &count) < 0) continue;
            for (uint i = 0; i < count; i++) result.Add((hardware, NameOf(activates[i])));
            ReleaseAll(activates, count);
        }
        return result;
    }

    private static int Enumerate(bool hardware, void*** activates, uint* count)
    {
        var input = new MFT_REGISTER_TYPE_INFO { guidMajorType = MFMediaType_Video, guidSubtype = MFVideoFormat_NV12 };
        var output = new MFT_REGISTER_TYPE_INFO { guidMajorType = MFMediaType_Video, guidSubtype = MFVideoFormat_H264 };
        uint flags = hardware
            ? MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER
            : MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER;
        return MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, flags, &input, &output, activates, count);
    }

    private static string NameOf(void* activate) =>
        GetAllocatedString(activate, MFT_FRIENDLY_NAME_Attribute, out string? name) >= 0 && !string.IsNullOrWhiteSpace(name)
            ? name
            : "H.264 encoder";

    private static void ReleaseAll(void** activates, uint count)
    {
        if (activates is null) return;
        for (uint i = 0; i < count; i++)
        {
            void* a = activates[i];
            Release(ref a);
        }
        CoTaskMemFree(activates);
    }
}
