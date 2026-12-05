using System.Runtime.CompilerServices;

namespace Marquee.Core.Tests.Fixtures;

/// <summary>Finds a committed file by its repo-relative path, from the folder that holds <c>Marquee.sln</c>.</summary>
internal static class RepoFiles
{
    /// <summary>
    /// The full path of <paramref name="repoRelative"/> (forward slashes are fine). Walks up from this source file's folder, and
    /// falls back to the test binaries' folder when the compiler's source path isn't a real path (a deterministic or mapped build).
    /// </summary>
    internal static string Find(string repoRelative, [CallerFilePath] string here = "")
    {
        var root = RootFrom(Path.GetDirectoryName(here)) ?? RootFrom(AppContext.BaseDirectory)
            ?? throw new DirectoryNotFoundException("No folder holding Marquee.sln above the test source or the test binaries");
        return Path.Combine(root, repoRelative.Replace('/', Path.DirectorySeparatorChar));
    }

    private static string? RootFrom(string? start)
    {
        if (string.IsNullOrEmpty(start) || !Directory.Exists(start)) return null;
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Marquee.sln"))) return dir.FullName;
        return null;
    }
}
