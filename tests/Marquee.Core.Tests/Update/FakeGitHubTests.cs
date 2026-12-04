using System.Net;
using Marquee.Core.Tests.IO;
using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

/// <summary>The fakes' own behaviour, so a downloader test that fails is never a fake that misbehaves.</summary>
public sealed class FakeGitHubTests
{
    private const string Url = "https://github.com/athrvk/marquee-hdr-player/releases/download/v0.0.1/a";

    [Fact]
    public async Task Redirect_and_RespondStream_and_Count_work()
    {
        var fake = new FakeGitHub();
        using var http = UpdateHttp.CreateClient(fake);
        fake.Redirect(Url, 302, "https://cdn.test/a");
        fake.RespondStream("https://cdn.test/a", new MemoryStream([7, 8, 9]), 3);

        var first = await http.GetAsync(Url);
        Assert.Equal(HttpStatusCode.Found, first.StatusCode);
        var second = await http.GetAsync(first.Headers.Location);
        Assert.Equal(3, second.Content.Headers.ContentLength);
        Assert.Equal(new byte[] { 7, 8, 9 }, await second.Content.ReadAsByteArrayAsync());
        Assert.Equal(1, fake.Count(Url));
        Assert.Equal(2, fake.Requests.Count);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("https://cdn.test/none")).StatusCode);
    }

    [Fact]
    public async Task SignalStream_serves_scripted_chunks_then_numbers_the_pending_reads()
    {
        var stream = new SignalStream([1, 2, 3, 4]);
        var buffer = new byte[3];
        Assert.Equal(3, await stream.ReadAsync(buffer));      // scripted, split
        Assert.Equal(1, await stream.ReadAsync(buffer));      // the rest of the chunk
        Assert.False(stream.ReadPending(1).IsCompleted);

        var read1 = stream.ReadAsync(buffer).AsTask();
        await Guard.CompletedAsync(stream.ReadPending(1), "pending 1");
        Assert.False(read1.IsCompleted);
        Assert.False(stream.ReadPending(2).IsCompleted);
        stream.Release([5, 6]);
        Assert.Equal(2, await Guard.ResultAsync(read1, "read 1"));

        var read2 = stream.ReadAsync(buffer).AsTask();
        await Guard.CompletedAsync(stream.ReadPending(2), "pending 2");
        stream.End();
        Assert.Equal(0, await Guard.ResultAsync(read2, "read 2"));
        Assert.Equal(0, await stream.ReadAsync(buffer));
    }

    [Fact]
    public async Task SignalStream_pending_read_is_cancelled_by_its_token()
    {
        var stream = new SignalStream();
        using var cts = new CancellationTokenSource();
        var read = stream.ReadAsync(new byte[1], cts.Token).AsTask();
        await Guard.CompletedAsync(stream.ReadPending(1), "pending");
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Guard.ResultAsync(read, "cancelled"));
    }
}
