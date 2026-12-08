namespace Marquee.Core.Screen;

/// <summary>What the playback screen is, as far as OLED care cares (see <see cref="OledCare.SceneOf"/>).</summary>
public enum Scene { None, Playing, Paused, Finished, Error, Ready, Buffering }

/// <summary>What kind of input woke the screen: a pointer move, a click or a key.</summary>
public enum InputKind { Mouse, Click, Key }

/// <summary>How the screen is dimmed: not at all, all black (a static scene idled), or only the stats panel faded.</summary>
public enum OledDim { None, Black, Stats }

/// <param name="WasBlack">The input woke a black screen.</param>
/// <param name="Swallow">The input is not to act: a move or click that woke a black screen (a key still acts).</param>
public readonly record struct OledWake(bool WasBlack, bool Swallow);

/// <param name="X">The overlay's shift in DIPs (<see cref="OledGeometry.PositionAt"/>).</param>
/// <param name="Y">The overlay's shift in DIPs (<see cref="OledGeometry.PositionAt"/>).</param>
public sealed record OledState(OledDim Dim, int X, int Y);

/// <summary>
/// OLED care's state machine (design: <c>docs/design/oled-care.md</c>): a static scene (paused, finished, error, the ready screen)
/// that sits idle for <see cref="IdleToDim"/> goes black, a stall (the "Buffering…" line up, the <see cref="Scene.Buffering"/> scene)
/// does so after <see cref="BufferingIdle"/> (<c>docs/design/buffering-fade-resume.md</c>), and the stats panel over playback fades after <see cref="StatsIdle"/>.
/// Any input wakes it. While on, the overlay also steps one DIP every <see cref="OrbitStep"/> along <see cref="OledGeometry"/>'s orbit
/// (a step due during a scrub waits for it to end). Pure logic with no UI types.
/// <para>
/// Thread-safe like <see cref="ScreenModel"/>: one lock, a timer from the injected clock, and an epoch so a stale callback does
/// nothing. <see cref="Changed"/> is raised outside the lock, only when <see cref="State"/> actually changed (log lines are
/// written there too, just before it); handlers must be quick and marshal to the UI themselves.
/// </para>
/// </summary>
public sealed class OledCare : IDisposable
{
    public static readonly TimeSpan IdleToDim = TimeSpan.FromMinutes(3);
    /// <summary>How long a stall (the "Buffering…" line up) sits idle before the screen goes black.</summary>
    public static readonly TimeSpan BufferingIdle = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan StatsIdle = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan OrbitStep = TimeSpan.FromMinutes(2);
    public const int RingHalf = 3;

    private readonly TimeProvider _clock;
    private readonly Action<string>? _log;
    private readonly TimeSpan _idleToDim, _bufferingIdle, _statsIdle, _orbitStep;
    private readonly object _gate = new();
    private bool _enabled, _statsOpen, _menuOpen, _scrubbing, _stepHeld, _disposed;
    private Scene _scene = Scene.None;
    private OledDim _dim = OledDim.None;
    private ITimer? _timer, _orbitTimer;
    private int _epoch, _orbitEpoch;
    private TimeSpan _timerDue;
    private DateTimeOffset _dueAt;
    private long _step;

    /// <param name="idle">Overrides all three idle times (a Debug aid); null uses <see cref="IdleToDim"/>, <see cref="BufferingIdle"/> and <see cref="StatsIdle"/>.</param>
    /// <param name="step">Overrides <see cref="OrbitStep"/> (a Debug aid).</param>
    public OledCare(TimeProvider clock, Action<string>? log = null, bool enabled = true, TimeSpan? idle = null, TimeSpan? step = null)
    {
        _clock = clock;
        _log = log;
        _enabled = enabled;
        _idleToDim = idle ?? IdleToDim;
        _bufferingIdle = idle ?? BufferingIdle;
        _statsIdle = idle ?? StatsIdle;
        _orbitStep = step ?? OrbitStep;
        lock (_gate) StartOrbit();
    }

    public OledState State { get { lock (_gate) return Compute(); } }

    public bool Enabled { get { lock (_gate) return _enabled; } }

    public event Action? Changed;

    /// <summary>Care on or off. Off: nothing dims, a dim clears (no wake line) and the count stops. On: a fresh count.</summary>
    public void SetEnabled(bool on) => Update(logs =>
    {
        if (_enabled == on) return;
        _enabled = on;
        if (!on) _dim = OledDim.None;
        _step = 0;
        _stepHeld = false;
        logs.Add(on ? "oled: care on" : "oled: care off");
        Restart();
        StartOrbit();
    });

    /// <summary>
    /// The seek bar is being dragged (or not). A step due meanwhile is held, and taken once, at once, when the drag ends
    /// (never skipped, never doubled); the next step is then a full orbit step away.
    /// </summary>
    public void SetScrubbing(bool scrubbing) => Update(_ =>
    {
        if (_scrubbing == scrubbing) return;
        _scrubbing = scrubbing;
        if (!scrubbing && _stepHeld) TakeStep();
    });

    /// <summary>The scene changed (a changed value restarts the count). A black screen wakes when playback starts.</summary>
    public void SetScene(Scene scene) => Update(logs =>
    {
        if (_scene == scene) return;
        _scene = scene;
        // A static scene to another stays black; a faded stats panel stays faded until input or black.
        if (_enabled && _dim == OledDim.Black && !IsStatic(scene))
        {
            _dim = OledDim.None;
            logs.Add("oled: woke (playback)");
        }
        Restart();
    });

    /// <summary>The stats panel opened or closed. Closing clears a stats fade.</summary>
    public void SetStatsOpen(bool open) => Update(_ =>
    {
        if (_statsOpen == open) return;
        _statsOpen = open;
        if (!open && _dim == OledDim.Stats) _dim = OledDim.None;
        Restart();
    });

    /// <summary>The context menu opened or closed. An open menu blocks the fade.</summary>
    public void SetMenuOpen(bool open) => Update(_ =>
    {
        if (_menuOpen == open) return;
        _menuOpen = open;
        Restart();
    });

    /// <summary>
    /// Any input: it restarts the count and wakes a black screen or a faded stats panel. A move or click that woke a black
    /// screen is swallowed (<see cref="OledWake.Swallow"/>); a key is not.
    /// </summary>
    public OledWake Input(InputKind kind)
    {
        var wake = new OledWake(false, false);
        Update(logs =>
        {
            if (!_enabled) return;
            bool restart = Counting() || _timer is not null;
            if (_dim != OledDim.None)
            {
                bool black = _dim == OledDim.Black;
                wake = new OledWake(black, black && kind != InputKind.Key);
                _dim = OledDim.None;
                logs.Add($"oled: woke ({kind.ToString().ToLowerInvariant()})");
                restart = true;
            }
            // Mouse moves arrive at 60 Hz or more: with nothing counting and no timer, there is nothing to restart.
            if (restart) Restart();
        });
        return wake;
    }

    /// <summary>
    /// The scene the screen shows: an error card (not a Retry's "Reconnecting…", which counts as playing) is <see cref="Scene.Error"/>,
    /// then Finished, Paused, the ready screen, <see cref="Scene.Buffering"/> (the "Buffering…" line is up, no card, an item open), playing
    /// (an item is open or opening) and none.
    /// </summary>
    public static Scene SceneOf(ScreenState state, bool ready, bool hasItem) =>
        state.Card == Card.Error ? state.Retrying ? Scene.Playing : Scene.Error
        : state.Card == Card.Finished ? Scene.Finished
        : state.Card == Card.Paused ? Scene.Paused
        : ready ? Scene.Ready
        : hasItem && state.BufferingLine ? Scene.Buffering
        : hasItem ? Scene.Playing
        : Scene.None;

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _epoch++;
            _timer?.Dispose();
            _timer = null;
            _orbitEpoch++;
            _orbitTimer?.Dispose();
            _orbitTimer = null;
        }
    }

    private static bool IsStatic(Scene scene) => scene is Scene.Paused or Scene.Finished or Scene.Error or Scene.Ready or Scene.Buffering;

    private OledState Compute()
    {
        var (x, y) = OledGeometry.PositionAt(_step);
        return new(_dim, x, y);
    }

    /// <summary>Does the idle count run now: care on, menu closed, not black, and a static scene or a playing one with the stats panel up.</summary>
    private bool Counting() =>
        _enabled && !_menuOpen && _dim != OledDim.Black
        && (IsStatic(_scene) || (_scene == Scene.Playing && _statsOpen && _dim == OledDim.None));

    /// <summary>
    /// Restarts the idle count (or stops it when nothing counts). Call under the lock. A running timer of the same length is
    /// moved (<see cref="ITimer.Change"/>), not re-created, so a stream of mouse moves makes no timers; the new deadline is
    /// kept in <c>_dueAt</c>, so a callback already in flight for the old one finds it not yet reached and does nothing.
    /// </summary>
    private void Restart()
    {
        if (!Counting())
        {
            _timer?.Dispose();
            _timer = null;
            _epoch++;
            return;
        }
        var due = _scene == Scene.Buffering ? _bufferingIdle : IsStatic(_scene) ? _idleToDim : _statsIdle;
        _dueAt = _clock.GetUtcNow() + due;
        if (_timer is not null && _timerDue == due)
        {
            _timer.Change(due, Timeout.InfiniteTimeSpan);
            return;
        }
        _timer?.Dispose();
        int mine = ++_epoch;
        _timerDue = due;
        _timer = _clock.CreateTimer(_ => OnElapsed(mine), null, due, Timeout.InfiniteTimeSpan);
    }

    /// <summary>(Re)starts the orbit clock: a fresh one-shot of one orbit step, or none when care is off. Call under the lock.</summary>
    private void StartOrbit()
    {
        _orbitTimer?.Dispose();
        _orbitTimer = null;
        int mine = ++_orbitEpoch;
        if (!_enabled || _disposed) return;
        _orbitTimer = _clock.CreateTimer(_ => OnOrbitDue(mine), null, _orbitStep, Timeout.InfiniteTimeSpan);
    }

    private void OnOrbitDue(int epoch) => Update(_ =>
    {
        if (epoch != _orbitEpoch || !_enabled) return;
        if (_scrubbing) _stepHeld = true; // no re-arm: the step is taken when the scrub ends
        else TakeStep();
    });

    /// <summary>Takes one step and restarts the orbit clock, so steps are never closer than one orbit step. Call under the lock.</summary>
    private void TakeStep()
    {
        _stepHeld = false;
        _step++;
        StartOrbit();
    }

    private void OnElapsed(int epoch) => Update(logs =>
    {
        if (epoch != _epoch || !Counting()) return;
        var remaining = _dueAt - _clock.GetUtcNow();
        if (remaining > TimeSpan.Zero)
        {
            // Not due yet: an input moved the deadline after this callback was dispatched, the timer fired a little early
            // against the wall clock, or the wall clock stepped back. The one-shot has fired, so re-arm it for what is left
            // (never more than the configured length, so a backward step cannot park the fade for long).
            _timer?.Change(remaining < _timerDue ? remaining : _timerDue, Timeout.InfiniteTimeSpan);
            return;
        }
        if (IsStatic(_scene))
        {
            _dim = OledDim.Black;
            logs.Add($"oled: faded ({_scene.ToString().ToLowerInvariant()})");
        }
        else
        {
            _dim = OledDim.Stats;
            logs.Add("oled: faded (stats)");
        }
    });

    private void Update(Action<List<string>> apply)
    {
        var logs = new List<string>();
        bool changed;
        lock (_gate)
        {
            if (_disposed) return;
            var before = Compute();
            apply(logs);
            changed = before != Compute();
        }
        foreach (var line in logs) _log?.Invoke(line);
        if (changed) Changed?.Invoke();
    }
}
