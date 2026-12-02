using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Video;

namespace Marquee.Core.Tests.Playback;

public sealed class LocalSourceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-localsource-" + Guid.NewGuid().ToString("N"));

    public LocalSourceTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_missing_file_is_unopenable()
    {
        var path = Path.Combine(_dir, "missing.mkv");

        var ex = Assert.Throws<UnopenableFileException>(() => LocalSource.Check(path));
        Assert.Equal("Marquee can't open this file", ex.Message);
        Assert.Equal(path, ex.Path);
    }

    [Fact]
    public void A_directory_is_unopenable()
    {
        Assert.Throws<UnopenableFileException>(() => LocalSource.Check(_dir));
    }

    [Fact]
    public void An_empty_file_is_unopenable()
    {
        var path = Path.Combine(_dir, "empty.mkv");
        File.WriteAllBytes(path, []);

        Assert.Throws<UnopenableFileException>(() => LocalSource.Check(path));
    }

    [Fact]
    public void A_file_locked_without_read_sharing_is_unopenable()
    {
        var path = Path.Combine(_dir, "locked.mkv");
        File.WriteAllBytes(path, [1, 2, 3]);
        using var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var ex = Assert.Throws<UnopenableFileException>(() => LocalSource.Check(path));
        Assert.NotNull(ex.InnerException);
    }

    [Fact]
    public void A_readable_file_passes()
    {
        var path = Path.Combine(_dir, "ok.mkv");
        File.WriteAllBytes(path, [1, 2, 3]);

        LocalSource.Check(path);
    }

    [Fact]
    public void ForOpen_maps_unopenable_to_the_cant_open_line()
    {
        Assert.Equal(ErrorMessages.CantOpenFile, ErrorMessages.ForOpen(new UnopenableFileException("x")));
        Assert.Equal("Marquee can't open this file", ErrorMessages.CantOpenFile);
    }

    [Theory]
    [InlineData("http://x.test/a.mkv", false)]
    [InlineData("https://x.test/a", false)]
    [InlineData("HTTP://x.test/a", false)]
    public void IsLocal_follows_the_byte_source_rule(string location, bool expected) =>
        Assert.Equal(expected, LocalSource.IsLocal(location));

    [Fact]
    public void A_text_file_named_mkv_is_unopenable_media()
    {
        var path = Path.Combine(_dir, "notes.mkv");
        File.WriteAllText(path, "These are notes, not a video.\r\nNothing here plays.\r\n");

        var ex = Record.Exception(() => GuardedOpen.Open(new FileByteSource(path), new PlaybackEnvironment(false, false)).Dispose());

        Assert.IsType<InvalidDataException>(ex);
        Assert.True(LocalSource.IsUnopenableMedia(path, ex));
    }

    [Fact]
    public void Only_a_local_files_invalid_data_is_unopenable_media()
    {
        var local = Path.Combine(_dir, "a.mkv");
        Assert.True(LocalSource.IsUnopenableMedia(local, new InvalidDataException("bad")));
        Assert.False(LocalSource.IsUnopenableMedia("http://x.test/a.mkv", new InvalidDataException("bad")));
        Assert.False(LocalSource.IsUnopenableMedia(local, new IOException("bad")));
        Assert.True(LocalSource.IsUnopenableMedia(local, new NotSupportedException("bad")));
        Assert.True(LocalSource.IsUnopenableMedia(local, new EndOfStreamException("bad")));
        Assert.True(LocalSource.IsUnopenableMedia(local, new UnsupportedMediaException(UnsupportedMediaException.NoStreamsMessage)));
        Assert.False(LocalSource.IsUnopenableMedia("http://x.test/a.mkv", new UnsupportedMediaException(UnsupportedMediaException.NoStreamsMessage)));
        Assert.False(LocalSource.IsUnopenableMedia(local, new UnsupportedMediaException("This codec isn't supported")));
        Assert.False(LocalSource.IsUnopenableMedia(local, new SourceFailedException("gave up")));
    }

    [FfmpegFact]
    public void Non_media_files_fail_to_open_as_unopenable()
    {
        var rng = new Random(7);
        byte[] Random(int n) { var b = new byte[n]; rng.NextBytes(b); return b; }
        byte[] Cat(byte[] head, byte[] tail) => [.. head, .. tail];
        var tone = new byte[4096];
        for (var i = 0; i < 1024; i++) { tone[i * 4] = 0xFF; tone[i * 4 + 1] = 0xFB; tone[i * 4 + 2] = 0x90; tone[i * 4 + 3] = 0x64; }
        var files = new Dictionary<string, byte[]>
        {
            ["notes.txt"] = System.Text.Encoding.UTF8.GetBytes("Plain notes.\r\nNot media.\r\n"),
            ["blob.bin"] = Random(64 * 1024),
            ["archive.zip"] = Cat([0x50, 0x4B, 3, 4], Random(8 * 1024)),
            ["paper.pdf"] = Cat(System.Text.Encoding.ASCII.GetBytes("%PDF-1.7"), Random(8 * 1024)),
            ["tone.mp3"] = tone,
        };
        var opened = new List<string>();
        foreach (var (name, bytes) in files)
        {
            var path = Path.Combine(_dir, name);
            File.WriteAllBytes(path, bytes);
            var ex = Record.Exception(() => GuardedOpen.Open(new FileByteSource(path), new PlaybackEnvironment(false, false)).Dispose());
            if (ex is null) { opened.Add(name); continue; }
            Assert.True(LocalSource.IsUnopenableMedia(path, ex), $"{name}: {ex.GetType().Name}: {ex.Message}");
            Assert.Equal("Marquee can't open this file", ErrorMessages.ForOpen(new UnopenableFileException(path, ex)));
        }
        // Files that open are Task 13's (the App path), not asserted here.
        Assert.DoesNotContain("notes.txt", opened);
    }

    [Fact]
    public void IsLocal_is_true_for_a_file_path()
    {
        Assert.True(LocalSource.IsLocal(Path.Combine(_dir, "a.mkv")));
        Assert.True(LocalSource.IsLocal("relative.mkv"));
    }
}
