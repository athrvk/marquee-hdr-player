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
        Assert.Equal(13, rows.Count);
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
        rig.Reg.DeleteTree(@"Software\Classes\Applications\Marquee.exe");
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
}
