using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Marquee.Core.Update;

/// <summary>Whether an update goes ahead when the window closes for it.</summary>
public enum CommitDecision { NotUpdating, Committed, Cancelled }

/// <summary>What a launch does first: carry on, or pass its source on and leave (an install is running).</summary>
public enum LaunchRoute { Normal, HandOffAndExit }

/// <summary>
/// <c>update-handoff.json</c>: the newest source that arrived while an install ran, <c>{"source": "..."}</c>. It holds a stream URL
/// or a path for a few seconds, so it is never logged and every stray temp or backup copy is removed with it.
/// </summary>
public sealed partial class HandoffFile(string path, Action<string>? log = null)
{
    private readonly string _dir = System.IO.Path.GetDirectoryName(path) ?? "";
    private readonly string _name = System.IO.Path.GetFileName(path);

    /// <summary>
    /// When a process started (UTC), or null when it is gone or unreadable; a seam for tests. A temp of another process is a write in
    /// flight only when that process started at or before the temp's last write: a later start is a reused pid, and a process whose
    /// start can't be read (a protected one, running until reboot) must not keep a stream URL on disk.
    /// </summary>
    internal Func<int, DateTime?> ProcessStart { get; init; } = ProcessStartUtc;

    /// <summary>Runs after <c>Write</c>'s temp file is written and before it is put in place; a seam for tests.</summary>
    internal Action? AfterTempWritten { get; init; }

    /// <summary>Stores <paramref name="source"/>, replacing any earlier one (the newest wins). False, and logged, on failure. Never throws.</summary>
    public bool Write(string source)
    {
        // Per process, so two launches during an install never share a temp file.
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            if (_dir.Length > 0) Directory.CreateDirectory(_dir);
            File.WriteAllText(temp, new JsonObject { ["source"] = source }.ToJsonString());
            AfterTempWritten?.Invoke();
            AtomicFile.Replace(temp, path);
            log?.Invoke("update: source handed off");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"update: hand-off not written ({ex.GetType().Name})");
            try { File.Delete(temp); } catch (Exception) { }
            return false;
        }
    }

    /// <summary>The stored source, which is then deleted; null when there is none or the file is unreadable (it is deleted too). Never throws.</summary>
    public string? Take()
    {
        // Moved aside first, so a source written while this one is read is kept for the next Take, not lost with the delete.
        // Its own name, so it can never be this process's Write temp.
        var taken = $"{path}.{Environment.ProcessId}.take.tmp";
        string? source = null;
        try
        {
            File.Move(path, taken, overwrite: true);
            using var stream = new FileStream(taken, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            if (JsonNode.Parse(reader.ReadToEnd()) is JsonObject o && o["source"] is JsonValue v && v.TryGetValue<string>(out var s)
                && !string.IsNullOrWhiteSpace(s))
                source = s;
            else log?.Invoke("update: hand-off file unusable, deleted");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) { log?.Invoke($"update: hand-off file not taken or unreadable ({ex.GetType().Name})"); }
        Sweep();
        return source;
    }

    /// <summary>Deletes the file and any stray temp or backup copy. Never throws.</summary>
    public void Delete()
    {
        try { File.Delete(path); } catch (Exception) { }
        Sweep();
    }

    [GeneratedRegex(@"^(?<pid>[0-9]{1,10})(?<kind>\.[A-Za-z]+)?\.tmp\z", RegexOptions.CultureInvariant)]
    private static partial Regex TempSuffix();

    // Leftovers of a crash hold a source too: "<file>.<pid>[.take].tmp" and the ".bak" a replace leaves. A temp of another live
    // process is that process's write in flight (a hand-off writer racing this read), and stays.
    private void Sweep()
    {
        try
        {
            try { File.Delete(path + ".bak"); } catch (Exception) { }
            if (!Directory.Exists(_dir)) return;
            foreach (var f in Directory.EnumerateFiles(_dir, _name + ".*.tmp"))
            {
                var m = TempSuffix().Match(System.IO.Path.GetFileName(f)[(_name.Length + 1)..]);
                if (m.Success && int.TryParse(m.Groups["pid"].ValueSpan, out var pid))
                {
                    // This process's own temp is a Write in flight, except the one Take moved aside.
                    var inFlight = pid == Environment.ProcessId
                        ? m.Groups["kind"].Value != ".take"
                        : ProcessStart(pid) is { } started && started <= File.GetLastWriteTimeUtc(f);
                    if (inFlight) continue;
                }
                try { File.Delete(f); } catch (Exception) { }
            }
        }
        catch (Exception) { }
    }

    /// <summary>When the process started (UTC); null when it isn't running or its start time can't be read (a protected process).</summary>
    internal static DateTime? ProcessStartUtc(int pid)
    {
        System.Diagnostics.Process p;
        try { p = System.Diagnostics.Process.GetProcessById(pid); }
        catch (Exception) { return null; }
        using (p)
        {
            try { return p.HasExited ? null : p.StartTime.ToUniversalTime(); }
            catch (Exception) { return null; }
        }
    }
}

/// <summary>The decisions around an update's install: commit or cancel, "is an install running", and the reopened copy's reads.</summary>
public static class UpdateHandoff
{
    /// <summary>The window is closing. No install requested: not updating. A source was kept meanwhile: cancel (it plays, the installer stays offered).</summary>
    public static CommitDecision Commit(bool installRequested, string? keptSource) =>
        !installRequested ? CommitDecision.NotUpdating : keptSource is null ? CommitDecision.Committed : CommitDecision.Cancelled;

    /// <summary>
    /// True when Setup's mutex exists, or Marquee or Setup from the record still runs with its recorded start time. The mutex counts
    /// with no record at all (an unreadable <c>update.json</c>).
    /// </summary>
    public static bool InstallInProgress(PendingInstall? pending, IInstallProbe probe)
    {
        if (probe.SetupMutexExists()) return true;
        if (pending is null) return false;
        if (probe.IsRunning(pending.MarqueePid, pending.MarqueeStart)) return true;
        return pending.SetupPid is { } sp && pending.SetupStart is { } ss && probe.IsRunning(sp, ss);
    }

    /// <summary>The reopened copy (<c>--after-update</c>) always carries on; any other launch during an install hands its source off and exits.</summary>
    public static LaunchRoute AtLaunch(PendingInstall? pending, bool afterUpdate, IInstallProbe probe) =>
        afterUpdate ? LaunchRoute.Normal : InstallInProgress(pending, probe) ? LaunchRoute.HandOffAndExit : LaunchRoute.Normal;

    /// <summary>
    /// A launch routed <see cref="LaunchRoute.HandOffAndExit"/>: writes its source (if any) for the reopened copy. True when the launch
    /// may exit (written, or nothing to write). False when the write failed: that is treated as no install in progress, and the
    /// launch carries on normally (the design's failure row), so its source is never lost to a hand-off that didn't happen.
    /// </summary>
    public static bool HandOffAtLaunch(string? source, HandoffFile handoff) => source is null || handoff.Write(source);

    /// <summary>The installer could not be started: forget the record, and return the newest source that arrived meanwhile (null if none).</summary>
    public static string? OnStartFailed(UpdateStore store, HandoffFile handoff)
    {
        ForgetPending(store);
        return handoff.Take();
    }

    /// <summary>
    /// The installer won't run: clears only the pending record (the ready installer and any handed-off source stay). False when it
    /// could not be saved. Never throws.
    /// </summary>
    public static bool ForgetPending(UpdateStore store) => store.Change(s => s with { Pending = null });

    /// <summary>
    /// The reopened copy plays the newest handed-off source, waits for Setup to exit (an event wait; cancelled with
    /// <paramref name="ct"/>), then reads once more, so a source written in between is never missed. A failed wait counts as exited.
    /// The second <paramref name="play"/> may run on a pool thread.
    /// </summary>
    public static async Task AfterUpdateAsync(PendingInstall? pending, IInstallProbe probe, HandoffFile handoff, Action<string> play, CancellationToken ct)
    {
        if (handoff.Take() is { } first) play(first);
        if (pending?.SetupPid is not { } pid || pending.SetupStart is not { } start) return;
        try
        {
            if (probe.WaitForExitAsync(pid, start, ct) is { } exit) await exit.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { }  // a failed wait counts as "exited": read again
        if (handoff.Take() is { } later) play(later);
    }
}
