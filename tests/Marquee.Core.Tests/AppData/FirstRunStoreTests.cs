using Marquee.Core.AppData;

namespace Marquee.Core.Tests.AppData;

public class FirstRunStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mq-firstrun-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "first-run.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        Assert.Equal(new FirstRunState(null, AutoHdr: true), new FirstRunStore(FilePath).Load());
    }

    [Fact]
    public void Saved_state_round_trips()
    {
        var state = new FirstRunState("0.5.0", false);
        new FirstRunStore(FilePath).Save(state);
        Assert.Equal(state, new FirstRunStore(FilePath).Load());
    }

    [Fact]
    public void Corrupt_file_gives_defaults_and_logs()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{not json");
        var lines = new List<string>();
        var loaded = new FirstRunStore(FilePath, lines.Add).Load();
        Assert.Equal(new FirstRunState(null, true), loaded);
        Assert.Contains(lines, l => l.Contains("first-run"));
    }

    [Fact]
    public void Locked_file_save_does_not_throw()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{}");
        using var held = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var lines = new List<string>();
        Assert.Null(Record.Exception(() => new FirstRunStore(FilePath, lines.Add).Save(new FirstRunState("0.5.0", false))));
    }

    [Fact]
    public void A_save_that_fails_reports_it()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{}");
        var store = new FirstRunStore(FilePath);
        using var held = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.False(store.SetAutoHdr(false));
        Assert.False(store.Dismiss("0.5.0"));
    }

    [Fact]
    public void Turning_auto_hdr_off_keeps_the_dismissed_version_and_writes_the_field()
    {
        var store = new FirstRunStore(FilePath);
        Assert.True(store.Save(new FirstRunState("0.5.0")));
        Assert.True(store.SetAutoHdr(false));
        Assert.Equal(new FirstRunState("0.5.0", AutoHdr: false), store.Load());
        Assert.Contains("\"AutoHdr\":false", File.ReadAllText(FilePath));
        store.SetAutoHdr(true);
        Assert.Equal(new FirstRunState("0.5.0", AutoHdr: true), store.Load());
    }

    [Fact]
    public void Dismissing_keeps_the_auto_hdr_choice()
    {
        var store = new FirstRunStore(FilePath);
        Assert.True(store.SetAutoHdr(false)); // from no file: the defaults, with the toggle off
        Assert.True(store.Dismiss("0.5.0"));
        Assert.Equal(new FirstRunState("0.5.0", AutoHdr: false), store.Load());
    }

    [Fact]
    public void The_dolby_hint_flag_round_trips_and_keeps_the_rest()
    {
        var store = new FirstRunStore(FilePath);
        Assert.True(store.Save(new FirstRunState("0.5.0", AutoHdr: false)));
        Assert.False(store.Load().DolbyHintShown);
        Assert.True(store.SetDolbyHintShown());
        Assert.Equal(new FirstRunState("0.5.0", AutoHdr: false, DolbyHintShown: true), new FirstRunStore(FilePath).Load());
    }

    [Fact]
    public void A_file_from_before_the_dolby_hint_reads_as_not_shown()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """{"DismissedForVersion":"0.5.0","AutoHdr":false}""");
        Assert.Equal(new FirstRunState("0.5.0", AutoHdr: false, DolbyHintShown: false), new FirstRunStore(FilePath).Load());
    }

    [Fact]
    public void Changing_the_other_fields_keeps_the_dolby_hint_flag()
    {
        var store = new FirstRunStore(FilePath);
        Assert.True(store.SetDolbyHintShown());
        Assert.True(store.SetAutoHdr(false));
        Assert.True(store.Dismiss("0.5.0"));
        Assert.Equal(new FirstRunState("0.5.0", AutoHdr: false, DolbyHintShown: true), store.Load());
    }

    [Theory]
    [InlineData(false, null, "0.5.0", true)]
    [InlineData(true, null, "0.5.0", false)]
    [InlineData(false, "0.5.0", "0.5.0", false)]
    [InlineData(false, "0.4.0", "0.5.0", true)]
    public void Shows_until_default_or_dismissed_for_this_version(bool isDefault, string? dismissed, string version, bool shows)
    {
        Assert.Equal(shows, FirstRun.ShouldShow(new FirstRunState(dismissed), isDefault, version));
    }
}
