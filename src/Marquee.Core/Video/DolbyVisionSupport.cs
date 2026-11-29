using Windows.Management.Deployment;

namespace Marquee.Core.Video;

public static class DolbyVisionSupport
{
    private const string FamilyName = "DolbyLaboratories.DolbyVisionAccess_rz1tebttyb220";

    /// <summary>True when the Dolby Vision Access package is installed for the current user. Never throws.</summary>
    public static bool IsInstalled()
    {
        try
        {
            var manager = new PackageManager();
            foreach (var package in manager.FindPackagesForUser(""))
            {
                if (string.Equals(package.Id.FamilyName, FamilyName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }
}
