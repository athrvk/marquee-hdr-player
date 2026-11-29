using System.Collections.Concurrent;
using Marquee.Core.Demux;
using Marquee.Core.Playback;

namespace Marquee.Core.Tests.Playback;

public class PacketPumpTests
{
    private const int Video = 0;
    private const int Audio = 1;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private static DemuxPacket Packet(int stream, int n, int size = 16) =>
        new(stream, new byte[size], TimeSpan.FromMilliseconds(n), null, TimeSpan.Zero, true);

    private static PumpStream Passthrough(int index, int capacity) =>
        new(index, capacity, p => [PumpSample.From(p)]);

    /// <summary>A reader over a fixed packet list that counts reads and can be made to fail or block.</summary>
    private sealed class FakeReader(IEnumerable<DemuxPacket> packets)
    {
        private readonly IEnumerator<DemuxPacket> _packets = packets.GetEnumerator();
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);
        public Exception? FailAtEnd { get; init; }
        public ManualResetEventSlim? BlockAtEnd { get; init; }

        public bool TryRead(out DemuxPacket packet)
        {
            if (_packets.MoveNext())
            {
                Interlocked.Increment(ref _reads);
                packet = _packets.Current;
                return true;
            }
            BlockAtEnd?.Wait();
            if (FailAtEnd is not null) throw FailAtEnd;
            packet = null!;
            return false;
        }
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }
        return condition();
    }

    [Fact]
    public async Task Delivers_packets_per_stream_then_null_at_end()
    {
        var reader = new FakeReader([Packet(Video, 0), Packet(Audio, 1), Packet(Video, 2)]);
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 10), Passthrough(Audio, 10)]);
        pump.Start();

        Assert.Equal(TimeSpan.FromMilliseconds(0), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(2), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
        Assert.Equal(TimeSpan.FromMilliseconds(1), (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait));
    }

    [Fact]
    public async Task Ignores_packets_of_unselected_streams()
    {
        var reader = new FakeReader([Packet(5, 0), Packet(Video, 1), Packet(99, 2)]);
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 10)]);
        pump.Start();

        Assert.Equal(TimeSpan.FromMilliseconds(1), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
    }

    [Fact]
    public async Task Blocks_when_a_queue_is_full_and_no_other_queue_is_starving()
    {
        // Video fills up while audio already holds a packet: the pump must stop reading (backpressure).
        var packets = new[] { Packet(Audio, 0) }.Concat(Enumerable.Range(1, 50).Select(i => Packet(Video, i)));
        var reader = new FakeReader(packets);
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 10), Passthrough(Audio, 10)]);
        pump.Start();

        Assert.True(WaitUntil(() => reader.Reads >= 12, Wait));
        Thread.Sleep(200);
        Assert.Equal(12, reader.Reads); // 1 audio + 10 video queued, the 11th video packet is held

        await pump.ReadAsync(Video).WaitAsync(Wait);
        Assert.True(WaitUntil(() => reader.Reads == 13, Wait), "a dequeue must let the pump continue");
    }

    [Fact]
    public async Task Overflows_a_full_queue_while_another_queue_is_empty()
    {
        // 300 video packets come before the first audio packet and nobody reads video:
        // with a plain bounded queue the audio consumer would wait forever.
        var packets = Enumerable.Range(0, 300).Select(i => Packet(Video, i)).Append(Packet(Audio, 1000));
        var reader = new FakeReader(packets);
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 120), Passthrough(Audio, 400)]);
        pump.Start();

        var audio = await pump.ReadAsync(Audio).WaitAsync(Wait);
        Assert.Equal(TimeSpan.FromMilliseconds(1000), audio!.Timestamp);

        for (int i = 0; i < 300; i++)
            Assert.Equal(TimeSpan.FromMilliseconds(i), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
    }

    [Fact]
    public async Task Overflow_stops_at_the_byte_budget()
    {
        // Capacity 2, budget 1000 bytes of 100-byte packets: at most 2 + 10 video packets before it blocks.
        var packets = Enumerable.Range(0, 100).Select(i => Packet(Video, i, size: 100)).Append(Packet(Audio, 1000));
        var reader = new FakeReader(packets);
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)], overflowLimitBytes: 1000);
        pump.Start();

        Assert.True(WaitUntil(() => reader.Reads >= 13, Wait));
        Thread.Sleep(200);
        Assert.Equal(13, reader.Reads); // 12 queued, the 13th is held: the budget is spent

        // Draining video frees budget and room, so the pump reaches the audio packet.
        for (int i = 0; i < 100; i++) await pump.ReadAsync(Video).WaitAsync(Wait);
        Assert.Equal(TimeSpan.FromMilliseconds(1000), (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
    }

    [Fact]
    public async Task Spent_overflow_budget_is_logged_once_per_stall()
    {
        var logs = new ConcurrentQueue<string>();
        var packets = Enumerable.Range(0, 100).Select(i => Packet(Video, i, size: 100)).Append(Packet(Audio, 1000));
        var reader = new FakeReader(packets);
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)], overflowLimitBytes: 1000, log: logs.Enqueue);
        pump.Start();

        Assert.True(WaitUntil(() => logs.Any(l => l.Contains("stalled", StringComparison.Ordinal)), Wait));
        Thread.Sleep(200);
        var stall = Assert.Single(logs, l => l.Contains("stalled", StringComparison.Ordinal));
        Assert.Contains("stream 0: 12/2", stall);  // the full lane, 10 over capacity
        Assert.Contains("stream 1: 0/2", stall);   // the starving lane
        Assert.Contains("1,000 of 1,000", stall);  // the budget

        // One dequeue frees 100 bytes: the held sample goes in, the next one stalls again, a new episode.
        await pump.ReadAsync(Video).WaitAsync(Wait);
        Assert.True(WaitUntil(() => logs.Count(l => l.Contains("stalled", StringComparison.Ordinal)) == 2, Wait));
    }

    [Fact]
    public async Task Starving_consumer_that_arrives_later_unblocks_the_pump()
    {
        // Audio has a packet, so video blocks at capacity. Once audio is drained (now empty), the rule applies.
        var packets = new[] { Packet(Audio, 0) }
            .Concat(Enumerable.Range(1, 30).Select(i => Packet(Video, i)))
            .Append(Packet(Audio, 1000));
        var reader = new FakeReader(packets);
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 10), Passthrough(Audio, 10)]);
        pump.Start();

        Assert.Equal(TimeSpan.Zero, (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(1000), (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
    }

    [Fact]
    public async Task Reader_failure_logs_and_ends_every_stream()
    {
        var logs = new ConcurrentQueue<string>();
        var reader = new FakeReader([Packet(Video, 0)]) { FailAtEnd = new InvalidOperationException("boom") };
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 10), Passthrough(Audio, 10)], log: logs.Enqueue);
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Video).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Contains(logs, l => l.Contains("boom", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Bad_packet_is_skipped_and_logged()
    {
        var logs = new ConcurrentQueue<string>();
        var reader = new FakeReader([Packet(Video, 0), Packet(Video, 1), Packet(Video, 2)]);
        var video = new PumpStream(Video, 10, p => p.Timestamp == TimeSpan.FromMilliseconds(1)
            ? throw new InvalidDataException("bad NAL")
            : [PumpSample.From(p)]);
        using var pump = new PacketPump(reader.TryRead, [video], log: logs.Enqueue);
        pump.Start();

        Assert.Equal(TimeSpan.Zero, (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(2), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
        Assert.Contains(logs, l => l.Contains("bad NAL", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Throwing_log_handler_does_not_kill_the_pump()
    {
        var reader = new FakeReader([Packet(Video, 0), Packet(Video, 1)]);
        var video = new PumpStream(Video, 10, p => p.Timestamp == TimeSpan.Zero
            ? throw new InvalidDataException("bad")
            : [PumpSample.From(p)]);
        using var pump = new PacketPump(reader.TryRead, [video], log: _ => throw new InvalidOperationException("handler"));
        pump.Start();

        Assert.Equal(TimeSpan.FromMilliseconds(1), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
    }

    [Fact]
    public async Task Dispose_unblocks_a_full_pump_and_pending_readers()
    {
        var exited = 0;
        var packets = Enumerable.Range(0, 50).Select(i => Packet(Video, i));
        var reader = new FakeReader(packets);
        var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 5), Passthrough(Audio, 5)],
            overflowLimitBytes: 0, onExit: () => Interlocked.Increment(ref exited));
        pump.Start();
        Assert.True(WaitUntil(() => reader.Reads >= 6, Wait));

        var pendingAudio = pump.ReadAsync(Audio);
        Assert.False(pendingAudio.IsCompleted);

        pump.Dispose();

        Assert.Null(await pendingAudio.WaitAsync(Wait));
        Assert.True(pump.Exited.Wait(Wait), "pump thread did not exit");
        Assert.Equal(1, Volatile.Read(ref exited));
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
    }

    [Fact]
    public async Task Dispose_runs_on_exit_after_a_blocked_read_returns()
    {
        var exited = 0;
        using var release = new ManualResetEventSlim();
        var reader = new FakeReader([]) { BlockAtEnd = release, FailAtEnd = new ObjectDisposedException("source") };
        var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 5)], onExit: () => Interlocked.Increment(ref exited));
        pump.Start();

        var pending = pump.ReadAsync(Video);
        pump.Dispose();
        Assert.Null(await pending.WaitAsync(Wait));
        Assert.Equal(0, Volatile.Read(ref exited)); // still inside the blocked read: nothing freed under it

        release.Set(); // what disposing the byte source does to a blocked read
        Assert.True(pump.Exited.Wait(Wait));
        Assert.Equal(1, Volatile.Read(ref exited));
    }
}
