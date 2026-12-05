using Marquee.Core.AppData;
using Marquee.Core.Update;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Update;

/// <summary>
/// The first-run card's update switch (M10 fix round 1): it shows what is in effect after a failed save, and an "off" that
/// could not be saved holds for the rest of the process, so the checker sends nothing whatever the file says.
/// </summary>
public sealed class UpdateSwitchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marquee-update-switch-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _path;
    private readonly SettingsStore _settings;

    public UpdateSwitchTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "settings.json");
        _settings = new SettingsStore(_path);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private UpdateSwitch Switch() => new(_settings.LoadUpdateCheck, _settings.SaveUpdateCheck);

    // A readable file whose write fails: the store writes through "<path>.tmp", so a folder of that name makes the write throw.
    private void BreakWrites() => Directory.CreateDirectory(_path + ".tmp");

    private void FixWrites() => Directory.Delete(_path + ".tmp");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_saved_change_shows_the_new_state_and_logs_it(bool on)
    {
        if (on) File.WriteAllText(_path, """{ "updateCheck": false }""");
        var sw = Switch();

        var change = sw.Toggle(on);

        Assert.Equal(on, change.Shown);
        Assert.Equal($"update: check switched {(on ? "on" : "off")} (saved)", change.Line);
        Assert.False(change.HeldOff);
        Assert.Equal(on, _settings.LoadUpdateCheck());
        Assert.Equal(on, sw.Read());
        Assert.Equal(on, sw.InEffect());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_unreadable_file_shows_off_and_logs_the_spec_line(bool on)
    {
        File.WriteAllText(_path, "{ not json");
        var sw = Switch();

        var change = sw.Toggle(on);

        Assert.False(change.Shown); // unreadable settings read off: the click never draws a state that isn't in effect
        Assert.Equal("update: settings unreadable, switch not saved", change.Line);
        Assert.Equal("{ not json", File.ReadAllText(_path)); // never overwritten
        Assert.NotEqual(true, sw.Read()); // the checker sees off (false) or unreadable (null), never on
        Assert.False(sw.InEffect());
    }

    [Fact]
    public void A_failed_off_holds_off_for_the_session_though_the_file_still_says_on()
    {
        BreakWrites();
        var sw = Switch();

        var change = sw.Toggle(false);

        Assert.False(change.Shown);
        Assert.Equal("update: settings not saved (write failed), switch shows off", change.Line);
        Assert.True(change.HeldOff);
        Assert.True(sw.OffForSession);
        Assert.True(_settings.LoadUpdateCheck()); // the file (absent) still means on
        Assert.False(sw.Read()); // but the checker reads off
        Assert.False(sw.InEffect());
    }

    [Fact]
    public void A_failed_on_shows_what_the_file_says()
    {
        File.WriteAllText(_path, """{ "updateCheck": false }""");
        BreakWrites();
        var sw = Switch();

        var change = sw.Toggle(true);

        Assert.False(change.Shown);
        Assert.Equal("update: settings not saved (write failed), switch shows off", change.Line);
        Assert.False(change.HeldOff);
        Assert.False(sw.Read());
    }

    [Fact]
    public void A_failed_on_after_a_held_off_keeps_the_hold()
    {
        BreakWrites();
        var sw = Switch();
        sw.Toggle(false);

        var change = sw.Toggle(true);

        Assert.False(change.Shown); // the file says on, but the hold is in effect
        Assert.Equal("update: settings not saved (write failed), switch shows off", change.Line);
        Assert.True(sw.OffForSession);
        Assert.False(sw.Read());
    }

    [Fact]
    public void A_saved_on_lifts_the_hold()
    {
        BreakWrites();
        var sw = Switch();
        sw.Toggle(false);
        FixWrites();

        var change = sw.Toggle(true);

        Assert.True(change.Shown);
        Assert.False(sw.OffForSession);
        Assert.True(sw.Read());
    }

    [Fact]
    public async Task A_checker_reading_the_switch_sends_nothing_after_a_failed_off()
    {
        BreakWrites();
        var sw = Switch();
        sw.Toggle(false);
        var fake = new FakeGitHub();
        var log = new List<string>();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 5, 10, 30, 0, TimeSpan.Zero));
        var store = new UpdateStore(Path.Combine(_dir, "update.json"));
        // The dev seam makes every call due and skips the disclosure: only the switch can stop the request.
        var checker = new UpdateChecker(new GitHubReleaseFeed(UpdateHttp.CreateClient(fake), clock, log.Add), store, sw.Read, clock,
            UpdateKind.Installed, new ReleaseVersion(0, 10, 0), devSeam: true, Path.Combine(_dir, "updates"), log.Add);

        Assert.Null(await checker.CheckAsync(disclosedAtStartup: true, CancellationToken.None));
        Assert.Empty(fake.Requests);
        Assert.Contains("update: off (turned off in settings)", log);
    }
}
