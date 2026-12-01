namespace DeskBridge.Agent.Core.Audio;

/// <summary>
/// Talk (A2): decoded 48 kHz mono speech waiting to be played. The receiving thread writes, the playback thread reads.
/// <para>
/// Playback waits ("buffering") until <see cref="TargetSamples"/> are queued, then plays through. Running dry is an
/// underrun: the rest of that read is silence and playback waits for the target again. When more than
/// <see cref="MaxSamples"/> are queued (the network delivered a burst after a stall), the oldest samples are dropped
/// down to the target so the delay does not grow.
/// </para>
/// </summary>
public sealed class TalkJitterBuffer
{
    private readonly object _gate = new();
    private readonly float[] _ring;
    private int _start;
    private int _count;
    private bool _buffering = true;

    /// <param name="targetSamples">Samples queued before playback starts, and what a trim leaves.</param>
    /// <param name="maxSamples">More than this queued drops the oldest samples down to the target.</param>
    public TalkJitterBuffer(int targetSamples, int maxSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetSamples);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSamples, targetSamples);
        TargetSamples = targetSamples;
        MaxSamples = maxSamples;
        // Room for the maximum plus one large write (a 120 ms packet) before the trim runs.
        _ring = new float[maxSamples + 6000];
    }

    public int TargetSamples { get; }

    public int MaxSamples { get; }

    /// <summary>Samples waiting to be played.</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _count;
        }
    }

    /// <summary>Times playback ran dry after it had started.</summary>
    public long Underruns { get; private set; }

    /// <summary>Samples dropped to keep the delay under the maximum.</summary>
    public long DroppedSamples { get; private set; }

    public void Write(ReadOnlySpan<float> samples)
    {
        lock (_gate)
        {
            if (samples.Length > _ring.Length)
            {
                DroppedSamples += samples.Length - _ring.Length;
                samples = samples[^_ring.Length..];
            }
            int overflow = _count + samples.Length - _ring.Length;
            if (overflow > 0) Skip(overflow);

            int end = (_start + _count) % _ring.Length;
            int first = Math.Min(samples.Length, _ring.Length - end);
            samples[..first].CopyTo(_ring.AsSpan(end));
            samples[first..].CopyTo(_ring);
            _count += samples.Length;

            if (_count > MaxSamples) Skip(_count - TargetSamples);
        }
    }

    /// <summary>Fills <paramref name="destination"/> completely: speech when there is some, silence otherwise.</summary>
    public void Read(Span<float> destination)
    {
        lock (_gate)
        {
            if (_buffering)
            {
                if (_count < TargetSamples)
                {
                    destination.Clear();
                    return;
                }
                _buffering = false;
            }

            int n = Math.Min(_count, destination.Length);
            int first = Math.Min(n, _ring.Length - _start);
            _ring.AsSpan(_start, first).CopyTo(destination);
            _ring.AsSpan(0, n - first).CopyTo(destination[first..]);
            _start = (_start + n) % _ring.Length;
            _count -= n;
            if (_count == 0) _start = 0;

            if (n < destination.Length)
            {
                destination[n..].Clear();
                Underruns++;
                _buffering = true;
            }
        }
    }

    /// <summary>Empties the buffer and waits for the target again (counters are kept).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _start = 0;
            _count = 0;
            _buffering = true;
        }
    }

    private void Skip(int samples)
    {
        _start = (_start + samples) % _ring.Length;
        _count -= samples;
        DroppedSamples += samples;
    }
}
