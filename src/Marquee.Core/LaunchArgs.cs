namespace Marquee.Core;

/// <summary>
/// Command line: <c>Marquee.exe [&lt;file | http(s) url | .m3u/.m3u8&gt;] [--log] [--overlay-check] [--seek-test] [--volume-check]
/// [--register] [--unregister] [--after-update]</c>, or the public contract <c>Marquee.exe -- &lt;url&gt;</c>. A null <see cref="Source"/> is the ready screen.
/// <see cref="FromPlaylist"/>: the source given was a <c>.m3u</c>/<c>.m3u8</c>, and <see cref="Source"/> is its first playable
/// entry (Stremio's hand-off is one, so the first-run card treats it as a playlist launch whatever the entry is).
/// <see cref="AfterUpdate"/>: the installer reopened this copy after an update (an internal flag, never a source).
/// </summary>
public sealed partial record LaunchArgs(string? Source, bool Log, bool OverlayCheck, bool SeekTest = false, bool VolumeCheck = false,
    bool Register = false, bool Unregister = false, bool FromPlaylist = false, bool AfterUpdate = false)
{
    public bool IsCheckMode => OverlayCheck || SeekTest || VolumeCheck;

    /// <summary>
    /// The first non-flag argument is the source, or the first argument after <c>--</c> (nothing after <c>--</c> is a flag);
    /// a <c>.m3u</c>/<c>.m3u8</c> file is replaced by its first playable entry (http(s) URL, file: URI, absolute or playlist-relative path).
    /// No source is not an error (the ready screen); throws <see cref="ArgumentException"/> only for a check mode without a source,
    /// and <see cref="InvalidDataException"/> for a playlist with nothing to play.
    /// </summary>
    public static LaunchArgs Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? source = null;
        bool log = false, overlayCheck = false, seekTest = false, volumeCheck = false, register = false, unregister = false, afterUpdate = false;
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
            else if (arg.Equals("--after-update", StringComparison.OrdinalIgnoreCase)) afterUpdate = true;
            else if (source is null && !arg.StartsWith("--", StringComparison.Ordinal)) source = arg;
        }

        if (string.IsNullOrWhiteSpace(source)) source = null;
        if (source is null && (overlayCheck || seekTest || volumeCheck))
            throw new ArgumentException("A check mode needs a source. Usage: Marquee.exe [--log] [--overlay-check] [--seek-test] [--volume-check] [--] <file | http(s) url | .m3u>");

        bool fromPlaylist = source is not null && IsPlaylist(source);
        if (fromPlaylist) source = FirstPlayableEntry(source!);
        return new LaunchArgs(source, log, overlayCheck, seekTest, volumeCheck, register, unregister, fromPlaylist, afterUpdate);
    }

    private static bool IsPlaylist(string source) =>
        !IsHttp(source) &&
        (source.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase) || source.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase));

    /// <summary>A URI scheme of two or more characters and <c>://</c> (http(s) and <c>file:</c> are handled before it).</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.-]+://")]
    private static partial System.Text.RegularExpressions.Regex OtherScheme();

    private static bool IsHttp(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The first non-blank, non-<c>#</c> line: an http(s) URL as is, a <c>file:</c> URI as its local path, an absolute path as is,
    /// a relative path resolved against the playlist's folder. Existence is not checked here.
    /// </summary>
    private static string FirstPlayableEntry(string playlistPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(playlistPath)) ?? "";
        foreach (var raw in File.ReadLines(playlistPath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (IsHttp(line)) return line;
            if (line.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(line, UriKind.Absolute, out var fileUri) && fileUri.IsFile)
                return fileUri.LocalPath;
            // Another scheme (ftp://, rtsp://, …) isn't playable: a later entry may be. A drive path ("<letter>:" and a
            // backslash) has no "//", and a scheme here is at least two characters, so a path is never taken for one.
            if (OtherScheme().IsMatch(line)) continue;
            try { return Path.GetFullPath(Path.Combine(dir, line)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { /* not a path: skip */ }
        }
        throw new InvalidDataException($"The playlist '{Path.GetFileName(playlistPath)}' has nothing to play.");
    }
}
