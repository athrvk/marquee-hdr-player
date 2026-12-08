using Marquee.Core.Screen;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Screen;

public class OledCareTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);

    private static (OledCare Care, FakeTimeProvider Clock, List<string> Log, Func<int> Changes) Create(
        Scene scene = Scene.Paused, bool enabled = true, TimeSpan? idle = null, TimeSpan? step = null)
    {
        var clock = new FakeTimeProvider();
        var log = new List<string>();
        var care = new OledCare(clock, log.Add, enabled, idle, step);
        int changes = 0;
        care.Changed += () => changes++;
        care.SetScene(scene);
        return (care, clock, log, () => changes);
    }

    private static OledDim Dim(OledCare care) => care.State.Dim;

    private static OledState At(int x, int y, OledDim dim = OledDim.None) => new(dim, x, y);

    /// <summary>A fake clock that counts the timers made on it.</summary>
    private sealed class CountingClock : FakeTimeProvider
    {
        public int Timers { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timers++;
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    /// <summary>A fake clock whose wall clock (<see cref="GetUtcNow"/>) can read behind its timers.</summary>
    private sealed class SkewedClock : FakeTimeProvider
    {
        public TimeSpan Behind { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() - Behind;
    }

    public static TheoryData<ScreenState, bool, bool, Scene> SceneCases()
    {
        ScreenState S(Card card, bool retrying = false, bool setup = false, bool buffering = false, string? opening = null, bool update = false) =>
            new(card, card != Card.None, false, false, buffering, null, null, retrying, setup, opening, update);
        return new TheoryData<ScreenState, bool, bool, Scene>
        {
            { S(Card.Error), false, true, Scene.Error },
            { S(Card.Error, retrying: true), false, true, Scene.Playing },
            { S(Card.Finished), false, true, Scene.Finished },
            { S(Card.Paused), false, true, Scene.Paused },
            { S(Card.None), true, false, Scene.Ready },
            { S(Card.None, buffering: true), false, true, Scene.Buffering },
            { S(Card.Error, buffering: true), false, true, Scene.Error },
            { S(Card.Error, retrying: true, buffering: true), false, true, Scene.Playing },
            { S(Card.Finished, buffering: true), false, true, Scene.Finished },
            { S(Card.Paused, buffering: true), false, true, Scene.Paused },
            { S(Card.None, buffering: true), true, false, Scene.Ready },
            { S(Card.None, opening: ScreenModel.OpeningText), false, true, Scene.Playing },
            { S(Card.Paused, setup: true), false, true, Scene.Paused },
            { S(Card.Paused, update: true), false, true, Scene.Paused },
            { S(Card.None, setup: true), true, false, Scene.Ready },
            { S(Card.None), false, false, Scene.None },
        };
    }

    [Theory]
    [MemberData(nameof(SceneCases))]
    public void SceneOf_maps_the_screen(ScreenState state, bool ready, bool hasItem, Scene expected) =>
        Assert.Equal(expected, OledCare.SceneOf(state, ready, hasItem));

    [Theory]
    [InlineData(Scene.Paused, "paused")]
    [InlineData(Scene.Finished, "finished")]
    [InlineData(Scene.Error, "error")]
    [InlineData(Scene.Ready, "ready")]
    public void A_static_scene_dims_after_exactly_three_minutes(Scene scene, string reason)
    {
        var (care, clock, log, _) = Create(scene);
        clock.Advance(OledCare.IdleToDim - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
        Assert.Equal([$"oled: faded ({reason})"], log);
    }

    [Fact]
    public void A_buffering_scene_dims_after_exactly_thirty_seconds()
    {
        var (care, clock, log, _) = Create(Scene.Buffering);
        Assert.Equal(TimeSpan.FromSeconds(30), OledCare.BufferingIdle);
        clock.Advance(OledCare.BufferingIdle - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
        Assert.Equal(["oled: faded (buffering)"], log);
    }

    [Fact]
    public void Input_during_buffering_restarts_the_thirty_seconds()
    {
        var (care, clock, _, _) = Create(Scene.Buffering);
        clock.Advance(TimeSpan.FromSeconds(20));
        care.Input(InputKind.Mouse);
        clock.Advance(OledCare.BufferingIdle - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Fact]
    public void The_debug_idle_override_sets_the_buffering_idle_too()
    {
        var (care, clock, _, _) = Create(Scene.Buffering, idle: TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(5) - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Fact]
    public void A_black_buffering_screen_wakes_when_playback_resumes()
    {
        var (care, clock, log, _) = Create(Scene.Buffering);
        clock.Advance(OledCare.BufferingIdle);
        Assert.Equal(OledDim.Black, Dim(care));
        care.SetScene(Scene.Playing);
        Assert.Equal(OledDim.None, Dim(care));
        Assert.Equal(["oled: faded (buffering)", "oled: woke (playback)"], log);
    }

    [Fact]
    public void Paused_then_buffering_switches_the_count_to_thirty_seconds()
    {
        var (care, clock, _, _) = Create(Scene.Paused);
        clock.Advance(TimeSpan.FromMinutes(1));
        care.SetScene(Scene.Buffering);
        clock.Advance(OledCare.BufferingIdle - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Fact]
    public void Buffering_that_ends_before_thirty_seconds_never_dims()
    {
        var (care, clock, log, _) = Create(Scene.Buffering);
        clock.Advance(TimeSpan.FromSeconds(20));
        care.SetScene(Scene.Playing);
        clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(OledDim.None, Dim(care));
        Assert.Empty(log);
    }

    [Fact]
    public void Buffering_with_the_stats_panel_open_goes_black_at_thirty_seconds_without_a_stats_fade()
    {
        var (care, clock, log, _) = Create(Scene.Buffering);
        care.SetStatsOpen(true);
        clock.Advance(OledCare.BufferingIdle - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
        Assert.Equal(["oled: faded (buffering)"], log);
    }

    [Theory]
    [InlineData(Scene.Paused)]
    [InlineData(Scene.Error)]
    public void A_black_buffering_screen_stays_black_when_a_static_scene_comes_up(Scene next)
    {
        var (care, clock, log, _) = Create(Scene.Buffering);
        clock.Advance(OledCare.BufferingIdle);
        care.SetScene(next);
        Assert.Equal(OledDim.Black, Dim(care));
        Assert.Equal(["oled: faded (buffering)"], log);
    }

    [Fact]
    public void Buffering_then_paused_starts_the_three_minute_count_fresh()
    {
        var (care, clock, _, _) = Create(Scene.Buffering);
        clock.Advance(TimeSpan.FromSeconds(29));
        care.SetScene(Scene.Paused);
        clock.Advance(OledCare.IdleToDim - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Theory]
    [InlineData(Scene.Playing)]
    [InlineData(Scene.None)]
    public void Playing_and_none_never_dim_in_a_day(Scene scene)
    {
        var (care, clock, log, _) = Create(scene);
        clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(OledDim.None, Dim(care));
        Assert.Empty(log);
    }

    [Fact]
    public void Input_restarts_the_count()
    {
        var (care, clock, _, _) = Create();
        clock.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(59));
        care.Input(InputKind.Mouse);
        clock.Advance(TimeSpan.FromMinutes(3) - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Theory]
    [InlineData(InputKind.Mouse, "mouse")]
    [InlineData(InputKind.Click, "click")]
    [InlineData(InputKind.Key, "key")]
    public void Each_kind_wakes_from_black(InputKind kind, string name)
    {
        var (care, clock, log, _) = Create();
        clock.Advance(OledCare.IdleToDim);
        Assert.Equal(OledDim.Black, Dim(care));
        care.Input(kind);
        Assert.Equal(OledDim.None, Dim(care));
        Assert.Equal($"oled: woke ({name})", log[^1]);
    }

    [Fact]
    public void A_move_or_click_that_woke_is_swallowed_a_key_is_not()
    {
        foreach (var (kind, expected) in new[]
        {
            (InputKind.Click, new OledWake(true, true)),
            (InputKind.Mouse, new OledWake(true, true)),
            (InputKind.Key, new OledWake(true, false)),
        })
        {
            var (care, clock, _, _) = Create();
            clock.Advance(OledCare.IdleToDim);
            Assert.Equal(expected, care.Input(kind));
        }
    }

    [Fact]
    public void Input_while_awake_is_never_swallowed()
    {
        var (care, _, _, _) = Create();
        Assert.Equal(new OledWake(false, false), care.Input(InputKind.Click));
    }

    [Fact]
    public void A_scene_change_restarts_the_count()
    {
        var (care, clock, _, _) = Create(Scene.Playing);
        clock.Advance(TimeSpan.FromMinutes(10));
        care.SetScene(Scene.Paused);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(OledCare.IdleToDim - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Theory]
    [InlineData(Scene.Playing)]
    [InlineData(Scene.None)]
    public void A_non_static_scene_wakes_with_playback(Scene scene)
    {
        var (care, clock, log, _) = Create();
        clock.Advance(OledCare.IdleToDim);
        care.SetScene(scene);
        Assert.Equal(OledDim.None, Dim(care));
        Assert.Equal("oled: woke (playback)", log[^1]);
    }

    [Fact]
    public void A_scene_change_before_the_key_wakes_once_with_playback()
    {
        var (care, clock, log, _) = Create();
        clock.Advance(OledCare.IdleToDim);
        care.SetScene(Scene.Playing);
        Assert.Equal(new OledWake(false, false), care.Input(InputKind.Key));
        Assert.Single(log, l => l.StartsWith("oled: woke"));
        Assert.Equal("oled: woke (playback)", log[^1]);
    }

    [Fact]
    public void A_static_to_static_change_while_black_stays_black()
    {
        var (care, clock, log, _) = Create();
        clock.Advance(OledCare.IdleToDim);
        int lines = log.Count;
        care.SetScene(Scene.Error);
        Assert.Equal(OledDim.Black, Dim(care));
        Assert.Equal(lines, log.Count);
    }

    [Fact]
    public void Stats_fade_while_playing_with_the_panel_open()
    {
        var (care, clock, log, _) = Create(Scene.Playing);
        care.SetStatsOpen(true);
        clock.Advance(OledCare.StatsIdle - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Stats, Dim(care));
        Assert.Equal(["oled: faded (stats)"], log);
    }

    [Fact]
    public void Input_restores_the_stats_panel()
    {
        var (care, clock, log, _) = Create(Scene.Playing);
        care.SetStatsOpen(true);
        clock.Advance(OledCare.StatsIdle);
        Assert.Equal(new OledWake(false, false), care.Input(InputKind.Mouse));
        Assert.Equal(OledDim.None, Dim(care));
        Assert.Equal("oled: woke (mouse)", log[^1]);
    }

    [Fact]
    public void No_stats_fade_with_the_panel_closed_or_outside_playing()
    {
        var (closed, clock1, log1, _) = Create(Scene.Playing);
        clock1.Advance(TimeSpan.FromDays(1));
        Assert.Equal(OledDim.None, Dim(closed));
        var (none, clock2, log2, _) = Create(Scene.None);
        none.SetStatsOpen(true);
        clock2.Advance(TimeSpan.FromDays(1));
        Assert.Equal(OledDim.None, Dim(none));
        Assert.Empty(log1);
        Assert.Empty(log2);
    }

    [Fact]
    public void A_pause_turns_a_stats_fade_into_a_black_countdown()
    {
        var (care, clock, log, _) = Create(Scene.Playing);
        care.SetStatsOpen(true);
        clock.Advance(OledCare.StatsIdle);
        care.SetScene(Scene.Paused);
        Assert.Equal(OledDim.Stats, Dim(care));
        clock.Advance(OledCare.IdleToDim - Tick);
        Assert.Equal(OledDim.Stats, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
        Assert.Equal("oled: faded (paused)", log[^1]);
    }

    [Fact]
    public void Closing_the_panel_clears_the_stats_fade()
    {
        var (care, clock, log, _) = Create(Scene.Playing);
        care.SetStatsOpen(true);
        clock.Advance(OledCare.StatsIdle);
        int lines = log.Count;
        care.SetStatsOpen(false);
        Assert.Equal(OledDim.None, Dim(care));
        Assert.Equal(lines, log.Count);
    }

    [Fact]
    public void An_open_menu_blocks_the_fade()
    {
        var (care, clock, _, _) = Create();
        clock.Advance(TimeSpan.FromMinutes(1));
        care.SetMenuOpen(true);
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(OledDim.None, Dim(care));
        care.SetMenuOpen(false);
        clock.Advance(OledCare.IdleToDim - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Fact]
    public void Care_off_never_dims()
    {
        var (care, clock, log, _) = Create();
        care.SetEnabled(false);
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(new OledState(OledDim.None, 0, 0), care.State);
        Assert.Equal(["oled: care off"], log);
    }

    [Fact]
    public void Care_off_while_black_wakes_with_no_woke_line()
    {
        var (care, clock, log, _) = Create();
        clock.Advance(OledCare.IdleToDim);
        care.SetEnabled(false);
        Assert.Equal(["oled: faded (paused)", "oled: care off"], log);
        Assert.Equal(OledDim.None, Dim(care));
    }

    [Fact]
    public void Care_on_again_starts_a_fresh_count()
    {
        var (care, clock, log, _) = Create();
        clock.Advance(TimeSpan.FromMinutes(2));
        care.SetEnabled(false);
        clock.Advance(TimeSpan.FromMinutes(8));
        care.SetEnabled(true);
        Assert.Equal("oled: care on", log[^1]);
        clock.Advance(OledCare.IdleToDim - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Fact]
    public void Setting_the_same_value_logs_nothing()
    {
        var (care, _, log, _) = Create(Scene.Playing);
        care.SetEnabled(true);
        care.SetScene(Scene.Playing);
        care.SetStatsOpen(false);
        care.SetMenuOpen(false);
        Assert.Empty(log);
    }

    [Fact]
    public void A_model_built_disabled_logs_nothing_and_never_dims()
    {
        var (care, clock, log, _) = Create(enabled: false);
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(new OledWake(false, false), care.Input(InputKind.Key));
        Assert.Equal(OledDim.None, Dim(care));
        Assert.False(care.Enabled);
        Assert.Empty(log);
    }

    [Fact]
    public void A_restarted_count_does_not_fire_at_the_old_deadline()
    {
        var (care, clock, _, _) = Create();
        clock.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(59));
        care.Input(InputKind.Mouse);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(OledDim.None, Dim(care));
    }

    [Fact]
    public void Changed_fires_once_per_state_change()
    {
        // A 5 s idle keeps the fade and the wake before any later 2 min step (the orbit, Task 5).
        var (care, clock, _, changes) = Create(idle: TimeSpan.FromSeconds(5));
        int before = changes();
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(before + 1, changes());
        care.Input(InputKind.Key);
        Assert.Equal(before + 2, changes());
        care.Input(InputKind.Mouse);
        Assert.Equal(before + 2, changes());
    }

    [Fact]
    public void A_debug_idle_overrides_both_idles()
    {
        var idle = TimeSpan.FromSeconds(5);
        var (paused, clock1, _, _) = Create(idle: idle);
        clock1.Advance(idle - Tick);
        Assert.Equal(OledDim.None, Dim(paused));
        clock1.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(paused));

        var (playing, clock2, _, _) = Create(Scene.Playing, idle: idle);
        playing.SetStatsOpen(true);
        clock2.Advance(idle - Tick);
        Assert.Equal(OledDim.None, Dim(playing));
        clock2.Advance(Tick);
        Assert.Equal(OledDim.Stats, Dim(playing));
    }

    [Fact]
    public void Dispose_stops_everything()
    {
        var (care, clock, log, changes) = Create();
        int before = changes();
        clock.Advance(TimeSpan.FromMinutes(1));
        care.Dispose();
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(before, changes());
        Assert.Empty(log);
    }

    [Fact]
    public void The_log_lines_exactly_in_order()
    {
        var (care, clock, log, _) = Create();
        clock.Advance(OledCare.IdleToDim);
        care.Input(InputKind.Key);
        care.SetScene(Scene.Playing);
        care.SetStatsOpen(true);
        clock.Advance(OledCare.StatsIdle);
        care.Input(InputKind.Mouse);
        care.SetEnabled(false);
        care.SetEnabled(true);
        Assert.Equal(
            ["oled: faded (paused)", "oled: woke (key)", "oled: faded (stats)", "oled: woke (mouse)", "oled: care off", "oled: care on"],
            log);
    }

    [Fact]
    public void A_burst_of_input_while_nothing_counts_makes_no_timers_and_no_noise()
    {
        var clock = new CountingClock();
        var log = new List<string>();
        var care = new OledCare(clock, log.Add);
        int changes = 0;
        care.Changed += () => changes++;
        care.SetScene(Scene.Playing);
        int timers = clock.Timers;
        for (int i = 0; i < 1000; i++) care.Input(InputKind.Mouse);
        Assert.Equal(timers, clock.Timers);
        Assert.Equal(0, changes);
        Assert.Empty(log);
        Assert.Equal(At(0, 0), care.State);
    }

    [Fact]
    public void Input_while_a_count_runs_restarts_it_from_the_input()
    {
        var clock = new CountingClock();
        var care = new OledCare(clock);
        care.SetScene(Scene.Paused);
        clock.Advance(TimeSpan.FromMinutes(1));
        care.Input(InputKind.Mouse);
        clock.Advance(OledCare.IdleToDim - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Fact]
    public void A_timer_that_fires_early_against_the_wall_clock_still_fades_the_screen()
    {
        var clock = new SkewedClock();
        var care = new OledCare(clock);
        care.SetScene(Scene.Paused);
        clock.Behind = Tick; // the callback reads the wall clock one tick short of the deadline
        clock.Advance(OledCare.IdleToDim);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Behind = TimeSpan.Zero;
        clock.Advance(Tick); // the re-armed timer fires for the tick that was left
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Fact]
    public void A_wall_clock_stepped_back_re_arms_for_at_most_the_configured_length()
    {
        var clock = new SkewedClock();
        var care = new OledCare(clock);
        care.SetScene(Scene.Paused);
        clock.Behind = TimeSpan.FromHours(1);
        clock.Advance(OledCare.IdleToDim);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Behind = TimeSpan.Zero;
        clock.Advance(OledCare.IdleToDim - Tick);
        Assert.Equal(OledDim.None, Dim(care));
        clock.Advance(Tick);
        Assert.Equal(OledDim.Black, Dim(care));
    }

    [Fact]
    public void Mouse_moves_while_a_count_runs_make_no_new_timers()
    {
        var clock = new CountingClock();
        var care = new OledCare(clock);
        care.SetScene(Scene.Paused);
        int timers = clock.Timers;
        for (int i = 0; i < 1000; i++) care.Input(InputKind.Mouse);
        Assert.Equal(timers, clock.Timers);
    }

    [Fact]
    public void A_faded_stats_panel_stays_faded_across_playing_to_none()
    {
        var (care, clock, log, _) = Create(Scene.Playing);
        care.SetStatsOpen(true);
        clock.Advance(OledCare.StatsIdle);
        Assert.Equal(OledDim.Stats, Dim(care));
        care.SetScene(Scene.None);
        Assert.Equal(OledDim.Stats, Dim(care));
        Assert.Equal(["oled: faded (stats)"], log);
    }

    [Fact]
    public void Care_off_while_the_stats_panel_is_faded_clears_the_dim()
    {
        var (care, clock, log, _) = Create(Scene.Playing);
        care.SetStatsOpen(true);
        clock.Advance(OledCare.StatsIdle);
        care.SetEnabled(false);
        Assert.Equal(OledDim.None, Dim(care));
        Assert.Equal(["oled: faded (stats)", "oled: care off"], log);
    }

    [Fact]
    public void Opening_the_stats_panel_while_the_menu_is_open_starts_no_fade()
    {
        var (care, clock, log, _) = Create(Scene.Playing);
        care.SetMenuOpen(true);
        care.SetStatsOpen(true);
        for (int i = 0; i < 5; i++) clock.Advance(OledCare.OrbitStep);
        Assert.Equal(OledDim.None, Dim(care));
        Assert.Empty(log);
    }

    [Fact]
    public void Care_on_starts_at_home() => Assert.Equal(At(0, 0), Create().Care.State);

    [Fact]
    public void One_step_per_orbit_step_exactly()
    {
        var (care, clock, _, _) = Create(Scene.Playing);
        clock.Advance(OledCare.OrbitStep - Tick);
        Assert.Equal(At(0, 0), care.State);
        clock.Advance(Tick);
        Assert.Equal(At(0, -1), care.State);
        clock.Advance(OledCare.OrbitStep);
        Assert.Equal(At(0, -2), care.State);
    }

    [Fact]
    public void A_step_during_a_scrub_waits_and_is_taken_once()
    {
        var (care, clock, _, _) = Create(Scene.Playing);
        care.SetScrubbing(true);
        clock.Advance(3 * OledCare.OrbitStep);
        Assert.Equal(At(0, 0), care.State);
        care.SetScrubbing(false);
        Assert.Equal(At(0, -1), care.State);
        clock.Advance(OledCare.OrbitStep - Tick);
        Assert.Equal(At(0, -1), care.State);
        clock.Advance(Tick);
        Assert.Equal(At(0, -2), care.State);
    }

    [Fact]
    public void A_scrub_with_no_step_due_takes_none()
    {
        var (care, clock, _, _) = Create(Scene.Playing);
        clock.Advance(TimeSpan.FromMinutes(1));
        care.SetScrubbing(true);
        care.SetScrubbing(false);
        Assert.Equal(At(0, 0), care.State);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(At(0, -1), care.State);
    }

    [Fact]
    public void Steps_continue_while_black()
    {
        var (care, clock, _, _) = Create(Scene.Paused);
        clock.Advance(OledCare.OrbitStep);
        Assert.Equal(At(0, -1, OledDim.None), care.State);
        clock.Advance(OledCare.IdleToDim - OledCare.OrbitStep);
        Assert.Equal(At(0, -1, OledDim.Black), care.State);
        clock.Advance(2 * OledCare.OrbitStep - OledCare.IdleToDim);
        Assert.Equal(At(0, -2, OledDim.Black), care.State);
    }

    [Fact]
    public void Care_off_returns_home_at_once_and_stops()
    {
        var (care, clock, _, _) = Create(Scene.Playing);
        for (int i = 0; i < 3; i++) clock.Advance(OledCare.OrbitStep);
        Assert.Equal(At(0, -3), care.State);
        care.SetEnabled(false);
        Assert.Equal(At(0, 0), care.State);
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(At(0, 0), care.State);
    }

    [Fact]
    public void Care_on_again_restarts_from_home()
    {
        var (care, clock, _, _) = Create(Scene.Playing);
        clock.Advance(OledCare.OrbitStep);
        care.SetEnabled(false);
        care.SetEnabled(true);
        Assert.Equal(At(0, 0), care.State);
        clock.Advance(OledCare.OrbitStep);
        Assert.Equal(At(0, -1), care.State);
    }

    [Fact]
    public void A_scrub_held_step_is_dropped_when_care_goes_off()
    {
        var (care, clock, _, _) = Create(Scene.Playing);
        care.SetScrubbing(true);
        clock.Advance(OledCare.OrbitStep);
        care.SetEnabled(false);
        care.SetEnabled(true);
        care.SetScrubbing(false);
        Assert.Equal(At(0, 0), care.State);
    }

    [Fact]
    public void A_debug_step_overrides_the_orbit_step()
    {
        var (care, clock, _, _) = Create(Scene.Playing, step: TimeSpan.FromSeconds(1));
        clock.Advance(TimeSpan.FromSeconds(1) - Tick);
        Assert.Equal(At(0, 0), care.State);
        clock.Advance(Tick);
        Assert.Equal(At(0, -1), care.State);
    }

    [Fact]
    public void No_log_line_per_step()
    {
        var (care, clock, log, changes) = Create(Scene.Playing);
        for (int i = 0; i < 30; i++) clock.Advance(OledCare.OrbitStep);
        Assert.Empty(log);
        Assert.Equal(30, changes());
        Assert.Equal(OledGeometry.PositionAt(30), (care.State.X, care.State.Y));
    }

    [Fact]
    public void A_model_built_disabled_never_steps()
    {
        var (care, clock, _, _) = Create(Scene.Playing, enabled: false);
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(At(0, 0), care.State);
    }
}
