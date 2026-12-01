using System.Runtime.InteropServices;

namespace Marquee.Core.Launch;

/// <summary>Whether the process runs with MSIX package identity (a packaged build registers via its manifest).</summary>
public static class PackageIdentity
{
    private const int APPMODEL_ERROR_NO_PACKAGE = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, char[]? packageFullName);

    public static bool HasIdentity()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, null) != APPMODEL_ERROR_NO_PACKAGE;
    }
}
