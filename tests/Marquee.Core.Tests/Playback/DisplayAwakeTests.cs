using Marquee.Core.Playback;
using Marquee.Core.Screen;

namespace Marquee.Core.Tests.Playback;

public class DisplayAwakeTests
{
    sealed class FakeRequest : IAwakeRequest
    {
        public int Holds, Releases;
        public bool Succeeds = true;
        public bool Hold() { Holds++; return Succeeds; }
        public void Release() => Releases++;
    }

    static (DisplayAwake Awake, FakeRequest Request, List<string> Log) Make()
    {
        var request = new FakeRequest();
        var log = new List<string>();
        return (new DisplayAwake(request, log.Add), request, log);
    }

    [Theory]
    [InlineData(MediaStatus.Playing, false, true, "playing")]
    [InlineData(MediaStatus.Playing, true, false, "minimised")]
    [InlineData(MediaStatus.Paused, false, false, "paused")]
    [InlineData(MediaStatus.Stopped, false, false, "ended or failed")]
    [InlineData(MediaStatus.Paused, true, false, "paused")]
    [InlineData(MediaStatus.Stopped, true, false, "ended or failed")]
    [InlineData(MediaStatus.Closed, false, false, "no item")]
    [InlineData(MediaStatus.Closed, true, false, "no item")]
    public void Decides(MediaStatus status, bool minimised, bool hold, string reason) =>
        Assert.Equal((hold, reason), DisplayAwake.Decide(status, minimised));

    [Fact]
    public void PlayingFromTheModelHoldsAHeldPlay()
    {
        // A Play pending behind an opening start is Playing for the model (Card None, not paused): it holds.
        var status = MediaControlsModel.From(hasItem: true, Card.None, paused: false, nextAvailable: false).Status;
        Assert.True(DisplayAwake.Decide(status, minimised: false).Hold);
    }

    [Fact]
    public void LogsAndActsOnTransitionsOnly()
    {
        var (awake, request, log) = Make();
        awake.Evaluate(MediaStatus.Closed, false); // already released: nothing
        awake.Evaluate(MediaStatus.Playing, false);
        awake.Evaluate(MediaStatus.Playing, false);
        awake.Evaluate(MediaStatus.Paused, false);
        awake.Evaluate(MediaStatus.Paused, false);
        awake.Evaluate(MediaStatus.Playing, false);
        awake.Evaluate(MediaStatus.Playing, true);
        awake.Evaluate(MediaStatus.Playing, false);
        awake.Evaluate(MediaStatus.Stopped, false);
        Assert.Equal(3, request.Holds);
        Assert.Equal(3, request.Releases);
        Assert.Equal(
            [
                "display: kept awake (playing)", "display: released (paused)", "display: kept awake (playing)",
                "display: released (minimised)", "display: kept awake (playing)", "display: released (ended or failed)",
            ],
            log);
    }

    [Fact]
    public void CloseReleasesAndLaterEvaluationsDoNothing()
    {
        var (awake, request, log) = Make();
        awake.Evaluate(MediaStatus.Playing, false);
        awake.Close();
        Assert.False(awake.Held);
        awake.Evaluate(MediaStatus.Playing, false);
        awake.Close();
        Assert.False(awake.Held);
        Assert.Equal(1, request.Holds);
        Assert.Equal(1, request.Releases);
        Assert.Equal("display: released (closing)", log[^1]);
    }

    [Fact]
    public void FailedHoldIsNotHeldRetriesAndLogsOnce()
    {
        var (awake, request, log) = Make();
        request.Succeeds = false;
        awake.Evaluate(MediaStatus.Playing, false);
        awake.Evaluate(MediaStatus.Playing, false);
        Assert.False(awake.Held);
        Assert.Equal(2, request.Holds);
        Assert.Equal(["display: keep awake failed (SetThreadExecutionState returned 0)"], log);
        request.Succeeds = true;
        awake.Evaluate(MediaStatus.Playing, false);
        Assert.True(awake.Held);
        Assert.Equal("display: kept awake (playing)", log[^1]);
    }

    [Fact]
    public void ScreenSaverIsBlockedOnlyWhileHeldAndLoggedOncePerPeriod()
    {
        var (awake, _, log) = Make();
        Assert.False(awake.ShouldBlockScreenSaver());
        awake.Evaluate(MediaStatus.Playing, false);
        Assert.True(awake.ShouldBlockScreenSaver());
        Assert.True(awake.ShouldBlockScreenSaver());
        awake.Evaluate(MediaStatus.Paused, false);
        Assert.False(awake.ShouldBlockScreenSaver());
        awake.Evaluate(MediaStatus.Playing, false);
        Assert.True(awake.ShouldBlockScreenSaver());
        Assert.Equal(2, log.Count(l => l == "display: screen saver blocked"));
    }

    [Fact]
    public void MediaStatusFromTheScreenState()
    {
        static ScreenState S(Card card) => new(card, false, false, false, false, null, null);
        Assert.Equal(MediaStatus.Closed, MediaControlsModel.From(false, S(Card.None), false).Status);
        Assert.Equal(MediaStatus.Playing, MediaControlsModel.From(true, S(Card.None), false).Status);
        Assert.Equal(MediaStatus.Paused, MediaControlsModel.From(true, S(Card.Paused), false).Status);
        Assert.Equal(MediaStatus.Stopped, MediaControlsModel.From(true, S(Card.Finished), true).Status);
        Assert.Equal(MediaStatus.Stopped, MediaControlsModel.From(true, S(Card.Error), false).Status);
    }

    [Fact]
    public void CloseWhileReleasedLogsNothing()
    {
        var (awake, request, log) = Make();
        awake.Close();
        Assert.Empty(log);
        Assert.Equal(0, request.Releases);
    }
}
