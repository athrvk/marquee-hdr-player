using Marquee.Core.Launch;

namespace Marquee.Core.Tests.Launch;

public class RegistrationTests
{
    private static readonly string Exe = Path.Combine(Path.GetTempPath(), "Marquee Test", "Marquee.exe");
    private static readonly string OtherExe = Path.Combine(Path.GetTempPath(), "Other Copy", "Marquee.exe");
    private const string CommandKey = @"Software\Classes\Marquee.m3u\shell\open\command";
    private const string UserChoiceKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.m3u\UserChoice";
    // Windows 11 24H2+: the current choice is the "ProgId" value of the ProgId subkey under UserChoiceLatest.
    private const string UserChoiceLatestKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.m3u\UserChoiceLatest\ProgId";

    private sealed class Rig
    {
        public FakeRegistry Reg { get; } = new();
        public int Notified;
        public HashSet<string> Existing { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Registration Make(bool packaged = false)
            => new(Reg, Exe, p => Existing.Contains(p), packaged, () => { Notified++; Reg.Log.Add("notify"); });
    }

    private static void AssertAllRows(FakeRegistry reg, string exe)
    {
        foreach (var r in RegistrationEntries.For(exe))
            Assert.Equal(r.Value, reg.GetString(r.SubKey, r.Name));
    }

    [Fact]
    public void Fresh_launch_writes_every_row_and_notifies_once()
    {
        var rig = new Rig();
        Assert.True(rig.Make().EnsureOnLaunch());
        AssertAllRows(rig.Reg, Exe);
        Assert.Equal(1, rig.Notified);
        Assert.Equal(RegistrationEntries.For(Exe).Count + 1, rig.Reg.WriteCount); // rows + the "notify" log entry
    }

    [Fact]
    public void The_rows_match_the_spec()
    {
        var rows = RegistrationEntries.For(Exe);
        var dir = Path.GetDirectoryName(Exe)!;
        bool Has(string sk, string? n, string v) => rows.Any(r => r.SubKey == sk && r.Name == n && r.Value == v);
        Assert.True(Has(@"Software\Classes\Marquee.m3u", null, "Marquee playlist"));
        Assert.True(Has(@"Software\Classes\Marquee.m3u\DefaultIcon", null, $"\"{Exe}\",0"));
        Assert.True(Has(CommandKey, null, $"\"{Exe}\" \"%1\""));
        Assert.True(Has(@"Software\Classes\.m3u\OpenWithProgids", "Marquee.m3u", ""));
        Assert.True(Has(@"Software\Classes\.m3u8\OpenWithProgids", "Marquee.m3u", ""));
        Assert.True(Has(@"Software\Marquee\Capabilities", "ApplicationName", "Marquee"));
        Assert.True(Has(@"Software\Marquee\Capabilities", "ApplicationDescription", "Dolby Vision, Atmos and HDR player"));
        Assert.True(Has(@"Software\Marquee\Capabilities\FileAssociations", ".m3u", "Marquee.m3u"));
        Assert.True(Has(@"Software\Marquee\Capabilities\FileAssociations", ".m3u8", "Marquee.m3u"));
        Assert.True(Has(@"Software\RegisteredApplications", "Marquee", @"Software\Marquee\Capabilities"));
        Assert.True(Has(@"Software\Microsoft\Windows\CurrentVersion\App Paths\Marquee.exe", null, Exe));
        Assert.True(Has(@"Software\Microsoft\Windows\CurrentVersion\App Paths\Marquee.exe", "Path", dir));
        Assert.True(Has(@"Software\Classes\Applications\Marquee.exe\shell\open\command", null, $"\"{Exe}\" \"%1\""));
        Assert.Equal(13 + 30, rows.Count);
    }

    [Fact]
    public void A_second_launch_writes_nothing()
    {
        var rig = new Rig();
        rig.Make().EnsureOnLaunch();
        rig.Reg.ClearLog();
        rig.Notified = 0;
        Assert.False(rig.Make().EnsureOnLaunch());
        Assert.Equal(0, rig.Reg.WriteCount);
        Assert.Equal(0, rig.Notified);
    }

    [Fact]
    public void A_valid_registration_of_another_copy_is_left_alone()
    {
        var rig = new Rig();
        rig.Reg.SeedAll(OtherExe);
        rig.Existing.Add(OtherExe);
        var reg = rig.Make();
        Assert.Equal(RegistrationState.OtherValid, reg.Check());
        Assert.False(reg.EnsureOnLaunch());
        Assert.Equal(0, rig.Reg.WriteCount);
        Assert.Equal(0, rig.Notified);
    }

    [Fact]
    public void A_registration_pointing_to_a_missing_exe_is_repaired()
    {
        var rig = new Rig();
        rig.Reg.SeedAll(OtherExe); // OtherExe is not in Existing
        var reg = rig.Make();
        Assert.Equal(RegistrationState.Dead, reg.Check());
        Assert.True(reg.EnsureOnLaunch());
        AssertAllRows(rig.Reg, Exe);
        Assert.Equal(1, rig.Notified);
    }

    [Fact]
    public void Missing_registration_is_reported_missing_and_ours_once_written()
    {
        var rig = new Rig();
        var reg = rig.Make();
        Assert.Equal(RegistrationState.Missing, reg.Check());
        reg.EnsureOnLaunch();
        Assert.Equal(RegistrationState.Ours, reg.Check());
    }

    [Fact]
    public void Owner_falls_back_to_the_App_Paths_default()
    {
        var rig = new Rig();
        rig.Reg.Seed(@"Software\Microsoft\Windows\CurrentVersion\App Paths\Marquee.exe", null, OtherExe);
        rig.Existing.Add(OtherExe);
        Assert.Equal(RegistrationState.OtherValid, rig.Make().Check());
    }

    [Fact]
    public void Register_takes_over_another_valid_copy()
    {
        var rig = new Rig();
        rig.Reg.SeedAll(OtherExe);
        rig.Existing.Add(OtherExe);
        rig.Make().Register();
        AssertAllRows(rig.Reg, Exe);
        Assert.Equal(1, rig.Notified);
    }

    [Fact]
    public void Unregister_restores_pending_hdr_first_then_removes_only_its_entries()
    {
        var rig = new Rig();
        rig.Reg.SeedAll(Exe);
        rig.Reg.Seed(@"Software\Classes\.m3u\OpenWithProgids", "VLC.m3u", "");
        rig.Reg.Seed(@"Software\RegisteredApplications", "VLC", @"Software\VLC\Capabilities");
        rig.Existing.Add(Exe);
        rig.Make().Unregister(() => rig.Reg.Log.Add("hdr"));
        Assert.Equal("hdr", rig.Reg.Log[0]);
        Assert.Null(rig.Reg.GetString(CommandKey, null));
        Assert.False(rig.Reg.HasAnyUnder(@"Software\Marquee"));
        Assert.False(rig.Reg.HasAnyUnder(@"Software\Classes\Marquee.m3u"));
        Assert.False(rig.Reg.HasAnyUnder(@"Software\Classes\Applications\Marquee.exe"));
        Assert.False(rig.Reg.HasAnyUnder(@"Software\Microsoft\Windows\CurrentVersion\App Paths\Marquee.exe"));
        Assert.Null(rig.Reg.GetString(@"Software\Classes\.m3u\OpenWithProgids", "Marquee.m3u"));
        Assert.Null(rig.Reg.GetString(@"Software\Classes\.m3u8\OpenWithProgids", "Marquee.m3u"));
        Assert.Null(rig.Reg.GetString(@"Software\RegisteredApplications", "Marquee"));
        Assert.Equal("", rig.Reg.GetString(@"Software\Classes\.m3u\OpenWithProgids", "VLC.m3u"));
        Assert.Equal(@"Software\VLC\Capabilities", rig.Reg.GetString(@"Software\RegisteredApplications", "VLC"));
        Assert.Equal(1, rig.Notified);
    }

    [Fact]
    public void Unregister_leaves_another_copys_entries()
    {
        var rig = new Rig();
        rig.Reg.SeedAll(OtherExe);
        rig.Existing.Add(OtherExe);
        rig.Make().Unregister(() => rig.Reg.Log.Add("hdr"));
        Assert.Equal(["hdr"], rig.Reg.Log);
        AssertAllRows(rig.Reg, OtherExe);
        Assert.Equal(0, rig.Notified);
    }

    [Fact]
    public void Unregister_with_a_dead_owner_removes_nothing()
    {
        var rig = new Rig();
        rig.Reg.SeedAll(OtherExe); // OtherExe does not exist
        rig.Make().Unregister(() => rig.Reg.Log.Add("hdr"));
        Assert.Equal(["hdr"], rig.Reg.Log);
        AssertAllRows(rig.Reg, OtherExe);
        Assert.Equal(0, rig.Notified);
    }

    [Fact]
    public void Unregister_with_nothing_registered_removes_nothing()
    {
        var rig = new Rig();
        rig.Reg.Seed(@"Software\Classes\.m3u\OpenWithProgids", "VLC.m3u", "");
        rig.Reg.Seed(@"Software\RegisteredApplications", "VLC", @"Software\VLC\Capabilities");
        rig.Make().Unregister(() => rig.Reg.Log.Add("hdr"));
        Assert.Equal(["hdr"], rig.Reg.Log);
        Assert.Equal("", rig.Reg.GetString(@"Software\Classes\.m3u\OpenWithProgids", "VLC.m3u"));
        Assert.Equal(@"Software\VLC\Capabilities", rig.Reg.GetString(@"Software\RegisteredApplications", "VLC"));
        Assert.Equal(0, rig.Notified);
    }

    [Fact]
    public void Nothing_ever_touches_UserChoice()
    {
        var rig = new Rig();
        rig.Reg.Seed(UserChoiceKey, "ProgId", "VLC.m3u");
        rig.Reg.Seed(UserChoiceLatestKey, "ProgId", "VLC.m3u");
        var reg = rig.Make();
        reg.EnsureOnLaunch();
        reg.Register();
        reg.IsM3uDefault();
        reg.Unregister(() => { });
        Assert.NotEmpty(rig.Reg.Paths);
        // "UserChoice" also matches "UserChoiceLatest": neither key is ever written or deleted.
        Assert.DoesNotContain(rig.Reg.Paths, p => p.Contains("UserChoice", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("VLC.m3u", rig.Reg.GetString(UserChoiceKey, "ProgId"));
        Assert.Equal("VLC.m3u", rig.Reg.GetString(UserChoiceLatestKey, "ProgId"));
    }

    [Fact]
    public void A_packaged_build_writes_nothing()
    {
        var rig = new Rig();
        var reg = rig.Make(packaged: true);
        Assert.False(reg.EnsureOnLaunch());
        reg.Register();
        int hdr = 0;
        reg.Unregister(() => hdr++);
        Assert.Equal(0, rig.Reg.WriteCount);
        Assert.Equal(0, rig.Notified);
        Assert.Equal(1, hdr);
    }

    [Fact]
    public void An_exe_path_with_spaces_is_quoted()
    {
        var rig = new Rig();
        rig.Make().EnsureOnLaunch();
        Assert.Contains(' ', Exe);
        Assert.Equal("\"" + Exe + "\" \"%1\"", rig.Reg.GetString(CommandKey, null));
    }

    [Fact]
    public void Register_and_unregister_notify_once_each()
    {
        var rig = new Rig();
        var reg = rig.Make();
        reg.Register();
        Assert.Equal(1, rig.Notified);
        rig.Existing.Add(Exe);
        reg.Unregister(() => { });
        Assert.Equal(2, rig.Notified);
    }

    [Fact]
    public void Ours_with_one_row_missing_writes_only_that_row()
    {
        var rig = new Rig();
        rig.Reg.SeedAll(Exe);
        rig.Reg.DeleteTree(@"Software\Classes\Applications\Marquee.exe\shell");
        rig.Reg.ClearLog();
        Assert.True(rig.Make().EnsureOnLaunch());
        Assert.Equal(["set Software\\Classes\\Applications\\Marquee.exe\\shell\\open\\command|", "notify"], rig.Reg.Log);
        Assert.Equal(1, rig.Notified);
    }

    [Theory]
    [InlineData("Marquee.m3u", true)]
    [InlineData("Applications\\Marquee.exe", true)]
    [InlineData("VLC.m3u", false)]
    [InlineData(null, false)]
    public void IsM3uDefault_reads_the_UserChoice_ProgId_when_UserChoiceLatest_is_absent(string? progId, bool expected)
    {
        var rig = new Rig();
        if (progId is not null) rig.Reg.Seed(UserChoiceKey, "ProgId", progId);
        Assert.Equal(expected, rig.Make().IsM3uDefault());
    }

    [Theory]
    [InlineData("Marquee.m3u", true)]
    [InlineData("Applications\\Marquee.exe", true)]
    [InlineData("VLC.m3u", false)]
    public void IsM3uDefault_reads_UserChoiceLatest_first(string latest, bool expected)
    {
        var rig = new Rig();
        rig.Reg.Seed(UserChoiceLatestKey, "ProgId", latest);
        Assert.Equal(expected, rig.Make().IsM3uDefault());
    }

    [Fact]
    public void IsM3uDefault_UserChoiceLatest_naming_another_app_wins_over_UserChoice()
    {
        var rig = new Rig();
        rig.Reg.Seed(UserChoiceKey, "ProgId", "Marquee.m3u");
        rig.Reg.Seed(UserChoiceLatestKey, "ProgId", "VLC.m3u");
        Assert.False(rig.Make().IsM3uDefault());
    }

    [Fact]
    public void IsM3uDefault_UserChoiceLatest_naming_Marquee_wins_over_UserChoice()
    {
        var rig = new Rig();
        rig.Reg.Seed(UserChoiceKey, "ProgId", "VLC.m3u");
        rig.Reg.Seed(UserChoiceLatestKey, "ProgId", "Marquee.m3u");
        Assert.True(rig.Make().IsM3uDefault());
    }

    private const string VideoKey = @"Software\Classes\Marquee.video";
    private const string SupportedTypesKey = @"Software\Classes\Applications\Marquee.exe\SupportedTypes";

    /// <summary>True for the rows the video registration adds on top of the v0.5.0 (.m3u only) set.</summary>
    private static bool IsVideoRow(RegistryValue r)
        => r.SubKey.StartsWith(VideoKey, StringComparison.OrdinalIgnoreCase)
        || r.SubKey.Equals(SupportedTypesKey, StringComparison.OrdinalIgnoreCase)
        || (r.Name == "Marquee.video")
        || (r.SubKey.EndsWith(@"\FileAssociations", StringComparison.OrdinalIgnoreCase)
            && RegistrationEntries.VideoTypes.Contains(r.Name!));

    [Fact]
    public void Fresh_launch_writes_the_video_rows()
    {
        var rig = new Rig();
        Assert.True(rig.Make().EnsureOnLaunch());
        var reg = rig.Reg;
        Assert.Equal("Marquee video", reg.GetString(VideoKey, null));
        Assert.Equal($"\"{Exe}\",0", reg.GetString(VideoKey + @"\DefaultIcon", null));
        Assert.Equal("Single", reg.GetString(VideoKey + @"\shell\open", "MultiSelectModel"));
        Assert.Equal($"\"{Exe}\" \"%1\"", reg.GetString(VideoKey + @"\shell\open\command", null));
        string[] videoTypes = [".mkv", ".mp4", ".m4v", ".mov", ".webm", ".ts", ".m2ts", ".avi"];
        Assert.Equal(videoTypes, RegistrationEntries.VideoTypes);
        foreach (var t in videoTypes)
        {
            Assert.Equal("", reg.GetString($@"Software\Classes\{t}\OpenWithProgids", "Marquee.video"));
            Assert.Equal("Marquee.video", reg.GetString(@"Software\Marquee\Capabilities\FileAssociations", t));
            Assert.Equal("", reg.GetString(SupportedTypesKey, t));
        }
        foreach (var t in new[] { ".m3u", ".m3u8" })
            Assert.Equal("", reg.GetString(SupportedTypesKey, t));
        Assert.Equal(new[] { ".m3u", ".m3u8" }, RegistrationEntries.FileTypes);
        AssertAllRows(reg, Exe);
    }

    [Fact]
    public void A_v050_registration_gains_the_video_rows_on_launch()
    {
        var rig = new Rig();
        var all = RegistrationEntries.For(Exe);
        foreach (var r in all.Where(r => !IsVideoRow(r))) rig.Reg.Seed(r.SubKey, r.Name, r.Value);
        var newRows = all.Count(IsVideoRow);
        Assert.Equal(30, newRows);
        Assert.Equal(RegistrationState.Ours, rig.Make().Check());

        Assert.True(rig.Make().EnsureOnLaunch());

        Assert.Equal(newRows + 1, rig.Reg.WriteCount); // new rows + notify
        Assert.Equal(1, rig.Notified);
        AssertAllRows(rig.Reg, Exe);
    }

    [Fact]
    public void Unregister_removes_the_video_rows_and_nothing_else()
    {
        var rig = new Rig();
        rig.Reg.SeedAll(Exe);
        rig.Reg.Seed(@"Software\Classes\.mkv\OpenWithProgids", "VLC.mkv", "");
        rig.Existing.Add(Exe);
        rig.Make().Unregister(() => { });
        Assert.False(rig.Reg.HasAnyUnder(VideoKey));
        Assert.False(rig.Reg.HasAnyUnder(@"Software\Marquee"));
        Assert.False(rig.Reg.HasAnyUnder(@"Software\Classes\Applications\Marquee.exe"));
        foreach (var t in RegistrationEntries.VideoTypes)
            Assert.Null(rig.Reg.GetString($@"Software\Classes\{t}\OpenWithProgids", "Marquee.video"));
        Assert.Equal("", rig.Reg.GetString(@"Software\Classes\.mkv\OpenWithProgids", "VLC.mkv"));
        Assert.Equal(1, rig.Notified);
    }

    [Fact]
    public void The_video_verb_opens_one_file_at_a_time()
    {
        var rig = new Rig();
        rig.Make().EnsureOnLaunch();
        Assert.Equal("Single", rig.Reg.GetString(VideoKey + @"\shell\open", "MultiSelectModel"));
    }

    [Fact]
    public void Ownership_still_comes_from_the_m3u_command()
    {
        var rig = new Rig();
        rig.Reg.Seed(VideoKey + @"\shell\open\command", null, $"\"{OtherExe}\" \"%1\"");
        Assert.Equal(RegistrationState.Missing, rig.Make().Check());
    }

    private const string Aumid = "Marquee.Placeholder_1abc2def3ghj4!App";
    private const string AppxProgId = "AppX0123456789abcdef0123456789abcdef";

    private static void ChooseAppx(Rig rig, string aumid, bool latest = true)
    {
        rig.Reg.Seed(latest ? UserChoiceLatestKey : UserChoiceKey, "ProgId", AppxProgId);
        rig.Reg.Seed(RegistrationEntries.ProgIdApplicationKey(AppxProgId), "AppUserModelID", aumid);
    }

    [Fact]
    public void An_AppX_progid_with_our_AUMID_is_the_default()
    {
        var rig = new Rig();
        ChooseAppx(rig, Aumid);
        Assert.True(rig.Make(packaged: true).IsM3uDefault(Aumid));
    }

    [Fact]
    public void Another_packages_AUMID_is_not()
    {
        var rig = new Rig();
        ChooseAppx(rig, "Other.App_9zzzzzzzzzzzz!App");
        Assert.False(rig.Make(packaged: true).IsM3uDefault(Aumid));
    }

    [Fact]
    public void UserChoiceLatest_wins_over_UserChoice_when_packaged()
    {
        var rig = new Rig();
        ChooseAppx(rig, Aumid, latest: true);
        rig.Reg.Seed(UserChoiceKey, "ProgId", "VLC.m3u");
        Assert.True(rig.Make(packaged: true).IsM3uDefault(Aumid));

        var other = new Rig();
        other.Reg.Seed(UserChoiceLatestKey, "ProgId", "VLC.m3u");
        ChooseAppx(other, Aumid, latest: false);
        Assert.False(other.Make(packaged: true).IsM3uDefault(Aumid));
    }

    [Fact]
    public void UserChoice_is_read_when_UserChoiceLatest_is_absent()
    {
        var rig = new Rig();
        ChooseAppx(rig, Aumid, latest: false);
        Assert.True(rig.Make(packaged: true).IsM3uDefault(Aumid));
    }

    [Fact]
    public void A_missing_Application_key_is_not_the_default()
    {
        var rig = new Rig();
        rig.Reg.Seed(UserChoiceLatestKey, "ProgId", AppxProgId);
        Assert.False(rig.Make(packaged: true).IsM3uDefault(Aumid));
    }

    [Fact]
    public void A_GitHub_copys_choice_is_not_the_packaged_copys_default()
    {
        var rig = new Rig();
        rig.Reg.Seed(UserChoiceKey, "ProgId", "Marquee.m3u");
        Assert.False(rig.Make(packaged: true).IsM3uDefault(Aumid));
        Assert.False(rig.Make(packaged: true).IsM3uDefault());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Packaged_without_an_AUMID_is_not_the_default(string? aumid)
    {
        var rig = new Rig();
        ChooseAppx(rig, Aumid);
        Assert.False(rig.Make(packaged: true).IsM3uDefault(aumid));
    }

    [Fact]
    public void Unpackaged_results_are_unchanged_whatever_the_AUMID()
    {
        var yes = new Rig();
        yes.Reg.Seed(UserChoiceKey, "ProgId", "Marquee.m3u");
        Assert.True(yes.Make().IsM3uDefault());
        Assert.True(yes.Make().IsM3uDefault(Aumid));

        var no = new Rig();
        ChooseAppx(no, Aumid);
        Assert.False(no.Make().IsM3uDefault(Aumid));
        Assert.False(no.Make().IsM3uDefault());
    }
}
