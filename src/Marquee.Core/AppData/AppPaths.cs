namespace Marquee.Core.AppData;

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

    /// <summary>
    /// <c>%LOCALAPPDATA%\Marquee</c>. A packaged build would later answer from <c>ApplicationData</c>;
    /// that is not built now.
    /// </summary>
    public static AppPaths ForCurrentUser(bool dev = false) =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Marquee"), dev);
}
