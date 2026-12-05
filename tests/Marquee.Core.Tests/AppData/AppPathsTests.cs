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

    private static readonly string Local = Path.Combine(Path.GetTempPath(), "mq-local");
    private static readonly string Package = Path.Combine(Local, "Packages", "Fam_123", "LocalState");

    [Fact]
    public void ResolveRoot_without_a_package_folder_is_LocalAppData_Marquee() =>
        Assert.Equal(Path.Combine(Local, "Marquee"), AppPaths.ResolveRoot(null, Local));

    [Fact]
    public void ResolveRoot_with_one_is_that_folder_exactly() =>
        Assert.Equal(Package, AppPaths.ResolveRoot(Package, Local));

    private static IEnumerable<string> EveryPath(AppPaths p) =>
        [p.Logs, p.ResumeStore, p.CinemetaCache, p.HdrRestoreRecord, p.FirstRunState, p.Settings, p.UpdateState, p.UpdateHandoff, p.Updates];

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Every_path_lies_under_the_resolved_root(bool packaged, bool dev)
    {
        var root = AppPaths.ResolveRoot(packaged ? Package : null, Local);
        var paths = new AppPaths(root, dev);
        Assert.Equal(root, paths.Root);
        foreach (var path in EveryPath(paths)) Assert.True(AppPaths.IsUnder(path, root), path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void With_a_package_folder_no_path_lies_under_the_shared_folder(bool dev)
    {
        var shared = Path.Combine(Local, "Marquee");
        var paths = new AppPaths(AppPaths.ResolveRoot(Package, Local), dev);
        foreach (var path in EveryPath(paths)) Assert.False(AppPaths.IsUnder(path, shared), path);
    }

    [Fact]
    public void IsUnder_compares_whole_segments()
    {
        var folder = Path.Combine(Local, "Marquee");
        Assert.False(AppPaths.IsUnder(Path.Combine(Local, "Marquee2", "x"), folder));
        Assert.True(AppPaths.IsUnder(Path.Combine(Local, "marquee", "logs"), folder));
        Assert.True(AppPaths.IsUnder(folder, folder));
    }

    [Fact]
    public void Dev_variants_have_the_same_names_under_either_root()
    {
        foreach (var root in new[] { AppPaths.ResolveRoot(null, Local), AppPaths.ResolveRoot(Package, Local) })
        {
            var r = new AppPaths(root);
            var d = new AppPaths(root, dev: true);
            Assert.Equal("settings-dev.json", Path.GetFileName(d.Settings));
            Assert.Equal("update-dev.json", Path.GetFileName(d.UpdateState));
            Assert.Equal("update-handoff-dev.json", Path.GetFileName(d.UpdateHandoff));
            Assert.Equal("updates-dev", Path.GetFileName(d.Updates));
            Assert.Equal(r.Logs, d.Logs);
            Assert.Equal(r.ResumeStore, d.ResumeStore);
        }
    }

    [Fact]
    public void ForCurrentUser_with_a_package_folder_roots_there() =>
        Assert.Equal(Package, AppPaths.ForCurrentUser(dev: true, packageFolder: Package).Root);

    [Fact]
    public void PackageLocalState_is_under_Packages_family() =>
        Assert.Equal(Package, AppPaths.PackageLocalState(Local, "Fam_123"));

    [Fact]
    public void ApplicationData_first()
    {
        var folder = AppPaths.ResolvePackageFolder(() => Package, () => "Other_1", Local, Path.GetTempPath());
        Assert.Equal(PackageFolderSource.ApplicationData, folder.Source);
        Assert.Equal(Package, folder.Path);
        Assert.Null(folder.Failure);
    }

    [Fact]
    public void ApplicationData_failure_falls_back_to_the_family_path()
    {
        var folder = AppPaths.ResolvePackageFolder(() => throw new InvalidOperationException(), () => "Fam_123", Local, Path.GetTempPath());
        Assert.Equal(PackageFolderSource.FamilyName, folder.Source);
        Assert.Equal(AppPaths.PackageLocalState(Local, "Fam_123"), folder.Path);
        Assert.Equal("InvalidOperationException", folder.Failure);
    }

    [Fact]
    public void No_family_name_falls_back_to_temp_never_the_shared_folder()
    {
        var temp = Path.GetTempPath();
        var folder = AppPaths.ResolvePackageFolder(() => throw new InvalidOperationException(), () => null, Local, temp);
        Assert.Equal(PackageFolderSource.Temp, folder.Source);
        Assert.Equal(Path.Combine(temp, "Marquee-Store"), folder.Path);
        Assert.False(AppPaths.IsUnder(folder.Path, Path.Combine(Local, "Marquee")));
        Assert.NotNull(folder.Failure);
    }

    [Fact]
    public void A_throwing_family_name_also_falls_back_to_temp()
    {
        var folder = AppPaths.ResolvePackageFolder(() => throw new InvalidOperationException(), () => throw new IOException(), Local, Path.GetTempPath());
        Assert.Equal(PackageFolderSource.Temp, folder.Source);
        Assert.Contains("IOException", folder.Failure);
    }
}
