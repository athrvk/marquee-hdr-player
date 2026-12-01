using System.Text;
using Marquee.Core.Subtitles;

namespace Marquee.Core.Tests.Subtitles;

public class SubtitleEncodingTests
{
    private const string Text = "Café déjà vu\r\n♪ naïve";

    private static readonly byte[] Utf8Text = new UTF8Encoding(false).GetBytes(Text);

    [Fact]
    public void Valid_UTF8_is_kept_as_it_is()
    {
        Assert.Equal(Utf8Text, SubtitleEncoding.ToUtf8(Utf8Text));
    }

    [Fact]
    public void A_UTF8_BOM_is_stripped()
    {
        Assert.Equal(Utf8Text, SubtitleEncoding.ToUtf8([0xEF, 0xBB, 0xBF, .. Utf8Text]));
    }

    [Fact]
    public void UTF16_little_endian_with_a_BOM_becomes_UTF8()
    {
        Assert.Equal(Utf8Text, SubtitleEncoding.ToUtf8([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Text)]));
    }

    [Fact]
    public void UTF16_big_endian_with_a_BOM_becomes_UTF8()
    {
        Assert.Equal(Utf8Text,
            SubtitleEncoding.ToUtf8([.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(Text)]));
    }

    [Fact]
    public void Invalid_UTF8_is_read_in_the_system_ANSI_code_page()
    {
        // "Café déjà vu" in Windows-1252 (the ANSI code page of an English system): é = E9, à = E0.
        byte[] ansi = [0x43, 0x61, 0x66, 0xE9, 0x20, 0x64, 0xE9, 0x6A, 0xE0, 0x20, 0x76, 0x75];
        Assert.Equal("Café déjà vu", Encoding.UTF8.GetString(SubtitleEncoding.ToUtf8(ansi)));
    }

    [Fact]
    public void Empty_stays_empty()
    {
        Assert.Empty(SubtitleEncoding.ToUtf8([]));
    }
}
