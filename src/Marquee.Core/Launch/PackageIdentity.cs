using System.Runtime.InteropServices;

namespace Marquee.Core.Launch;

/// <summary>Whether the process runs with MSIX package identity (a packaged build registers via its manifest), and who it is.</summary>
public static class PackageIdentity
{
    private const int APPMODEL_ERROR_NO_PACKAGE = 15700;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    /// <summary>The manifest's <c>Application Id</c>; the AUMID is <c>&lt;family name&gt;!App</c>.</summary>
    public const string AppId = "App";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, char[]? packageFullName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFamilyName(ref uint packageFamilyNameLength, char[]? packageFamilyName);

    public static bool HasIdentity()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, null) != APPMODEL_ERROR_NO_PACKAGE;
    }

    /// <summary>The package family name (<c>Name_PublisherId</c>), or null when unpackaged or on any failure.</summary>
    public static string? FamilyName()
    {
        try
        {
            uint length = 0;
            var first = GetCurrentPackageFamilyName(ref length, null);
            if (first != ERROR_INSUFFICIENT_BUFFER || length == 0) return null;
            var buffer = new char[length];
            if (GetCurrentPackageFamilyName(ref length, buffer) != 0 || length == 0) return null;
            return new string(buffer, 0, (int)length - 1);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentException) { return null; }
    }

    /// <summary>The application user model id: <c>&lt;family name&gt;!App</c>.</summary>
    public static string Aumid(string familyName) => familyName + "!" + AppId;
}
