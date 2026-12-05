namespace Marquee.Core.Launch;

/// <summary>The Settings link for "make Marquee the default": the registered-app page for each build kind.</summary>
public static class DefaultAppsLink
{
    public const string Unpackaged = "ms-settings:defaultapps?registeredAppUser=Marquee";
    public const string Plain = "ms-settings:defaultapps";

    /// <summary>A packaged build names its AUMID; with none known it opens the plain Default apps page.</summary>
    public static string For(bool packaged, string? aumid)
    {
        if (!packaged) return Unpackaged;
        return string.IsNullOrWhiteSpace(aumid) ? Plain : Plain + "?registeredAUMID=" + Uri.EscapeDataString(aumid);
    }
}
