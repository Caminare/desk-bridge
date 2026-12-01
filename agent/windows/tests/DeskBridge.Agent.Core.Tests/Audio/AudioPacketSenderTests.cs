using System.Collections.Concurrent;
using DeskBridge.Agent.Core.Audio;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Audio;

public class AudioPacketSenderTests
{
    private sealed class Clock
    {
        private long _now;
        public long Now => Interlocked.Read(ref _now);
        public void Set(long ms) => Interlocked.Exchange(ref _now, ms);
    }

    private sealed class FakeSocket
    {
        public ConcurrentQueue<(byte[] Data, TimeSpan MaxWait)> Sent { get; } = new();
        public Func<byte[], bool> Accept { get; set; } = _ => true;

        public Task<bool> TrySend(ReadOnlyMemory<byte> data, TimeSpan maxWait, CancellationToken ct)
        {
            byte[] bytes = data.ToArray();
            bool ok = Accept(bytes);
            if (ok) Sent.Enqueue((bytes, maxWait));
            return Task.FromResult(ok);
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met");
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task Packets_are_sent_in_order_with_the_remaining_age_budget()
    {
        var clock = new Clock();
        var socket = new FakeSocket();
        var sender = new AudioPacketSender(socket.TrySend, () => clock.Now);
        sender.Post([1]);
        sender.Post([2]);
        clock.Set(30);

        using var cts = new CancellationTokenSource();
        Task run = sender.RunAsync(cts.Token);
        await Until(() => sender.SentCount == 2);
        await cts.CancelAsync();
        await run;

        Assert.Equal(new byte[] { 1, 2 }, socket.Sent.Select(s => s.Data[0]));
        Assert.All(socket.Sent, s => Assert.Equal(TimeSpan.FromMilliseconds(70), s.MaxWait));
        Assert.Equal(0, sender.DroppedCount);
    }

    [Fact]
    public async Task A_full_queue_drops_the_oldest_packets()
    {
        var socket = new FakeSocket();
        var sender = new AudioPacketSender(socket.TrySend, () => 0);
        for (byte i = 1; i <= 8; i++) sender.Post([i]);

        using var cts = new CancellationTokenSource();
        Task run = sender.RunAsync(cts.Token);
        await Until(() => sender.SentCount == AudioPacketSender.Capacity);
        await cts.CancelAsync();
        await run;

        Assert.Equal(new byte[] { 4, 5, 6, 7, 8 }, socket.Sent.Select(s => s.Data[0]));
        Assert.Equal(3, sender.DroppedCount);
    }

    [Fact]
    public async Task Packets_older_than_100_ms_are_dropped_without_touching_the_socket()
    {
        var clock = new Clock();
        var socket = new FakeSocket();
        var sender = new AudioPacketSender(socket.TrySend, () => clock.Now);
        sender.Post([1]);
        clock.Set(100);
        sender.Post([2]);

        using var cts = new CancellationTokenSource();
        Task run = sender.RunAsync(cts.Token);
        await Until(() => sender.SentCount + sender.DroppedCount == 2);
        await cts.CancelAsync();
        await run;

        (byte[] data, _) = Assert.Single(socket.Sent);
        Assert.Equal(2, data[0]);
        Assert.Equal(1, sender.DroppedCount);
    }

    [Fact]
    public async Task Refused_or_failed_sends_count_as_dropped_and_the_pump_keeps_going()
    {
        var socket = new FakeSocket
        {
            Accept = b => b[0] switch
            {
                1 => false,
                2 => throw new InvalidOperationException("socket closed"),
                _ => true,
            },
        };
        var sender = new AudioPacketSender(socket.TrySend, () => 0);
        sender.Post([1]);
        sender.Post([2]);
        sender.Post([3]);

        using var cts = new CancellationTokenSource();
        Task run = sender.RunAsync(cts.Token);
        await Until(() => sender.SentCount == 1);
        await cts.CancelAsync();
        await run;

        Assert.Equal(3, Assert.Single(socket.Sent).Data[0]);
        Assert.Equal(2, sender.DroppedCount);
    }

    [Fact]
    public async Task Packets_posted_after_the_pump_stopped_are_dropped()
    {
        var socket = new FakeSocket();
        var sender = new AudioPacketSender(socket.TrySend, () => 0);
        using var cts = new CancellationTokenSource();
        Task run = sender.RunAsync(cts.Token);
        await cts.CancelAsync();
        await run;

        sender.Post([1]);
        Assert.Equal(1, sender.DroppedCount);
        Assert.Empty(socket.Sent);
    }
}
