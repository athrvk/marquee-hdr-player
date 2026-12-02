using Marquee.Core.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Logging;

public sealed class SessionLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-log-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 3, 4, 5, 6, 7, 89, TimeSpan.Zero));

    public SessionLogTests() => _clock.SetLocalTimeZone(TimeZoneInfo.Utc);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string[] ReadLines(SessionLog log)
    {
        using var fs = new FileStream(log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void Lines_carry_a_local_time_and_a_level()
    {
        using var log = new SessionLog(_dir, "a.log", detailed: false, _clock, null);
        log.Info("hello");
        log.Warn("careful");
        log.Error("broken");

        Assert.Equal(["05:06:07.089 INFO hello", "05:06:07.089 WARN careful", "05:06:07.089 ERROR broken"], ReadLines(log));
    }

    [Fact]
    public void Detail_lines_are_written_only_when_detailed()
    {
        using var quiet = new SessionLog(_dir, "quiet.log", detailed: false, _clock, null);
        quiet.Info("a");
        quiet.Detail("hidden");
        Assert.Single(ReadLines(quiet));
        Assert.False(quiet.Detailed);

        using var loud = new SessionLog(_dir, "loud.log", detailed: true, _clock, null);
        loud.Info("a");
        loud.Detail("shown");
        Assert.Equal(2, ReadLines(loud).Length);
        Assert.EndsWith("shown", ReadLines(loud)[1]);
        Assert.True(loud.Detailed);
    }

    [Fact]
    public void The_log_stops_at_the_cap_with_one_last_line()
    {
        using var log = new SessionLog(_dir, "cap.log", detailed: false, _clock, null, capBytes: 200);
        for (int i = 0; i < 100; i++) log.Info("line " + i);

        var lines = ReadLines(log);
        Assert.Equal("05:06:07.089 INFO log capped at 10 MB", lines[^1]);
        Assert.Equal(1, lines.Count(l => l.EndsWith("log capped at 10 MB")));
        Assert.True(lines.Length < 100);
        var size = new FileInfo(log.FilePath).Length;
        log.Info("more");
        Assert.Equal(size, new FileInfo(log.FilePath).Length);
    }

    [Fact]
    public void A_line_is_masked_before_it_is_written()
    {
        var profile = Path.Combine(Path.GetTempPath(), "profile-home");
        using var log = new SessionLog(_dir, "m.log", detailed: false, _clock, profile);
        log.Info("file " + Path.Combine(profile, "v", "x.mkv") + " from http://127.0.0.1:11470/" + new string('b', 40) + "/0?k=1");

        Assert.EndsWith("file ~\\v\\x.mkv from http://127.0.0.1:11470/<id>/0?…", ReadLines(log)[0]);
    }

    [Fact]
    public void The_file_cannot_be_deleted_while_open()
    {
        using var log = new SessionLog(_dir, "held.log", detailed: false, _clock, null);
        log.Info("x");
        Assert.Throws<IOException>(() => File.Delete(log.FilePath));
    }

    [Fact]
    public void An_unusable_folder_never_throws()
    {
        var blocker = Path.Combine(Path.GetTempPath(), "marquee-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(blocker);
        try
        {
            var file = Path.Combine(blocker, "file");
            File.WriteAllText(file, "x");
            using var log = new SessionLog(Path.Combine(file, "sub"), "a.log", detailed: true, _clock, null);
            log.Info("a");
            log.Detail("b");
        }
        finally { Directory.Delete(blocker, true); }
    }

    [Fact]
    public void Parallel_writers_produce_whole_lines()
    {
        using var log = new SessionLog(_dir, "p.log", detailed: false, _clock, null);
        Parallel.For(0, 200, i => log.Info("msg " + i));
        var lines = ReadLines(log);
        Assert.Equal(200, lines.Length);
        Assert.All(lines, l => Assert.Matches(@"^05:06:07\.089 INFO msg \d+$", l));
    }
}
