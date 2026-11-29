using Marquee.Core.Demux;
using Windows.Management.Deployment;

namespace Marquee.Core.Video;

public static class DolbyVisionSupport
{
    private const string FamilyName = "DolbyLaboratories.DolbyVisionAccess_rz1tebttyb220";

    /// <summary>
    /// The DV codec string Marquee tags the stream with, or null when it plays as plain HEVC: "dvhe.08" for profile 8 with
    /// BL compatibility 1, "dvhe.05" for profile 5 (experimental), and only when the DV plugin is installed. The single
    /// source of truth for "this plays as Dolby Vision", shared by the video format and Auto-HDR.
    /// </summary>
    public static string? CodecString(DoviConfig? dovi, bool dolbyVisionInstalled) =>
        !dolbyVisionInstalled || dovi is null ? null
        : dovi is { Profile: 8, BlCompatibilityId: 1 } ? "dvhe.08"
        : dovi.Profile == 5 ? "dvhe.05"
        : null;

    /// <summary>True when the stream will be presented as Dolby Vision (see <see cref="CodecString"/>).</summary>
    public static bool PresentsAsDolbyVision(DoviConfig? dovi, bool dolbyVisionInstalled) =>
        CodecString(dovi, dolbyVisionInstalled) is not null;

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
