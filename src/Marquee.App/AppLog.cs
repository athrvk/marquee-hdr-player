using Marquee.Core.Logging;

namespace Marquee.App;

/// <summary>
/// The session log (<see cref="SessionLog"/>: masked, capped, held open), always on for the Marquee that plays. Lines
/// logged before <see cref="Init"/> are kept in memory and written first; a process that never plays (a redirected launch
/// or a registration mode without <c>--log</c>) calls <see cref="Discard"/> and writes nothing.
/// <para>
/// Two levels: <see cref="Info"/>, <see cref="Warn"/> and <see cref="Error"/> always; <see cref="Detail"/> only with
/// <c>--log</c>. Detailed lines are the ones that repeat per cue, per sample or per drained packet, and the repeated stall
/// line (see <see cref="CoreLines"/>); every line the run-marquee and acceptance-checks skills read stays at Info.
/// </para>
/// </summary>
static class AppLog
{
    /// <summary>Pre-init lines kept at most (a launch logs a handful; the cap only guards against a runaway).</summary>
    const int PendingCap = 500;

    // One lock for every write and for the hand-off from the buffer to the session: a redirected activation can log from
    // another thread while Init flushes.
    static readonly object Gate = new();
    static List<(Level Level, string Msg)>? _pending = [];
    static SessionLog? _session;

    enum Level { Info, Warn, Error, Detail }

    /// <summary>The session file, or "" before <see cref="Init"/> (and in a process that never writes one).</summary>
    public static string FilePath => Volatile.Read(ref _session)?.FilePath ?? "";

    /// <summary>Whether <see cref="Detail"/> lines are written (<c>--log</c>). A caller can skip building or queuing one.</summary>
    public static bool Detailed => Volatile.Read(ref _session)?.Detailed ?? false;

    /// <summary>
    /// Once, from Main: opens this session's file (<c>marquee_…_&lt;pid&gt;.log</c>, or <c>marquee-dev_…</c> for a dev build),
    /// names the folder (a WinExe has no console), then writes the lines logged so far.
    /// </summary>
    public static void Init(string folder, bool detailed, bool dev)
    {
        lock (Gate)
        {
            if (_session is not null || _pending is null) return; // already open, or discarded
            var pid = Environment.ProcessId;
            var name = LogRotation.SessionFileName(TimeProvider.System.GetLocalNow(), pid, dev);
            var session = new SessionLog(folder, name, detailed, TimeProvider.System,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            session.Info($"log folder: {folder}");
            session.Info($"log started, pid={pid}, detailed={(detailed ? "yes" : "no")}");
            foreach (var (level, msg) in _pending) Write(session, level, msg);
            _pending = null;
            Volatile.Write(ref _session, session);
        }
    }

    /// <summary>This process writes no log: the lines kept so far are dropped, and every later line too.</summary>
    public static void Discard()
    {
        lock (Gate)
        {
            if (_session is null) _pending = null;
        }
    }

    /// <summary>At process exit, after the window's teardown lines. Later lines are dropped.</summary>
    public static void Close()
    {
        lock (Gate)
        {
            _session?.Dispose();
            _pending = null;
        }
    }

    public static void Info(string msg) => Log(Level.Info, msg);
    public static void Warn(string msg) => Log(Level.Warn, msg);
    public static void Error(string msg) => Log(Level.Error, msg);

    /// <summary>Written only with <c>--log</c>: per-cue, per-sample, per-packet and repeated stall lines.</summary>
    public static void Detail(string msg) => Log(Level.Detail, msg);

    static void Log(Level level, string msg)
    {
        try
        {
            lock (Gate)
            {
                if (_session is { } session) Write(session, level, msg);
                else if (_pending is { Count: < PendingCap } pending) pending.Add((level, msg));
            }
        }
        catch (Exception) { /* logging must never take the player down */ }
    }

    static void Write(SessionLog session, Level level, string msg)
    {
        switch (level)
        {
            case Level.Warn: session.Warn(msg); break;
            case Level.Error: session.Error(msg); break;
            case Level.Detail: session.Detail(msg); break;
            default: session.Info(msg); break;
        }
    }

    /// <summary>
    /// The split of the Core's log lines (the source's and the pump's, logged as <c>core: …</c>). Detailed: lines that
    /// repeat per sample request or per packet in normal playback, and every stall line of a pipeline after its first.
    /// Errors (skipped samples or packets, failures) and every seek line (<c>seek to …</c>, <c>… retargeted to …</c>) stay
    /// at Info.
    /// </summary>
    public sealed class CoreLines
    {
        /// <summary>Per sample request, after every seek and around every audio switch: (start, end) of the line.</summary>
        static readonly (string Start, string End)[] PerRequest =
        [
            ("a stream ", " request from before a seek was answered with no sample"),
            ("a sample request for audio stream ", "was answered with no sample"), // "…, not the live audio lane (…), …"
        ];

        /// <summary>Once per stalled push: the first of a pipeline stays at Info, the rest are detailed.</summary>
        const string StallStart = "read-ahead stalled";

        int _stalls;

        public void Log(string msg)
        {
            var text = $"core: {msg}";
            if (IsDetail(msg)) Detail(text);
            else Info(text);
        }

        bool IsDetail(string msg)
        {
            if (msg.StartsWith(StallStart, StringComparison.Ordinal)) return Interlocked.Increment(ref _stalls) > 1;
            foreach (var (start, end) in PerRequest)
                if (msg.StartsWith(start, StringComparison.Ordinal) && msg.EndsWith(end, StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
