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

    // "Café déjà vu" in Windows-1252 (the ANSI code page of an English system): é = E9, à = E0. Not valid UTF-8.
    private static readonly byte[] Ansi = [0x43, 0x61, 0x66, 0xE9, 0x20, 0x64, 0xE9, 0x6A, 0xE0, 0x20, 0x76, 0x75];

    [Fact]
    public void Invalid_UTF8_is_read_in_the_fallback_code_page()
    {
        Assert.Equal("Café déjà vu", Encoding.UTF8.GetString(SubtitleEncoding.ToUtf8(Ansi, SubtitleEncoding.Windows1252)));
    }

    [Fact]
    public void The_public_path_reads_invalid_UTF8_in_the_resolved_system_fallback()
    {
        Assert.Equal(SubtitleEncoding.ToUtf8(Ansi, SubtitleEncoding.SystemFallback), SubtitleEncoding.ToUtf8(Ansi));
        Assert.NotEqual(65001, SubtitleEncoding.SystemFallback.CodePage);
    }

    [Fact]
    public void A_UTF8_system_code_page_falls_back_to_Windows_1252()
    {
        Assert.Equal(1252, SubtitleEncoding.Resolve(new UTF8Encoding(false)).CodePage);
        Assert.Equal(1252, SubtitleEncoding.Resolve(SubtitleEncoding.Windows1252).CodePage);
    }

    [Fact]
    public void Empty_stays_empty()
    {
        Assert.Empty(SubtitleEncoding.ToUtf8([]));
    }

    private const string AsciiSrt = "1\r\n00:00:01,000 --> 00:00:03,000\r\nHello there\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\nSecond\r\n";
    private const string CyrillicSrt = "1\r\n00:00:01,000 --> 00:00:03,000\r\nПривет, мир\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\nВторая строка\r\n";

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void UTF16_without_a_BOM_is_detected(bool bigEndian, bool cyrillic)
    {
        var text = cyrillic ? CyrillicSrt : AsciiSrt;
        var enc = bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode;
        Assert.Equal(new UTF8Encoding(false).GetBytes(text), SubtitleEncoding.ToUtf8(enc.GetBytes(text), SubtitleEncoding.Windows1252));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void UTF32_with_and_without_a_BOM_is_detected(bool bigEndian, bool withBom)
    {
        var enc = new UTF32Encoding(bigEndian, false);
        var body = enc.GetBytes(AsciiSrt);
        var raw = withBom ? [.. enc.GetPreamble(), .. body] : body;
        Assert.Equal(new UTF8Encoding(false).GetBytes(AsciiSrt), SubtitleEncoding.ToUtf8(raw, SubtitleEncoding.Windows1252));
    }

    [Fact]
    public void A_UTF32_LE_BOM_is_not_taken_for_UTF16()
    {
        var enc = new UTF32Encoding(false, true);
        var result = SubtitleEncoding.ToUtf8([.. enc.GetPreamble(), .. enc.GetBytes(AsciiSrt)], SubtitleEncoding.Windows1252);
        Assert.DoesNotContain((byte)0, result);
        Assert.Equal(new UTF8Encoding(false).GetBytes(AsciiSrt), result);
    }

    [Fact]
    public void Plain_UTF8_with_no_zero_bytes_is_unchanged()
    {
        var raw = new UTF8Encoding(false).GetBytes(CyrillicSrt);
        Assert.Equal(raw, SubtitleEncoding.ToUtf8(raw, SubtitleEncoding.Windows1252));
    }
}
