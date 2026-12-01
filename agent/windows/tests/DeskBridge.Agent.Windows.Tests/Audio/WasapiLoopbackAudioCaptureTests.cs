using System.Runtime.InteropServices;
using DeskBridge.Agent.Core.Audio;
using DeskBridge.Agent.Windows.Audio;
using Xunit;

namespace DeskBridge.Agent.Windows.Tests.Audio;

public sealed class WasapiLoopbackAudioCaptureTests
{
    [Fact]
    public void Dispose_without_start_touches_no_audio_api()
    {
        var capture = new WasapiLoopbackAudioCapture();
        capture.Stop();
        capture.Dispose();
        capture.Dispose();
    }

    /// <summary>
    /// CI runners usually have no output device, so a COM "not found" error is an accepted outcome; on a PC with
    /// speakers the capture must start, deliver 48 kHz audio (if anything plays) and stop without a stopped callback.
    /// </summary>
    [Fact]
    public void Starts_and_stops_on_the_default_output_or_reports_that_there_is_none()
    {
        using var capture = new WasapiLoopbackAudioCapture();
        var rates = new List<int>();
        bool stoppedCalled = false;
        string description;
        try
        {
            description = capture.Start(
                (_, format) =>
                {
                    lock (rates) rates.Add(format.SampleRate);
                },
                _ => stoppedCalled = true);
        }
        catch (COMException)
        {
            return;
        }

        Assert.False(string.IsNullOrWhiteSpace(description));
        Thread.Sleep(200);
        capture.Stop();
        Assert.False(stoppedCalled);
        lock (rates) Assert.All(rates, r => Assert.Equal(AudioPacketCodec.SampleRate, r));

        // Restartable after a stop.
        capture.Start((_, _) => { }, _ => { });
        capture.Stop();
    }

    [Fact]
    public void Start_after_dispose_throws()
    {
        var capture = new WasapiLoopbackAudioCapture();
        capture.Dispose();
        Assert.Throws<ObjectDisposedException>(() => capture.Start((_, _) => { }, _ => { }));
    }
}
