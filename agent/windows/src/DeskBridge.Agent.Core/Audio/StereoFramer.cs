using System.Numerics;

namespace DeskBridge.Agent.Core.Audio;

/// <summary>Receives one 20 ms stereo frame: <see cref="StereoFramer.FrameFloats"/> interleaved L/R floats, valid only during the call.</summary>
public delegate void StereoFrameHandler(ReadOnlySpan<float> frame);

/// <summary>
/// Turns 48 kHz interleaved float audio with any channel count into 20 ms stereo frames (960 samples per channel)
/// for the Opus encoder, keeping the remainder across calls.
/// <para>
/// Channel mapping: mono is duplicated to both sides; stereo passes through; more channels are downmixed with the
/// usual Lo/Ro coefficients: front left/right at 1, centre at 0.707 to both sides, surround (back, side) and
/// front-of-centre channels at 0.707 to their side, back centre and top centre at 0.5 to both, LFE dropped. Channels
/// are identified by the WAVEFORMATEXTENSIBLE speaker mask (channels appear in mask bit order); with no mask the
/// Windows default layout for the channel count is assumed (3: 2.1, 4: quad, 5: 5.0, 6: 5.1, 7: 6.1, 8: 7.1), and for
/// other counts the first two channels are taken as left and right. There is no normalisation (stereo content on a
/// surround device is mostly in the front pair and must not get quieter); every output sample is clamped to -1..1 and
/// NaN becomes 0.
/// </para>
/// </summary>
/// <remarks>Not thread-safe; one capture thread pushes.</remarks>
public sealed class StereoFramer
{
    /// <summary>20 ms at 48 kHz.</summary>
    public const int SamplesPerChannel = AudioPacketCodec.SampleRate * AudioPacketCodec.FrameMs / 1000;

    public const int FrameFloats = SamplesPerChannel * 2;

    private const float Minus3dB = 0.70710678f;

    private readonly float[] _frame = new float[FrameFloats];
    private int _fill;
    private int _gainChannels;
    private uint _gainMask;
    private float[] _gainL = [];
    private float[] _gainR = [];

    /// <summary>Samples per channel waiting for the next frame.</summary>
    public int PendingSamples => _fill / 2;

    /// <summary>Drops the partial frame (after a gap, so old audio is not glued onto new).</summary>
    public void Reset() => _fill = 0;

    /// <summary>
    /// Appends samples and calls <paramref name="onFrame"/> for every completed frame. A trailing partial sample
    /// frame (fewer values than <see cref="AudioFormat.Channels"/>) is ignored.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The channel count is not positive.</exception>
    public void Push(ReadOnlySpan<float> interleaved, AudioFormat format, StereoFrameHandler onFrame)
    {
        int channels = format.Channels;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        if (channels > 2) EnsureGains(channels, format.ChannelMask);
        int frames = interleaved.Length / channels;
        float[] frame = _frame;
        for (int i = 0, p = 0; i < frames; i++, p += channels)
        {
            float l, r;
            if (channels == 1)
            {
                l = r = interleaved[p];
            }
            else if (channels == 2)
            {
                l = interleaved[p];
                r = interleaved[p + 1];
            }
            else
            {
                l = 0;
                r = 0;
                for (int c = 0; c < channels; c++)
                {
                    float s = interleaved[p + c];
                    l += s * _gainL[c];
                    r += s * _gainR[c];
                }
            }
            frame[_fill++] = Clamp(l);
            frame[_fill++] = Clamp(r);
            if (_fill == FrameFloats)
            {
                _fill = 0;
                onFrame(frame);
            }
        }
    }

    private static float Clamp(float v) => float.IsNaN(v) ? 0f : Math.Clamp(v, -1f, 1f);

    private void EnsureGains(int channels, uint mask)
    {
        if (channels == _gainChannels && mask == _gainMask) return;
        (_gainL, _gainR) = DownmixGains(channels, mask);
        _gainChannels = channels;
        _gainMask = mask;
    }

    /// <summary>Per input channel left and right gains (see the class remarks).</summary>
    public static (float[] Left, float[] Right) DownmixGains(int channels, uint mask)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        var left = new float[channels];
        var right = new float[channels];
        if (channels == 1)
        {
            left[0] = right[0] = 1f;
            return (left, right);
        }
        if (mask == 0) mask = DefaultMask(channels);
        if (mask == 0 || BitOperations.PopCount(mask) < 2)
        {
            left[0] = 1f;
            right[1] = 1f;
            return (left, right);
        }

        int ch = 0;
        for (int bit = 0; bit < 32 && ch < channels; bit++)
        {
            uint speaker = 1u << bit;
            if ((mask & speaker) == 0) continue;
            (left[ch], right[ch]) = SpeakerGains(speaker);
            ch++;
        }
        // Channels beyond the mask's speakers stay silent.
        return (left, right);
    }

    /// <summary>KSAUDIO_SPEAKER_* default layouts by channel count; 0 when there is none.</summary>
    public static uint DefaultMask(int channels) => channels switch
    {
        2 => 0x3,     // FL FR
        3 => 0xB,     // 2.1: FL FR LFE
        4 => 0x33,    // quad: FL FR BL BR
        5 => 0x607,   // 5.0: FL FR FC SL SR
        6 => 0x3F,    // 5.1: FL FR FC LFE BL BR
        7 => 0x13F,   // 6.1: FL FR FC LFE BL BR BC
        8 => 0x63F,   // 7.1: FL FR FC LFE BL BR SL SR
        _ => 0,
    };

    private static (float L, float R) SpeakerGains(uint speaker) => speaker switch
    {
        0x1 => (1f, 0f),                  // front left
        0x2 => (0f, 1f),                  // front right
        0x4 => (Minus3dB, Minus3dB),      // front centre
        0x8 => (0f, 0f),                  // LFE
        0x10 => (Minus3dB, 0f),           // back left
        0x20 => (0f, Minus3dB),           // back right
        0x40 => (Minus3dB, 0f),           // front left of centre
        0x80 => (0f, Minus3dB),           // front right of centre
        0x100 => (0.5f, 0.5f),            // back centre
        0x200 => (Minus3dB, 0f),          // side left
        0x400 => (0f, Minus3dB),          // side right
        0x800 => (0.5f, 0.5f),            // top centre
        0x1000 => (Minus3dB, 0f),         // top front left
        0x2000 => (0.5f, 0.5f),           // top front centre
        0x4000 => (0f, Minus3dB),         // top front right
        0x8000 => (Minus3dB, 0f),         // top back left
        0x10000 => (0.5f, 0.5f),          // top back centre
        0x20000 => (0f, Minus3dB),        // top back right
        _ => (0f, 0f),
    };
}
