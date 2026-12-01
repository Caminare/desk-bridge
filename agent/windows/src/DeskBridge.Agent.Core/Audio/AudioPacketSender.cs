using System.Diagnostics;
using System.Threading.Channels;

namespace DeskBridge.Agent.Core.Audio;

/// <summary>
/// Gets audio packets onto the relay socket without ever holding up frames. The capture thread posts packets into
/// a queue of at most <see cref="Capacity"/> (100 ms of audio; the oldest is dropped when full) and never blocks.
/// One pump sends them in order through the relay client's send serialisation, but only with
/// <c>RelayClient.TrySendBinaryAsync</c>: a packet waits for the socket at most until it is
/// <see cref="MaxAge"/> old and is dropped after that, so a large frame in flight costs audio packets, never the
/// other way round, and stale audio never piles up. Audio is not part of the frame send window.
/// </summary>
public sealed class AudioPacketSender
{
    /// <summary>Five 20 ms packets.</summary>
    public const int Capacity = 5;

    public static readonly TimeSpan MaxAge = TimeSpan.FromMilliseconds(100);

    private readonly Func<ReadOnlyMemory<byte>, TimeSpan, CancellationToken, Task<bool>> _trySend;
    private readonly Func<long> _nowMs;
    private readonly Channel<(byte[] Packet, long PostedAt)> _queue;
    private long _sent;
    private long _dropped;

    /// <param name="trySend">Sends one binary message if the socket is free within the given wait; false otherwise.</param>
    /// <param name="nowMs">Tests: a millisecond clock.</param>
    public AudioPacketSender(Func<ReadOnlyMemory<byte>, TimeSpan, CancellationToken, Task<bool>> trySend, Func<long>? nowMs = null)
    {
        _trySend = trySend;
        if (nowMs is null)
        {
            var clock = Stopwatch.StartNew();
            _nowMs = () => clock.ElapsedMilliseconds;
        }
        else
        {
            _nowMs = nowMs;
        }
        _queue = Channel.CreateBounded<(byte[] Packet, long PostedAt)>(
            new BoundedChannelOptions(Capacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            },
            _ => Interlocked.Increment(ref _dropped));
    }

    public long SentCount => Interlocked.Read(ref _sent);

    /// <summary>Packets dropped because the queue was full, they got too old, or the send failed.</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>Queues a packet; never blocks. Packets posted after <see cref="RunAsync"/> ended are dropped.</summary>
    public void Post(byte[] packet)
    {
        if (!_queue.Writer.TryWrite((packet, _nowMs()))) Interlocked.Increment(ref _dropped);
    }

    /// <summary>Sends queued packets until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await foreach ((byte[] packet, long postedAt) in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                TimeSpan budget = MaxAge - TimeSpan.FromMilliseconds(_nowMs() - postedAt);
                bool sent = false;
                if (budget > TimeSpan.Zero)
                {
                    try
                    {
                        sent = await _trySend(packet, budget, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        // Connection dropped mid-send: the relay client reconnects; Listen restarts on host:listen.
                    }
                }
                if (sent) Interlocked.Increment(ref _sent);
                else Interlocked.Increment(ref _dropped);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            _queue.Writer.TryComplete();
        }
    }
}
