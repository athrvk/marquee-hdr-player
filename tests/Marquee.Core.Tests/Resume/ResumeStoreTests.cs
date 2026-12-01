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
