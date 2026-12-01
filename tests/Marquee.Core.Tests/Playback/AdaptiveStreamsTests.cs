using Marquee.Core.Playback;

namespace Marquee.Core.Tests.Playback;

public class AdaptiveStreamsTests
{
    [Theory]
    [InlineData("https://media.example.invalid/live/master.m3u8?token=x", null, true)]
    [InlineData("https://media.example.invalid/a/manifest.MPD", null, true)]
    [InlineData("https://media.example.invalid/stream/0", "application/vnd.apple.mpegurl", true)]
    [InlineData("https://media.example.invalid/stream/0", "application/dash+xml", true)]
    [InlineData("https://media.example.invalid/stream/0", "application/x-mpegURL", true)]
    [InlineData("https://media.example.invalid/stream/0", "audio/mpegurl", true)]
    [InlineData("https://media.example.invalid/stream/0", "Application/Dash+XML; charset=utf-8", true)]
    [InlineData("http://127.0.0.1:11470/testid/0", "video/x-matroska", false)]
    [InlineData("http://127.0.0.1:11470/testid/0", null, false)]
    [InlineData("https://media.example.invalid/a/movie.mkv?x=file.m3u8", null, false)]
    public void Detects_hls_and_dash(string location, string? mediaType, bool expected) =>
        Assert.Equal(expected, AdaptiveStreams.IsAdaptive(location, mediaType));

    [Fact]
    public void The_unsupported_line_is_the_designed_text() =>
        Assert.Equal("This stream type isn't supported yet", ErrorMessages.UnsupportedStreamType);
}
