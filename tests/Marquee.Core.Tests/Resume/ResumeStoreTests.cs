using Microsoft.Extensions.Time.Testing;
using Marquee.Core.Resume;

namespace Marquee.Core.Tests.Resume;

public class ResumeStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-resume-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private string FilePath => Path.Combine(_dir, "resume.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static readonly TimeSpan Pos = new(0, 42, 10), Dur = new(1, 50, 41);

    [Fact]
    public void Saved_entry_reads_back_by_name_and_length()
    {
        var store = new ResumeStore(FilePath, _clock);
        store.Save(new ResumeKey("Glass Orchard.mkv", 1000), Pos, Dur);

        var back = store.Get(new ResumeKey("GLASS orchard.MKV", 1000));
        Assert.NotNull(back);
        Assert.Equal(Pos, back.Position);
        Assert.Equal(Dur, back.Duration);
        Assert.Null(store.Get(new ResumeKey("Glass Orchard.mkv", 1001)));

        // a fresh store reads the file
        Assert.Equal(Pos, new ResumeStore(FilePath, _clock).Get(new ResumeKey("glass orchard.mkv", 1000))?.Position);
    }

    [Fact]
    public void Clear_removes_the_entry()
    {
        var store = new ResumeStore(FilePath, _clock);
        var key = new ResumeKey("a.mkv", 5);
        store.Save(key, Pos, Dur);
        store.Clear(key);
        Assert.Null(store.Get(key));
        Assert.Null(new ResumeStore(FilePath, _clock).Get(key));
    }

    [Fact]
    public void Keeps_the_500_most_recent()
    {
        var store = new ResumeStore(FilePath, _clock);
        for (var i = 0; i <= ResumeStore.Capacity; i++)
        {
            store.Save(new ResumeKey($"f{i}.mkv", 100), Pos, Dur);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Null(store.Get(new ResumeKey("f0.mkv", 100)));
        Assert.NotNull(store.Get(new ResumeKey("f1.mkv", 100)));
        Assert.NotNull(store.Get(new ResumeKey($"f{ResumeStore.Capacity}.mkv", 100)));

        var reloaded = new ResumeStore(FilePath, _clock);
        Assert.Null(reloaded.Get(new ResumeKey("f0.mkv", 100)));
        Assert.NotNull(reloaded.Get(new ResumeKey("f1.mkv", 100)));
    }

    [Fact]
    public void Unknown_length_gives_no_key()
    {
        Assert.Null(ResumeKey.TryCreate("a.mkv", -1));
        Assert.Null(ResumeKey.TryCreate("a.mkv", 0));
        Assert.Null(ResumeKey.TryCreate("a.mkv", null));
        Assert.Null(ResumeKey.TryCreate(" ", 10));
        Assert.Null(ResumeKey.TryCreate(null, 10));
        Assert.NotNull(ResumeKey.TryCreate("a.mkv", 10));
    }

    [Fact]
    public void Corrupt_file_counts_as_empty_and_is_replaced_on_save()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ not json");
        var store = new ResumeStore(FilePath, _clock);
        var key = new ResumeKey("a.mkv", 5);
        Assert.Null(store.Get(key));

        store.Save(key, Pos, Dur);
        Assert.Equal(Pos, new ResumeStore(FilePath, _clock).Get(key)?.Position);
    }

    // ---- Per-track subtitle offsets (M9, spec B1) ----

    private static readonly ResumeKey Film = new("Northbound.S01E03.mkv", 1234);

    private static List<(string, TimeSpan)> Offsets(ResumeEntry? entry) =>
        [.. (entry?.SubtitleOffsets ?? new Dictionary<string, TimeSpan>())
            .OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => (e.Key, e.Value))];

    [Fact]
    public void The_map_survives_Save()
    {
        var store = new ResumeStore(FilePath, _clock);
        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.FromMilliseconds(-800));
        store.SetSubtitleOffset(Film, "file:Northbound.S01E03.en.srt", TimeSpan.FromSeconds(2));

        store.Save(Film, Pos, Dur);

        var expected = new[] { ("file:Northbound.S01E03.en.srt", TimeSpan.FromSeconds(2)), ("stream:3", TimeSpan.FromMilliseconds(-800)) };
        Assert.Equal(expected, Offsets(store.Get(Film)));
        Assert.Equal(Pos, store.Get(Film)?.Position);
        Assert.Equal(expected, Offsets(new ResumeStore(FilePath, _clock).Get(Film)));
    }

    [Fact]
    public void Clear_keeps_an_entry_with_offsets_at_position_0()
    {
        var store = new ResumeStore(FilePath, _clock);
        store.Save(Film, Pos, Dur);
        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.FromSeconds(1));
        var lastPlayed = store.Get(Film)!.LastPlayed;
        _clock.Advance(TimeSpan.FromHours(2));

        store.Clear(Film);

        foreach (var reader in new[] { store, new ResumeStore(FilePath, _clock) })
        {
            var kept = reader.Get(Film);
            Assert.NotNull(kept);
            Assert.Equal(TimeSpan.Zero, kept.Position);
            Assert.Equal(Dur, kept.Duration);
            Assert.Equal(lastPlayed, kept.LastPlayed);
            Assert.Equal(new[] { ("stream:3", TimeSpan.FromSeconds(1)) }, Offsets(kept));
        }
    }

    [Fact]
    public void Clear_without_offsets_removes_the_entry()
    {
        var store = new ResumeStore(FilePath, _clock);
        store.Save(Film, Pos, Dur);
        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.FromSeconds(1));
        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.Zero); // the map is empty again

        store.Clear(Film);

        Assert.Null(store.Get(Film));
        Assert.Null(new ResumeStore(FilePath, _clock).Get(Film));
    }

    [Fact]
    public void An_old_file_reads_an_empty_map()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath,
            "{\"Entries\":[{\"FileName\":\"Northbound.S01E03.mkv\",\"Length\":1234,\"PositionTicks\":25300000000,"
            + "\"DurationTicks\":66410000000,\"LastPlayed\":\"2025-12-31T00:00:00+00:00\"}]}");

        var entry = new ResumeStore(FilePath, _clock).Get(Film);

        Assert.NotNull(entry);
        Assert.Equal(Pos, entry.Position);
        Assert.Empty(Offsets(entry));
        Assert.True(entry.SubtitleOffsets is null or { Count: 0 });
    }

    [Fact]
    public void SetSubtitleOffset_creates_and_zero_removes()
    {
        var store = new ResumeStore(FilePath, _clock);

        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.FromMilliseconds(500));
        var created = store.Get(Film);
        Assert.NotNull(created);
        Assert.Equal((TimeSpan.Zero, TimeSpan.Zero), (created.Position, created.Duration));
        Assert.Equal(_clock.GetUtcNow(), created.LastPlayed);
        Assert.Equal(new[] { ("stream:3", TimeSpan.FromMilliseconds(500)) }, Offsets(created));

        store.SetSubtitleOffset(Film, "stream:4", TimeSpan.FromMilliseconds(-300));
        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.Zero);
        Assert.Equal(new[] { ("stream:4", TimeSpan.FromMilliseconds(-300)) }, Offsets(store.Get(Film)));

        // The last offset gone from an entry at position 0: nothing is left to remember.
        store.SetSubtitleOffset(Film, "stream:4", TimeSpan.Zero);
        Assert.Null(store.Get(Film));
        Assert.Null(new ResumeStore(FilePath, _clock).Get(Film));

        // A zero for an entry with a position keeps the entry; a zero with no entry creates none.
        store.Save(Film, Pos, Dur);
        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.FromSeconds(1));
        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.Zero);
        Assert.Equal(Pos, store.Get(Film)?.Position);
        Assert.Empty(Offsets(store.Get(Film)));
        var other = new ResumeKey("Glass Orchard.mkv", 99);
        store.SetSubtitleOffset(other, "stream:3", TimeSpan.Zero);
        Assert.Null(store.Get(other));
    }

    [Fact]
    public void A_handed_out_map_never_changes()
    {
        var store = new ResumeStore(FilePath, _clock);
        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.FromSeconds(1));
        var before = store.Get(Film)!.SubtitleOffsets!;

        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.FromSeconds(2));
        store.SetSubtitleOffset(Film, "stream:4", TimeSpan.FromSeconds(3));

        Assert.Equal(new[] { ("stream:3", TimeSpan.FromSeconds(1)) }, before.Select(e => (e.Key, e.Value)));
    }

    [Fact]
    public void A_kept_entry_ages_in_the_LRU()
    {
        var store = new ResumeStore(FilePath, _clock);
        store.Save(Film, Pos, Dur);
        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.FromSeconds(1));
        store.Clear(Film);
        Assert.NotNull(store.Get(Film));

        for (var i = 0; i < ResumeStore.Capacity; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            store.Save(new ResumeKey($"f{i}.mkv", 100), Pos, Dur);
        }

        Assert.Null(store.Get(Film));
        Assert.Null(new ResumeStore(FilePath, _clock).Get(Film));
    }

    [Fact]
    public void The_map_round_trips_on_disk_as_ticks()
    {
        var store = new ResumeStore(FilePath, _clock);
        store.Save(new ResumeKey("Glass Orchard.mkv", 99), Pos, Dur); // no offsets: no field written
        store.SetSubtitleOffset(Film, "stream:3", TimeSpan.FromMilliseconds(-800));

        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(FilePath));
        var entries = doc.RootElement.GetProperty("Entries").EnumerateArray().ToList();
        var film = entries.Single(e => e.GetProperty("FileName").GetString() == Film.FileName);
        var map = film.GetProperty("SubtitleOffsets");
        Assert.Equal(TimeSpan.FromMilliseconds(-800).Ticks, map.GetProperty("stream:3").GetInt64());
        var plain = entries.Single(e => e.GetProperty("FileName").GetString() == "Glass Orchard.mkv");
        Assert.False(plain.TryGetProperty("SubtitleOffsets", out _));

        Assert.Equal(new[] { ("stream:3", TimeSpan.FromMilliseconds(-800)) }, Offsets(new ResumeStore(FilePath, _clock).Get(Film)));
    }

    [Fact]
    public void A_tampered_offset_is_clamped_on_load_and_never_throws_downstream()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath,
            "{\"Entries\":[{\"FileName\":\"Northbound.S01E03.mkv\",\"Length\":1234,\"PositionTicks\":1,\"DurationTicks\":2,"
            + $"\"LastPlayed\":\"2026-01-01T00:00:00+00:00\",\"SubtitleOffsets\":{{\"stream:3\":{long.MaxValue},\"file:a.srt\":{long.MinValue}}}}}]}}");

        var loaded = new ResumeStore(FilePath, _clock).Get(Film)!.SubtitleOffsets!;
        Assert.Equal(TimeSpan.FromMilliseconds(1_000_000), loaded["stream:3"]);
        Assert.Equal(TimeSpan.FromMilliseconds(-1_000_000), loaded["file:a.srt"]);

        // the book's Load and Stored path rounds and clamps them without an OverflowException
        var book = new Marquee.Core.Sync.SubtitleOffsetBook();
        book.Load(loaded);
        Assert.Equal(Marquee.Core.Sync.SyncOffsets.SubtitleLimit, book.Wanted("stream:3"));
        Assert.Equal(-Marquee.Core.Sync.SyncOffsets.SubtitleLimit, book.Wanted("file:a.srt"));
    }

    [Fact]
    public void Locked_file_does_not_throw()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{\"Entries\":[]}");
        using var held = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var store = new ResumeStore(FilePath, _clock);
        var key = new ResumeKey("a.mkv", 5);

        store.Save(key, Pos, Dur);
        Assert.Equal(Pos, store.Get(key)?.Position); // kept in memory while the file is busy
    }
}
