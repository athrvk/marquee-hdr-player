using Marquee.Core.Subtitles;
using Guard = Marquee.Core.Tests.IO.Guard;

namespace Marquee.Core.Tests.Subtitles;

public class ImageStoreTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    /// <summary>One event with one image whose size totals <paramref name="bytes"/> (a 1-entry palette is 4 bytes).</summary>
    private static PictureEvent Ev(int stream, double startS, double? durS, int bytes) =>
        new(stream, S(startS), durS is { } d ? S(d) : null, 1920, 1080,
            [new PictureImage(0, 0, bytes - 4, 1, new byte[bytes - 4], new uint[1])]);

    private static PictureEvent Clear(int stream, double startS) => new(stream, S(startS), null, 1920, 1080, []);

    private static (ImageStore Store, List<string> Log) Make(long cap)
    {
        var log = new List<string>();
        return (new ImageStore(cap, log.Add), log);
    }

    [Fact]
    public void Within_the_cap_everything_is_kept()
    {
        var (store, log) = Make(300);
        store.Put(1, Ev(1, 1, 1, 100));
        store.Put(2, Ev(1, 5, null, 100));
        store.Put(3, Ev(2, 9, null, 100));

        Assert.Equal(300, store.Bytes);
        Assert.Equal(3, store.Count);
        Assert.True(store.TryGet(1, out _) && store.TryGet(2, out _) && store.TryGet(3, out _));
        Assert.Empty(log);
    }

    [Fact]
    public void The_eviction_order_is_ended_then_other_tracks_ahead_then_the_presented_track()
    {
        var (store, log) = Make(300);
        store.SetPlayhead(S(6));
        store.SetPresented(1);

        store.Put(1, Ev(1, 1, 1, 100));      // A: ended at 2 s
        store.Put(2, Ev(1, 5, null, 100));   // B: open
        store.Put(3, Ev(2, 9, null, 100));   // C: other track
        Assert.Equal(3, store.Count);

        store.Put(4, Ev(1, 12, null, 100));  // D: A is dropped (ended); B now ends at D's 12 s
        Assert.False(store.TryGet(1, out _));
        Assert.True(store.TryGet(2, out _));

        store.Put(5, Ev(2, 20, null, 100));  // E: C dropped (B is not ended)
        Assert.False(store.TryGet(3, out _));
        Assert.True(store.TryGet(2, out _));

        store.Put(6, Ev(1, 15, null, 100));  // F: E dropped (other track)
        Assert.False(store.TryGet(5, out _));

        store.Put(7, Ev(1, 18, null, 100));  // G: F dropped, the presented track's farthest ahead
        Assert.False(store.TryGet(6, out _));
        Assert.True(store.TryGet(2, out _) && store.TryGet(4, out _) && store.TryGet(7, out _));

        Assert.Equal(300, store.Bytes);
        Assert.Equal(3, log.Count);
        Assert.Contains("event 3 (stream 2, 9 s)", log[0]);
        Assert.Contains("event 5 (stream 2, 20 s)", log[1]);
        Assert.Contains("event 6 (stream 1, 15 s)", log[2]);
        Assert.All(log, l => Assert.Contains("ahead of the playhead to stay within", l));
        Assert.DoesNotContain(log, l => l.Contains("event 1 "));
    }

    [Fact]
    public void An_open_ended_event_ends_at_the_next_start_on_its_track_clears_included()
    {
        var (store, _) = Make(200);
        store.SetPlayhead(S(10));
        store.SetPresented(1);

        store.Put(1, Ev(1, 1, null, 100));  // open, ends at the clear at 4 s: ended by 10 s
        store.Put(2, Clear(1, 4));          // a clear stores nothing but ends event 1
        store.Put(3, Ev(1, 30, null, 100));
        store.Put(4, Ev(1, 40, null, 100)); // over the cap: tier 1 takes the ended event 1, not the farther ones

        Assert.False(store.TryGet(1, out _));
        Assert.True(store.TryGet(3, out _) && store.TryGet(4, out _));
    }

    [Fact]
    public void An_open_ended_event_without_a_successor_ends_after_60_s()
    {
        // Event 1 starts at 1 s with no successor before 70 s, so it ends at 61 s.
        var (store, _) = Make(200);
        store.SetPresented(1);
        store.SetPlayhead(S(61));
        store.Put(1, Ev(1, 1, null, 100));
        store.Put(2, Ev(1, 70, null, 100));
        store.Put(3, Ev(1, 80, null, 100)); // at 61 s event 1 has ended, so it goes first

        Assert.False(store.TryGet(1, out _));
        Assert.True(store.TryGet(2, out _) && store.TryGet(3, out _));

        // One tick earlier it has not ended, so the presented track's farthest-ahead event (2) goes instead.
        var (store2, _) = Make(200);
        store2.SetPresented(1);
        store2.SetPlayhead(S(61) - TimeSpan.FromTicks(1));
        store2.Put(1, Ev(1, 1, null, 100));
        store2.Put(2, Ev(1, 70, null, 100));
        store2.Put(3, Ev(1, 80, null, 100));
        Assert.True(store2.TryGet(1, out _));
        Assert.False(store2.TryGet(2, out _));

        // With no successor at all the 60 s cap alone applies.
        var (store3, _) = Make(100);
        store3.SetPlayhead(S(61));
        store3.Put(1, Ev(1, 1, null, 100));
        store3.Put(2, Ev(2, 90, null, 100));
        Assert.False(store3.TryGet(1, out _));
        Assert.True(store3.TryGet(2, out _));
    }

    [Fact]
    public void A_refill_puts_the_images_back_under_the_same_id_and_raises_ImagesArrived()
    {
        var (store, _) = Make(200);
        store.SetPresented(1);
        var arrived = new List<long>();
        store.ImagesArrived += arrived.Add;

        store.Put(1, Ev(1, 10, 1, 100));
        store.Put(2, Ev(1, 20, 1, 100));
        store.Put(3, Ev(1, 30, 1, 100)); // the presented track's farthest ahead, excluding the new one: event 2 goes
        Assert.False(store.TryGet(2, out _));

        arrived.Clear();
        store.Put(2, Ev(1, 20, 1, 100)); // refill: back under id 2 (event 3 goes in turn)
        Assert.True(store.TryGet(2, out var back));
        Assert.Equal(S(20), back.Start);
        Assert.Equal([2L], arrived);
    }

    [Fact]
    public void A_put_of_a_present_id_changes_nothing_and_raises_nothing()
    {
        var (store, _) = Make(1000);
        var arrived = new List<long>();
        store.ImagesArrived += arrived.Add;

        var first = Ev(1, 1, 1, 100);
        store.Put(1, first);
        arrived.Clear();
        store.Put(1, Ev(1, 1, 1, 400));

        Assert.Equal(100, store.Bytes);
        Assert.Equal(1, store.Count);
        Assert.True(store.TryGet(1, out var kept));
        Assert.Same(first, kept);
        Assert.Empty(arrived);
    }

    [Fact]
    public void A_clear_is_never_stored()
    {
        var (store, _) = Make(1000);
        var arrived = new List<long>();
        store.ImagesArrived += arrived.Add;
        store.Put(1, Ev(1, 1, 1, 100));
        arrived.Clear();

        store.Put(2, Clear(1, 5));

        Assert.False(store.TryGet(2, out var none));
        Assert.Null(none);
        Assert.Equal(100, store.Bytes);
        Assert.Equal(1, store.Count);
        Assert.Empty(arrived);
    }

    [Fact]
    public void An_event_bigger_than_the_cap_is_not_stored_and_is_logged()
    {
        var (store, log) = Make(100);
        store.Put(1, Ev(1, 1, 1, 50));
        var arrived = new List<long>();
        store.ImagesArrived += arrived.Add;

        store.Put(2, Ev(1, 5, 1, 101));

        Assert.False(store.TryGet(2, out _));
        Assert.True(store.TryGet(1, out _));
        Assert.Equal(50, store.Bytes);
        Assert.Empty(arrived);
        var line = Assert.Single(log);
        Assert.Contains("event 2", line);
    }

    [Fact]
    public void A_throwing_ImagesArrived_handler_does_not_stop_the_others()
    {
        var (store, log) = Make(1000);
        var arrived = new List<(string Handler, long Id)>();
        store.ImagesArrived += id => arrived.Add(("first", id));
        store.ImagesArrived += _ => throw new InvalidOperationException("a broken handler");
        store.ImagesArrived += id => arrived.Add(("third", id));

        store.Put(1, Ev(1, 1, 1, 100)); // does not throw

        Assert.Equal([("first", 1L), ("third", 1L)], arrived);
        Assert.True(store.TryGet(1, out _));
        Assert.Contains(log, l => l.Contains("a broken handler", StringComparison.Ordinal));
    }

    [Fact]
    public void ImagesArrived_is_raised_outside_the_lock()
    {
        var (store, _) = Make(1000);
        var otherThreadSawIt = false;
        // The handler waits for another thread to read the store: it can only finish if the lock is free.
        store.ImagesArrived += id =>
            otherThreadSawIt = Guard.Result(Task.Run(() => store.TryGet(id, out _)), "TryGet from another thread inside ImagesArrived");

        store.Put(1, Ev(1, 1, 1, 100));

        Assert.True(otherThreadSawIt);
    }

    [Fact]
    public void Twenty_tracks_under_pressure_keep_the_presented_tracks_upcoming_events()
    {
        const int eventBytes = 1000;
        var (store, log) = Make(100L * eventBytes);
        store.SetPlayhead(S(0));
        store.SetPresented(7);

        var id = 0L;
        var ids = new Dictionary<(int Track, int K), long>();
        for (var k = 0; k < 10; k++)
            for (var t = 0; t < 20; t++)
            {
                id++;
                ids[(t, k)] = id;
                store.Put(id, Ev(t, 10 + k * 3 + t * 0.1, null, eventBytes));
            }

        Assert.Equal(100, store.Count);
        Assert.Equal(100L * eventBytes, store.Bytes);
        for (var k = 0; k < 10; k++)
            Assert.True(store.TryGet(ids[(7, k)], out _), $"track 7 event {k} kept");

        // Every drop was an event ahead on another track; the nearest event of every track survives.
        Assert.Equal(100, log.Count);
        Assert.All(log, l => Assert.DoesNotContain("(stream 7,", l));
        for (var t = 0; t < 20; t++)
            Assert.True(store.TryGet(ids[(t, 0)], out _), $"track {t} next event kept");
    }
}
