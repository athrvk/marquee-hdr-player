namespace Marquee.Core.Launch;

/// <summary>How the process was activated: a plain launch, a file activation, or anything else.</summary>
public enum LaunchKind { Launch, File, Other }

/// <summary>
/// What a packaged cold launch plays: a file activation (the user opened a file with Marquee) has no command line, so its first
/// path becomes the source, in the same shape as <c>Marquee.exe -- &lt;path&gt;</c>.
/// </summary>
public static class FirstLaunch
{
    /// <summary>The same source rule as <see cref="LaunchArgs.Parse"/> (the first non-flag argument, or the one after <c>--</c>; blank is none), without reading a playlist.</summary>
    public static bool HasSource(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? source = null;
        foreach (var (arg, index) in args.Select((a, i) => (a, i)))
        {
            if (arg == "--")
            {
                if (index + 1 < args.Length) source = args[index + 1];
                break;
            }
            if (IsFlag(arg)) continue;
            if (source is null && !arg.StartsWith("--", StringComparison.Ordinal)) source = arg;
        }
        return !string.IsNullOrWhiteSpace(source);
    }

    /// <summary>
    /// The arguments to parse: <paramref name="args"/> when they hold a source or the activation is not a file; otherwise the flags
    /// given, then <c>--</c> and the first file path.
    /// </summary>
    public static string[] Argv(string[] args, LaunchKind kind, IReadOnlyList<string?> files)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(files);
        if (kind != LaunchKind.File || HasSource(args)) return args;
        var fromFile = ActivationArgs.FromFile(files);
        if (fromFile.Length == 0) return args;
        // A lone "--" (or "--" and a blank) is no source: the flags before it stay, the file takes its place.
        var cut = Array.IndexOf(args, "--");
        var flags = cut < 0 ? args : args[..cut];
        return [.. flags, .. fromFile];
    }

    private static bool IsFlag(string arg) =>
        arg.Equals("--log", StringComparison.OrdinalIgnoreCase)
        || arg.Equals("--overlay-check", StringComparison.OrdinalIgnoreCase)
        || arg.Equals("--seek-test", StringComparison.OrdinalIgnoreCase)
        || arg.Equals("--volume-check", StringComparison.OrdinalIgnoreCase)
        || arg.Equals("--register", StringComparison.OrdinalIgnoreCase)
        || arg.Equals("--unregister", StringComparison.OrdinalIgnoreCase)
        || arg.Equals("--after-update", StringComparison.OrdinalIgnoreCase);
}
