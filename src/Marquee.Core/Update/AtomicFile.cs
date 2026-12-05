using System.Text.RegularExpressions;

namespace Marquee.Core.Update;

/// <summary>Replacing a file in one step, safe against another process that has the target open.</summary>
internal static partial class AtomicFile
{
    /// <summary>
    /// Moves <paramref name="temp"/> over <paramref name="target"/>. <c>File.Move(overwrite)</c> is refused while another process
    /// holds the target open, even with FileShare.Delete; <c>File.Replace</c> with a backup file succeeds then (the old file is
    /// renamed away, and deleted once its readers close). The backup is removed afterwards, since it holds the old content. Its
    /// name is per process (<see cref="BackupOf"/>), so two writers never delete or replace each other's backup.
    /// Another process may delete the target between the check and the replace, or create it between the check and the move
    /// (a hand-off writer racing a reader); either way the step is tried again with the other method, a few times at most.
    /// <paramref name="afterCheck"/> runs right after the existence check, a seam for tests.
    /// </summary>
    public static void Replace(string temp, string target, Action? afterCheck = null)
    {
        const int Attempts = 4;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (!File.Exists(target))
                {
                    afterCheck?.Invoke();
                    File.Move(temp, target);
                }
                else
                {
                    afterCheck?.Invoke();
                    var backup = BackupOf(target);
                    try { File.Delete(backup); } catch (Exception) { }
                    File.Replace(temp, target, backup);
                    try { File.Delete(backup); } catch (Exception) { }
                }
                return;
            }
            // The target vanished (Replace) or appeared (Move). A missing temp is a real failure, and so is the last attempt.
            catch (Exception ex) when (ex is IOException && attempt < Attempts && File.Exists(temp)) { }
        }
    }

    /// <summary>This process's backup of <paramref name="target"/> during a replace: <c>&lt;target&gt;.&lt;pid&gt;.bak</c>.</summary>
    public static string BackupOf(string target) => $"{target}.{Environment.ProcessId}.bak";

    /// <summary>
    /// The live-pid rule for another process's leftover (a temp or a backup): it may be that process's write in flight only when the
    /// process runs and started at or before the file's last write. A later start is a reused pid, and a start that can't be read
    /// (<paramref name="processStart"/> gives null) counts as gone.
    /// </summary>
    public static bool MayBeInFlight(int pid, string file, Func<int, DateTime?> processStart) =>
        processStart(pid) is { } started && started <= File.GetLastWriteTimeUtc(file);

    [GeneratedRegex(@"^(?<pid>[0-9]{1,10})\.bak\z", RegexOptions.CultureInvariant)]
    private static partial Regex BackupSuffix();

    /// <summary>
    /// Deletes the backups (<c>&lt;target&gt;.&lt;pid&gt;.bak</c>) a replace left behind: this process's own (a replace deletes
    /// it, so one that is left is stale) and another process's under <see cref="MayBeInFlight"/>. Other names are left alone.
    /// Never throws.
    /// </summary>
    public static void SweepBackups(string target, Func<int, DateTime?> processStart)
    {
        try
        {
            var dir = Path.GetDirectoryName(target);
            var name = Path.GetFileName(target);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, name + ".*.bak"))
            {
                var m = BackupSuffix().Match(Path.GetFileName(f)[(name.Length + 1)..]);
                if (!m.Success || !int.TryParse(m.Groups["pid"].ValueSpan, out var pid)) continue;
                if (pid != Environment.ProcessId && MayBeInFlight(pid, f, processStart)) continue;
                try { File.Delete(f); } catch (Exception) { }
            }
        }
        catch (Exception) { }
    }
}
