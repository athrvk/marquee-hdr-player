using System.Collections.Concurrent;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.IO;

namespace Marquee.Core.Tests.Playback;

public class PacketPumpTests
{
    internal const int Video = 0;
    internal const int Audio = 1;
    /// <summary>Every wait is only a hang guard.</summary>
    private static readonly TimeSpan Wait = Guard.HangGuard;

    private static DemuxPacket Packet(int stream, int n, int size = 16) =>
        new(stream, new byte[size], TimeSpan.FromMilliseconds(n), null, TimeSpan.Zero, true);

    internal static PumpStream Passthrough(int index, int capacity) =>
        new(index, capacity, p => [PumpSample.From(p)]);

    /// <summary>A reader over a fixed packet list that counts reads and can be made to fail or block.</summary>
    private sealed class FakeReader(IEnumerable<DemuxPacket> packets)
    {
        private readonly IEnumerator<DemuxPacket> _packets = packets.GetEnumerator();
        private int _reads;

        private volatile bool _blockedAtEnd;

        public int Reads => Volatile.Read(ref _reads);
        public Exception? FailAtEnd { get; init; }
        public ManualResetEventSlim? BlockAtEnd { get; init; }

        /// <summary>
        /// Every packet has been read and the pump is blocked in the reader at the end (until <see cref="BlockAtEnd"/> is
        /// set): it has pushed, ended lanes and logged all it ever will before that.
        /// </summary>
        public bool BlockedAtEnd => _blockedAtEnd;

        public bool TryRead(out DemuxPacket packet)
        {
            if (_packets.MoveNext())
            {
                Interlocked.Increment(ref _reads);
                packet = _packets.Current;
                return true;
            }
            if (BlockAtEnd is { IsSet: false } block)
            {
                _blockedAtEnd = true;
                block.Wait();
                _blockedAtEnd = false;
            }
            if (FailAtEnd is not null) throw FailAtEnd;
            packet = null!;
            return false;
        }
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
    public async Task An_interrupted_read_on_a_pump_that_cannot_seek_fails_with_a_named_cause()
    {
        // Nothing should interrupt a source that can't seek; if something does, it is a clear failure, not a NullReferenceException.
        var reader = new FakeReader([Packet(Video, 0)]) { FailAtEnd = new ReadInterruptedException() };
        var ended = new ConcurrentQueue<(EndReason Reason, string? Detail)>();
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 10)], onEnded: (r, d) => ended.Enqueue((r, d)));
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Video).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
        await pump.Exited.WaitAsync(Wait);
        var (reason, detail) = Assert.Single(ended);
        Assert.Equal(EndReason.SourceFailed, reason);
        Assert.DoesNotContain("NullReference", detail);
        Assert.Contains("interrupted", detail);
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

        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting for room");
        Assert.Equal(12, reader.Reads); // 1 audio + 10 video queued, the 11th video packet is held

        await pump.ReadAsync(Video).WaitAsync(Wait);
        Guard.WaitUntil(() => reader.Reads == 13, "a dequeue must let the pump continue");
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

        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting with the budget spent");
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

        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting with the budget spent"); // it logs before it waits
        var stall = Assert.Single(logs, l => l.Contains("stalled", StringComparison.Ordinal));
        Assert.Contains("stream 0: 12/2", stall);  // the full lane, 10 over capacity
        Assert.Contains("stream 1: 0/2", stall);   // the starving lane
        Assert.Contains("1,000 of 1,000", stall);  // the budget

        // One dequeue frees 100 bytes: the held sample goes in, the next one stalls again, a new episode.
        await pump.ReadAsync(Video).WaitAsync(Wait);
        Guard.WaitUntil(() => Count(logs, "stalled") == 2, "a second stall log");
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
        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting with the budget spent");
        Assert.Equal(14, reader.Reads);
        Assert.Equal(0, Count(logs, "ended"));
        Assert.Equal(1, Count(logs, "stalled"));

        // Each video read lets one more packet in: after 8, the held packet is at 10 s, exactly 10 s past audio's last.
        for (int i = 0; i < 8; i++)
        {
            await pump.ReadAsync(Video).WaitAsync(Wait);
            Guard.WaitUntil(() => reader.Reads == 15 + i, $"read {15 + i}");
        }
        // Waiting again after taking that read: the 10 s packet was weighed and audio kept.
        Guard.WaitUntil(() => reader.Reads == 22 && pump.IsIdle, "the pump waiting with the 10 s packet held");
        Assert.Equal(0, Count(logs, "ended")); // 10 s is not more than 10 s

        // One more: the held packet is at 10.5 s, so audio is ended; a read then gets null at once.
        await pump.ReadAsync(Video).WaitAsync(Wait);
        Guard.WaitUntil(() => Count(logs, "stream 1 ended") == 1, "audio being ended");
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
        Guard.WaitUntil(() => reader.Reads == 14, "14 reads"); // 1 audio + 12 video queued + the held 12 s packet
        Assert.Equal(1, Count(logs, "stream 1 ended"));

        // Freed budget is not refilled: draining the overflow (10 reads) lets nothing in...
        for (int i = 0; i < 10; i++) await pump.ReadAsync(Video).WaitAsync(Wait);
        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting after the overflow drained");
        Assert.Equal(14, reader.Reads);

        // ...only regular room does, one packet per read, as plain backpressure.
        for (int i = 0; i < 5; i++)
        {
            await pump.ReadAsync(Video).WaitAsync(Wait);
            Guard.WaitUntil(() => reader.Reads == 15 + i, $"read {15 + i}");
        }
        Guard.WaitUntil(() => reader.Reads == 19 && pump.IsIdle, "the pump waiting for room");
        Assert.Equal(19, reader.Reads);
        Assert.Equal(0, Count(logs, "stalled"));
    }

    [Fact]
    public async Task Stale_lane_is_not_ended_while_the_budget_has_room()
    {
        // Audio is 30 s stale, but the overflow absorbs all the video: no pressure, so audio is left open.
        var logs = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        var packets = new[] { At(Audio, 0) }.Concat(Enumerable.Range(0, 30).Select(i => At(Video, i * 1000)));
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)], log: logs.Enqueue);
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait));
        var pending = pump.ReadAsync(Audio);
        // Every packet read and queued, the pump blocked at the end: an ending would have been logged by now.
        Guard.WaitUntil(() => reader.BlockedAtEnd, "the pump reaching the end");
        Assert.Equal(31, reader.Reads);
        Assert.Equal(0, Count(logs, "ended"));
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
        var logs = new ConcurrentQueue<string>();
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 2), Passthrough(Audio, 2)], overflowLimitBytes: 100_000, log: logs.Enqueue);
        pump.Start();

        for (int t = 0; t < 28; t++)
            Assert.Equal(TimeSpan.FromSeconds(t), (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
        var pending = pump.ReadAsync(Audio);
        // Every packet read and queued, the pump blocked at the end: an ending would have been logged by now.
        Guard.WaitUntil(() => reader.BlockedAtEnd, "the pump reaching the end");
        Assert.Equal(packets.Count, reader.Reads);
        Assert.Equal(0, Count(logs, "ended"));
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
        Guard.WaitUntil(() => reader.Reads == 24, "every packet read"); // every packet was read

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

        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting with audio ended");
        Assert.Equal(23, reader.Reads); // 1 audio + video 0-10.5 s; the 10.5 s one is held
        var ended = Assert.Single(logs, l => l.Contains("stream 1 ended", StringComparison.Ordinal));
        Assert.Contains("demux at 00:00:10.5", ended);
        Assert.DoesNotContain("ceiling", ended);
        Assert.Equal(1, Count(logs, "soft"));

        // Back to plain backpressure: the extra overflow is drained, not refilled.
        for (int i = 0; i < 15; i++) await pump.ReadAsync(Video).WaitAsync(Wait);
        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting after the extra overflow drained");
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
        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting at the ceiling");
        Assert.Equal(24, reader.Reads);
        var ended = Assert.Single(logs, l => l.Contains("stream 1 ended", StringComparison.Ordinal));
        Assert.Contains("ceiling", ended);
        Assert.Contains("demux at 00:00:02.2", ended);

        for (int i = 0; i < 15; i++) await pump.ReadAsync(Video).WaitAsync(Wait);
        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting after the overflow drained");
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
        // Settled: blocked at the end with every packet read, or waiting with nothing to wake it.
        Guard.WaitUntil(() => reader.BlockedAtEnd || pump.IsIdle, "the pump settling");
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
        Guard.WaitUntil(() => reader.Reads == 22, "22 reads"); // video 2-12.5 s
        var ended = Assert.Single(logs, l => l.Contains("stream 1 ended", StringComparison.Ordinal));
        Assert.Contains("last packet at none", ended);
        Assert.Contains("demux at 00:00:12.5", ended);
    }

    [Fact]
    public async Task Seek_reopens_ended_lanes_and_drops_queued_and_held_samples()
    {
        var logs = new ConcurrentQueue<string>();
        var packets = new[] { At(Audio, 0) }
            .Concat(Enumerable.Range(0, 20).Select(i => At(Video, i * 1000)))
            .Append(At(Video, 20_000)).Append(At(Audio, 20_000)).Append(At(Video, 21_000)).ToList();
        var reader = new TimelineReader(packets, Video) { BlockAt = 24 }; // no end of stream: nulls are lane ends
        using var pump = SeekablePump(reader, [Passthrough(Video, 2), Passthrough(Audio, 2)], overflowLimitBytes: 1000, log: logs.Enqueue);
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait)); // ended at the 12 s video packet
        Guard.WaitUntil(() => reader.Reads == 14, "14 reads");    // the 12 s packet is held in Push

        Assert.Equal(TimeSpan.FromSeconds(20), await pump.SeekAsync(TimeSpan.FromSeconds(20)).WaitAsync(Wait));

        // The old queue (video 0-11 s) is gone, and so is the packet the pump held (12 s): after a seek it is stale.
        // Audio is open again: its 20 s packet is delivered, not dropped as late.
        Assert.Equal(TimeSpan.FromSeconds(20), (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(TimeSpan.FromSeconds(20), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(TimeSpan.FromSeconds(21), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(0, Count(logs, "late"));
    }

    // ---- Seeking ----

    /// <summary>
    /// A demuxer stand-in over a fixed packet list in file order. Seek goes back to the last keyframe of the video
    /// stream at or before the target (or, with no video stream, to the last packet at a multiple of
    /// <see cref="AudioCueEvery"/>, like sparse Matroska cues). Reads can be made to block at an index (a stall) until
    /// <see cref="Release"/> or an interrupt; interrupts are sticky like <c>ReadAheadSource</c>'s, and after one the
    /// reader throws until a Seek, like <c>MediaDemuxer</c>'s must-seek guard.
    /// </summary>
    internal sealed class TimelineReader(IReadOnlyList<DemuxPacket> packets, int? videoStream)
    {
        private readonly object _gate = new();
        private int _next;
        private int _reads;
        private bool _interrupt;
        private bool _mustSeek;
        private bool _released;
        private bool _blocked;
        private readonly List<TimeSpan> _seeks = [];

        public int? BlockAt { get; set; }
        public int LandEarlyBy { get; init; }
        public TimeSpan AudioCueEvery { get; init; } = TimeSpan.FromSeconds(5);
        public int Reads { get { lock (_gate) return _reads; } }
        public bool Blocked { get { lock (_gate) return _blocked; } }
        public IReadOnlyList<TimeSpan> Seeks { get { lock (_gate) return [.. _seeks]; } }
        public int Interrupts { get; private set; }

        public bool TryRead(out DemuxPacket packet)
        {
            lock (_gate)
            {
                if (_mustSeek) throw new ReadInterruptedException();
                while (true)
                {
                    if (_interrupt)
                    {
                        _interrupt = false;
                        _mustSeek = true;
                        _blocked = false;
                        throw new ReadInterruptedException();
                    }
                    if (_next == BlockAt && !_released)
                    {
                        _blocked = true;
                        Monitor.Wait(_gate);
                        continue;
                    }
                    break;
                }
                _blocked = false;
                if (_next >= packets.Count)
                {
                    packet = null!;
                    return false;
                }
                packet = packets[_next++];
                _reads++;
                return true;
            }
        }

        public void Seek(TimeSpan target)
        {
            lock (_gate)
            {
                _seeks.Add(target);
                int index = 0;
                for (int i = 0; i < packets.Count; i++)
                {
                    var p = packets[i];
                    bool cue = videoStream is { } v
                        ? p.StreamIndex == v && p.IsKeyframe
                        : p.Timestamp.Ticks % AudioCueEvery.Ticks == 0;
                    if (cue && p.Timestamp <= target) index = i;
                }
                _next = Math.Max(0, index - LandEarlyBy);
                _mustSeek = false;
            }
        }

        public void Interrupt()
        {
            lock (_gate)
            {
                Interrupts++;
                _interrupt = true;
                Monitor.PulseAll(_gate);
            }
        }

        public void ClearInterrupt()
        {
            lock (_gate) _interrupt = false;
        }

        public void Release()
        {
            lock (_gate)
            {
                _released = true;
                Monitor.PulseAll(_gate);
            }
        }
    }

    internal static PacketPump SeekablePump(
        TimelineReader reader, IReadOnlyList<PumpStream> streams, long overflowLimitBytes = PacketPump.DefaultOverflowLimitBytes,
        Action<string>? log = null, Action<EndReason, string?>? onEnded = null) =>
        new(reader.TryRead, streams, overflowLimitBytes, Math.Max(overflowLimitBytes, PacketPump.DefaultOverflowCeilingBytes),
            log: log, onEnded: onEnded, seek: reader.Seek, interrupt: reader.Interrupt, clearInterrupt: reader.ClearInterrupt);

    /// <summary>A packet at <paramref name="ms"/> with a duration and keyframe flag.</summary>
    internal static DemuxPacket Frame(int stream, int ms, int durationMs, bool keyframe, int size = 100) =>
        new(stream, new byte[size], TimeSpan.FromMilliseconds(ms), null, TimeSpan.FromMilliseconds(durationMs), keyframe);

    /// <summary>Video every 0.5 s (a keyframe every 2 s) interleaved with audio every 0.25 s, for <paramref name="seconds"/>.</summary>
    private static List<DemuxPacket> Interleaved(int seconds)
    {
        var packets = new List<DemuxPacket>();
        for (int ms = 0; ms < seconds * 1000; ms += 250)
        {
            if (ms % 500 == 0) packets.Add(Frame(Video, ms, 500, keyframe: ms % 2000 == 0));
            packets.Add(Frame(Audio, ms, 250, keyframe: true));
        }
        return packets;
    }

    internal static PumpStream VideoLane(int capacity) => Passthrough(Video, capacity) with { IsVideo = true };

    /// <summary>
    /// An audio lane whose decoder holds one frame at the end: its drain yields a 250 ms sample at <paramref name="at"/>
    /// and records the thread it ran on; its conversion records its thread too.
    /// </summary>
    internal static PumpStream DrainingAudio(TimeSpan at, ConcurrentQueue<string> calls) =>
        new PumpStream(Audio, 100, p =>
        {
            calls.Enqueue($"convert {Environment.CurrentManagedThreadId}");
            return [PumpSample.From(p)];
        })
        {
            Drain = () =>
            {
                calls.Enqueue($"drain {Environment.CurrentManagedThreadId}");
                return [new PumpSample(new byte[8], at, null, TimeSpan.FromMilliseconds(250), true)];
            },
        };

    [Fact]
    public async Task Snapshot_reports_how_far_each_lane_is_ahead()
    {
        // Packets 0-12 are V0 A0 A250 V500 A500 A750 V1000 A1000 A1250 V1500 A1500 A1750 V2000; the 13th read blocks for
        // good, so once the reader is blocked nothing moves but what the test reads.
        var reader = new TimelineReader(Interleaved(10), Video) { BlockAt = 13 };
        using var pump = new PacketPump(reader.TryRead, [VideoLane(100), Passthrough(Audio, 100)]);
        pump.Start();
        Guard.WaitUntil(() => reader.Blocked, "the reader blocking at packet 13");

        var before = pump.Snapshot();
        Assert.Null(before.VideoAhead); // nothing served yet
        Assert.Null(before.AudioAhead);

        Assert.Equal(TimeSpan.Zero, (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(500), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(TimeSpan.Zero, (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);

        var snapshot = pump.Snapshot();
        Assert.Equal(TimeSpan.FromMilliseconds(2000 - 500), snapshot.VideoAhead); // newest video packet - newest served
        Assert.Equal(TimeSpan.FromMilliseconds(1750 - 0), snapshot.AudioAhead);
        Assert.Equal(0, snapshot.OverflowBytes);
        reader.Release();
    }

    [Fact]
    public async Task Snapshot_of_an_audio_only_pump_has_no_video_ahead()
    {
        var audioOnly = Interleaved(10).Where(p => p.StreamIndex == Audio).ToList();
        var reader = new TimelineReader(audioOnly, videoStream: null) { BlockAt = 4 }; // A0 A250 A500 A750
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Audio, 100)]);
        pump.Start();
        Guard.WaitUntil(() => reader.Blocked, "the reader blocking at packet 4");

        Assert.Equal(TimeSpan.Zero, (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);

        var snapshot = pump.Snapshot();
        Assert.Null(snapshot.VideoAhead);
        Assert.Equal(TimeSpan.FromMilliseconds(750), snapshot.AudioAhead);
        reader.Release();
    }

    [Fact]
    public async Task Snapshot_reports_the_overflow_bytes()
    {
        // As Overflows_a_full_queue_while_another_queue_is_empty: video overflows past its capacity of 2 while audio is empty.
        using var release = new ManualResetEventSlim();
        var packets = new[] { At(Audio, 0) }.Concat(Enumerable.Range(1, 5).Select(i => At(Video, i * 100)));
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(reader.TryRead, [VideoLane(2), Passthrough(Audio, 2)]);
        pump.Start();

        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait)); // audio is empty from now on
        Guard.WaitUntil(() => reader.BlockedAtEnd, "every packet read");

        Assert.Equal(3 * 100, pump.Snapshot().OverflowBytes); // 5 video packets of 100 bytes, 2 of them regular
        release.Set();
    }

    [Fact]
    public async Task An_ended_lane_reports_no_ahead()
    {
        // As Ended_lane_no_longer_triggers_overflow: audio's only packet is at 0 and video runs on, so audio is ended.
        var logs = new ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        var packets = new[] { At(Audio, 0) }.Concat(Enumerable.Range(0, 60).Select(i => At(Video, i * 1000)));
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        using var pump = new PacketPump(
            reader.TryRead, [VideoLane(2), Passthrough(Audio, 2)], overflowLimitBytes: 1000, log: logs.Enqueue);
        pump.Start();

        // Served at 0 and last at 0: an open lane would report zero ahead, not null.
        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Guard.WaitUntil(() => Count(logs, "stream 1 ended") == 1, "audio being ended");
        Assert.NotNull(await pump.ReadAsync(Video).WaitAsync(Wait));

        var snapshot = pump.Snapshot();
        Assert.Null(snapshot.AudioAhead);
        Assert.NotNull(snapshot.VideoAhead);
        release.Set();
    }

    [Fact]
    public void Snapshot_is_readable_after_dispose()
    {
        var reader = new TimelineReader(Interleaved(2), Video);
        var pump = new PacketPump(reader.TryRead, [VideoLane(100), Passthrough(Audio, 100)]);
        pump.Start();
        pump.Dispose();

        var snapshot = pump.Snapshot();
        Assert.Equal(0, snapshot.OverflowBytes);
    }

    [Fact]
    public async Task A_lane_drain_is_queued_once_at_the_end_and_again_after_a_seek()
    {
        var packets = Interleaved(4); // audio to 3.75 s + 0.25 s
        var reader = new TimelineReader(packets, Video);
        var calls = new ConcurrentQueue<string>();
        var held = TimeSpan.FromSeconds(4);
        using var pump = SeekablePump(reader, [VideoLane(100), DrainingAudio(held, calls)]);
        pump.Start();

        var first = new List<TimeSpan>();
        while (await pump.ReadAsync(Audio).WaitAsync(Wait) is { } a) first.Add(a.Timestamp);
        Assert.Equal([.. packets.Where(p => p.StreamIndex == Audio).Select(p => p.Timestamp), held], first);
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);

        // A seek after the end: the lane plays on from the new start, and the next end drains again, once.
        Assert.Equal(TimeSpan.FromSeconds(2), await pump.SeekAsync(TimeSpan.FromSeconds(2.5)).WaitAsync(Wait));
        var second = new List<TimeSpan>();
        while (await pump.ReadAsync(Audio).WaitAsync(Wait) is { } a) second.Add(a.Timestamp);
        Assert.Equal(
            [.. packets.Where(p => p.StreamIndex == Audio && p.Timestamp >= TimeSpan.FromSeconds(2)).Select(p => p.Timestamp), held],
            second);

        Assert.Equal(2, calls.Count(c => c.StartsWith("drain", StringComparison.Ordinal)));
        // On the pump thread, the one that runs the conversions.
        Assert.Single(calls.Select(c => c.Split(' ')[1]).Distinct());
    }

    [Fact]
    public async Task A_pump_that_cannot_seek_queues_the_drain_before_its_streams_end()
    {
        var calls = new ConcurrentQueue<string>();
        var reader = new FakeReader([Packet(Audio, 0), Packet(Audio, 1)]);
        using var pump = new PacketPump(reader.TryRead, [DrainingAudio(TimeSpan.FromMilliseconds(2), calls)]);
        pump.Start();

        var got = new List<TimeSpan>();
        while (await pump.ReadAsync(Audio).WaitAsync(Wait) is { } a) got.Add(a.Timestamp);

        Assert.Equal([TimeSpan.FromMilliseconds(0), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2)], got);
        Assert.Single(calls, c => c.StartsWith("drain", StringComparison.Ordinal));
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
    }

    [Fact]
    public async Task Seek_while_pump_blocked_in_read_completes_by_interrupting_a_read_that_is_never_released()
    {
        // The read at 10 s is never released: the seek can only complete by interrupting it.
        var logs = new ConcurrentQueue<string>();
        var reader = new TimelineReader(Interleaved(60), Video) { BlockAt = 30 }; // stalls for good at 10 s
        using var pump = SeekablePump(reader, [VideoLane(100), Passthrough(Audio, 100)], log: logs.Enqueue);
        pump.Start();
        Guard.WaitUntil(() => reader.Blocked, "the reader blocking");

        var actual = await pump.SeekAsync(TimeSpan.FromSeconds(31)).WaitAsync(Wait);

        Assert.Equal(1, reader.Interrupts);
        Assert.Equal(TimeSpan.FromSeconds(30), actual); // the keyframe at or before 31 s
        Assert.Equal([TimeSpan.FromSeconds(31)], reader.Seeks);
        var first = await pump.ReadAsync(Video).WaitAsync(Wait);
        Assert.True(first!.IsKeyframe);
        Assert.Equal(TimeSpan.FromSeconds(30), first.Timestamp);
        Assert.Null(pump.EndedWith); // the interrupt is not a failure
        Assert.DoesNotContain(logs, l => l.Contains("failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Samples_from_before_a_seek_are_never_served()
    {
        // Audio converts each packet into 4 samples (as PCM does), so with small queues the pump blocks partway
        // through one packet's samples: both the sample it holds and the rest of that packet's must be dropped.
        var packets = Interleaved(60);
        var reader = new TimelineReader(packets, Video);
        var audio = new PumpStream(Audio, 10, p => Enumerable.Range(0, 4).Select(i => new PumpSample(
            new byte[10], p.Timestamp + TimeSpan.FromMilliseconds(i * 62.5), null, TimeSpan.FromMilliseconds(62.5), true)));
        using var pump = SeekablePump(reader, [VideoLane(3), audio], overflowLimitBytes: 0);
        pump.Start();

        var old = await pump.ReadAsync(Video).WaitAsync(Wait);
        Guard.WaitUntil(() => pump.IsIdle, "the pump blocked in Push"); // holding a sample, partway through a packet
        Assert.Equal(pump.Generation, old!.Generation);

        var actual = await pump.SeekAsync(TimeSpan.FromSeconds(41)).WaitAsync(Wait);
        Assert.Equal(TimeSpan.FromSeconds(40), actual);
        Assert.NotEqual(pump.Generation, old.Generation); // a consumer holding it can tell it is stale

        var video = new List<PumpSample>();
        var audioSamples = new List<PumpSample>();
        for (int i = 0; i < 20; i++)
        {
            video.Add((await pump.ReadAsync(Video).WaitAsync(Wait))!);
            audioSamples.Add((await pump.ReadAsync(Audio).WaitAsync(Wait))!);
        }
        Assert.True(video[0].IsKeyframe);
        Assert.Equal(actual, video[0].Timestamp);
        Assert.All(video, s => Assert.True(s.Timestamp >= actual, $"video sample at {s.Timestamp} from before the seek"));
        Assert.All(audioSamples, s => Assert.True(s.Timestamp + s.Duration > actual, $"audio sample at {s.Timestamp} ends before the start"));
        Assert.All(video.Concat(audioSamples), s => Assert.Equal(pump.Generation, s.Generation));
        Assert.Equal(actual, audioSamples[0].Timestamp); // nothing lost after the start either
    }

    [Fact]
    public async Task Seek_drops_video_before_the_first_keyframe_and_audio_that_ends_before_it()
    {
        // Audio is muxed 1 s behind the video in file order, and the reader lands 3 packets early (mid-GOP, as some
        // demuxers do): after the seek come a non-keyframe, audio from before the keyframe, then the keyframe.
        var packets = new List<DemuxPacket>();
        for (int ms = 0; ms < 30_000; ms += 250)
        {
            if (ms % 500 == 0) packets.Add(Frame(Video, ms, 500, keyframe: ms % 2000 == 0));
            if (ms >= 1000) packets.Add(Frame(Audio, ms - 1000, 250, keyframe: true));
        }
        var reader = new TimelineReader(packets, Video) { LandEarlyBy = 3 };
        using var pump = SeekablePump(reader, [VideoLane(100), Passthrough(Audio, 200)]);
        pump.Start();
        Guard.WaitUntil(() => reader.Reads > 100, "100 reads");

        var actual = await pump.SeekAsync(TimeSpan.FromSeconds(9)).WaitAsync(Wait);

        Assert.Equal(TimeSpan.FromSeconds(8), actual);
        var firstVideo = (await pump.ReadAsync(Video).WaitAsync(Wait))!;
        Assert.True(firstVideo.IsKeyframe);
        Assert.Equal(actual, firstVideo.Timestamp);
        var firstAudio = (await pump.ReadAsync(Audio).WaitAsync(Wait))!;
        Assert.Equal(actual, firstAudio.Timestamp); // 6.5-7.75 s, held until the start was known, then dropped
    }

    [Fact]
    public async Task Straddling_audio_is_trimmed_to_the_start()
    {
        // Audio packets of 0.3 s: the one at 7.8 s straddles the 8 s start and is trimmed (as PCM is), not dropped.
        var packets = new List<DemuxPacket>();
        for (int ms = 0; ms < 30_000; ms += 100)
        {
            if (ms % 500 == 0) packets.Add(Frame(Video, ms, 500, keyframe: ms % 2000 == 0));
            if (ms >= 1000 && (ms - 1000) % 300 == 0) packets.Add(Frame(Audio, ms - 1000, 300, keyframe: true)); // 1 s behind
        }
        var reader = new TimelineReader(packets, Video);
        var audio = Passthrough(Audio, 200) with
        {
            TrimStart = (s, start) => s with { Timestamp = start, Duration = s.Timestamp + s.Duration - start, Data = new byte[1] },
        };
        using var pump = SeekablePump(reader, [VideoLane(100), audio]);
        pump.Start();

        var actual = await pump.SeekAsync(TimeSpan.FromSeconds(9)).WaitAsync(Wait);

        Assert.Equal(TimeSpan.FromSeconds(8), actual);
        var first = (await pump.ReadAsync(Audio).WaitAsync(Wait))!;
        Assert.Equal(TimeSpan.FromSeconds(8), first.Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(100), first.Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(8100), (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
    }

    [Fact]
    public async Task Audio_only_seek_starts_at_the_target_not_the_sparse_cue()
    {
        // Cues only every 5 s (as an audio-only Matroska file has): the reader goes back to 0 for a 4.1 s target.
        var packets = Enumerable.Range(0, 32).Select(i => Frame(Audio, i * 250, 250, keyframe: true)).ToList();
        var reader = new TimelineReader(packets, videoStream: null);
        using var pump = SeekablePump(reader, [Passthrough(Audio, 100)]);
        pump.Start();

        var actual = await pump.SeekAsync(TimeSpan.FromSeconds(4.1)).WaitAsync(Wait);

        Assert.Equal(TimeSpan.FromSeconds(4), actual); // the packet that straddles the target
        Assert.Equal(TimeSpan.FromSeconds(4.1), Assert.Single(reader.Seeks));
        Assert.Equal(actual, (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
    }

    [Fact]
    public async Task End_of_media_parks_the_pump_and_a_later_seek_plays_on()
    {
        var ended = new ConcurrentQueue<EndReason>();
        var reader = new TimelineReader(Interleaved(10), Video);
        // Small queues: after the seek the pump can't reach the end again before the video is read.
        using var pump = SeekablePump(reader, [VideoLane(2), Passthrough(Audio, 100)], onEnded: (r, _) => ended.Enqueue(r));
        pump.Start();

        int videoCount = 0;
        while (await pump.ReadAsync(Video).WaitAsync(Wait) is not null) videoCount++;
        Assert.Equal(20, videoCount);
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
        // The pump wakes the readers before it raises Ended, so the event may still be on its way.
        Guard.WaitUntil(() => ended.Count == 1, "first end raised");
        Assert.Single(ended);
        Guard.WaitUntil(() => pump.IsIdle || pump.Exited.IsCompleted, "the pump parking at the end");
        Assert.False(pump.Exited.IsCompleted, "a seekable pump must park at the end, not exit");

        var seek = pump.SeekAsync(TimeSpan.FromSeconds(5));
        Assert.Null(pump.EndedWith); // the seek cleared it
        Assert.Equal(TimeSpan.FromSeconds(4), await seek.WaitAsync(Wait));
        Assert.Equal(TimeSpan.FromSeconds(4), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        while (await pump.ReadAsync(Video).WaitAsync(Wait) is not null) { }
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
        Guard.WaitUntil(() => ended.Count == 2, "Ended is raised once per run to the end");
    }

    [Fact]
    public async Task Phantom_interrupt_reseeks_to_the_resume_point_without_duplicates()
    {
        // An interrupt with no seek behind it must not end playback or repeat samples: the pump seeks back to the
        // last video packet it handed on and resumes right after it.
        var logs = new ConcurrentQueue<string>();
        var packets = Interleaved(20);
        var reader = new TimelineReader(packets, Video) { BlockAt = 25 };
        using var pump = SeekablePump(reader, [VideoLane(100), Passthrough(Audio, 100)], log: logs.Enqueue);
        pump.Start();
        Guard.WaitUntil(() => reader.Blocked, "the reader blocking");

        reader.Interrupt(); // nobody asked for a seek
        Guard.WaitUntil(() => reader.Seeks.Count == 1 && reader.Blocked, "the pump did not re-seek");
        reader.Release();

        var video = new List<TimeSpan>();
        var audio = new List<TimeSpan>();
        while (await pump.ReadAsync(Video).WaitAsync(Wait) is { } v) video.Add(v.Timestamp);
        while (await pump.ReadAsync(Audio).WaitAsync(Wait) is { } a) audio.Add(a.Timestamp);

        Assert.Equal(packets.Where(p => p.StreamIndex == Video).Select(p => p.Timestamp), video);
        Assert.Equal(packets.Where(p => p.StreamIndex == Audio).Select(p => p.Timestamp), audio);
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
        Assert.Contains(logs, l => l.Contains("no seek pending", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_newer_seek_supersedes_one_still_waiting_for_its_start()
    {
        var reader = new TimelineReader(Interleaved(60), Video);
        using var pump = SeekablePump(reader, [VideoLane(100), Passthrough(Audio, 100)]);
        // Not started yet: both seeks are pending when the pump thread begins, and both callers get the newer start.
        var first = pump.SeekAsync(TimeSpan.FromSeconds(11));
        var second = pump.SeekAsync(TimeSpan.FromSeconds(23));
        pump.Start();

        Assert.Equal(TimeSpan.FromSeconds(22), await second.WaitAsync(Wait));
        Assert.Equal(TimeSpan.FromSeconds(22), await first.WaitAsync(Wait));
        Assert.Equal(TimeSpan.FromSeconds(22), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
    }

    /// <summary>A seekable pump over <paramref name="reader"/> whose seek callback is <paramref name="seek"/>.</summary>
    private static PacketPump PumpWithSeek(
        TimelineReader reader, IReadOnlyList<PumpStream> streams, Action<TimeSpan> seek, Action<string>? log = null) =>
        new(reader.TryRead, streams, log: log, seek: seek, interrupt: reader.Interrupt, clearInterrupt: reader.ClearInterrupt);

    [Fact]
    public async Task A_seek_that_fails_once_resumes_at_the_old_position_and_keeps_playing()
    {
        // The seek callback fails for 15 s only (say the server errors on that range). Playback must not end: the pump
        // re-seeks to the old position, the newest video sample served (2.5 s), not the read-ahead edge (video is read
        // ahead up to 5 s: audio's queue of 20 is full at 4.75 s). The failed seek's task completes with the re-seek's
        // actual start: the keyframe at or before 2.5 s, so never ahead of what was served.
        var logs = new ConcurrentQueue<string>();
        var packets = Interleaved(20);
        var reader = new TimelineReader(packets, Video);
        var failing = TimeSpan.FromSeconds(15);
        var attempts = new ConcurrentQueue<TimeSpan>();
        using var pump = PumpWithSeek(reader, [VideoLane(100), Passthrough(Audio, 20)], t =>
        {
            attempts.Enqueue(t);
            if (t == failing) throw new IOException("the server answered 503");
            reader.Seek(t);
        }, logs.Enqueue);
        pump.Start();
        Guard.WaitUntil(() => pump.IsIdle, "the pump blocked on the full audio queue");
        TimeSpan served = default;
        for (int i = 0; i < 6; i++) served = (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp; // 0 to 2.5 s
        Assert.Equal(TimeSpan.FromSeconds(2.5), served);
        var generation = pump.Generation;

        var start = await pump.SeekAsync(failing).WaitAsync(Wait);

        Assert.Equal(TimeSpan.FromSeconds(2), start); // the keyframe at or before what was served
        Assert.True(start <= served, $"resumed at {start}, ahead of the {served} served");
        Assert.Equal([failing, served], attempts); // the failed seek, then the resume: once each
        Assert.Contains("seek to 00:00:15 failed (the server answered 503); staying at 00:00:02.5000000", logs);
        Assert.Equal(generation + 1, pump.Generation); // the resume keeps the failed seek's generation

        var video = new List<PumpSample>();
        while (await pump.ReadAsync(Video).WaitAsync(Wait) is { } v) video.Add(v);
        Assert.True(video[0].IsKeyframe);
        Assert.Equal( // from the start to the end, nothing repeated or lost
            packets.Where(p => p.StreamIndex == Video && p.Timestamp >= start).Select(p => p.Timestamp),
            video.Select(s => s.Timestamp));
        Assert.All(video, s => Assert.Equal(pump.Generation, s.Generation));
        Assert.Equal(start, (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith); // played on to the end: the failure did not end it
    }

    [Fact]
    public async Task A_failed_resume_seek_ends_the_pump()
    {
        // The seek fails, then the resume seek fails too, as it does once the byte source has given up for good (the
        // source keeps its failure, and the demuxer's Seek rethrows it first). Only one recovery: the pump ends. Nothing
        // was served, so the resume falls back to the seek gate's resume point (the last video packet handed on, 5 s).
        var logs = new ConcurrentQueue<string>();
        var reader = new TimelineReader(Interleaved(20), Video);
        var failing = TimeSpan.FromSeconds(15);
        var attempts = new ConcurrentQueue<TimeSpan>();
        using var pump = PumpWithSeek(reader, [VideoLane(100), Passthrough(Audio, 20)], t =>
        {
            attempts.Enqueue(t);
            if (t == failing) throw new IOException("the server answered 503");
            throw new SourceFailedException("gave up after 90 s: no response");
        }, logs.Enqueue);
        pump.Start();
        Guard.WaitUntil(() => pump.IsIdle, "the pump blocked on the full audio queue");

        var start = pump.SeekAsync(failing);

        await pump.Exited.WaitAsync(Wait);
        Assert.Equal(failing, await start.WaitAsync(Wait)); // never faults: the pump stopped, so it gets the target
        Assert.Equal([failing, TimeSpan.FromSeconds(5)], attempts); // one resume, not a second
        Assert.Contains(logs, l => l.Contains("staying at 00:00:05", StringComparison.Ordinal));
        Assert.Equal(EndReason.SourceFailed, pump.EndedWith);
        Assert.Equal("gave up after 90 s: no response", pump.EndDetail);
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
    }

    [Fact]
    public async Task A_phantom_reseek_that_fails_still_ends_the_pump()
    {
        // Only a requested seek is recovered: the re-seek of a phantom interrupt failing ends playback, as before.
        var logs = new ConcurrentQueue<string>();
        var reader = new TimelineReader(Interleaved(20), Video) { BlockAt = 25 };
        var attempts = new ConcurrentQueue<TimeSpan>();
        using var pump = PumpWithSeek(reader, [VideoLane(100), Passthrough(Audio, 100)], t =>
        {
            attempts.Enqueue(t);
            throw new IOException("the server answered 503");
        }, logs.Enqueue);
        pump.Start();
        Guard.WaitUntil(() => reader.Blocked, "the reader blocking");

        reader.Interrupt(); // nobody asked for a seek

        await pump.Exited.WaitAsync(Wait);
        Assert.Single(attempts);
        Assert.Equal(EndReason.SourceFailed, pump.EndedWith);
        Assert.Equal("IOException: the server answered 503", pump.EndDetail);
        Assert.DoesNotContain(logs, l => l.Contains("staying at", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_seek_that_fails_after_a_newer_seek_came_in_gives_way_to_it()
    {
        // The seek to 10 s is still in its callback when a seek to 15 s comes in, then fails. The newer seek runs instead
        // of a resume to the old position, and both tasks get its start.
        var logs = new ConcurrentQueue<string>();
        var reader = new TimelineReader(Interleaved(20), Video);
        var first = TimeSpan.FromSeconds(10);
        var attempts = new ConcurrentQueue<TimeSpan>();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var pump = PumpWithSeek(reader, [VideoLane(100), Passthrough(Audio, 20)], t =>
        {
            attempts.Enqueue(t);
            if (t == first)
            {
                entered.Set();
                if (!release.Wait(Wait)) throw new TimeoutException("hang guard: the test never released the seek");
                throw new IOException("the server answered 503");
            }
            reader.Seek(t);
        }, logs.Enqueue);
        pump.Start();
        Guard.WaitUntil(() => pump.IsIdle, "the pump blocked on the full audio queue");

        var older = pump.SeekAsync(first);
        Assert.True(entered.Wait(Wait), "hung: the first seek's callback");
        var newer = pump.SeekAsync(TimeSpan.FromSeconds(15));
        release.Set();

        Assert.Equal(TimeSpan.FromSeconds(14), await newer.WaitAsync(Wait));
        Assert.Equal(TimeSpan.FromSeconds(14), await older.WaitAsync(Wait));
        Assert.Equal([first, TimeSpan.FromSeconds(15)], attempts); // no resume to the old position in between
        Assert.DoesNotContain(logs, l => l.Contains("staying at", StringComparison.Ordinal));
        Assert.Equal(TimeSpan.FromSeconds(14), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Null(pump.EndedWith);
    }

    [Fact]
    public async Task Seek_after_dispose_or_failure_completes_with_the_target()
    {
        var reader = new FakeReader([Packet(Video, 0)]) { FailAtEnd = new InvalidOperationException("boom") };
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 10)], seek: _ => { });
        pump.Start();
        await pump.Exited.WaitAsync(Wait);
        Assert.Equal(EndReason.SourceFailed, pump.EndedWith);

        Assert.Equal(TimeSpan.FromSeconds(3), await pump.SeekAsync(TimeSpan.FromSeconds(3)).WaitAsync(Wait));
        Assert.Equal(EndReason.SourceFailed, pump.EndedWith); // terminal: a seek does not revive it

        var blocked = new TimelineReader(Interleaved(10), Video) { BlockAt = 3 };
        var other = SeekablePump(blocked, [VideoLane(10)]);
        other.Start();
        Guard.WaitUntil(() => blocked.Blocked, "the reader blocking");
        var pending = other.SeekAsync(TimeSpan.FromSeconds(100)); // completes whether or not the start was found first
        other.Dispose();
        blocked.Release();
        await pending.WaitAsync(Wait); // never hangs
    }

    [Fact]
    public async Task Dispose_unblocks_a_full_pump_and_pending_readers()
    {
        var exited = 0;
        var packets = Enumerable.Range(0, 50).Select(i => Packet(Video, i));
        // No end of stream: once the audio consumer waits, the soft budget lets the pump overflow all the video, and an
        // end would then end the audio lane too. Blocked at the end instead, only Dispose can answer the audio read.
        using var release = new ManualResetEventSlim();
        var reader = new FakeReader(packets) { BlockAtEnd = release };
        var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 5), Passthrough(Audio, 5)],
            overflowLimitBytes: 0, onExit: () => Interlocked.Increment(ref exited));
        pump.Start();
        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting for room");

        var pendingAudio = pump.ReadAsync(Audio);
        Guard.WaitUntil(() => reader.BlockedAtEnd || pump.IsIdle, "the pump settling with the audio read waiting");
        Assert.False(pendingAudio.IsCompleted);

        pump.Dispose();

        Assert.Null(await pendingAudio.WaitAsync(Wait));
        release.Set(); // what disposing the byte source does to a blocked read
        Guard.Completed(pump.Exited, "the pump thread exiting");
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
        Guard.Completed(pump.Exited, "the pump thread exiting");
        Assert.Equal(1, Volatile.Read(ref exited));
    }

    internal const int OtherAudio = 2;

    /// <summary><see cref="Interleaved"/> with a second audio track (stream 2) beside the first, as a multi-language file.</summary>
    private static List<DemuxPacket> TwoAudioTracks(int seconds, bool withVideo = true)
    {
        var packets = new List<DemuxPacket>();
        for (int ms = 0; ms < seconds * 1000; ms += 250)
        {
            if (withVideo && ms % 500 == 0) packets.Add(Frame(Video, ms, 500, keyframe: ms % 2000 == 0));
            packets.Add(Frame(Audio, ms, 250, keyframe: true));
            packets.Add(Frame(OtherAudio, ms, 250, keyframe: true));
        }
        return packets;
    }

    [Fact]
    public async Task Audio_lane_swap_takes_effect_at_the_next_seek_and_runs_on_the_pump_thread_before_its_seek()
    {
        var reader = new TimelineReader(TwoAudioTracks(20), Video);
        var calls = new ConcurrentQueue<string>();
        using var pump = new PacketPump(
            reader.TryRead, [VideoLane(4), Passthrough(Audio, 4)],
            seek: t => { calls.Enqueue($"seek on {Thread.CurrentThread.Name}"); reader.Seek(t); },
            interrupt: reader.Interrupt, clearInterrupt: reader.ClearInterrupt,
            laneReplaced: s => calls.Enqueue($"lane {s.Index} on {Thread.CurrentThread.Name}"));
        pump.Start();
        Assert.Equal(Audio, (await pump.ReadAsync(Audio).WaitAsync(Wait))!.StreamIndex);

        pump.ReplaceAudioLaneOnNextSeek(Passthrough(OtherAudio, 4));
        // Staged only: without a seek the lane plays on as it was.
        for (int i = 0; i < 8; i++)
        {
            var sample = (await pump.ReadAsync(Audio).WaitAsync(Wait))!;
            Assert.Equal(Audio, sample.StreamIndex);
            Assert.Equal(0, sample.Generation);
        }
        Assert.Empty(calls);

        var actual = await pump.SeekAsync(TimeSpan.FromSeconds(9)).WaitAsync(Wait);
        Assert.Equal(TimeSpan.FromSeconds(8), actual);
        Assert.Equal(["lane 2 on Marquee packet pump", "seek on Marquee packet pump"], calls.ToArray());
        var video = (await pump.ReadAsync(Video).WaitAsync(Wait))!;
        Assert.True(video.IsKeyframe && video.Timestamp == actual, $"first video at {video.Timestamp}");
        var audio = new List<PumpSample>();
        for (int i = 0; i < 12; i++) audio.Add((await pump.ReadAsync(Audio).WaitAsync(Wait))!); // the lane keeps its key
        Assert.All(audio, s => Assert.Equal(OtherAudio, s.StreamIndex));
        Assert.All(audio, s => Assert.Equal(pump.Generation, s.Generation));
        Assert.Equal(actual, audio[0].Timestamp);

        // A plain seek later keeps the new track; no second swap.
        await pump.SeekAsync(TimeSpan.FromSeconds(3)).WaitAsync(Wait);
        Assert.Equal(OtherAudio, (await pump.ReadAsync(Audio).WaitAsync(Wait))!.StreamIndex);
        Assert.Single(calls, c => c.StartsWith("lane", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_lane_staged_while_a_seek_is_in_flight_waits_for_the_next_seek()
    {
        // Starting #1's seek is still running (held in its callback, then interrupted and retried, as behind a stall) when
        // SwitchStreamsRequested stages the new lane: the swap must not land in that seek's generation, or the old
        // descriptor would be served the new track.
        var reader = new TimelineReader(TwoAudioTracks(20), Video);
        using var hold = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        int seeks = 0;
        using var pump = new PacketPump(
            reader.TryRead, [VideoLane(4), Passthrough(Audio, 4)],
            seek: t =>
            {
                if (Interlocked.Increment(ref seeks) == 1)
                {
                    entered.Set();
                    Assert.True(hold.Wait(Wait), "hung: the held seek");
                    throw new ReadInterruptedException(); // the pump retries the same seek
                }
                reader.Seek(t);
            },
            interrupt: reader.Interrupt, clearInterrupt: reader.ClearInterrupt);
        pump.Start();

        var first = pump.SeekAsync(TimeSpan.FromSeconds(9));
        Assert.True(entered.Wait(Wait), "hung: the first seek's callback");
        pump.ReplaceAudioLaneOnNextSeek(Passthrough(OtherAudio, 4));
        hold.Set();
        Assert.Equal(TimeSpan.FromSeconds(8), await first.WaitAsync(Wait));
        int firstGeneration = pump.Generation;
        for (int i = 0; i < 8; i++)
            Assert.Equal(Audio, (await pump.ReadAsync(Audio, firstGeneration).WaitAsync(Wait)).Sample!.StreamIndex);

        Assert.Equal(TimeSpan.FromSeconds(8), await pump.SeekAsync(TimeSpan.FromSeconds(9)).WaitAsync(Wait));
        for (int i = 0; i < 8; i++)
            Assert.Equal(OtherAudio, (await pump.ReadAsync(Audio, pump.Generation).WaitAsync(Wait)).Sample!.StreamIndex);
    }

    [Fact]
    public async Task Audio_only_swap_moves_the_seek_anchor_to_the_new_track()
    {
        var logs = new ConcurrentQueue<string>();
        var reader = new TimelineReader(TwoAudioTracks(20, withVideo: false), videoStream: null);
        using var pump = SeekablePump(reader, [Passthrough(Audio, 4)], log: logs.Enqueue);
        pump.Start();
        Assert.Equal(Audio, (await pump.ReadAsync(Audio).WaitAsync(Wait))!.StreamIndex);

        pump.ReplaceAudioLaneOnNextSeek(Passthrough(OtherAudio, 4));
        var actual = await pump.SeekAsync(TimeSpan.FromSeconds(7)).WaitAsync(Wait);

        Assert.Equal(TimeSpan.FromSeconds(7), actual); // the first sample of the new track that doesn't end by the target
        var sample = (await pump.ReadAsync(Audio).WaitAsync(Wait))!;
        Assert.Equal((OtherAudio, actual), (sample.StreamIndex, sample.Timestamp));
        Assert.DoesNotContain(logs, l => l.Contains("no start after seeking", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_seek_with_an_audio_lane_swap_on_an_audio_only_file_resumes_at_the_served_position()
    {
        // Audio only, with a swap bound to the seek that fails. The swap is applied before the seek callback, and it makes
        // the seek gate forget the old track, so the gate's resume point would be 0. The old position is what the lane
        // served, taken when the seek was asked for: 3 s. The new track plays on from there.
        var logs = new ConcurrentQueue<string>();
        var reader = new TimelineReader(TwoAudioTracks(20, withVideo: false), videoStream: null);
        var failing = TimeSpan.FromSeconds(15);
        var attempts = new ConcurrentQueue<TimeSpan>();
        using var pump = PumpWithSeek(reader, [Passthrough(Audio, 4)], t =>
        {
            attempts.Enqueue(t);
            if (t == failing) throw new IOException("the server answered 503");
            reader.Seek(t);
        }, logs.Enqueue);
        pump.Start();
        TimeSpan served = default;
        for (int i = 0; i < 13; i++) served = (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp; // 0 to 3 s
        Assert.Equal(TimeSpan.FromSeconds(3), served);

        pump.ReplaceAudioLaneOnNextSeek(Passthrough(OtherAudio, 4));
        var start = await pump.SeekAsync(failing).WaitAsync(Wait);

        Assert.Equal(served, start); // audio starts exactly where it was (no trim needed: a sample starts at 3 s)
        Assert.Equal([failing, served], attempts);
        Assert.Contains("seek to 00:00:15 failed (the server answered 503); staying at 00:00:03", logs);
        var sample = (await pump.ReadAsync(Audio).WaitAsync(Wait))!;
        Assert.Equal((OtherAudio, served, pump.Generation), (sample.StreamIndex, sample.Timestamp, sample.Generation));
        Assert.Null(pump.EndedWith);
    }

    [Fact]
    public void Replacing_the_audio_lane_is_refused_without_a_seek_a_single_audio_lane_or_for_video()
    {
        var packets = TwoAudioTracks(2);
        using var cannotSeek = new PacketPump(new TimelineReader(packets, Video).TryRead, [VideoLane(4), Passthrough(Audio, 4)]);
        Assert.Throws<NotSupportedException>(() => cannotSeek.ReplaceAudioLaneOnNextSeek(Passthrough(OtherAudio, 4)));

        var reader = new TimelineReader(packets, Video);
        using var twoAudio = SeekablePump(reader, [VideoLane(4), Passthrough(Audio, 4), Passthrough(OtherAudio, 4)]);
        Assert.Throws<InvalidOperationException>(() => twoAudio.ReplaceAudioLaneOnNextSeek(Passthrough(3, 4)));

        using var pump = SeekablePump(new TimelineReader(packets, Video), [VideoLane(4), Passthrough(Audio, 4)]);
        Assert.Throws<ArgumentException>(() => pump.ReplaceAudioLaneOnNextSeek(VideoLane(4)));
        Assert.Throws<ArgumentException>(() => pump.ReplaceAudioLaneOnNextSeek(Passthrough(Video, 4))); // the video lane's stream
        pump.ReplaceAudioLaneOnNextSeek(Passthrough(OtherAudio, 4));
        pump.ReplaceAudioLaneOnNextSeek(null); // drops it
    }

    private const int Subtitle = 3;

    /// <summary>A sink lane (a subtitle track): its packets go straight to <paramref name="sink"/>, never to a queue.</summary>
    private static PumpStream SinkLane(int index, Action<DemuxPacket, int> sink) => PumpStream.ForSink(index, sink);

    [Fact]
    public async Task A_sink_lane_is_fed_on_the_pump_thread_and_never_queues_starves_or_holds_up_the_end()
    {
        var fed = new ConcurrentQueue<(TimeSpan Timestamp, string? Thread)>();
        // Video fills up while audio holds a packet. An empty sink must not count as starving: the pump stops reading
        // (backpressure) instead of overflowing the video queue for it.
        var packets = new[] { Packet(Audio, 0), Packet(Subtitle, 1) }.Concat(Enumerable.Range(2, 50).Select(i => Packet(Video, i)));
        var reader = new FakeReader(packets);
        using var pump = new PacketPump(
            reader.TryRead, [Passthrough(Video, 10), Passthrough(Audio, 10), SinkLane(Subtitle, (p, _) => fed.Enqueue((p.Timestamp, Thread.CurrentThread.Name)))]);
        pump.Start();

        Guard.WaitUntil(() => pump.IsIdle, "the pump waiting for room");
        Assert.Equal(13, reader.Reads); // audio, the subtitle, 10 video queued, and the 11th video packet held
        Assert.Equal([(TimeSpan.FromMilliseconds(1), "Marquee packet pump")], fed.ToArray());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => pump.ReadAsync(Subtitle)); // not a lane anyone reads

        for (int i = 2; i < 52; i++) Assert.Equal(TimeSpan.FromMilliseconds(i), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
        Assert.NotNull(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Null(await pump.ReadAsync(Audio).WaitAsync(Wait));
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
    }

    [Fact]
    public async Task A_sink_that_throws_skips_that_packet_only()
    {
        var logs = new ConcurrentQueue<string>();
        var fed = new ConcurrentQueue<TimeSpan>();
        var reader = new FakeReader([Packet(Subtitle, 0), Packet(Video, 1), Packet(Subtitle, 2), Packet(Video, 3)]);
        using var pump = new PacketPump(reader.TryRead, [Passthrough(Video, 10), SinkLane(Subtitle, (p, _) =>
        {
            if (p.Timestamp == TimeSpan.Zero) throw new InvalidOperationException("a broken subtitle decoder");
            fed.Enqueue(p.Timestamp);
        })], log: logs.Enqueue);
        pump.Start();

        Assert.Equal(TimeSpan.FromMilliseconds(1), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(3), (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp);
        Assert.Null(await pump.ReadAsync(Video).WaitAsync(Wait));
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
        Assert.Equal([TimeSpan.FromMilliseconds(2)], fed.ToArray());
        Assert.Contains(logs, l => l.Contains("a broken subtitle decoder", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_sink_gets_the_generation_its_packet_was_checked_in()
    {
        // D4: the sink requests a seek while it handles its packet, as a seek from another thread can land at that moment. The
        // generation it was handed is the one the pump checked the packet in, not the pump's (already bumped) generation.
        var packets = Interleaved(4);
        packets.Insert(1, Frame(Subtitle, 0, 500, keyframe: true));
        var reader = new TimelineReader(packets, Video);
        var seen = new TaskCompletionSource<(int Given, int Before, int After)>(TaskCreationOptions.RunContinuationsAsynchronously);
        PacketPump? self = null;
        using var pump = SeekablePump(reader, [VideoLane(4), Passthrough(Audio, 4), SinkLane(Subtitle, (packet, generation) =>
        {
            if (seen.Task.IsCompleted) return;
            var before = self!.Generation;
            _ = self.SeekAsync(TimeSpan.FromSeconds(2)); // not awaited: it completes on the pump thread, after this returns
            seen.TrySetResult((generation, before, self.Generation));
        })]);
        self = pump;
        pump.Start();

        var (given, before, after) = await Guard.ResultAsync(seen.Task, "the sink's first packet");

        Assert.Equal(before, given);
        Assert.True(after > given, $"the pump's generation {after} after the seek, the packet's {given}");
    }

    [Fact]
    public void A_pump_needs_a_lane_besides_its_sinks()
    {
        var reader = new FakeReader([]);
        Assert.Throws<ArgumentException>(() => new PacketPump(reader.TryRead, [SinkLane(Subtitle, (_, _) => { })]));
    }

    [Fact]
    public async Task A_sink_lane_stays_through_an_audio_lane_swap_and_is_fed_from_the_seek_on()
    {
        // Two audio tracks plus a subtitle packet every second. A sink is not an audio lane: the swap still sees exactly one.
        var packets = TwoAudioTracks(20);
        for (int s = 19; s >= 0; s--)
            // Right after that second's first packet (a video keyframe at even seconds), so a seek to it reads the subtitle too.
            packets.Insert(packets.FindIndex(p => p.Timestamp == TimeSpan.FromSeconds(s)) + 1, Frame(Subtitle, s * 1000, 500, keyframe: true));
        var reader = new TimelineReader(packets, Video);
        var fed = new ConcurrentQueue<(TimeSpan Timestamp, int Generation)>();
        using var pump = new PacketPump(
            reader.TryRead, [VideoLane(4), Passthrough(Audio, 4), SinkLane(Subtitle, (p, generation) => fed.Enqueue((p.Timestamp, generation)))],
            seek: reader.Seek, interrupt: reader.Interrupt, clearInterrupt: reader.ClearInterrupt);
        Assert.Throws<ArgumentException>(() => pump.ReplaceAudioLaneOnNextSeek(Passthrough(Subtitle, 4))); // the sink's stream
        pump.ReplaceAudioLaneOnNextSeek(Passthrough(OtherAudio, 4));
        pump.Start();

        var actual = await pump.SeekAsync(TimeSpan.FromSeconds(9)).WaitAsync(Wait);
        Assert.Equal(TimeSpan.FromSeconds(8), actual);
        for (int i = 0; i < 12; i++) Assert.Equal(OtherAudio, (await pump.ReadAsync(Audio).WaitAsync(Wait))!.StreamIndex);
        Guard.WaitUntil(() => fed.Any(f => f.Generation == 1 && f.Timestamp == TimeSpan.FromSeconds(9)), "the subtitle at 9 s after the seek");
        // From the seek on, the sink is fed in file order from where the demuxer landed.
        var after = fed.Where(f => f.Timestamp >= actual && f.Generation == 1).Select(f => f.Timestamp).ToArray();
        Assert.Equal(TimeSpan.FromSeconds(8), after[0]);
    }

    // ---- The read position a seek hands out (M8 final wave, item A) ----

    /// <summary>
    /// A subtitle packet at each of the first <paramref name="seconds"/> whole seconds, just before that second's first packet
    /// (a video keyframe at even seconds).
    /// </summary>
    private static List<DemuxPacket> WithSubtitles(List<DemuxPacket> packets, int seconds)
    {
        for (int s = seconds - 1; s >= 0; s--)
        {
            int at = packets.FindIndex(p => p.Timestamp == TimeSpan.FromSeconds(s));
            packets.Insert(at, Frame(Subtitle, s * 1000, 500, keyframe: true));
        }
        return packets;
    }

    private static int IndexOf(List<DemuxPacket> packets, int stream, int seconds) =>
        packets.FindIndex(p => p.StreamIndex == stream && p.Timestamp == TimeSpan.FromSeconds(seconds));

    [Fact]
    public async Task A_seek_hands_out_the_latest_subtitle_time_its_sinks_got_before_it()
    {
        var packets = WithSubtitles(Interleaved(20), 20);
        // The read stalls just before the subtitle at 6 s: the sink got the ones at 0 to 5 s.
        var reader = new TimelineReader(packets, Video) { BlockAt = IndexOf(packets, Subtitle, 6) };
        using var pump = SeekablePump(reader, [VideoLane(100), Passthrough(Audio, 100), SinkLane(Subtitle, (_, _) => { })]);
        pump.Start();
        Guard.WaitUntil(() => reader.Blocked, "the read stalling before the subtitle at 6 s");

        var start = await Guard.ResultAsync(pump.SeekToAsync(TimeSpan.FromSeconds(12)), "the seek to 12 s");

        Assert.Equal(new PumpStart(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(5)), start);
    }

    [Fact]
    public async Task A_subtitle_packet_read_but_dropped_as_pre_seek_does_not_count()
    {
        // No interrupt: the seek bumps the generation while the read stays blocked on the subtitle at 6 s, then the released
        // read returns it in the old generation. The sink never gets it, so it must not count, or a clear read that way would
        // hide the gap after it.
        var packets = WithSubtitles(Interleaved(20), 20);
        var reader = new TimelineReader(packets, Video) { BlockAt = IndexOf(packets, Subtitle, 6) };
        var fed = new ConcurrentQueue<(TimeSpan Timestamp, int Generation)>();
        using var pump = new PacketPump(
            reader.TryRead, [VideoLane(100), Passthrough(Audio, 100), SinkLane(Subtitle, (p, g) => fed.Enqueue((p.Timestamp, g)))],
            seek: reader.Seek);
        pump.Start();
        Guard.WaitUntil(() => reader.Blocked, "the read stalling on the subtitle at 6 s");

        var seek = pump.SeekToAsync(TimeSpan.FromSeconds(12));
        reader.Release();
        var start = await Guard.ResultAsync(seek, "the seek to 12 s");

        Assert.Equal(new PumpStart(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(5)), start);
        Assert.Contains(reader.Seeks, t => t == TimeSpan.FromSeconds(12)); // so the 6 s packet was read before the seek ran
        Assert.DoesNotContain(fed, f => f.Timestamp == TimeSpan.FromSeconds(6) && f.Generation == 0);
    }

    [Fact]
    public async Task A_generation_whose_sinks_got_nothing_hands_out_no_read_position()
    {
        // Subtitles only in the first 4 s: after the seek to 12 s the sink gets nothing, so the next seek has no read position,
        // although an older generation had one.
        var packets = WithSubtitles(Interleaved(20), 4);
        var reader = new TimelineReader(packets, Video);
        using var pump = SeekablePump(reader, [VideoLane(100), Passthrough(Audio, 100), SinkLane(Subtitle, (_, _) => { })]);
        pump.Start();

        var first = await Guard.ResultAsync(pump.SeekToAsync(TimeSpan.FromSeconds(12)), "the seek to 12 s");
        Assert.Equal(TimeSpan.FromSeconds(12), first.Start);
        var second = await Guard.ResultAsync(pump.SeekToAsync(TimeSpan.FromSeconds(4)), "the seek to 4 s");

        Assert.Equal(new PumpStart(TimeSpan.FromSeconds(4), null), second);
    }

    [Fact]
    public async Task A_retargeted_seek_keeps_the_later_read_position_of_the_generations_it_left()
    {
        // The read stalls before the subtitle at 6 s (the sink got 0 to 5 s). The seek to 2 s lands one packet early, on the
        // subtitle at 2 s, which the sink gets, then stalls before the keyframe, so its start is unknown. Retargeted to 16 s,
        // it hands out 5 s: the later of what either generation delivered before it landed.
        var packets = WithSubtitles(Interleaved(20), 20);
        var reader = new TimelineReader(packets, Video) { BlockAt = IndexOf(packets, Subtitle, 6), LandEarlyBy = 1 };
        var fed = new ConcurrentQueue<(TimeSpan Timestamp, int Generation)>();
        using var pump = SeekablePump(
            reader, [VideoLane(100), Passthrough(Audio, 100), SinkLane(Subtitle, (p, g) => fed.Enqueue((p.Timestamp, g)))]);
        pump.Start();
        Guard.WaitUntil(() => reader.Blocked, "the read stalling before the subtitle at 6 s");

        reader.BlockAt = IndexOf(packets, Video, 2);
        var seek = pump.SeekToAsync(TimeSpan.FromSeconds(2));
        Guard.WaitUntil(() => fed.Any(f => f.Generation == 1 && f.Timestamp == TimeSpan.FromSeconds(2)) && reader.Blocked,
            "the subtitle at 2 s delivered after the seek, and the read stalling before its keyframe");
        Assert.True(pump.TryRetarget(TimeSpan.FromSeconds(16)));
        var start = await Guard.ResultAsync(seek, "the retargeted seek to 16 s");

        Assert.Equal(new PumpStart(TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(5)), start);
    }

    // ---- Retargeting (M4) ----

    /// <summary>
    /// A read held inside a seek callback, like a demuxer seek stuck behind a server that stopped responding. The tests
    /// never call <see cref="Release"/>: only an interrupt ends a wait (with <see cref="ReadInterruptedException"/>), and the
    /// interrupt is kept until <see cref="Clear"/>, like a sticky source's, so entered again after the pump cleared it, it
    /// holds again. The wait's own timeout is only a hang guard.
    /// </summary>
    internal sealed class SeekHold
    {
        private readonly object _gate = new();
        private bool _interrupted;
        private bool _released;
        private int _waiting;
        private int _entered;

        /// <summary>Whether the hold was opened (the server answered). Never, in these tests.</summary>
        public bool Released { get { lock (_gate) return _released; } }

        /// <summary>Opens the hold for good: a waiting read returns normally. Unused by the retarget tests, by design.</summary>
        public void Release()
        {
            lock (_gate)
            {
                _released = true;
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>How many times a callback entered the hold.</summary>
        public int Entered { get { lock (_gate) return _entered; } }

        /// <summary>A callback is waiting in the hold right now.</summary>
        public bool Holding { get { lock (_gate) return _waiting > 0; } }

        public void Interrupt()
        {
            lock (_gate)
            {
                _interrupted = true;
                Monitor.PulseAll(_gate);
            }
        }

        public void Clear()
        {
            lock (_gate) _interrupted = false;
        }

        public void Enter()
        {
            lock (_gate)
            {
                _entered++;
                _waiting++;
                try
                {
                    while (!_interrupted && !_released)
                        if (!Monitor.Wait(_gate, Wait)) throw new TimeoutException("hang guard: the held seek was never interrupted");
                    if (_interrupted) throw new ReadInterruptedException();
                }
                finally
                {
                    _waiting--;
                }
            }
        }
    }

    /// <summary>A seekable pump whose interrupts reach both <paramref name="reader"/> and <paramref name="hold"/>.</summary>
    internal static PacketPump HeldSeekPump(
        TimelineReader reader, IReadOnlyList<PumpStream> streams, SeekHold hold, Action<TimeSpan> seek, Action<string>? log = null) =>
        new(reader.TryRead, streams, log: log, seek: seek,
            interrupt: () =>
            {
                reader.Interrupt();
                hold.Interrupt();
            },
            clearInterrupt: () =>
            {
                reader.ClearInterrupt();
                hold.Clear();
            });

    [Fact]
    public async Task A_retarget_while_the_first_seek_is_stalled_lands_on_the_second_target()
    {
        // The seek to 41 s is held in its callback by a read that is never released (only an interrupt ends it, and taken
        // again it would hold again). So the 41 s seek's task can only complete by the retarget replacing it: with 23 s's start.
        var first = TimeSpan.FromSeconds(41);
        var second = TimeSpan.FromSeconds(23);
        var reader = new TimelineReader(Interleaved(60), Video);
        var hold = new SeekHold();
        var attempts = new ConcurrentQueue<TimeSpan>();
        using var pump = HeldSeekPump(reader, [VideoLane(100), Passthrough(Audio, 100)], hold, t =>
        {
            attempts.Enqueue(t);
            if (t == first) hold.Enter();
            reader.Seek(t);
        });
        pump.Start();
        int generation = pump.Generation;

        var seek = pump.SeekAsync(first);
        Guard.WaitUntil(() => hold.Holding, "the first seek held in its callback");

        Assert.True(pump.TryRetarget(second));

        Assert.Equal(TimeSpan.FromSeconds(22), await seek.WaitAsync(Wait)); // the keyframe at or before 23 s; never 40 s
        Assert.Equal([first, second], attempts);
        Assert.Equal([second], reader.Seeks); // the demuxer never got to the first target
        Assert.Equal(1, hold.Entered); // the hold was left by the retarget's interrupt only, and never entered again
        Assert.False(hold.Released); // still held: the first target's read never got through
        Assert.Equal(generation + 2, pump.Generation); // the seek's, then the retarget's
        var video = (await pump.ReadAsync(Video, pump.Generation).WaitAsync(Wait)).Sample!;
        Assert.True(video.IsKeyframe);
        Assert.Equal((TimeSpan.FromSeconds(22), pump.Generation), (video.Timestamp, video.Generation));
        Assert.Equal(TimeSpan.FromSeconds(22), (await pump.ReadAsync(Audio, pump.Generation).WaitAsync(Wait)).Sample!.Timestamp);
        Assert.False(pump.TryRetarget(first)); // landed: nothing to retarget
    }

    [Fact]
    public async Task A_retarget_while_the_read_after_the_first_seek_is_stalled_lands_on_the_second_target()
    {
        // The demuxer seek to 41 s succeeded, but the read of its keyframe never returns: no seek is pending any more, and
        // the start is still unknown. Small queues, so nothing reads ahead as far as the blocked packet after the retarget.
        var first = TimeSpan.FromSeconds(41);
        var second = TimeSpan.FromSeconds(23);
        var packets = Interleaved(60);
        var reader = new TimelineReader(packets, Video)
        {
            BlockAt = packets.FindIndex(p => p.StreamIndex == Video && p.Timestamp == TimeSpan.FromSeconds(40)),
        };
        using var pump = SeekablePump(reader, [VideoLane(10), Passthrough(Audio, 10)]);
        pump.Start();
        int generation = pump.Generation;

        var seek = pump.SeekAsync(first);
        Guard.WaitUntil(() => reader.Blocked && reader.Seeks.Count == 1, "the read after the first seek blocking");

        Assert.True(pump.TryRetarget(second));

        Assert.Equal(TimeSpan.FromSeconds(22), await seek.WaitAsync(Wait));
        Assert.Equal([first, second], reader.Seeks);
        Assert.Equal(generation + 2, pump.Generation);
        var video = (await pump.ReadAsync(Video, pump.Generation).WaitAsync(Wait)).Sample!;
        Assert.True(video.IsKeyframe);
        Assert.Equal((TimeSpan.FromSeconds(22), pump.Generation), (video.Timestamp, video.Generation));
    }

    [Fact]
    public async Task Retarget_after_the_start_is_known_returns_false_and_keeps_the_generation()
    {
        var reader = new TimelineReader(Interleaved(60), Video);
        using var pump = SeekablePump(reader, [VideoLane(100), Passthrough(Audio, 100)]);
        Assert.False(pump.TryRetarget(TimeSpan.FromSeconds(23))); // no seek at all
        using var cannotSeek = new PacketPump(new FakeReader([]).TryRead, [Passthrough(Video, 4)]);
        Assert.False(cannotSeek.TryRetarget(TimeSpan.FromSeconds(23)));
        pump.Start();
        Assert.Equal(TimeSpan.FromSeconds(40), await pump.SeekAsync(TimeSpan.FromSeconds(41)).WaitAsync(Wait));
        int generation = pump.Generation;
        int interrupts = reader.Interrupts;

        Assert.False(pump.TryRetarget(TimeSpan.FromSeconds(23)));

        Assert.Equal(generation, pump.Generation);
        Assert.Equal(interrupts, reader.Interrupts); // not even an interrupt, which would be a phantom
        Assert.Equal([TimeSpan.FromSeconds(41)], reader.Seeks);
        var video = (await pump.ReadAsync(Video, generation).WaitAsync(Wait)).Sample!;
        Assert.True(video.IsKeyframe);
        Assert.Equal(TimeSpan.FromSeconds(40), video.Timestamp);
    }

    [Fact]
    public async Task Retarget_is_refused_for_a_seek_bound_to_a_lane_swap()
    {
        // Refused while the swap is bound (the pump isn't running, so nothing took the seek), and still refused once the pump
        // applied it and the seek is held in its callback: that generation is the new track's.
        var first = TimeSpan.FromSeconds(9);
        var second = TimeSpan.FromSeconds(15);
        var reader = new TimelineReader(TwoAudioTracks(20), Video);
        var hold = new SeekHold();
        var lanes = new ConcurrentQueue<int>();
        using var pump = new PacketPump(
            reader.TryRead, [VideoLane(4), Passthrough(Audio, 4)],
            seek: t =>
            {
                if (t == first) hold.Enter();
                reader.Seek(t);
            },
            interrupt: () =>
            {
                reader.Interrupt();
                hold.Interrupt();
            },
            clearInterrupt: () =>
            {
                reader.ClearInterrupt();
                hold.Clear();
            },
            laneReplaced: s => lanes.Enqueue(s.Index));
        pump.ReplaceAudioLaneOnNextSeek(Passthrough(OtherAudio, 4));
        var seek = pump.SeekAsync(first);
        int generation = pump.Generation;
        int interrupts = reader.Interrupts;

        Assert.False(pump.TryRetarget(second));
        Assert.Equal((generation, interrupts), (pump.Generation, reader.Interrupts));

        pump.Start();
        Guard.WaitUntil(() => hold.Holding, "the swapping seek held in its callback");
        Assert.Equal([OtherAudio], lanes); // applied before the callback

        Assert.False(pump.TryRetarget(second));
        Assert.Equal((generation, interrupts), (pump.Generation, reader.Interrupts));
        Assert.True(hold.Holding);

        // The caller queues instead: a seek of its own replaces the held one, and both tasks get its start.
        Assert.Equal(TimeSpan.FromSeconds(14), await pump.SeekAsync(second).WaitAsync(Wait));
        Assert.Equal(TimeSpan.FromSeconds(14), await seek.WaitAsync(Wait));
        var audio = (await pump.ReadAsync(Audio, pump.Generation).WaitAsync(Wait)).Sample!;
        Assert.Equal((OtherAudio, TimeSpan.FromSeconds(14)), (audio.StreamIndex, audio.Timestamp));
    }

    [Fact]
    public async Task Retarget_is_refused_for_a_resume_seek_or_a_phantom_reseek()
    {
        // A resume seek (the failed seek's recovery to the old position) held in its callback: refused.
        var reader = new TimelineReader(Interleaved(20), Video);
        var failing = TimeSpan.FromSeconds(15);
        var hold = new SeekHold();
        using var pump = HeldSeekPump(reader, [VideoLane(100), Passthrough(Audio, 20)], hold, t =>
        {
            if (t == failing) throw new IOException("the server answered 503");
            if (t == TimeSpan.FromSeconds(2.5)) hold.Enter(); // the resume seek, to what was served
            reader.Seek(t);
        });
        pump.Start();
        Guard.WaitUntil(() => pump.IsIdle, "the pump blocked on the full audio queue");
        for (int i = 0; i < 6; i++) await pump.ReadAsync(Video).WaitAsync(Wait); // 0 to 2.5 s served
        var failed = pump.SeekAsync(failing);
        Guard.WaitUntil(() => hold.Holding, "the resume seek held in its callback");
        int generation = pump.Generation;
        int interrupts = reader.Interrupts;

        Assert.False(pump.TryRetarget(TimeSpan.FromSeconds(5)));
        Assert.Equal((generation, interrupts), (pump.Generation, reader.Interrupts));
        Assert.Equal(TimeSpan.FromSeconds(4), await pump.SeekAsync(TimeSpan.FromSeconds(5)).WaitAsync(Wait)); // queued instead
        Assert.Equal(TimeSpan.FromSeconds(4), await failed.WaitAsync(Wait));

        // A phantom re-seek while a seek's start is still unknown, held in its callback: refused.
        var packets = Interleaved(20);
        var blocked = new TimelineReader(packets, Video)
        {
            BlockAt = packets.FindIndex(p => p.StreamIndex == Video && p.Timestamp == TimeSpan.FromSeconds(8)),
        };
        var phantomHold = new SeekHold();
        int calls = 0;
        using var other = HeldSeekPump(blocked, [VideoLane(10), Passthrough(Audio, 10)], phantomHold, t =>
        {
            if (Interlocked.Increment(ref calls) == 2) phantomHold.Enter(); // the phantom's re-seek
            blocked.Seek(t);
        });
        other.Start();
        var seek = other.SeekAsync(TimeSpan.FromSeconds(9));
        Guard.WaitUntil(() => blocked.Blocked && blocked.Seeks.Count == 1, "the read after the seek blocking");
        blocked.Interrupt(); // nobody asked for a seek
        Guard.WaitUntil(() => phantomHold.Holding, "the phantom re-seek held in its callback");
        generation = other.Generation;
        interrupts = blocked.Interrupts;

        Assert.False(other.TryRetarget(TimeSpan.FromSeconds(5)));
        Assert.Equal((generation, interrupts), (other.Generation, blocked.Interrupts));
        Assert.Equal(TimeSpan.FromSeconds(4), await other.SeekAsync(TimeSpan.FromSeconds(5)).WaitAsync(Wait));
        Assert.Equal(TimeSpan.FromSeconds(4), await seek.WaitAsync(Wait));
    }

    // ---- Timestamp jumps ----

    [Fact]
    public async Task A_bogus_timestamp_jump_does_not_end_the_lane()
    {
        // One corrupt video packet at +3 h in the middle of 30 s. Only audio is read, so video fills and the overflow
        // budget runs out: real pressure, the state in which a stale lane is ended. Were the demux position to take the
        // +3 h, audio would look hours stale and be ended at once; it must play to its real end instead.
        var logs = new ConcurrentQueue<string>();
        var packets = Interleaved(30);
        var bogus = Frame(Video, 3 * 60 * 60 * 1000, 500, keyframe: false);
        packets.Insert(packets.FindIndex(p => p.StreamIndex == Video && p.Timestamp == TimeSpan.FromSeconds(15)) + 1, bogus);
        var reader = new TimelineReader(packets, Video);
        using var pump = SeekablePump(reader, [VideoLane(2), Passthrough(Audio, 2)], overflowLimitBytes: 1000, log: logs.Enqueue);
        pump.Start();

        var audio = new List<TimeSpan>();
        while (await pump.ReadAsync(Audio).WaitAsync(Wait) is { } sample) audio.Add(sample.Timestamp);

        Assert.Equal(packets.Where(p => p.StreamIndex == Audio).Select(p => p.Timestamp), audio);
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
        Assert.Equal(0, Count(logs, "ended"));
        var jump = Assert.Single(logs, l => l.Contains("jump", StringComparison.Ordinal));
        Assert.Contains("stream 0", jump);

        // The bogus packet itself was delivered, in file order.
        var video = new List<TimeSpan>();
        while (await pump.ReadAsync(Video).WaitAsync(Wait) is { } sample) video.Add(sample.Timestamp);
        Assert.Equal(packets.Where(p => p.StreamIndex == Video).Select(p => p.Timestamp), video);
    }

    [Fact]
    public async Task A_bogus_first_packet_of_a_lane_after_a_seek_does_not_end_the_other_lane()
    {
        // A seek resets every lane, so the audio lane has no last timestamp when its first packet after the seek comes in
        // at +3 h. It is measured against the demux position (the video keyframe at 30 s) instead. Only video is read, so
        // audio fills and the overflow budget runs out: were the demux position to take the +3 h, video would look hours
        // stale and be ended under that pressure, and the picture would stop until the next seek.
        var logs = new ConcurrentQueue<string>();
        var packets = Interleaved(60);
        int keyframe = packets.FindIndex(p => p.StreamIndex == Video && p.Timestamp == TimeSpan.FromSeconds(30));
        packets.Insert(keyframe + 1, Frame(Audio, 3 * 60 * 60 * 1000, 250, keyframe: true));
        var reader = new TimelineReader(packets, Video);
        using var pump = SeekablePump(reader, [VideoLane(2), Passthrough(Audio, 2)], overflowLimitBytes: 1000, log: logs.Enqueue);
        pump.Start();

        Assert.Equal(TimeSpan.FromSeconds(30), await pump.SeekAsync(TimeSpan.FromSeconds(30)).WaitAsync(Wait));
        var video = new List<TimeSpan>();
        while (await pump.ReadAsync(Video).WaitAsync(Wait) is { } sample) video.Add(sample.Timestamp);

        Assert.Equal(
            packets.Where(p => p.StreamIndex == Video && p.Timestamp >= TimeSpan.FromSeconds(30)).Select(p => p.Timestamp), video);
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
        Assert.Equal(0, Count(logs, "ended"));
        var jump = Assert.Single(logs, l => l.Contains("jump", StringComparison.Ordinal));
        Assert.Contains("stream 1", jump);
        Assert.Contains("demux at 00:00:30", jump); // the demux position stayed on the real timeline

        // The bogus packet was still delivered, first in the audio lane after the seek.
        Assert.Equal(TimeSpan.FromHours(3), (await pump.ReadAsync(Audio).WaitAsync(Wait))!.Timestamp);
    }

    [Fact]
    public async Task A_jump_is_logged_once_per_lane_until_a_seek()
    {
        // Two bogus video packets in one run: one log line. A seek starts a new generation, and the same jump is logged again.
        var logs = new ConcurrentQueue<string>();
        var packets = Interleaved(20);
        packets.Insert(packets.FindIndex(p => p.StreamIndex == Video && p.Timestamp == TimeSpan.FromSeconds(10)) + 1,
            Frame(Video, 3 * 60 * 60 * 1000, 500, keyframe: false));
        packets.Insert(packets.FindIndex(p => p.StreamIndex == Video && p.Timestamp == TimeSpan.FromSeconds(12)) + 1,
            Frame(Video, 4 * 60 * 60 * 1000, 500, keyframe: false));
        var reader = new TimelineReader(packets, Video);
        using var pump = SeekablePump(reader, [VideoLane(200), Passthrough(Audio, 200)], log: logs.Enqueue);
        pump.Start();

        Guard.WaitUntil(() => pump.EndedWith == EndReason.EndOfMedia, "the first run to the end");
        Assert.Equal(1, Count(logs, "jump"));

        Assert.Equal(TimeSpan.FromSeconds(4), await pump.SeekAsync(TimeSpan.FromSeconds(4)).WaitAsync(Wait));
        Guard.WaitUntil(() => pump.EndedWith == EndReason.EndOfMedia, "the run after the seek to the end");
        Assert.Equal(2, Count(logs, "jump"));
    }
}
