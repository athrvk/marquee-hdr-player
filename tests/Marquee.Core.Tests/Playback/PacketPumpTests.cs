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

    /// <summary>A packet at <paramref name="ms"/> milliseconds (for timelines measured in seconds).</summary>
    private static DemuxPacket At(int stream, int ms, int size = 100) =>
        new(stream, new byte[size], TimeSpan.FromMilliseconds(ms), null, TimeSpan.Zero, true);

    private static int Count(ConcurrentQueue<string> logs, string text) =>
        logs.Count(l => l.Contains(text, StringComparison.Ordinal));

    [Fact]
    public async Task Lane_with_no_packets_for_10s_of_demux_time_is_ended()
    {
        // Audio's only packet is at 0; video comes every 0.5 s, 100 bytes, and nobody reads it except as told.
        // Capacity 2 + 1000-byte budget: once audio is empty, video overflows by 10 and the pump is stuck (pressure).
        var logs = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        var packets = new[] { At(Audio, 0) }.Concat(Enumerable.Range(0, 100).Select(i => At(Video, i * 500)));
        var reader = new FakeReader(packets) { BlockAtEnd = release }; // no end of stream: a null must be the early end
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)], overflowLimitBytes: 1000, log: logs.Enqueue);
        pump.Start();

        // Audio is taken but no further audio read is pending, so the soft budget (for a waiting consumer) stays off.
        Assert.Equal(TimeSpan.Zero, (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);

        // 1 audio + 12 video queued (0-5.5 s), the 6 s packet held: pressure, but audio is only 6 s stale.
        Assert.True(WaitUntil(() => reader.Reads >= 14, Wait));
        Thread.Sleep(200);
        Assert.Equal(14, reader.Reads);
        Assert.Equal(0, Count(logs, "ended"));
        Assert.Equal(1, Count(logs, "stalled"));

        // Each video read lets one more packet in: after 8, the held packet is at 10 s, exactly 10 s past audio's last.
        for (int i = 0; i < 8; i++)
        {
            await pump.ReadAsync(Video).WaitAsync(Wait);
            Assert.True(WaitUntil(() => reader.Reads == 15 + i, Wait));
        }
        Thread.Sleep(200);
        Assert.Equal(0, Count(logs, "ended")); // 10 s is not more than 10 s

        // One more: the held packet is at 10.5 s, so audio is ended; a read then gets null at once.
        await pump.ReadAsync(Video).WaitAsync(Wait);
        Assert.True(WaitUntil(() => Count(logs, "stream 1 ended") == 1, Wait));
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Equal(0, Count(logs, "soft"));
        var ended = Assert.Single(logs, l => l.Contains("stream 1 ended", StringComparison.Ordinal));
        Assert.Contains("last packet at 00:00:00", ended);
        Assert.Contains("demux at 00:00:10.5", ended);
        Assert.Null(pump.EndedWith); // the pump itself is still running

        // Video is unaffected.
        Assert.Equal(TimeSpan.FromMilliseconds(4500), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
    }

    [Fact]
    public async Task Ended_lane_no_longer_triggers_overflow()
    {
        // Video every 1 s: when the budget is spent the held packet is at 12 s, so audio (last at 0) ends at once.
        var logs = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        var packets = new[] { At(Audio, 0) }.Concat(Enumerable.Range(0, 60).Select(i => At(Video, i * 1000)));
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)], overflowLimitBytes: 1000, log: logs.Enqueue);
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.True(WaitUntil(() => reader.Reads == 14, Wait)); // 1 audio + 12 video queued + the held 12 s packet
        Assert.Equal(1, Count(logs, "stream 1 ended"));

        // Freed budget is not refilled: draining the overflow (10 reads) lets nothing in...
        for (int i = 0; i < 10; i++) await pump.ReadAsync(Video).WaitAsync(Wait);
        Thread.Sleep(200);
        Assert.Equal(14, reader.Reads);

        // ...only regular room does, one packet per read, as plain backpressure.
        for (int i = 0; i < 5; i++)
        {
            await pump.ReadAsync(Video).WaitAsync(Wait);
            Assert.True(WaitUntil(() => reader.Reads == 15 + i, Wait));
        }
        Thread.Sleep(200);
        Assert.Equal(19, reader.Reads);
        Assert.Equal(0, Count(logs, "stalled"));
    }

    [Fact]
    public async Task Stale_lane_is_not_ended_while_the_budget_has_room()
    {
        // Audio is 30 s stale, but the overflow absorbs all the video: no pressure, so audio is left open.
        using var release = new ManualResetEventSlim();
        var packets = new[] { At(Audio, 0) }.Concat(Enumerable.Range(0, 30).Select(i => At(Video, i * 1000)));
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)]);
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait));
        var pending = pump.ReadAsync(Audio);
        Assert.True(WaitUntil(() => reader.Reads == 31, Wait));
        Thread.Sleep(200);
        Assert.False(pending.IsCompleted);

        release.Set(); // end of stream ends it the normal way
        Assert.Null(await pending.WaitAsync(Wait));
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
    }

    [Fact]
    public async Task Lagging_lane_that_keeps_getting_packets_is_not_ended()
    {
        // Audio for time T arrives next to video for T + 12 s, all the way through: always more than 10 s stale,
        // and video is never read until the end, but the budget holds it, so audio is never ended.
        using var release = new ManualResetEventSlim();
        var packets = new List<DemuxPacket>();
        for (int t = 0; t < 40; t++)
        {
            packets.Add(At(Video, t * 1000));
            if (t >= 12) packets.Add(At(Audio, (t - 12) * 1000));
        }
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)], overflowLimitBytes: 100_000);
        pump.Start();

        for (int t = 0; t < 28; t++)
            Assert.Equal(TimeSpan.FromSeconds(t), (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
        var pending = pump.ReadAsync(Audio);
        Thread.Sleep(200);
        Assert.False(pending.IsCompleted);
        release.Set();
        Assert.Null(await pending.WaitAsync(Wait));
    }

    [Fact]
    public async Task Late_packets_for_an_ended_lane_are_dropped_and_logged_once()
    {
        var logs = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        var packets = new[] { At(Audio, 0) }
            .Concat(Enumerable.Range(0, 20).Select(i => At(Video, i * 1000)))
            .Append(At(Audio, 20_000)).Append(At(Audio, 21_000)).Append(At(Video, 20_000));
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)], overflowLimitBytes: 1000, log: logs.Enqueue);
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait)); // ended at the 12 s video packet

        for (int i = 0; i < 21; i++)
            Assert.Equal(TimeSpan.FromSeconds(i), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.True(WaitUntil(() => reader.Reads == 24, Wait)); // every packet was read

        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait)); // the late ones are not delivered
        var late = Assert.Single(logs, l => l.Contains("late", StringComparison.Ordinal));
        Assert.Contains("stream 1", late);
        Assert.Contains("00:00:20", late);
    }

    [Fact]
    public async Task Soft_budget_carries_a_waiting_lane_until_it_is_10s_stale_then_ends_it()
    {
        // High-bitrate shape: the 1000-byte budget is spent with audio only 6 s stale. The audio consumer is waiting,
        // so the pump goes past the budget (logged once) until the demux is 10.5 s past audio's last packet.
        var logs = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        var packets = new[] { At(Audio, 0) }.Concat(Enumerable.Range(0, 100).Select(i => At(Video, i * 500)));
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)],
            overflowLimitBytes: 1000, overflowCeilingBytes: 100_000, log: logs.Enqueue);
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait)); // without the soft budget this waits forever

        Assert.True(WaitUntil(() => reader.Reads == 23, Wait)); // 1 audio + video 0-10.5 s; the 10.5 s one is held
        Thread.Sleep(200);
        Assert.Equal(23, reader.Reads);
        var ended = Assert.Single(logs, l => l.Contains("stream 1 ended", StringComparison.Ordinal));
        Assert.Contains("demux at 00:00:10.5", ended);
        Assert.DoesNotContain("ceiling", ended);
        Assert.Equal(1, Count(logs, "soft"));

        // Back to plain backpressure: the extra overflow is drained, not refilled.
        for (int i = 0; i < 15; i++) await pump.ReadAsync(Video).WaitAsync(Wait);
        Thread.Sleep(200);
        Assert.Equal(23, reader.Reads);
    }

    [Fact]
    public async Task Ceiling_ends_a_waiting_lane_even_before_it_is_10s_stale()
    {
        // Budget 1000, ceiling 2000, video every 0.1 s: the ceiling is reached with audio only 2.2 s stale. That state
        // can't resolve itself (the consumer waits on audio that isn't coming), so audio is ended: a picture with no
        // sound beats a frozen one.
        var logs = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        var packets = new[] { At(Audio, 0) }.Concat(Enumerable.Range(0, 200).Select(i => At(Video, i * 100)));
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)],
            overflowLimitBytes: 1000, overflowCeilingBytes: 2000, log: logs.Enqueue);
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait));

        // 2 regular + 20 overflow (2000 bytes, the ceiling) + the held 2.2 s packet: never past the ceiling.
        Assert.True(WaitUntil(() => reader.Reads == 24, Wait));
        var ended = Assert.Single(logs, l => l.Contains("stream 1 ended", StringComparison.Ordinal));
        Assert.Contains("ceiling", ended);
        Assert.Contains("demux at 00:00:02.2", ended);

        for (int i = 0; i < 15; i++) await pump.ReadAsync(Video).WaitAsync(Wait);
        Thread.Sleep(200);
        Assert.Equal(24, reader.Reads);
    }

    [Fact]
    public async Task Lagging_lane_under_real_pressure_is_carried_and_never_ended()
    {
        // Audio 8 s behind video in file order needs 16 video packets of overflow: more than the 1000-byte budget
        // (10), so there is real pressure, but audio keeps arriving and is never more than 10 s stale. The soft
        // budget carries it as long as its consumer waits; it is never ended.
        var logs = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        var packets = new List<DemuxPacket>();
        for (int t = 0; t < 80; t++)
        {
            packets.Add(At(Video, t * 500));
            if (t >= 16) packets.Add(At(Audio, (t - 16) * 500));
        }
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)],
            overflowLimitBytes: 1000, overflowCeilingBytes: 100_000, log: logs.Enqueue);
        pump.Start();

        for (int t = 0; t < 64; t++)
            Assert.Equal(TimeSpan.FromMilliseconds(t * 500), (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
        var pending = pump.ReadAsync(Audio);
        Thread.Sleep(200);
        Assert.False(pending.IsCompleted);
        Assert.Equal(0, Count(logs, "ended"));
        Assert.True(Count(logs, "soft") >= 1, "the budget was not exceeded: no real pressure");

        release.Set();
        Assert.Null(await pending.WaitAsync(Wait));
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
    }

    [Fact]
    public async Task Lane_that_never_had_a_packet_is_measured_from_the_first_packet()
    {
        // No audio packet at all; video starts at 2 s. Audio counts as stale from 2 s, so it ends at demux 12.5 s.
        var logs = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        var packets = Enumerable.Range(0, 100).Select(i => At(Video, 2000 + i * 500));
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)],
            overflowLimitBytes: 1000, overflowCeilingBytes: 100_000, log: logs.Enqueue);
        pump.Start();

        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.True(WaitUntil(() => reader.Reads == 22, Wait)); // video 2-12.5 s
        var ended = Assert.Single(logs, l => l.Contains("stream 1 ended", StringComparison.Ordinal));
        Assert.Contains("last packet at none", ended);
        Assert.Contains("demux at 00:00:12.5", ended);
    }

    [Fact]
    public async Task Reset_for_seek_reopens_ended_lanes_and_drops_queued_samples()
    {
        var logs = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        var packets = new[] { At(Audio, 0) }
            .Concat(Enumerable.Range(0, 20).Select(i => At(Video, i * 1000)))
            .Append(At(Audio, 20_000)).Append(At(Video, 20_000)).Append(At(Video, 21_000));
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)], overflowLimitBytes: 1000, log: logs.Enqueue);
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait)); // ended at the 12 s video packet
        Assert.True(WaitUntil(() => reader.Reads == 14, Wait));

        pump.ResetForSeek();

        // The old queue (video 0-11 s) is gone; the pump goes on from the packet it held, with a fresh budget, and
        // audio is open again: its 20 s packet is delivered, not dropped as late.
        Assert.Equal(TimeSpan.FromSeconds(20), (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(TimeSpan.FromSeconds(12), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(0, Count(logs, "late"));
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
