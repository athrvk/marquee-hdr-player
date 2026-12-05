namespace Marquee.Core.Update;

/// <summary>
/// The installer's command line. The elements are <c>ProcessStartInfo.ArgumentList</c> entries and carry no quote characters:
/// .NET quotes an element that holds a space (the log path of a user name with a space), and Inno Setup reads it back whole.
/// </summary>
public static class InstallerCommand
{
    /// <summary>The switches for a silent update: close Marquee, no restart, log to <paramref name="logPath"/>, and the update markers.</summary>
    public static IReadOnlyList<string> For(string logPath, int marqueePid) =>
    [
        "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/CLOSEAPPLICATIONS", "/FORCECLOSEAPPLICATIONS",
        "/LOG=" + logPath, "/MARQUEEUPDATE=1", "/MARQUEEPID=" + marqueePid.ToString(System.Globalization.CultureInfo.InvariantCulture),
    ];

    /// <summary>The installer's log file name for a release: <c>setup-X.Y.Z.log</c>.</summary>
    public static string LogFileName(ReleaseVersion v) => $"setup-{v}.log";

    /// <summary>
    /// The logged form: the installer's file name, then the switches. A log path is reduced to its file name, so no local folder
    /// reaches the session log.
    /// </summary>
    public static string Describe(string installerPath, IReadOnlyList<string> args)
    {
        const string LogPrefix = "/LOG=";
        var parts = new List<string>(args.Count + 1) { Path.GetFileName(installerPath) };
        foreach (var a in args)
            parts.Add(a.StartsWith(LogPrefix, StringComparison.Ordinal) ? LogPrefix + Path.GetFileName(a[LogPrefix.Length..]) : a);
        return string.Join(' ', parts);
    }
}
