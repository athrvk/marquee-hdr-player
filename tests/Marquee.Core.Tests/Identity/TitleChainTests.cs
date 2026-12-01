using Marquee.Core.Identity;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Identity;

public class TitleChainTests
{
    private const string StatsUrl = "http://127.0.0.1:11470/testid/0/stats.json";
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Stremio_url_reads_only_streamName_from_stats_json()
    {
        var stub = new StubHttpHandler().Respond(StatsUrl, 200,
            "{\"streamName\":\"Northbound.S01E03.The.Pass.2160p.mkv\",\"peers\":12,\"downloaded\":1}");
        var chain = new TitleChain(new FakeTimeProvider(), stub);

        var name = await chain.LocalFileNameAsync("http://127.0.0.1:11470/testid/0");

        Assert.Equal("Northbound.S01E03.The.Pass.2160p.mkv", name);
        Assert.Equal([StatsUrl], stub.Requests);
    }

    [Theory]
    [InlineData("http://127.0.0.1:11470/testid/0", "http://127.0.0.1:11470/testid/0/stats.json")]
    [InlineData("http://127.0.0.1:11470/testid/0/extra", null)]
    [InlineData("http://127.0.0.1:8080/testid/0", null)]
    [InlineData("http://127.0.0.1:11470/testid/name", null)]
    [InlineData("https://media.example.invalid/testid/0", null)]
    public void StatsUrl_matches_only_the_local_stremio_shape(string location, string? expected)
    {
        Assert.Equal(expected, TitleChain.StatsUrl(location)?.AbsoluteUri);
    }

    [Fact]
    public async Task Other_urls_make_no_request_and_use_the_decoded_last_segment()
    {
        var stub = new StubHttpHandler();
        var chain = new TitleChain(new FakeTimeProvider(), stub);

        var name = await chain.LocalFileNameAsync("https://media.example.invalid/files/Northbound.S01E03.The%20Pass.mkv");

        Assert.Equal("Northbound.S01E03.The Pass.mkv", name);
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task A_last_segment_without_a_media_extension_is_no_name()
    {
        var stub = new StubHttpHandler();
        var chain = new TitleChain(new FakeTimeProvider(), stub);

        Assert.Null(await chain.LocalFileNameAsync("https://media.example.invalid/stream/0"));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("", 500)]
    [InlineData("<html>", 200)]
    [InlineData("{}", 200)]
    [InlineData("{\"streamName\":42}", 200)]
    [InlineData("{\"streamName\":\"  \"}", 200)]
    public async Task A_bad_stats_answer_is_no_name_once_the_budget_runs_out(string body, int status)
    {
        var stub = new SequenceHandler(_ => (status, body));
        var clock = new RetryClock();
        var chain = new TitleChain(clock, stub);

        var pending = chain.LocalFileNameAsync("http://127.0.0.1:11470/testid/0");
        await stub.RunUntilDoneAsync(pending, clock);

        Assert.Null(await pending.WaitAsync(HangGuard));
    }

    [Fact]
    public async Task A_cold_stream_is_named_once_stremio_knows_it()
    {
        var stub = new SequenceHandler(n => n < 3 ? (200, "{}") : (200, "{\"streamName\":\"Northbound.S01E03.The.Pass.mkv\"}"));
        var clock = new RetryClock();
        var chain = new TitleChain(clock, stub);

        var pending = chain.LocalFileNameAsync("http://127.0.0.1:11470/testid/0");
        await stub.RunUntilDoneAsync(pending, clock);

        Assert.Equal("Northbound.S01E03.The.Pass.mkv", await pending.WaitAsync(HangGuard));
        Assert.Equal(3, stub.Count);
    }

    [Fact]
    public async Task A_stream_that_never_gets_a_name_gives_up_after_30_s()
    {
        var stub = new SequenceHandler(_ => (200, "{}"));
        var clock = new RetryClock();
        var chain = new TitleChain(clock, stub);

        var pending = chain.LocalFileNameAsync("http://127.0.0.1:11470/testid/0");
        await stub.RunUntilDoneAsync(pending, clock);

        Assert.Null(await pending.WaitAsync(HangGuard));
        var after = stub.Count;
        // One request per virtual second from t = 0; at t = 30 the retry delay and the budget fall due together, and their order
        // isn't something this test should depend on, so one more request is allowed. The give-up itself is proven above.
        Assert.InRange(after, 30, 31);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(after, stub.Count);
    }

    [Fact]
    public async Task A_transient_error_is_retried()
    {
        var stub = new SequenceHandler(n => n < 2 ? (503, "") : (200, "{\"streamName\":\"Northbound.S01E03.mkv\"}"));
        var clock = new RetryClock();
        var chain = new TitleChain(clock, stub);

        var pending = chain.LocalFileNameAsync("http://127.0.0.1:11470/testid/0");
        await stub.RunUntilDoneAsync(pending, clock);

        Assert.Equal("Northbound.S01E03.mkv", await pending.WaitAsync(HangGuard));
        Assert.Equal(2, stub.Count);
    }

    [Fact]
    public async Task A_dropped_connection_mid_answer_is_retried()
    {
        var stub = new SequenceHandler(
            n => n switch
            {
                1 => throw new HttpRequestException("refused"),
                2 => throw new IOException("connection reset"),
                _ => (200, "{\"streamName\":\"Northbound.S01E03.mkv\"}"),
            });
        var clock = new RetryClock();
        var chain = new TitleChain(clock, stub);

        var pending = chain.LocalFileNameAsync("http://127.0.0.1:11470/testid/0");
        await stub.RunUntilDoneAsync(pending, clock);

        Assert.Equal("Northbound.S01E03.mkv", await pending.WaitAsync(HangGuard));
        Assert.Equal(3, stub.Count);
    }

    [Fact]
    public async Task Caller_cancellation_ends_quietly()
    {
        var stub = new SequenceHandler(_ => (200, "{}"));
        var clock = new RetryClock();
        var chain = new TitleChain(clock, stub);
        using var cts = new CancellationTokenSource();

        var pending = chain.LocalFileNameAsync("http://127.0.0.1:11470/testid/0", cts.Token);
        await stub.NextRequest(); // first answer is unnamed; the chain is now waiting to retry
        cts.Cancel();

        Assert.Null(await pending.WaitAsync(HangGuard));
        Assert.Equal(1, stub.Count);
    }

    [Fact]
    public async Task A_streamName_with_a_folder_keeps_the_file_part()
    {
        var stub = new StubHttpHandler().Respond(StatsUrl, 200, "{\"streamName\":\"Season 1/Northbound.S01E03.mkv\"}");
        var chain = new TitleChain(new FakeTimeProvider(), stub);

        Assert.Equal("Northbound.S01E03.mkv", await chain.LocalFileNameAsync("http://127.0.0.1:11470/testid/0"));
    }

    [Fact]
    public async Task A_stalled_stats_request_gives_up_after_30_s()
    {
        var stub = new StubHttpHandler().Hang(StatsUrl);
        var clock = new FakeTimeProvider();
        var chain = new TitleChain(clock, stub);

        var pending = chain.LocalFileNameAsync("http://127.0.0.1:11470/testid/0");
        await stub.Entered.WaitAsync(HangGuard);
        clock.Advance(TitleChain.StatsTimeout);

        Assert.Null(await pending.WaitAsync(HangGuard));
    }

    [Fact]
    public async Task A_local_path_gives_its_file_name()
    {
        var chain = new TitleChain(new FakeTimeProvider(), new StubHttpHandler());
        var path = Path.Combine(Path.GetTempPath(), "Glass Orchard (2021).mkv");

        Assert.Equal("Glass Orchard (2021).mkv", await chain.LocalFileNameAsync(path));
    }

    [Fact]
    public void PickWithStep_names_the_step_the_name_came_from()
    {
        var local = Path.Combine(Path.GetTempPath(), "Northbound.S01E03.The.Pass.1080p.mkv");
        Assert.Equal(("local.mkv", TitleStep.LocalFile), TitleChain.PickWithStep(local, "local.mkv", "cd.mkv", "Container"));
        Assert.Equal(("stats.mkv", TitleStep.StremioStats),
            TitleChain.PickWithStep("http://127.0.0.1:11470/testid/0", "stats.mkv", null, null));
        Assert.Equal(("Northbound.mkv", TitleStep.Url),
            TitleChain.PickWithStep("https://media.example.invalid/v/Northbound.mkv", "Northbound.mkv", null, null));
        Assert.Equal(("cd.mkv", TitleStep.ContentDisposition),
            TitleChain.PickWithStep("https://media.example.invalid/v/1", " ", "cd.mkv", "Container"));
        Assert.Equal(("Container", TitleStep.ContainerTitle),
            TitleChain.PickWithStep("https://media.example.invalid/v/1", null, "", "Container"));
        Assert.Equal((null, TitleStep.None), TitleChain.PickWithStep("https://media.example.invalid/v/1", null, null, " "));
    }

    [Theory]
    [InlineData(TitleStep.LocalFile, "local file")]
    [InlineData(TitleStep.StremioStats, "stremio stats")]
    [InlineData(TitleStep.Url, "url")]
    [InlineData(TitleStep.ContentDisposition, "content-disposition")]
    [InlineData(TitleStep.ContainerTitle, "container title")]
    [InlineData(TitleStep.None, "none")]
    public void Describe_words_each_step_for_the_log(TitleStep step, string expected) =>
        Assert.Equal(expected, TitleChain.Describe(step));

    [Fact]
    public void Pick_follows_the_chain_order()
    {
        Assert.Equal("cd.mkv", TitleChain.Pick(null, "cd.mkv", "Container"));
        Assert.Equal("Container", TitleChain.Pick(" ", null, "Container"));
        Assert.Null(TitleChain.Pick(null, null, null));
        Assert.Equal("local.mkv", TitleChain.Pick("local.mkv", "cd.mkv", "Container"));
    }

    /// <summary>A fake clock that signals each time a 1 s timer (the retry wait) is created, so a test advances only once it is parked.</summary>
    private sealed class RetryClock : FakeTimeProvider
    {
        private readonly SemaphoreSlim _parked = new(0);

        public async Task WaitRetryTimer()
        {
            if (!await _parked.WaitAsync(HangGuard)) throw new TimeoutException("The chain never parked on its retry wait.");
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == TimeSpan.FromSeconds(1)) _parked.Release();
            return timer;
        }
    }

    /// <summary>Answers each stats request from a script of (status, body) by request number; signals every request.</summary>
    private sealed class SequenceHandler(Func<int, (int Status, string Body)> script) : HttpMessageHandler
    {
        private readonly SemaphoreSlim _seen = new(0);
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public Task NextRequest() => _seen.WaitAsync(HangGuard);

        /// <summary>Drives the fake clock 1 s each time the chain parks on its retry wait, until the chain call finishes.</summary>
        public async Task RunUntilDoneAsync(Task<string?> pending, RetryClock clock)
        {
            while (!pending.IsCompleted)
            {
                var parked = clock.WaitRetryTimer();
                if (await Task.WhenAny(parked, pending) == pending) break;
                await parked;
                clock.Advance(TimeSpan.FromSeconds(1));
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var n = Interlocked.Increment(ref _count);
            var (status, body) = script(n);
            _seen.Release();
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }
}
