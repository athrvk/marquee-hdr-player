using Marquee.Core.Launch;

namespace Marquee.Core.Update;

/// <summary>Which kind of build is running, which decides whether it checks and what it offers.</summary>
public enum UpdateKind { Packaged, Debug, Installed, Portable }

/// <summary>Classifies the running build. Pure apart from the one registry read.</summary>
public static class BuildKind
{
    /// <summary>The installer's HKCU uninstall key (the Inno <c>AppId</c> plus <c>_is1</c>).</summary>
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{3949B6B7-5552-46D7-8B2F-9699951EF32D}_is1";

    /// <summary>
    /// Packaged, then debug, then the registry: installed when the HKCU uninstall entry's <c>InstallLocation</c> is this exe's
    /// folder (full paths, case-insensitive, trailing separator ignored). Anything else, or any failure, is portable.
    /// </summary>
    public static UpdateKind Classify(bool packaged, bool debug, string? exePath, IRegistryWriter registry)
    {
        if (packaged) return UpdateKind.Packaged;
        if (debug) return UpdateKind.Debug;
        if (string.IsNullOrWhiteSpace(exePath)) return UpdateKind.Portable;
        try
        {
            var location = registry.GetString(UninstallKey, "InstallLocation");
            if (string.IsNullOrWhiteSpace(location)) return UpdateKind.Portable;
            var exeFolder = Path.GetDirectoryName(Path.GetFullPath(exePath));
            if (string.IsNullOrEmpty(exeFolder)) return UpdateKind.Portable;
            return string.Equals(Normalise(location), Normalise(exeFolder), StringComparison.OrdinalIgnoreCase)
                ? UpdateKind.Installed
                : UpdateKind.Portable;
        }
        catch (Exception)
        {
            return UpdateKind.Portable;
        }
    }

    private static string Normalise(string folder)
        => Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>The kind as the log line reads it: <c>update: kind=…</c>.</summary>
    public static string Describe(UpdateKind kind) => kind switch
    {
        UpdateKind.Packaged => "packaged",
        UpdateKind.Debug => "debug build",
        UpdateKind.Installed => "installed (HKCU uninstall entry matches this folder)",
        _ => "portable (no HKCU uninstall entry for this folder)",
    };
}