using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Marquee.Core.Display;

/// <summary>
/// Switches Windows HDR on for HDR content and puts it back afterwards (Auto-HDR).
/// <list type="bullet">
/// <item>Only a display that supports HDR, with HDR off, is switched. A display already in HDR is never touched.</item>
/// <item>Before switching, an entry is added to the restore file at <c>stateFilePath</c>. Each entry names the display by
/// its current (LUID, target id) and by its monitor device path, which survives reboots, plus the owning process (pid
/// and start time). A crashed run is undone by <see cref="RestorePending"/> on the next launch.</item>
/// <item>An entry is only removed once its display is back off. A display that is not connected, or refuses, keeps its
/// entry so a later launch can retry.</item>
/// <item>Never throws: failures are logged and playback goes on.</item>
/// </list>
/// Thread-safe: <see cref="Restore"/> may be called from process-exit or crash handlers.
/// </summary>
public sealed class HdrSession(IHdrDisplay display, string stateFilePath, Action<string>? log = null) : IDisposable
{
    private readonly object _gate = new();
    private DisplayTarget? _switched;
    private volatile bool _switchedOn; // mirrors _switched is not null, for reads that must not wait on _gate
    private bool _disposed;
    private volatile bool _autoSwitch = true;

    /// <summary>
    /// The user's consent to switch Windows HDR on for HDR content. When false, <see cref="PrepareFor"/> (and so
    /// <see cref="MoveTo"/>) never switches a display on; restoring what this session switched is unaffected.
    /// </summary>
    public bool AutoSwitch
    {
        get => _autoSwitch;
        set => _autoSwitch = value;
    }

    /// <summary>
    /// True while this session has Windows HDR switched on for a display (from a <see cref="PrepareFor"/> that switched it
    /// until it is restored). Safe to read from any thread, and never waits: it doesn't take the lock that a switch in
    /// progress holds (the UI thread reads it), so during a switch it still reports the state from before it.
    /// </summary>
    public bool SwitchedOn => _switchedOn;

    /// <summary>Gets <paramref name="target"/> ready for the content. Returns true when it switched HDR on.</summary>
    public bool PrepareFor(DisplayTarget target, bool contentIsHdr)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            try
            {
                if (_switched is { } previous && previous != target) RestoreLocked();
                if (!contentIsHdr)
                {
                    if (_switched == target)
                    {
                        // An SDR item after an HDR item this session switched on: put it back now, not at exit.
                        Log($"hdr: {target} SDR content after a switch, restoring now");
                        RestoreLocked();
                    }
                    else
                    {
                        Log($"hdr: {target} SDR content, setting left alone");
                    }
                    return false;
                }
                if (!AutoSwitch)
                {
                    Log($"hdr: auto-switch is off, {target} left alone");
                    return false;
                }
                if (!display.IsHdrSupported(target))
                {
                    Log($"hdr: {target} does not support HDR, setting left alone");
                    return false;
                }
                if (display.IsHdrEnabled(target))
                {
                    Log($"hdr: {target} HDR already on, setting left alone");
                    return false;
                }

                var entry = new Entry(target.AdapterLuid, target.TargetId, false, display.StableId(target), Self.Pid, Self.StartTicks);
                if (!TryUpdateEntries(entries => [.. entries.Where(e => !IsOwn(e, target)), entry]))
                {
                    // Without a record a crash could leave HDR on for good, so don't switch.
                    Log($"hdr: cannot write restore file, not switching {target}");
                    return false;
                }
                if (!display.TrySetHdrEnabled(target, true, out var error))
                {
                    Log($"hdr: switching {target} on failed: {error}");
                    TryUpdateEntries(entries => [.. entries.Where(e => !IsOwn(e, target))]);
                    return false;
                }
                _switched = target;
                _switchedOn = true;
                Log($"hdr: switched {target} on (device path {(entry.DevicePath is null ? "unknown" : "recorded")})");
                return true;
            }
            catch (Exception ex)
            {
                Log($"hdr: prepare {target} failed: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>The window moved to another display: put the old one back, then prepare the new one.</summary>
    public void MoveTo(DisplayTarget newTarget, bool contentIsHdr)
    {
        lock (_gate)
        {
            if (_disposed) return;
            Log($"hdr: window moved to {newTarget}");
            RestoreLocked();
            PrepareFor(newTarget, contentIsHdr);
        }
    }

    /// <summary>
    /// Switches back only what this session switched on, and removes its entry from the restore file (deleting the file
    /// when it is empty). If Windows refuses, the entry stays for the next launch. Idempotent.
    /// </summary>
    public void Restore()
    {
        lock (_gate) RestoreLocked();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            RestoreLocked();
            _disposed = true;
        }
    }

    /// <summary>
    /// Startup: undo entries left in the restore file by runs that ended without restoring (a crash).
    /// <list type="bullet">
    /// <item>An entry whose owner process is still running is left alone (another Marquee instance is using it).</item>
    /// <item>The display is found by its device path (LUIDs change across reboots), falling back to the stored pair.</item>
    /// <item>An entry whose display is not connected, or whose restore fails, is kept for a later launch.</item>
    /// <item>A corrupt file is logged and deleted.</item>
    /// </list>
    /// <paramref name="isOwnerAlive"/> (pid, start time in UTC ticks) defaults to <see cref="IsProcessAlive"/>.
    /// </summary>
    public static void RestorePending(IHdrDisplay display, string stateFilePath, Action<string>? log = null,
        Func<int, long, bool>? isOwnerAlive = null)
    {
        try
        {
            if (!File.Exists(stateFilePath)) return;
            if (!TryReadEntries(stateFilePath, out var entries))
            {
                log?.Invoke("hdr: restore file is corrupt, deleting it");
                DeleteFile(stateFilePath, log);
                return;
            }

            var alive = isOwnerAlive ?? IsProcessAlive;
            var keep = new List<Entry>();
            foreach (var e in entries)
            {
                if (e.OwnerPid is { } pid && e.OwnerStartUtcTicks is { } start && alive(pid, start))
                {
                    log?.Invoke($"hdr: restore entry for {e.Target} belongs to running process {pid}, leaving it");
                    keep.Add(e);
                    continue;
                }
                if (e.OriginalEnabled) continue;

                if (ResolveTarget(display, e) is not { } target)
                {
                    log?.Invoke($"hdr: display {e.Target} left on by a previous run is not connected, keeping its restore entry");
                    keep.Add(e);
                    continue;
                }
                log?.Invoke($"hdr: restoring {target} left on by a previous run");
                if (!display.TrySetHdrEnabled(target, false, out var error))
                {
                    log?.Invoke($"hdr: restoring {target} failed: {error}; keeping its restore entry");
                    keep.Add(e);
                }
            }
            WriteOrDelete(stateFilePath, keep, log);
        }
        catch (Exception ex)
        {
            log?.Invoke($"hdr: pending restore failed: {ex.Message}");
        }
    }

    /// <summary>True when process <paramref name="pid"/> is running and started at <paramref name="startUtcTicks"/> (± 1 s).</summary>
    internal static bool IsProcessAlive(int pid, long startUtcTicks)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            return Math.Abs(p.StartTime.ToUniversalTime().Ticks - startUtcTicks) < TimeSpan.TicksPerSecond;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false; // gone, or not a process we can read (so not a Marquee run by this user)
        }
    }

    private void RestoreLocked()
    {
        if (_switched is not { } target) return;
        _switched = null;
        _switchedOn = false;
        try
        {
            if (!display.TrySetHdrEnabled(target, false, out var error))
            {
                Log($"hdr: switching {target} back off failed: {error}; keeping its restore entry for the next launch");
                return;
            }
            Log($"hdr: switched {target} back off");
        }
        catch (Exception ex)
        {
            Log($"hdr: restore {target} failed: {ex.Message}; keeping its restore entry for the next launch");
            return;
        }
        TryUpdateEntries(entries => [.. entries.Where(e => !IsOwn(e, target))]);
    }

    private static bool IsOwn(Entry e, DisplayTarget target) =>
        e.Target == target && e.OwnerPid == Self.Pid && e.OwnerStartUtcTicks == Self.StartTicks;

    private static DisplayTarget? ResolveTarget(IHdrDisplay display, Entry e)
    {
        if (e.DevicePath is null) return e.Target;
        if (display.Resolve(e.DevicePath) is { } current) return current;
        // Fallback: the stored pair, but only while it is still the same monitor.
        return string.Equals(display.StableId(e.Target), e.DevicePath, StringComparison.OrdinalIgnoreCase) ? e.Target : null;
    }

    /// <summary>
    /// Read-modify-write of the restore file. A corrupt file counts as empty. A file that can't be read (locked, no
    /// access) is left as it is, since replacing it would drop other entries: logged, and false.
    /// </summary>
    private bool TryUpdateEntries(Func<IReadOnlyList<Entry>, List<Entry>> update)
    {
        IReadOnlyList<Entry> current = [];
        try
        {
            if (File.Exists(stateFilePath) && !TryReadEntries(stateFilePath, out current))
            {
                Log("hdr: restore file is corrupt, replacing it");
                current = [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"hdr: cannot read restore file, leaving it as it is: {ex.Message}");
            return false;
        }
        return WriteOrDelete(stateFilePath, update(current), log);
    }

    private static bool WriteOrDelete(string path, List<Entry> entries, Action<string>? log)
    {
        if (entries.Count == 0) return DeleteFile(path, log);
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new { Entries = entries }));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"hdr: cannot write restore file: {ex.Message}");
            return false;
        }
    }

    private static bool DeleteFile(string path, Action<string>? log)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"hdr: cannot delete restore file: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Strict parse: any missing or mistyped required field makes the whole file corrupt (false). A read failure
    /// (<see cref="IOException"/>, <see cref="UnauthorizedAccessException"/>) is not corruption and propagates.
    /// </summary>
    private static bool TryReadEntries(string path, out IReadOnlyList<Entry> entries)
    {
        entries = [];
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("Entries", out var array) || array.ValueKind != JsonValueKind.Array)
                return false;
            var list = new List<Entry>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !TryNumber(item, "AdapterLuid", out var luid) || luid is not { } luidValue
                    || !TryNumber(item, "TargetId", out var id) || id is not { } idValue || idValue is < 0 or > uint.MaxValue
                    || !item.TryGetProperty("OriginalEnabled", out var original)
                    || original.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                    || !TryOptionalString(item, "DevicePath", out var devicePath)
                    || !TryNumber(item, "OwnerPid", out var pid, optional: true) || pid is < 0 or > int.MaxValue
                    || !TryNumber(item, "OwnerStartUtcTicks", out var start, optional: true))
                    return false;
                list.Add(new Entry(luidValue, (uint)idValue, original.GetBoolean(), devicePath, (int?)pid, start));
            }
            entries = list;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads an integer field. Missing or null is accepted only when <paramref name="optional"/> (value null); any other
    /// non-number (e.g. a string) fails rather than throwing.
    /// </summary>
    private static bool TryNumber(JsonElement e, string name, out long? value, bool optional = false)
    {
        value = null;
        if (!e.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null) return optional;
        if (p.ValueKind != JsonValueKind.Number || !p.TryGetInt64(out var v)) return false;
        value = v;
        return true;
    }

    private static bool TryOptionalString(JsonElement e, string name, out string? value)
    {
        value = null;
        if (!e.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null) return true;
        if (p.ValueKind != JsonValueKind.String) return false;
        value = p.GetString();
        return true;
    }

    private void Log(string message) => log?.Invoke(message);

    /// <summary>One display Marquee switched on. Property names are the JSON names.</summary>
    private sealed record Entry(long AdapterLuid, uint TargetId, bool OriginalEnabled, string? DevicePath, int? OwnerPid,
        long? OwnerStartUtcTicks)
    {
        [JsonIgnore] public DisplayTarget Target => new(AdapterLuid, TargetId);
    }

    private static readonly (int Pid, long? StartTicks) Self = CurrentProcess();

    private static (int, long?) CurrentProcess()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            return (p.Id, p.StartTime.ToUniversalTime().Ticks);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return (Environment.ProcessId, null);
        }
    }
}
