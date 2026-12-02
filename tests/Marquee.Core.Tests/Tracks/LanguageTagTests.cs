using Marquee.Core.Tracks;

namespace Marquee.Core.Tests.Tracks;

public class LanguageTagTests
{
    [Theory]
    [InlineData("eng", "en")]
    [InlineData("ENG", "en-US")]
    [InlineData("ger", "de")]
    [InlineData("deu", "de")]
    [InlineData("fre", "fra")]
    [InlineData("chi", "zh")]
    [InlineData("rus", "ru")]
    [InlineData("jpn", "ja")]
    [InlineData("spa", "es")]
    public void Same_language_in_any_code_form(string a, string b)
    {
        Assert.True(LanguageTag.Same(a, b));
        Assert.True(LanguageTag.Same(b, a));
    }

    [Theory]
    [InlineData("alb", "sq")]
    [InlineData("arm", "hy")]
    [InlineData("baq", "eu")]
    [InlineData("bur", "my")]
    [InlineData("cze", "cs")]
    [InlineData("dut", "nl")]
    [InlineData("geo", "ka")]
    [InlineData("gre", "el")]
    [InlineData("ice", "is")]
    [InlineData("mac", "mk")]
    [InlineData("mao", "mi")]
    [InlineData("may", "ms")]
    [InlineData("per", "fa")]
    [InlineData("rum", "ro")]
    [InlineData("slo", "sk")]
    [InlineData("tib", "bo")]
    [InlineData("wel", "cy")]
    public void Bibliographic_aliases(string alias, string two) => Assert.Equal(two, LanguageTag.Primary(alias));

    [Fact]
    public void Different_languages_are_not_the_same() => Assert.False(LanguageTag.Same("eng", "fr"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("und")]
    [InlineData("UND")]
    [InlineData("qqq")]
    [InlineData("zz")]
    public void Untagged_or_unknown_has_no_primary(string? tag)
    {
        Assert.Null(LanguageTag.Primary(tag));
        Assert.False(LanguageTag.Same(tag, tag));
    }

    [Theory]
    [InlineData("nb", "no")]
    [InlineData("nb", "nn")]
    [InlineData("nb", "nob")]
    [InlineData("nb", "nor")]
    [InlineData("nb", "nno")]
    [InlineData("nb", "NB-no")]
    [InlineData("no", "nn")]
    [InlineData("no", "nob")]
    [InlineData("no", "nor")]
    [InlineData("no", "nno")]
    [InlineData("no", "NB-no")]
    [InlineData("nn", "nob")]
    [InlineData("nn", "nor")]
    [InlineData("nn", "nno")]
    [InlineData("nn", "NB-no")]
    [InlineData("nob", "nor")]
    [InlineData("nob", "nno")]
    [InlineData("nob", "NB-no")]
    [InlineData("nor", "nno")]
    [InlineData("nor", "NB-no")]
    [InlineData("nno", "NB-no")]
    public void Norwegian_codes_match_each_other(string a, string b)
    {
        Assert.True(LanguageTag.Same(a, b));
        Assert.True(LanguageTag.Same(b, a));
        Assert.NotEqual(LanguageTag.DisplayName("nb"), LanguageTag.DisplayName("nn"));
        Assert.False(LanguageTag.Same("nb", "da"));
    }

    [Fact]
    public void Primary_is_two_letter_lower_case() => Assert.Equal("en", LanguageTag.Primary("EN-gb"));

    [Fact]
    public void DisplayName_unknown_for_untagged()
    {
        Assert.Equal("Unknown", LanguageTag.DisplayName(null));
        Assert.Equal("Unknown", LanguageTag.DisplayName("und"));
    }

    [Fact]
    public void DisplayName_is_in_the_display_language()
    {
        var saved = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en-US");
            Assert.Equal("English", LanguageTag.DisplayName("eng"));
            Assert.Equal("German", LanguageTag.DisplayName("ger"));
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = saved; }
    }
}
