using Marquee.Core.IO;
using Marquee.Core.Playback;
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
        Assert.False(LocalSource.IsUnopenableMedia(local, new UnsupportedMediaException("no video")));
        Assert.False(LocalSource.IsUnopenableMedia(local, new SourceFailedException("gave up")));
    }

    [Fact]
    public void IsLocal_is_true_for_a_file_path()
    {
        Assert.True(LocalSource.IsLocal(Path.Combine(_dir, "a.mkv")));
        Assert.True(LocalSource.IsLocal("relative.mkv"));
    }
}
