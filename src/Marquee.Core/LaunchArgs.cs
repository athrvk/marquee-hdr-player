namespace Marquee.Core;

/// <summary>Command line: <c>Marquee.exe &lt;file | http(s) url | .m3u/.m3u8&gt; [--log] [--overlay-check] [--seek-test] [--volume-check]</c>.</summary>
public sealed record LaunchArgs(string Source, bool Log, bool OverlayCheck, bool SeekTest = false, bool VolumeCheck = false)
{
    /// <summary>
    /// The first non-flag argument is the source; a <c>.m3u</c>/<c>.m3u8</c> file is replaced by its first http(s) entry.
    /// Throws <see cref="ArgumentException"/> when there is no source and <see cref="InvalidDataException"/> for a
    /// playlist with no http(s) entry.
    /// </summary>
    public static LaunchArgs Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? source = null;
        bool log = false, overlayCheck = false, seekTest = false, volumeCheck = false;
        foreach (var arg in args)
        {
            if (arg.Equals("--log", StringComparison.OrdinalIgnoreCase)) log = true;
            else if (arg.Equals("--overlay-check", StringComparison.OrdinalIgnoreCase)) overlayCheck = true;
            else if (arg.Equals("--seek-test", StringComparison.OrdinalIgnoreCase)) seekTest = true;
            else if (arg.Equals("--volume-check", StringComparison.OrdinalIgnoreCase)) volumeCheck = true;
            else if (source is null && !arg.StartsWith("--", StringComparison.Ordinal)) source = arg;
        }

        if (string.IsNullOrWhiteSpace(source))
            throw new ArgumentException("No source given. Usage: Marquee.exe <file | http(s) url | .m3u> [--log] [--overlay-check] [--seek-test] [--volume-check]");

        if (IsPlaylist(source)) source = FirstHttpEntry(source);
        return new LaunchArgs(source, log, overlayCheck, seekTest, volumeCheck);
    }

    private static bool IsPlaylist(string source) =>
        !IsHttp(source) &&
        (source.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase) || source.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase));

    private static bool IsHttp(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string FirstHttpEntry(string playlistPath)
    {
        foreach (var raw in File.ReadLines(playlistPath))
        {
            var line = raw.Trim();
            if (line.Length > 0 && line[0] != '#' && IsHttp(line)) return line;
        }
        throw new InvalidDataException($"The playlist '{Path.GetFileName(playlistPath)}' has no http(s) entry.");
    }
}
