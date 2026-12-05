namespace Marquee.Core.AppData;

/// <summary>Which answer gave the packaged data folder.</summary>
public enum PackageFolderSource { ApplicationData, FamilyName, Temp }

/// <summary>The packaged data folder, where it came from, and why a better source failed (an exception type name or a reason), if one did.</summary>
public sealed record PackageFolder(string Path, PackageFolderSource Source, string? Failure);

/// <summary>Where Marquee keeps its per-user files. Every file the app owns lives under one root.</summary>
public sealed class AppPaths(string root, bool dev = false)
{
    public string Root { get; } = root;
    public string Logs { get; } = Path.Combine(root, "logs");
    public string ResumeStore { get; } = Path.Combine(root, "resume.json");
    public string CinemetaCache { get; } = Path.Combine(root, "cinemeta-cache.json");
    public string HdrRestoreRecord { get; } = Path.Combine(root, "hdr-restore.json");
    public string FirstRunState { get; } = Path.Combine(root, "first-run.json");

    // The files a Debug build must not share with an installed copy (M10, O2): settings.json (the update switch) and the
    // update files each get a -dev name. The logs, resume store, caches and first-run state are shared, as before.
    public string Settings { get; } = Path.Combine(root, dev ? "settings-dev.json" : "settings.json");
    public string UpdateState { get; } = Path.Combine(root, dev ? "update-dev.json" : "update.json");
    public string UpdateHandoff { get; } = Path.Combine(root, dev ? "update-handoff-dev.json" : "update-handoff.json");
    public string Updates { get; } = Path.Combine(root, dev ? "updates-dev" : "updates");

    /// <summary>The root: the package's data folder when there is one, else <c>%LOCALAPPDATA%\Marquee</c>.</summary>
    public static string ResolveRoot(string? packageFolder, string localAppData) =>
        packageFolder ?? Path.Combine(localAppData, "Marquee");

    /// <summary>
    /// The paths for this user: under <paramref name="packageFolder"/> for a packaged build (M11, so a Store copy never shares files
    /// with the GitHub copy), else under <c>%LOCALAPPDATA%\Marquee</c>.
    /// </summary>
    public static AppPaths ForCurrentUser(bool dev = false, string? packageFolder = null) =>
        new(ResolveRoot(packageFolder, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), dev);

    /// <summary><c>%LOCALAPPDATA%\Packages\&lt;family&gt;\LocalState</c>: where the package's data folder is.</summary>
    public static string PackageLocalState(string localAppData, string familyName) =>
        Path.Combine(localAppData, "Packages", familyName, "LocalState");

    /// <summary>
    /// The packaged data folder. <c>ApplicationData.Current.LocalFolder</c> first; if it throws, the family-name path; if that fails
    /// too, a private folder under the temp path, never the shared <c>%LOCALAPPDATA%\Marquee</c>. Never throws.
    /// </summary>
    public static PackageFolder ResolvePackageFolder(Func<string> applicationDataLocalFolder, Func<string?> familyName,
        string localAppData, string tempPath)
    {
        string? failure;
        try
        {
            var folder = applicationDataLocalFolder();
            if (!string.IsNullOrWhiteSpace(folder)) return new PackageFolder(folder, PackageFolderSource.ApplicationData, null);
            failure = "empty folder";
        }
        catch (Exception ex) { failure = ex.GetType().Name; }

        try
        {
            var family = familyName();
            if (!string.IsNullOrWhiteSpace(family))
                return new PackageFolder(PackageLocalState(localAppData, family), PackageFolderSource.FamilyName, failure);
            failure += "; no family name";
        }
        catch (Exception ex) { failure += "; " + ex.GetType().Name; }

        return new PackageFolder(Path.Combine(tempPath, "Marquee-Store"), PackageFolderSource.Temp, failure);
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or lies inside it (whole path segments, case-insensitive).</summary>
    internal static bool IsUnder(string path, string folder)
    {
        static string Trim(string p) => p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var f = Trim(folder);
        var p = Trim(path);
        if (p.Equals(f, StringComparison.OrdinalIgnoreCase)) return true;
        return p.Length > f.Length
            && p.StartsWith(f, StringComparison.OrdinalIgnoreCase)
            && (p[f.Length] == Path.DirectorySeparatorChar || p[f.Length] == Path.AltDirectorySeparatorChar);
    }
}
