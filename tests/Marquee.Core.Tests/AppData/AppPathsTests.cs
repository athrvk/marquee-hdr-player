using Marquee.Core.AppData;

namespace Marquee.Core.Tests.AppData;

public class AppPathsTests
{
    [Fact]
    public void Paths_live_under_the_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "mq-paths");
        var p = new AppPaths(root);
        Assert.Equal(root, p.Root);
        Assert.Equal(Path.Combine(root, "logs"), p.Logs);
        Assert.Equal(Path.Combine(root, "resume.json"), p.ResumeStore);
        Assert.Equal(Path.Combine(root, "cinemeta-cache.json"), p.CinemetaCache);
        Assert.Equal(Path.Combine(root, "hdr-restore.json"), p.HdrRestoreRecord);
        Assert.Equal(Path.Combine(root, "first-run.json"), p.FirstRunState);
        Assert.Equal(Path.Combine(root, "settings.json"), p.Settings);
    }

    [Fact]
    public void Current_user_paths_are_the_unchanged_locations()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal(Path.Combine(local, "Marquee", "hdr-restore.json"), AppPaths.ForCurrentUser().HdrRestoreRecord);
        Assert.Equal(Path.Combine(local, "Marquee", "logs"), AppPaths.ForCurrentUser().Logs);
    }
}
