namespace Marquee.Core.AppData;

/// <summary>Where Marquee keeps its per-user files. Every file the app owns lives under one root.</summary>
public sealed class AppPaths(string root)
{
    public string Root { get; } = root;
    public string Logs { get; } = Path.Combine(root, "logs");
    public string ResumeStore { get; } = Path.Combine(root, "resume.json");
    public string CinemetaCache { get; } = Path.Combine(root, "cinemeta-cache.json");
    public string HdrRestoreRecord { get; } = Path.Combine(root, "hdr-restore.json");
    public string FirstRunState { get; } = Path.Combine(root, "first-run.json");
    public string Settings { get; } = Path.Combine(root, "settings.json");

    /// <summary>
    /// <c>%LOCALAPPDATA%\Marquee</c>. A packaged build would later answer from <c>ApplicationData</c>;
    /// that is not built now.
    /// </summary>
    public static AppPaths ForCurrentUser() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Marquee"));
}
