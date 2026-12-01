using System.Diagnostics;
using DeskBridge.Agent.Core.Cursor;
using DeskBridge.Agent.Core.Streaming;
using DeskBridge.Agent.Mac.Displays;
using DeskBridge.Agent.Mac.Native;

namespace DeskBridge.Agent.Mac.Capture;

/// <summary>
/// Captures one display with ScreenCaptureKit through the Swift shim. ScreenCaptureKit scales and crops, so a frame
/// arrives at the stream size; a new size, crop or pointer setting restarts the stream. ScreenCaptureKit only delivers
/// a frame when the screen changed, so "no change" is a frame that did not come in time. Dirty rectangles are not
/// used yet: the engine diffs tiles itself.
/// </summary>
/// <remarks>Used from the engine's capture thread only, apart from <see cref="DrawCursor"/>.</remarks>
public sealed unsafe class ScreenCaptureFrameSource : IFrameSource
{
    /// <summary>After a failed start, wait this long before trying again, so a missing permission doesn't spin.</summary>
    private const int RetryDelayMs = 1000;

    private readonly MacDisplay _display;
    private readonly int _fps;
    private readonly Action<string> _log;
    private nint _handle;
    private CaptureConfig _config;
    private bool _firstFrame;
    private byte[] _pixels = [];
    private string? _lastError;
    private long _retryAt;
    private volatile bool _drawCursor = true;

    public ScreenCaptureFrameSource(MacDisplay display, Action<string> log, int fps = 60)
    {
        _display = display;
        _fps = fps;
        _log = log;
    }

    public string Method => "sck";

    public (int Width, int Height) SourceSize => (_display.PixelWidth, _display.PixelHeight);

    /// <summary>The pointer is drawn by ScreenCaptureKit into frames; the agent doesn't send it separately on macOS yet.</summary>
    public CursorSnapshot Cursor => default;

    public bool DrawCursor
    {
        get => _drawCursor;
        set => _drawCursor = value;
    }

    public CaptureResult TryCapture(int targetWidth, int targetHeight, TimeSpan timeout, bool forceFrame, PixelRect? sourceRect = null)
    {
        CaptureConfig wanted = CaptureGeometry.For(_display, targetWidth, targetHeight, sourceRect, _drawCursor);
        if (_handle == 0 || wanted != _config)
        {
            Stop();
            if (!Start(wanted, timeout)) return Lost();
        }

        byte* pixels;
        int width, height, stride;
        int timeoutMs = (int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue);
        int status = ShimNative.db_capture_next(_handle, timeoutMs, forceFrame || _firstFrame ? 1 : 0, &pixels, &width, &height, &stride);
        switch (status)
        {
            case ShimNative.StatusFrame:
                break;
            case ShimNative.StatusNoChange:
                return new CaptureResult(CaptureStatus.NoChange, default, null, 0);
            default:
                _log("Screen capture stopped (display changed, or screen recording was turned off). Restarting.");
                Stop();
                return Lost();
        }

        long started = Stopwatch.GetTimestamp();
        int size = targetWidth * targetHeight * 4;
        if (_pixels.Length != size) _pixels = new byte[size];
        CaptureGeometry.CopyFrame(new ReadOnlySpan<byte>(pixels, stride * height), width, height, stride, _pixels, targetWidth, targetHeight);
        _firstFrame = false;
        var image = new FrameImage(_pixels, targetWidth, targetHeight, targetWidth * 4);
        return new CaptureResult(CaptureStatus.Frame, image, null, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private bool Start(CaptureConfig config, TimeSpan timeout)
    {
        long now = Environment.TickCount64;
        if (now < _retryAt)
        {
            Thread.Sleep((int)Math.Min(_retryAt - now, Math.Max(1, timeout.TotalMilliseconds)));
            return false;
        }

        byte* error = stackalloc byte[512];
        error[0] = 0;
        nint handle = ShimNative.db_capture_start(_display.Id, config.Width, config.Height,
            config.SrcX, config.SrcY, config.SrcW, config.SrcH, config.ShowCursor ? 1 : 0, _fps, error, 512);
        if (handle == 0)
        {
            string message = System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)error) ?? "unknown error";
            if (message != _lastError) _log($"Screen capture could not start on display {_display.Id}: {message}");
            _lastError = message;
            _retryAt = Environment.TickCount64 + RetryDelayMs;
            return false;
        }
        if (_lastError is not null) _log($"Screen capture started on display {_display.Id}.");
        _lastError = null;
        _handle = handle;
        _config = config;
        _firstFrame = true;
        return true;
    }

    private void Stop()
    {
        nint handle = _handle;
        _handle = 0;
        if (handle != 0) ShimNative.db_capture_stop(handle);
    }

    private static CaptureResult Lost() => new(CaptureStatus.Lost, default, null, 0);

    public void Dispose() => Stop();
}
