using System.Collections.Concurrent;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.IO;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// The production network chain, ResilientHttpSource → ReadAheadSource → MarqueeSource, over a
/// <see cref="FakeHttpHandler"/>, with the HTTP source on a <see cref="TestClock"/>. Fake time moves only when the test
/// advances it, so a stall timeout, backoff or give-up never happens on its own: a server pause just holds until the
/// test releases it, however slow the machine. The test fires a stall timeout only while the source is provably parked
/// on it (<see cref="FireStall"/>), as the IO tests do.
/// </summary>
internal sealed class NetworkRig
{
    public static readonly Uri Url = new("http://example.test/clip.mkv");

    /// <summary>
    /// The spec's values, except two:
    /// <list type="bullet">
    /// <item>No backoff, so a retry goes out at once and the only timers are stall timeouts.</item>
    /// <item>A small read-ahead (not 64 MB), so the read-ahead doesn't swallow the whole clip and the network trouble
    /// lands while the pump is reading.</item>
    /// </list>
    /// </summary>
    public static readonly ResilienceOptions Options = ResilienceOptions.Default with { Backoff = [], ReadAheadBytes = 128 * 1024 };

    /// <summary>The spec's values with the small read-ahead, backoff included: for driving a give-up (<see cref="GiveUp"/>).</summary>
    public static readonly ResilienceOptions WithBackoff = ResilienceOptions.Default with { ReadAheadBytes = 128 * 1024 };

    private readonly ResilienceOptions _options;
    private readonly object _gate = new();
    private readonly List<SourceState> _states = [];
    private readonly List<int> _timersAtRetry = [];

    private NetworkRig(FakeHttpHandler handler, ResilienceOptions options)
    {
        Handler = handler;
        _options = options;
        Http = new ResilientHttpSource(Url, options, handler, Clock);
        ReadAhead = new ReadAheadSource(Http, options.ReadAheadBytes);
        // After the read-ahead's own subscription, which relays synchronously to the MarqueeSource: once a state is
        // recorded here, MarqueeSource.SourceState already has it. (No state can come before this: nothing fails
        // until the test moves the clock or the scripted server dies, after Open.)
        Http.StateChanged += s =>
        {
            lock (_gate)
            {
                _states.Add(s);
                // Raised just before the backoff delay: the next timer created is that delay.
                if (s is SourceState.Retrying) _timersAtRetry.Add(Clock.TimersCreated);
            }
        };
    }

    public FakeHttpHandler Handler { get; }

    public TestClock Clock { get; } = new();

    public ResilientHttpSource Http { get; }

    public ReadAheadSource ReadAhead { get; }

    public MarqueeSource Source { get; private set; } = null!;

    /// <summary>The HTTP source's states, in order, as it raised them.</summary>
    public IReadOnlyList<SourceState> States
    {
        get
        {
            lock (_gate) return [.. _states];
        }
    }

    public override string ToString() =>
        $"states [{string.Join(", ", States)}] range starts [{string.Join(", ", Handler.RangeStarts)}] " +
        $"pause triggered={Handler.PauseTriggered} waits={Handler.PauseWaitsEntered} released={Handler.Released} " +
        $"fake time {Clock.GetUtcNow() - Clock.Start}";

    /// <summary>
    /// Opens the chain. <see cref="MarqueeSource.Open"/> reads the container header over the network, so it runs on a
    /// worker under the hang guard: a pause offset inside the header would hold it for good.
    /// </summary>
    public static NetworkRig Open(FakeHttpHandler handler, PlaybackEnvironment env, ResilienceOptions? options = null)
    {
        var rig = new NetworkRig(handler, options ?? Options);
        rig.Source = Guard.Result(
            Task.Run(() => MarqueeSource.Open(rig.ReadAhead, env)), "opening over HTTP (is the pause inside the header?)");
        return rig;
    }

    /// <summary>
    /// Waits until the pump has taken everything the read-ahead had before the pause: the read-ahead's producer waits on
    /// the paused server and the pump waits on the read-ahead (or for room in a full queue). Nothing has been consumed if
    /// no player has started, so the pump's queues then hold exactly what the bytes before the pause decode to.
    /// </summary>
    public void WaitUntilDrainedToThePause()
    {
        Guard.WaitUntil(
            () => Handler.PauseWaitsEntered >= 1 && (ReadAhead.IsReadInProgress || Source.IsPumpIdle),
            $"the pump draining the bytes before the pause: {this}");
    }

    /// <summary>
    /// Once a request or body read waits on the paused server for the <paramref name="pauseWait"/>th time, fires that
    /// wait's stall timeout (armed just before it, so it is the clock's latest timer), and waits for the Retrying it causes.
    /// </summary>
    public TestClock.ArmedTimer FireStall(int pauseWait)
    {
        Guard.WaitUntil(() => Handler.PauseWaitsEntered == pauseWait, $"pause wait {pauseWait}: {this}");
        int retries = RetryCount;
        var stall = Clock.LastTimer;
        Assert.Equal(_options.StallTimeout, stall.DueTime);
        Clock.AdvanceTo(stall);
        Guard.WaitUntil(() => RetryCount > retries, $"the Retrying after stall {pauseWait}: {this}");
        return stall;
    }

    /// <summary>
    /// For a dead server: waits until the first retry is parked on its backoff (the source's only timer then), then moves
    /// fake time on by the whole give-up budget. The retry after it finds the budget spent and the source gives up.
    /// </summary>
    public void GiveUp()
    {
        Assert.NotEmpty(_options.Backoff);
        Guard.WaitUntil(
            () =>
            {
                lock (_gate) return _timersAtRetry.Count >= 1 && Clock.TimersCreated > _timersAtRetry[0];
            },
            $"the first retry's backoff: {this}");
        Clock.Advance(_options.GiveUpAfter);
    }

    private int RetryCount
    {
        get
        {
            lock (_gate) return _states.Count(s => s is SourceState.Retrying);
        }
    }
}
