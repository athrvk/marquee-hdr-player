namespace Marquee.Core.Launch;

/// <summary>One registry value to write: key under HKCU, value name (null = default) and its string data.</summary>
public sealed record RegistryValue(string SubKey, string? Name, string Value);

/// <summary>The per-user rows that make Marquee a <c>.m3u</c>/<c>.m3u8</c> handler, as data.</summary>
public static class RegistrationEntries
{
    public static readonly string[] FileTypes = [".m3u", ".m3u8"];
    public static readonly string[] VideoTypes = [".mkv", ".mp4", ".m4v", ".mov", ".webm", ".ts", ".m2ts", ".avi"];

    internal const string ProgId = "Marquee.m3u";
    internal const string ProgIdKey = @"Software\Classes\Marquee.m3u";
    internal const string VideoProgId = "Marquee.video";
    internal const string VideoProgIdKey = @"Software\Classes\Marquee.video";
    internal const string CommandKey = @"Software\Classes\Marquee.m3u\shell\open\command";
    internal const string CapabilitiesKey = @"Software\Marquee\Capabilities";
    internal const string AppKey = @"Software\Marquee";
    internal const string RegisteredApplicationsKey = @"Software\RegisteredApplications";
    internal const string AppPathsKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths\Marquee.exe";
    internal const string ApplicationsKey = @"Software\Classes\Applications\Marquee.exe";
    internal const string UserChoiceKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.m3u\UserChoice";
    /// <summary>Windows 11 24H2+: the current choice is the <c>ProgId</c> value of this subkey (read only).</summary>
    internal const string UserChoiceLatestKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.m3u\UserChoiceLatest\ProgId";

    /// <summary>A packaged app's ProgId carries its AUMID here (value <c>AppUserModelID</c>), read only.</summary>
    internal static string ProgIdApplicationKey(string progId) => @"Software\Classes\" + progId + @"\Application";

    internal static string OpenWithProgidsKey(string fileType) => @"Software\Classes\" + fileType + @"\OpenWithProgids";

    /// <summary>Every row for <paramref name="exePath"/> (full path). No environment variables in any value.</summary>
    public static IReadOnlyList<RegistryValue> For(string exePath)
    {
        var dir = Path.GetDirectoryName(exePath) ?? "";
        var command = "\"" + exePath + "\" \"%1\"";
        var rows = new List<RegistryValue>
        {
            new(ProgIdKey, null, "Marquee playlist"),
            new(ProgIdKey + @"\DefaultIcon", null, "\"" + exePath + "\",0"),
            new(CommandKey, null, command),
        };
        foreach (var type in FileTypes)
            rows.Add(new(OpenWithProgidsKey(type), ProgId, ""));
        rows.Add(new(CapabilitiesKey, "ApplicationName", "Marquee"));
        rows.Add(new(CapabilitiesKey, "ApplicationDescription", "Dolby Vision, Atmos and HDR player"));
        foreach (var type in FileTypes)
            rows.Add(new(CapabilitiesKey + @"\FileAssociations", type, ProgId));
        rows.Add(new(RegisteredApplicationsKey, "Marquee", CapabilitiesKey));
        rows.Add(new(AppPathsKey, null, exePath));
        rows.Add(new(AppPathsKey, "Path", dir));
        rows.Add(new(ApplicationsKey + @"\shell\open\command", null, command));
        rows.Add(new(VideoProgIdKey, null, "Marquee video"));
        rows.Add(new(VideoProgIdKey + @"\DefaultIcon", null, "\"" + exePath + "\",0"));
        rows.Add(new(VideoProgIdKey + @"\shell\open", "MultiSelectModel", "Single"));
        rows.Add(new(VideoProgIdKey + @"\shell\open\command", null, command));
        foreach (var type in VideoTypes)
        {
            rows.Add(new(OpenWithProgidsKey(type), VideoProgId, ""));
            rows.Add(new(CapabilitiesKey + @"\FileAssociations", type, VideoProgId));
        }
        foreach (var type in VideoTypes.Concat(FileTypes))
            rows.Add(new(ApplicationsKey + @"\SupportedTypes", type, ""));
        return rows;
    }
}
