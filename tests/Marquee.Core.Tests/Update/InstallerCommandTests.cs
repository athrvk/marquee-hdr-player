using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class InstallerCommandTests
{
    private static string Updates() => Path.Combine(Path.GetTempPath(), "updates");

    [Fact]
    public void The_argument_list_is_exact()
    {
        var log = Path.Combine(Updates(), "setup-0.10.1.log");
        Assert.Equal(
            new[]
            {
                "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/CLOSEAPPLICATIONS", "/FORCECLOSEAPPLICATIONS",
                "/LOG=" + log, "/MARQUEEUPDATE=1", "/MARQUEEPID=4321",
            },
            InstallerCommand.For(log, 4321));
    }

    [Fact]
    public void A_log_path_with_spaces_is_one_element_with_no_quotes()
    {
        // The space is in a folder name, as a user name with a space puts it.
        var log = Path.Combine(Path.GetTempPath(), "A B", "updates", "setup-0.10.1.log");
        var args = InstallerCommand.For(log, 7);
        Assert.Contains("/LOG=" + log, args);
        Assert.DoesNotContain(args, a => a.Contains('"'));
        Assert.Equal(9, args.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4321)]
    [InlineData(int.MaxValue)]
    public void Update_switches_are_always_present(int pid)
    {
        var args = InstallerCommand.For(Path.Combine(Updates(), "x.log"), pid);
        Assert.Contains("/MARQUEEUPDATE=1", args);
        Assert.Contains("/MARQUEEPID=" + pid, args);
    }

    [Fact]
    public void The_log_file_is_named_for_the_version()
    {
        Assert.Equal("setup-0.10.1.log", InstallerCommand.LogFileName(new ReleaseVersion(0, 10, 1)));
    }

    [Fact]
    public void Describe_gives_the_file_name_and_the_switches_without_a_folder()
    {
        var log = Path.Combine(Path.GetTempPath(), "A B", "updates", "setup-0.10.1.log");
        var text = InstallerCommand.Describe(Path.Combine(Updates(), "Marquee-0.10.1-setup.exe"), InstallerCommand.For(log, 7));
        Assert.Equal(
            "Marquee-0.10.1-setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS " +
            "/LOG=setup-0.10.1.log /MARQUEEUPDATE=1 /MARQUEEPID=7",
            text);
    }
}
