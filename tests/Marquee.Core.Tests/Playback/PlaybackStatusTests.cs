using Marquee.Core.IO;
using Marquee.Core.Playback;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Playback;

public class PlaybackStatusTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static (PlaybackStatus Status, FakeTimeProvider Clock, List<bool> Shown) Create()
    {
        var clock = new FakeTimeProvider();
        var status = new PlaybackStatus(clock);
        var shown = new List<bool>();
        status.Changed += () => shown.Add(status.ShowBuffering);
        return (status, clock, shown);
    }

    [Fact]
    public void Buffering_shows_only_after_1s_of_starvation()
    {
        var (status, clock, _) = Create();
        status.OnBufferingStarted();
        clock.Advance(TimeSpan.FromSeconds(0.9));
        Assert.False(status.ShowBuffering);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True(status.ShowBuffering);
        status.OnBufferingEnded();
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Short_buffering_blips_never_show()
    {
        var (status, clock, shown) = Create();
        status.OnBufferingStarted();
        clock.Advance(TimeSpan.FromSeconds(0.9));
        status.OnBufferingEnded();
        clock.Advance(Second * 5);
        Assert.False(status.ShowBuffering);
        Assert.DoesNotContain(true, shown);
    }

    [Fact]
    public void Source_retrying_counts_as_starvation_and_streaming_clears_it()
    {
        var (status, clock, _) = Create();
        status.OnSourceState(new SourceState.Retrying(1, "stalled"));
        clock.Advance(Second);
        Assert.True(status.ShowBuffering);
        status.OnSourceState(new SourceState.Streaming());
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Source_failed_end_sets_one_line_error()
    {
        var (status, clock, _) = Create();
        status.OnSourceState(new SourceState.Retrying(3, "stalled"));
        clock.Advance(Second * 2);
        Assert.True(status.ShowBuffering);

        status.OnSourceState(new SourceState.Failed("gave up"));
        status.OnEnded(EndReason.SourceFailed, null);

        Assert.Equal("Stream stopped responding", status.Error);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Source_failed_wins_over_a_retrying_just_before_it()
    {
        var (status, clock, _) = Create();
        status.OnSourceState(new SourceState.Retrying(9, "stalled"));
        status.OnSourceState(new SourceState.Failed("gave up"));
        status.OnEnded(EndReason.SourceFailed, "Connection refused\r\nat somewhere");
        clock.Advance(Second * 5);
        Assert.False(status.ShowBuffering);
        Assert.Equal("Connection refused", status.Error);
    }

    [Fact]
    public void End_of_media_sets_no_error()
    {
        var (status, clock, _) = Create();
        status.OnEnded(EndReason.EndOfMedia, null);
        clock.Advance(Second * 5);
        Assert.Null(status.Error);
        Assert.False(status.ShowBuffering);
    }

    [Fact]
    public void Overlapping_starvation_causes_clear_only_when_both_end()
    {
        var (status, clock, _) = Create();
        status.OnBufferingStarted();
        status.OnSourceState(new SourceState.Retrying(1, "stalled"));
        clock.Advance(Second);
        Assert.True(status.ShowBuffering);
        status.OnBufferingEnded();
        Assert.True(status.ShowBuffering);
        status.OnSourceState(new SourceState.Streaming());
        Assert.False(status.ShowBuffering);
    }
}
