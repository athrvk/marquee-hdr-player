using Marquee.Core.Launch;

namespace Marquee.Core.Tests.Launch;

public class FirstLaunchTests
{
    private static readonly string File1 = Path.Combine(Path.GetTempPath(), "one.mkv");
    private static readonly string File2 = Path.Combine(Path.GetTempPath(), "two.mkv");

    [Fact]
    public void Args_with_a_source_win() =>
        Assert.Equal(["clip.mkv"], FirstLaunch.Argv(["clip.mkv"], LaunchKind.File, [File1]));

    [Fact]
    public void A_launch_after_double_dash_is_a_source() =>
        Assert.Equal(["--", "clip.mkv"], FirstLaunch.Argv(["--", "clip.mkv"], LaunchKind.File, [File1]));

    [Fact]
    public void No_args_and_a_File_activation_take_the_path() =>
        Assert.Equal(["--", File1], FirstLaunch.Argv([], LaunchKind.File, [File1]));

    [Fact]
    public void Flags_only_args_take_the_file_and_keep_the_flags() =>
        Assert.Equal(["--log", "--", File1], FirstLaunch.Argv(["--log"], LaunchKind.File, [File1]));

    [Fact]
    public void A_lone_double_dash_is_no_source() =>
        Assert.Equal(["--", File1], FirstLaunch.Argv(["--"], LaunchKind.File, [File1]));

    [Fact]
    public void Several_files_take_the_first() =>
        Assert.Equal(["--", File1], FirstLaunch.Argv([], LaunchKind.File, [File1, File2]));

    [Fact]
    public void A_File_activation_with_a_blank_first_path_changes_nothing() =>
        Assert.Equal(["--log"], FirstLaunch.Argv(["--log"], LaunchKind.File, ["  ", File2]));

    [Theory]
    [InlineData(LaunchKind.Launch)]
    [InlineData(LaunchKind.Other)]
    public void A_non_file_activation_without_args_is_the_ready_screen(LaunchKind kind) =>
        Assert.Empty(FirstLaunch.Argv([], kind, [File1]));

    [Fact]
    public void A_Launch_activation_without_args_is_the_ready_screen() =>
        Assert.Empty(FirstLaunch.Argv([], LaunchKind.Launch, []));

    [Fact]
    public void The_result_parses_to_the_file()
    {
        Assert.Equal(File1, LaunchArgs.Parse(FirstLaunch.Argv(["--log"], LaunchKind.File, [File1])).Source);
    }

    public static TheoryData<string[], bool> Inputs => new()
    {
        { [], false },
        { ["--log"], false },
        { ["--after-update"], false },
        { ["--"], false },
        { ["--", ""], false },
        { ["a.mkv"], true },
        { ["--log", "--", "--x"], true },
        { ["  "], false },
    };

    [Theory]
    [MemberData(nameof(Inputs))]
    public void HasSource_agrees_with_LaunchArgs_Parse(string[] args, bool expected)
    {
        Assert.Equal(expected, FirstLaunch.HasSource(args));
        Assert.Equal(expected, LaunchArgs.Parse(args).Source is not null);
    }
}
