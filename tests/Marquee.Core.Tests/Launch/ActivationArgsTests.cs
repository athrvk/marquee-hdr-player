using Marquee.Core.Launch;

namespace Marquee.Core.Tests.Launch;

public sealed class ActivationArgsTests
{
    private static readonly string Url = "http://127.0.0.1:11470/testid/0?a=1&b=%20x&q=" + new string('q', 4000);

    [Fact]
    public void A_quoted_url_with_ampersand_percent_and_long_query_arrives_unchanged()
    {
        var args = ActivationArgs.FromLaunchArguments("\"Marquee.exe\" -- \"" + Url + "\"", unpackaged: true);

        Assert.Equal(["--", Url], args);
        Assert.Equal(Url, LaunchArgs.Parse(args).Source);
    }

    [Fact]
    public void An_unquoted_url_arrives_unchanged()
    {
        Assert.Equal(["--", Url], ActivationArgs.FromLaunchArguments("Marquee.exe -- " + Url, unpackaged: true));
    }

    [Fact]
    public void Unpackaged_drops_argv0_however_the_exe_was_typed()
    {
        // Typed without the extension: "marquee" is the exe, never the source.
        var typed = ActivationArgs.FromLaunchArguments("marquee \"Glass Orchard (2021).mkv\"", unpackaged: true);
        Assert.Equal(["Glass Orchard (2021).mkv"], typed);
        Assert.Equal("Glass Orchard (2021).mkv", LaunchArgs.Parse(typed).Source);

        // A quoted full path with spaces.
        var exe = Path.Combine(Path.GetTempPath(), "Marquee Player", "Marquee.exe");
        Assert.Equal(["--", Url], ActivationArgs.FromLaunchArguments($"\"{exe}\" -- \"{Url}\"", unpackaged: true));
    }

    [Fact]
    public void Unpackaged_exe_alone_gives_no_source()
    {
        Assert.Empty(ActivationArgs.FromLaunchArguments("marquee", unpackaged: true));
        Assert.Empty(ActivationArgs.FromLaunchArguments("\"Marquee.exe\"", unpackaged: true));
    }

    [Fact]
    public void Packaged_arguments_without_the_exe_token_are_kept()
    {
        Assert.Equal(["--", Url], ActivationArgs.FromLaunchArguments("-- " + Url, unpackaged: false));
    }

    [Fact]
    public void Packaged_still_drops_a_leading_exe_token()
    {
        Assert.Equal(["--", Url], ActivationArgs.FromLaunchArguments("\"Marquee.exe\" -- " + Url, unpackaged: false));
    }

    [Fact]
    public void A_path_with_spaces_stays_one_argument()
    {
        Assert.Equal(["Glass Orchard (2021).mkv"],
            ActivationArgs.FromLaunchArguments("\"Glass Orchard (2021).mkv\"", unpackaged: false));
        Assert.Equal(["Glass Orchard (2021).mkv"],
            ActivationArgs.FromLaunchArguments("Marquee.exe \"Glass Orchard (2021).mkv\"", unpackaged: true));
    }

    [Fact]
    public void A_launch_without_a_source_gives_no_arguments()
    {
        Assert.Empty(ActivationArgs.FromLaunchArguments("", unpackaged: true));
        Assert.Empty(ActivationArgs.FromLaunchArguments("", unpackaged: false));
        Assert.Empty(ActivationArgs.FromLaunchArguments("\"Marquee.exe\"", unpackaged: false));
        Assert.Null(LaunchArgs.Parse([]).Source);
    }

    [Fact]
    public void FromFile_one_path() => Assert.Equal(["--", "clip.mkv"], ActivationArgs.FromFile(["clip.mkv"]));

    [Fact]
    public void FromFile_several_takes_the_first() => Assert.Equal(["--", "a.mkv"], ActivationArgs.FromFile(["a.mkv", "b.mkv"]));

    [Fact]
    public void FromFile_none_is_empty() => Assert.Empty(ActivationArgs.FromFile([]));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_first_path_gives_no_source(string? first) => Assert.Empty(ActivationArgs.FromFile([first, "b.mkv"]));
}
