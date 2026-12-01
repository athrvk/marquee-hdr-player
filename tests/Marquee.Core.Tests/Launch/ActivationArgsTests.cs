using Marquee.Core.Launch;

namespace Marquee.Core.Tests.Launch;

public sealed class ActivationArgsTests
{
    private static readonly string Url = "http://127.0.0.1:11470/testid/0?a=1&b=%20x&q=" + new string('q', 4000);

    [Fact]
    public void A_quoted_url_with_ampersand_percent_and_long_query_arrives_unchanged()
    {
        var args = ActivationArgs.FromLaunchArguments("\"Marquee.exe\" -- \"" + Url + "\"");

        Assert.Equal(["--", Url], args);
        Assert.Equal(Url, LaunchArgs.Parse(args).Source);
    }

    [Fact]
    public void An_unquoted_url_arrives_unchanged()
    {
        Assert.Equal(["--", Url], ActivationArgs.FromLaunchArguments("Marquee.exe -- " + Url));
    }

    [Fact]
    public void Arguments_without_the_exe_token_are_kept()
    {
        Assert.Equal(["--", Url], ActivationArgs.FromLaunchArguments("-- " + Url));
    }

    [Fact]
    public void A_path_with_spaces_stays_one_argument()
    {
        Assert.Equal(["Glass Orchard (2021).mkv"], ActivationArgs.FromLaunchArguments("\"Glass Orchard (2021).mkv\""));
    }

    [Fact]
    public void A_launch_without_a_source_gives_no_arguments()
    {
        Assert.Empty(ActivationArgs.FromLaunchArguments(""));
        Assert.Empty(ActivationArgs.FromLaunchArguments("\"Marquee.exe\""));
        Assert.Null(LaunchArgs.Parse([]).Source);
    }
}
