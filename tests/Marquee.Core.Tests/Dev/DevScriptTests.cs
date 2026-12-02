using Marquee.Core.Dev;

namespace Marquee.Core.Tests.Dev;

public class DevScriptTests
{
    private static DevStep One(string line)
    {
        var parse = DevScript.Parse(line);
        Assert.Null(parse.Error);
        return Assert.Single(parse.Steps);
    }

    private static DevScriptError Fails(string text)
    {
        var parse = DevScript.Parse(text);
        Assert.Empty(parse.Steps);
        return Assert.IsType<DevScriptError>(parse.Error);
    }

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    // ---- Every step kind ----

    [Fact]
    public void Seek_takes_a_time()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.Seek, "seek 95.5", Time: S(95.5)), One("seek 95.5"));
    }

    [Fact]
    public void Skip_forward_and_back_by_the_sign()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.Skip, "skip +10", Forward: true), One("skip +10"));
        Assert.Equal(new DevStep(1, null, DevStepKind.Skip, "skip -10", Forward: false), One("skip -10"));
    }

    [Theory]
    [InlineData("skip -5")]
    [InlineData("skip +5")]
    [InlineData("skip +10.0")]
    [InlineData("skip -010")]
    [InlineData("skip +ten")]
    [InlineData("skip +")]
    public void Skip_takes_only_plus_10_or_minus_10(string line)
    {
        var error = Fails(line);
        Assert.Equal(1, error.Line);
        Assert.Contains("+10 or -10", error.Reason);
    }

    [Fact]
    public void Play_and_pause()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.Play, "play"), One("play"));
        Assert.Equal(new DevStep(1, null, DevStepKind.Pause, "pause"), One("pause"));
    }

    [Fact]
    public void Audio_takes_a_stream_index()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.Audio, "audio 4", Stream: 4), One("audio 4"));
    }

    [Fact]
    public void Subtitle_takes_a_stream_index_or_off()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.Subtitle, "subtitle 3", Stream: 3), One("subtitle 3"));
        Assert.Equal(new DevStep(1, null, DevStepKind.Subtitle, "subtitle off", Stream: null), One("subtitle off"));
    }

    [Fact]
    public void Bar_hold_and_release()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.Bar, "bar hold", On: true), One("bar hold"));
        Assert.Equal(new DevStep(1, null, DevStepKind.Bar, "bar release", On: false), One("bar release"));
    }

    [Fact]
    public void Window_takes_a_size()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.Window, "window 1280x720", Width: 1280, Height: 720), One("window 1280x720"));
    }

    [Fact]
    public void Fullscreen_on_and_off()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.Fullscreen, "fullscreen on", On: true), One("fullscreen on"));
        Assert.Equal(new DevStep(1, null, DevStepKind.Fullscreen, "fullscreen off", On: false), One("fullscreen off"));
    }

    [Fact]
    public void State_stats_and_quit_take_nothing()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.State, "state"), One("state"));
        Assert.Equal(new DevStep(1, null, DevStepKind.Stats, "stats"), One("stats"));
        Assert.Equal(new DevStep(1, null, DevStepKind.Quit, "quit"), One("quit"));
    }

    [Fact]
    public void Snap_takes_a_name()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.Snap, "snap pgs-two", Name: "pgs-two"), One("snap pgs-two"));
        Assert.Equal("Bar_lifted.2", One("snap Bar_lifted.2").Name);
    }

    [Fact]
    public void Wait_takes_seconds()
    {
        Assert.Equal(new DevStep(1, null, DevStepKind.Wait, "wait 2.5", Time: S(2.5)), One("wait 2.5"));
    }

    [Fact]
    public void Keywords_ignore_case_and_extra_spaces()
    {
        var step = One("  AT 1.2   Seek   3  ");
        Assert.Equal(new DevStep(1, S(1.2), DevStepKind.Seek, "AT 1.2   Seek   3", Time: S(3)), step);
    }

    // ---- Every time form ----

    [Theory]
    [InlineData("95", 95.0)]
    [InlineData("95.5", 95.5)]
    [InlineData("0", 0.0)]
    [InlineData("1.25", 1.25)]
    [InlineData("01:35", 95.0)]
    [InlineData("1:35.5", 95.5)]
    [InlineData("75:00", 4500.0)]
    [InlineData("01:02:03", 3723.0)]
    [InlineData("1:02:03.250", 3723.25)]
    public void Times_in_seconds_mm_ss_and_hh_mm_ss(string text, double seconds)
    {
        Assert.True(DevScript.TryParseTime(text, out var time));
        Assert.Equal(TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond)), time);
    }

    [Fact]
    public void A_fraction_is_exact()
    {
        Assert.True(DevScript.TryParseTime("1.2", out var time));
        Assert.Equal(TimeSpan.FromTicks(12_000_000), time);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("1e3")]
    [InlineData("1.")]
    [InlineData(".5")]
    [InlineData("1,5")]
    [InlineData("1:60")]
    [InlineData("1:2:60")]
    [InlineData("1:60:00")]
    [InlineData("1:2:3:4")]
    [InlineData(":30")]
    [InlineData("1::30")]
    [InlineData("1.5:30")]
    public void Bad_times_are_refused(string text)
    {
        Assert.False(DevScript.TryParseTime(text, out _));
    }

    // ---- at prefixes ----

    [Fact]
    public void At_prefixes_a_step_with_its_time()
    {
        Assert.Equal(new DevStep(1, S(3.3), DevStepKind.Snap, "at 3.3 snap pgs-two", Name: "pgs-two"), One("at 3.3 snap pgs-two"));
        Assert.Equal(S(95), One("at 1:35 state").At);
        Assert.Equal(S(3723.5), One("at 01:02:03.5 stats").At);
    }

    // ---- Comments, blank lines, numbering ----

    [Fact]
    public void Comments_and_blank_lines_are_skipped_and_steps_keep_their_line_numbers()
    {
        var parse = DevScript.Parse("# a check\r\n\r\nstate\n   \n  # indented comment\nat 1.2 state\r\nquit\n");
        Assert.Null(parse.Error);
        Assert.Equal(
        [
            new DevStep(3, null, DevStepKind.State, "state"),
            new DevStep(6, S(1.2), DevStepKind.State, "at 1.2 state"),
            new DevStep(7, null, DevStepKind.Quit, "quit"),
        ], parse.Steps);
    }

    [Fact]
    public void An_empty_script_has_no_steps_and_no_error()
    {
        var parse = DevScript.Parse("\n# nothing\n");
        Assert.Null(parse.Error);
        Assert.Empty(parse.Steps);
    }

    // ---- Each error, with its line number; the first error wins and no step is kept ----

    [Fact]
    public void An_unknown_step_is_an_error()
    {
        var error = Fails("state\njump 4\n");
        Assert.Equal(2, error.Line);
        Assert.Contains("unknown step", error.Reason);
        Assert.Contains("jump", error.Reason);
    }

    [Theory]
    [InlineData("seek soon")]
    [InlineData("seek -3")]
    [InlineData("at x state")]
    [InlineData("wait 1:60")]
    public void A_bad_time_is_an_error(string line)
    {
        var error = Fails(line);
        Assert.Equal(1, error.Line);
        Assert.Contains("bad time", error.Reason);
    }

    [Theory]
    [InlineData("window 1280")]
    [InlineData("window 1280x")]
    [InlineData("window x720")]
    [InlineData("window 0x720")]
    [InlineData("window 1280x-720")]
    [InlineData("window 12.5x720")]
    [InlineData("window 1280*720")]
    public void A_bad_size_is_an_error(string line)
    {
        Assert.Contains("bad size", Fails(line).Reason);
    }

    [Theory]
    [InlineData("skip 10")]
    [InlineData("skip *10")]
    public void A_skip_without_a_sign_is_an_error(string line)
    {
        Assert.Contains("sign", Fails(line).Reason);
    }

    [Theory]
    [InlineData("seek")]
    [InlineData("skip")]
    [InlineData("audio")]
    [InlineData("subtitle")]
    [InlineData("bar")]
    [InlineData("window")]
    [InlineData("fullscreen")]
    [InlineData("snap")]
    [InlineData("wait")]
    [InlineData("at 3")]
    [InlineData("at")]
    public void A_missing_argument_is_an_error(string line)
    {
        Assert.Contains("missing", Fails(line).Reason);
    }

    [Theory]
    [InlineData("state now")]
    [InlineData("play 2")]
    [InlineData("seek 3 4")]
    [InlineData("bar hold tight")]
    public void An_extra_argument_is_an_error(string line)
    {
        Assert.Contains("unexpected", Fails(line).Reason);
    }

    [Theory]
    [InlineData("audio two")]
    [InlineData("audio -1")]
    [InlineData("subtitle on")]
    public void A_bad_stream_index_is_an_error(string line)
    {
        Assert.Contains("bad stream", Fails(line).Reason);
    }

    [Theory]
    [InlineData("bar up")]
    [InlineData("fullscreen yes")]
    public void A_bad_switch_word_is_an_error(string line)
    {
        Assert.Contains("bad argument", Fails(line).Reason);
    }

    [Theory]
    [InlineData("snap ../up")]
    [InlineData("snap a/b")]
    [InlineData("snap a\\b")]
    [InlineData("snap ..")]
    [InlineData("snap c:x")]
    public void A_snap_name_that_is_not_a_plain_file_name_is_an_error(string line)
    {
        Assert.Contains("bad snap name", Fails(line).Reason);
    }

    [Fact]
    public void At_cannot_prefix_another_at()
    {
        Assert.Contains("unknown step", Fails("at 1 at 2 state").Reason);
    }

    [Fact]
    public void The_first_error_wins()
    {
        var error = Fails("state\nseek\njump\n");
        Assert.Equal(2, error.Line);
    }
}
