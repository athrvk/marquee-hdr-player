using System.Globalization;
using System.Text.RegularExpressions;

namespace Marquee.Core.Logging;

/// <summary>Session log file names and the keep-the-newest-N rule.</summary>
public static class LogRotation
{
    public const int Keep = 10;

    private static string Prefix(bool dev) => dev ? "marquee-dev" : "marquee";

    /// <summary>
    /// <c>marquee_yyyyMMdd_HHmmss_&lt;pid&gt;.log</c>, or <c>marquee-dev_…</c> for a dev build. Uses the clock reading as
    /// given.
    /// </summary>
    public static string SessionFileName(DateTimeOffset now, int pid, bool dev) =>
        string.Create(CultureInfo.InvariantCulture, $"{Prefix(dev)}_{now:yyyyMMdd_HHmmss}_{pid}.log");

    /// <summary>
    /// Deletes all but the newest <paramref name="keep"/> session files of this build kind (newest by name; the other
    /// kind's files are never counted or touched). A file that cannot be deleted (held open by a running session) is skipped.
    /// </summary>
    public static void Prune(string folder, bool dev, int keep = Keep, Action<string>? log = null)
    {
        string[] files;
        try
        {
            if (!Directory.Exists(folder)) return;
            // Exactly the two name shapes: with the pid, and 0.5.0's without it.
            var shape = new Regex("^" + Prefix(dev) + @"_\d{8}_\d{6}(_\d+)?\.log$", RegexOptions.CultureInvariant);
            files = Directory.GetFiles(folder, Prefix(dev) + "_*.log").Where(f => shape.IsMatch(Path.GetFileName(f))).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"log prune: cannot list {Path.GetFileName(folder)}: {e.GetType().Name}");
            return;
        }

        var names = files.Select(Path.GetFileName).OfType<string>().OrderByDescending(n => n, StringComparer.Ordinal);
        foreach (var name in names.Skip(Math.Max(keep, 0)))
        {
            try
            {
                File.Delete(Path.Combine(folder, name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"log prune: skipped {name}: {e.GetType().Name}");
            }
        }
    }
}
