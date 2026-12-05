namespace Marquee.Core.Update;

/// <summary>The rules that stop a check before any request, as the log lines say them.</summary>
public static class UpdateGate
{
    /// <summary>
    /// Null when a check may run, otherwise the reason. Privacy fails closed: unreadable settings mean off. The dev seam
    /// lets a Debug build check and skips the disclosure, but never the packaged rule or the settings switch.
    /// </summary>
    public static string? WhyNot(UpdateKind kind, bool? updateCheckSetting, bool disclosedAtStartup, bool devSeam)
    {
        if (kind == UpdateKind.Packaged) return "off (packaged)";
        if (kind == UpdateKind.Debug && !devSeam) return "off (debug build)";
        if (updateCheckSetting is null) return "off (settings unreadable)";
        if (updateCheckSetting == false) return "off (turned off in settings)";
        if (!disclosedAtStartup && !devSeam) return "not disclosed yet, no check this session";
        return null;
    }
}