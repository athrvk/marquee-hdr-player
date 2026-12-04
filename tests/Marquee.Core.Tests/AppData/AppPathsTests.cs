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

    [Fact]
    public void Dev_paths_split_settings_and_the_update_files_only()
    {
        var root = Path.Combine(Path.GetTempPath(), "mq-paths");
        var r = new AppPaths(root);
        var d = new AppPaths(root, dev: true);
        Assert.Equal(Path.Combine(root, "settings.json"), r.Settings);
        Assert.Equal(Path.Combine(root, "update.json"), r.UpdateState);
        Assert.Equal(Path.Combine(root, "update-handoff.json"), r.UpdateHandoff);
        Assert.Equal(Path.Combine(root, "updates"), r.Updates);
        Assert.Equal(Path.Combine(root, "settings-dev.json"), d.Settings);
        Assert.Equal(Path.Combine(root, "update-dev.json"), d.UpdateState);
        Assert.Equal(Path.Combine(root, "update-handoff-dev.json"), d.UpdateHandoff);
        Assert.Equal(Path.Combine(root, "updates-dev"), d.Updates);
        Assert.Equal(r.ResumeStore, d.ResumeStore);
        Assert.Equal(r.FirstRunState, d.FirstRunState);
        Assert.Equal(r.Logs, d.Logs);
        Assert.Equal(r.CinemetaCache, d.CinemetaCache);
        Assert.Equal(r.HdrRestoreRecord, d.HdrRestoreRecord);
    }

    [Fact]
    public void Current_user_dev_paths_use_the_same_root()
    {
        Assert.Equal(AppPaths.ForCurrentUser().Root, AppPaths.ForCurrentUser(dev: true).Root);
        Assert.EndsWith("settings-dev.json", AppPaths.ForCurrentUser(dev: true).Settings);
    }
}
