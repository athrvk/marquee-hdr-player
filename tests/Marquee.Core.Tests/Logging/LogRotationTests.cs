using Marquee.Core.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Logging;

public sealed class LogRotationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-log-" + Guid.NewGuid().ToString("N"));

    public LogRotationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Make(string prefix, int n)
    {
        var name = $"{prefix}_20260101_0000{n:00}_100.log";
        File.WriteAllText(Path.Combine(_dir, name), "x");
        return name;
    }

    [Fact]
    public void Prune_counts_the_pidless_names_of_0_5_0_with_the_release_kind()
    {
        var old = Enumerable.Range(1, 8).Select(n => $"marquee_2026113{n}_101010.log").ToList();
        var fresh = Enumerable.Range(1, 5).Select(n => $"marquee_20261201_10101{n}_42.log").ToList();
        var dev = new[] { "marquee-dev_20261201_101010_42.log", "marquee-dev_20261130_101010.log" };
        var other = "marquee_notes.log";
        foreach (var n in old.Concat(fresh).Concat(dev).Append(other)) File.WriteAllText(Path.Combine(_dir, n), "x");

        LogRotation.Prune(_dir, dev: false);

        var left = Directory.GetFiles(_dir).Select(Path.GetFileName).ToHashSet();
        foreach (var n in fresh) Assert.Contains(n, left);
        foreach (var n in old.Skip(3)) Assert.Contains(n, left);
        foreach (var n in old.Take(3)) Assert.DoesNotContain(n, left);
        foreach (var n in dev) Assert.Contains(n, left);
        Assert.Contains(other, left);
        Assert.Equal(10 + 2 + 1, left.Count);
    }

    [Fact]
    public void The_session_file_name_carries_the_pid()
    {
        var now = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        Assert.Equal("marquee_20260304_050607_4242.log", LogRotation.SessionFileName(now, 4242, dev: false));
        Assert.Equal("marquee-dev_20260304_050607_4242.log", LogRotation.SessionFileName(now, 4242, dev: true));
    }

    [Fact]
    public void Prune_keeps_the_newest_10_of_its_own_kind()
    {
        var release = Enumerable.Range(1, 12).Select(n => Make("marquee", n)).ToList();
        var dev = Enumerable.Range(1, 3).Select(n => Make("marquee-dev", n)).ToList();

        LogRotation.Prune(_dir, dev: false);

        var left = Directory.GetFiles(_dir).Select(Path.GetFileName).ToHashSet();
        Assert.Equal(13, left.Count);
        Assert.DoesNotContain(release[0], left);
        Assert.DoesNotContain(release[1], left);
        Assert.Contains(release[2], left);
        Assert.Contains(release[11], left);
        Assert.All(dev, d => Assert.Contains(d, left));
    }

    [Fact]
    public void Prune_of_a_missing_folder_does_nothing()
    {
        LogRotation.Prune(Path.Combine(_dir, "nope"), dev: false);
    }

    [Fact]
    public void Prune_skips_a_file_held_open()
    {
        var release = Enumerable.Range(1, 12).Select(n => Make("marquee", n)).ToList();
        var messages = new List<string>();

        using var held = new SessionLog(_dir, release[0], detailed: false, new FakeTimeProvider(), null);
        LogRotation.Prune(_dir, dev: false, log: messages.Add);

        Assert.True(File.Exists(Path.Combine(_dir, release[0])));
        Assert.False(File.Exists(Path.Combine(_dir, release[1])));
        Assert.Single(messages);
    }
}
