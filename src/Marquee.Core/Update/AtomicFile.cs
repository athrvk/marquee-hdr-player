namespace Marquee.Core.Update;

/// <summary>Replacing a file in one step, safe against another process that has the target open.</summary>
internal static class AtomicFile
{
    /// <summary>
    /// Moves <paramref name="temp"/> over <paramref name="target"/>. <c>File.Move(overwrite)</c> is refused while another process
    /// holds the target open, even with FileShare.Delete; <c>File.Replace</c> with a backup file succeeds then (the old file is
    /// renamed away, and deleted once its readers close). The backup is removed afterwards, since it holds the old content.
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
                    var backup = target + ".bak";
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
}
