namespace Marquee.Core;

/// <summary>
/// Command line: <c>Marquee.exe [&lt;file | http(s) url | .m3u/.m3u8&gt;] [--log] [--overlay-check] [--seek-test] [--volume-check]
/// [--register] [--unregister]</c>, or the public contract <c>Marquee.exe -- &lt;url&gt;</c>. A null <see cref="Source"/> is the ready screen.
/// </summary>
public sealed record LaunchArgs(string? Source, bool Log, bool OverlayCheck, bool SeekTest = false, bool VolumeCheck = false,
    bool Register = false, bool Unregister = false)
{
    public bool IsCheckMode => OverlayCheck || SeekTest || VolumeCheck;

    /// <summary>
    /// The first non-flag argument is the source, or the first argument after <c>--</c> (nothing after <c>--</c> is a flag);
    /// a <c>.m3u</c>/<c>.m3u8</c> file is replaced by its first http(s) entry. No source is not an error (the ready screen);
    /// throws <see cref="ArgumentException"/> only for a check mode without a source, and <see cref="InvalidDataException"/>
    /// for a playlist with no http(s) entry.
    /// </summary>
    public static LaunchArgs Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? source = null;
        bool log = false, overlayCheck = false, seekTest = false, volumeCheck = false, register = false, unregister = false;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                // Nothing after "--" is a flag: the next argument is the source, verbatim.
                if (i + 1 < args.Length) source = args[i + 1];
                break;
            }
            if (arg.Equals("--log", StringComparison.OrdinalIgnoreCase)) log = true;
            else if (arg.Equals("--overlay-check", StringComparison.OrdinalIgnoreCase)) overlayCheck = true;
            else if (arg.Equals("--seek-test", StringComparison.OrdinalIgnoreCase)) seekTest = true;
            else if (arg.Equals("--volume-check", StringComparison.OrdinalIgnoreCase)) volumeCheck = true;
            else if (arg.Equals("--register", StringComparison.OrdinalIgnoreCase)) register = true;
            else if (arg.Equals("--unregister", StringComparison.OrdinalIgnoreCase)) unregister = true;
            else if (source is null && !arg.StartsWith("--", StringComparison.Ordinal)) source = arg;
        }

        if (string.IsNullOrWhiteSpace(source)) source = null;
        if (source is null && (overlayCheck || seekTest || volumeCheck))
            throw new ArgumentException("A check mode needs a source. Usage: Marquee.exe [--log] [--overlay-check] [--seek-test] [--volume-check] [--] <file | http(s) url | .m3u>");

        if (source is not null && IsPlaylist(source)) source = FirstHttpEntry(source);
        return new LaunchArgs(source, log, overlayCheck, seekTest, volumeCheck, register, unregister);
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
