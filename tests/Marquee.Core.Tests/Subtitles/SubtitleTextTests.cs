using Marquee.Core.Subtitles;

namespace Marquee.Core.Tests.Subtitles;

/// <summary>The plain-text rule (plan, Global Constraints "Plain-text subtitles").</summary>
public class SubtitleTextTests
{
    [Fact]
    public void Ass_override_blocks_are_stripped_and_hard_breaks_become_line_breaks() =>
        Assert.Equal("Hello\nWorld", SubtitleText.ToPlain(@"{\i1}Hello{\i0}\NWorld"));

    [Fact]
    public void Html_style_tags_are_stripped_and_runs_of_spaces_collapse() =>
        Assert.Equal("Hi there", SubtitleText.ToPlain("<i>Hi</i>  there"));

    [Fact]
    public void Font_bold_and_underline_tags_are_stripped() =>
        Assert.Equal("Red bold under", SubtitleText.ToPlain("<font color=\"#ff0000\">Red</font> <b>bold</b> <U>under</U>"));

    [Fact]
    public void A_cue_that_is_only_markup_is_dropped() =>
        Assert.Null(SubtitleText.ToPlain(@"{\pos(10,10)}"));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\N\N")]
    [InlineData("<i> </i>")]
    public void A_cue_that_ends_up_empty_is_dropped(string text) =>
        Assert.Null(SubtitleText.ToPlain(text));

    [Fact]
    public void Three_lines_are_capped_to_the_first_two()
    {
        Assert.Equal("one\ntwo", SubtitleText.ToPlain(@"one\Ntwo\Nthree"));
        Assert.Equal("one\ntwo", SubtitleText.ToPlain("one\r\ntwo\r\nthree"));
    }

    [Fact]
    public void Soft_breaks_are_line_breaks_too() =>
        Assert.Equal("one\ntwo", SubtitleText.ToPlain(@"one\ntwo"));

    [Fact]
    public void Hard_space_becomes_a_space() =>
        Assert.Equal("a b", SubtitleText.ToPlain(@"a\hb"));

    [Fact]
    public void Lines_are_trimmed_and_empty_lines_dropped() =>
        Assert.Equal("one\ntwo", SubtitleText.ToPlain("  one \n\n\t two  "));
}
