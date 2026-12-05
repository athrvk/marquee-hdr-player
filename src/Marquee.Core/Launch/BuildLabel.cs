namespace Marquee.Core.Launch;

/// <summary>How a build names itself: in the stats and debug text, and on the log's first line.</summary>
public static class BuildLabel
{
    public static string Version(string version, bool packaged) => packaged ? version + " Store" : version;

    public static string StartLine(string version, bool packaged, int argumentCount) =>
        $"marquee {version}{(packaged ? " (store)" : "")}, args: {argumentCount} argument(s)";
}
