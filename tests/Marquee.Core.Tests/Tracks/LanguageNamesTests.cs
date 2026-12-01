using Marquee.Core.Tracks;

namespace Marquee.Core.Tests.Tracks;

public class LanguageNamesTests
{
    [Theory]
    [InlineData("English", "en")]
    [InlineData("french", "fr")]
    [InlineData("Portuguese", "pt")]
    [InlineData("Klingonese", null)]
    [InlineData("", null)]
    public void ToCode_maps_english_names(string word, string? code) => Assert.Equal(code, LanguageNames.ToCode(word));
}
