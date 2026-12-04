namespace Marquee.Core.Update;

/// <summary>Replacing a file in one step, safe against another process that has the target open.</summary>
internal static class AtomicFile
{
    /// <summary>
    /// Moves <paramref name="temp"/> over <paramref name="target"/>. <c>File.Move(overwrite)</c> is refused while another process
    /// holds the target open, even with FileShare.Delete; <c>File.Replace</c> with a backup file succeeds then (the old file is
    /// renamed away, and deleted once its readers close). The backup is removed afterwards, since it holds the old content.
    /// </summary>
    public static void Replace(string temp, string target)
    {
        if (!File.Exists(target)) { File.Move(temp, target); return; }
        var backup = target + ".bak";
        try { File.Delete(backup); } catch (Exception) { }
        File.Replace(temp, target, backup);
        try { File.Delete(backup); } catch (Exception) { }
    }
}
