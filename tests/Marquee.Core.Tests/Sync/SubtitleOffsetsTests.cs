using Marquee.Core.Subtitles;
using Marquee.Core.Sync;
using Marquee.Core.Tests.Subtitles;
using Marquee.Core.Tracks;

namespace Marquee.Core.Tests.Sync;

public class SubtitleOffsetsTests
{
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    private static List<(string, TimeSpan)> Sorted(IReadOnlyDictionary<string, TimeSpan> map) =>
        [.. map.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => (e.Key, e.Value))];

    private static SubtitleTrack Embedded(int stream) => new(stream, "eng", $"track {stream}", false, false, false);

    private static SubtitleTrack File(int stream) => new(stream, "eng", "file", false, false, false, IsFile: true);

    [Fact]
    public void Keys_name_the_track()
    {
        Assert.Equal("stream:3", SubtitleOffsetKey.For(Embedded(3), null));
        Assert.Equal("stream:3", SubtitleOffsetKey.For(Embedded(3), "ignored.srt")); // an embedded track has no file
        Assert.Equal("file:Northbound.S01E03.en.srt", SubtitleOffsetKey.For(File(9), "Northbound.S01E03.en.srt"));
        Assert.True(SubtitleOffsetKey.IsFile("file:Northbound.S01E03.en.srt"));
        Assert.False(SubtitleOffsetKey.IsFile("stream:3"));
    }

    [Fact]
    public void A_file_track_without_its_name_has_no_key()
    {
        // Never "stream:n": that would give a subtitle file the built-in -1 s floor.
        Assert.ThrowsAny<ArgumentException>(() => SubtitleOffsetKey.For(File(9), null));
        Assert.ThrowsAny<ArgumentException>(() => SubtitleOffsetKey.For(File(9), " "));
    }

    [Fact]
    public void A_file_tracks_key_keeps_only_the_bare_file_name()
    {
        // A full local path must never reach resume.json: the key keeps the name after the last separator.
        Assert.Equal("file:Northbound.S01E03.en.srt", SubtitleOffsetKey.For(File(9), @"Media\Northbound\Northbound.S01E03.en.srt"));
        Assert.Equal("file:Northbound.S01E03.en.srt", SubtitleOffsetKey.For(File(9), "/media/Northbound/Northbound.S01E03.en.srt"));
        Assert.ThrowsAny<ArgumentException>(() => SubtitleOffsetKey.For(File(9), @"Media\Northbound\")); // no name left
    }

    [Fact]
    public void Steps_are_bounded_by_the_keys_kind()
    {
        var book = new SubtitleOffsetBook();
        for (int i = 0; i < 12; i++) book.Step("stream:3", SyncMove.Earlier);
        for (int i = 0; i < 12; i++) book.Step("file:a.srt", SyncMove.Earlier);

        Assert.Equal(Ms(-1000), book.Wanted("stream:3"));
        Assert.Equal(Ms(-1200), book.Wanted("file:a.srt"));
        Assert.Equal(new OffsetStep(Ms(-1000), true), book.Step("stream:3", SyncMove.Earlier));
        Assert.Equal(new OffsetStep(Ms(0), false), book.Step("stream:3", SyncMove.Reset));
        Assert.Equal(new OffsetStep(Ms(-30000), true), book.Set("file:a.srt", Ms(-45000)));
        Assert.Equal(new OffsetStep(Ms(1300), false), book.Set("stream:4", Ms(1250)));
        Assert.Equal(TimeSpan.Zero, book.Wanted("stream:99"));
    }

    [Fact]
    public void A_change_then_a_switch_before_the_settle_leaves_the_change_on_its_track()
    {
        // Review Focus 2 (and pre-flight F34): G on track 3, then S to track 5 before the 500 ms settle. The settle re-times
        // every unapplied key, so track 3 gets its change and track 5 is left alone.
        var tracks = new[] { Embedded(3), Embedded(5) };
        var streamOf = tracks.ToDictionary(t => SubtitleOffsetKey.For(t, null), t => t.StreamIndex);
        var router = new CueRouter(tracks);
        var writer = new RecordingCueWriter();
        var retimer = new CueRetimer(writer);
        for (int i = 0; i < 40; i++)
        {
            retimer.Add(SubtitleCue.FromDecoded(3, TimeSpan.FromSeconds(i), TimeSpan.FromSeconds(1), "three"));
            retimer.Add(SubtitleCue.FromDecoded(5, TimeSpan.FromSeconds(i), TimeSpan.FromSeconds(1), "five"));
        }
        var fiveBefore = retimer.IdsOn(5).Order().ToList();
        var book = new SubtitleOffsetBook();
        router.Show(3);

        book.Step("stream:3", SyncMove.Later);
        router.Show(5); // the switch, before the settle

        Assert.Equal(new[] { "stream:3" }, book.Unapplied);

        // The settle (Task 7's OnSyncSettled, reduced to Core): each unapplied key's track is re-timed to its wanted value.
        foreach (var key in book.Unapplied.ToList())
        {
            var run = retimer.Begin(streamOf[key], book.Wanted(key));
            router.SetTrackTiming(run.StreamIndex, run.Epoch, run.Offset);
            while (retimer.Step(run)) { }
            book.MarkApplied(key, run.Offset);
        }

        Assert.Empty(book.Unapplied);
        Assert.Equal((1, Ms(100)), (retimer.EpochOf(3), retimer.OffsetOf(3)));
        Assert.All(retimer.IdsOn(3), id => Assert.Equal(1, CueId.Parse(id)!.Value.Epoch));
        Assert.All(writer.On(3), p => Assert.Equal(p.Raw.Start + Ms(100), p.Start));
        Assert.Equal(Ms(100), router.OffsetOf(3));

        Assert.Equal((0, TimeSpan.Zero), (retimer.EpochOf(5), retimer.OffsetOf(5)));
        Assert.Equal(fiveBefore, retimer.IdsOn(5).Order().ToList());
        Assert.Equal(0, writer.RemovesOn(5));
        Assert.Equal(TimeSpan.Zero, router.OffsetOf(5));
        Assert.Equal(5, router.Presented);
    }

    [Fact]
    public void Unapplied_lists_wanted_values_not_yet_applied()
    {
        var book = new SubtitleOffsetBook();
        Assert.Empty(book.Unapplied);

        book.Step("stream:3", SyncMove.Later);
        book.Step("stream:3", SyncMove.Earlier); // back to 0: nothing to apply
        Assert.Empty(book.Unapplied);

        book.Set("file:a.srt", Ms(2000));
        book.MarkApplied("file:a.srt", Ms(2000));
        Assert.Empty(book.Unapplied);
        book.Step("file:a.srt", SyncMove.Reset);
        Assert.Equal(new[] { "file:a.srt" }, book.Unapplied); // 0 wanted, 2 s applied: re-time back
    }

    [Fact]
    public void Stored_subtitle_values_are_clamped_and_rounded_per_kind()
    {
        // Review Focus 3: a hand-edited or older store.
        var book = new SubtitleOffsetBook();
        book.Load(new Dictionary<string, TimeSpan>
        {
            ["stream:3"] = Ms(-5000),
            ["file:a.srt"] = Ms(31000),
            ["stream:4"] = Ms(150),
        });

        Assert.Equal(Ms(-1000), book.Wanted("stream:3"));
        Assert.Equal(Ms(30000), book.Wanted("file:a.srt"));
        Assert.Equal(Ms(200), book.Wanted("stream:4"));
        // Loaded values are to be re-timed at open, and are not session changes.
        Assert.Equal(new[] { "file:a.srt", "stream:3", "stream:4" }, book.Unapplied);
        Assert.Empty(book.MergeLate(new Dictionary<string, TimeSpan>()));
    }

    [Fact]
    public void MergeLate_keeps_the_session_value_for_a_changed_track_and_takes_the_stored_one_for_the_rest()
    {
        var book = new SubtitleOffsetBook();
        book.Set("stream:3", Ms(500));
        book.Step("file:a.srt", SyncMove.Later);
        book.Step("file:a.srt", SyncMove.Reset); // changed back to 0: the stored value must go

        var save = book.MergeLate(new Dictionary<string, TimeSpan>
        {
            ["stream:3"] = Ms(-800),
            ["file:a.srt"] = Ms(4000),
            ["stream:4"] = Ms(-2500), // unchanged here: taken, clamped to the built-in floor
        });

        Assert.Equal(Ms(500), book.Wanted("stream:3"));
        Assert.Equal(TimeSpan.Zero, book.Wanted("file:a.srt"));
        Assert.Equal(Ms(-1000), book.Wanted("stream:4"));
        Assert.Equal(new[] { ("file:a.srt", TimeSpan.Zero), ("stream:3", Ms(500)) }, Sorted(save));
        Assert.Equal(new[] { "stream:3", "stream:4" }, book.Unapplied);
    }

    [Fact]
    public void NonZero_lists_the_wanted_values_to_carry_and_save()
    {
        var book = new SubtitleOffsetBook();
        book.Set("stream:3", Ms(500));
        book.Set("stream:4", TimeSpan.Zero);
        book.Load(new Dictionary<string, TimeSpan> { ["file:a.srt"] = Ms(-3000) });

        Assert.Equal(new[] { ("file:a.srt", Ms(-3000)), ("stream:3", Ms(500)) }, Sorted(book.NonZero()));
    }

    [Fact]
    public void Reopened_makes_every_wanted_value_unapplied_and_keeps_the_session_changes()
    {
        // A Retry's new pipeline has nothing re-timed: the window's book is carried, and its applied values go back to 0.
        var book = new SubtitleOffsetBook();
        book.Set("stream:3", Ms(500));
        book.MarkApplied("stream:3", Ms(500));
        book.Load(new Dictionary<string, TimeSpan> { ["file:a.srt"] = Ms(-3000) });
        book.MarkApplied("file:a.srt", Ms(-3000));
        book.Set("stream:4", Ms(200));
        book.MarkApplied("stream:4", Ms(200));
        book.Step("stream:4", SyncMove.Reset);
        book.MarkApplied("stream:4", TimeSpan.Zero);
        Assert.Empty(book.Unapplied);

        book.Reopened();

        Assert.Equal(new[] { "file:a.srt", "stream:3" }, book.Unapplied); // stream:4 is at 0: nothing to re-time
        Assert.Equal(Ms(500), book.Wanted("stream:3"));
        // Still the session's changes: a late key's stored value doesn't replace them, and they are saved under it.
        var save = book.MergeLate(new Dictionary<string, TimeSpan> { ["stream:3"] = Ms(-800), ["stream:4"] = Ms(300) });
        Assert.Equal(new[] { ("stream:3", Ms(500)), ("stream:4", TimeSpan.Zero) }, Sorted(save));
    }
}
