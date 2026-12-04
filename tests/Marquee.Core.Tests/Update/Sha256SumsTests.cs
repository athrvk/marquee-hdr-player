using System.Security.Cryptography;
using System.Text;
using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class Sha256SumsTests
{
    private static string Hex(string seed) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed))).ToLowerInvariant();

    private static readonly string H1 = Hex("one");
    private static readonly string H2 = Hex("two");

    [Fact]
    public void Two_space_and_star_forms_upper_case_crlf_and_a_trailing_blank_line()
    {
        Assert.True(Sha256Sums.TryParse($"{H1}  a.zip\r\n{H2.ToUpperInvariant()} *Marquee-0.10.1-setup.exe\r\n\r\n", out var s, out var error), error);
        Assert.Equal(2, s.Count);
        Assert.Equal(H1, s["a.zip"]);
        Assert.Equal(H2, s["Marquee-0.10.1-setup.exe"]);
    }

    [Fact]
    public void Lf_line_ends_and_the_single_space_form_parse()
    {
        Assert.True(Sha256Sums.TryParse($"{H1} a.zip\n{H2}  b.zip", out var s, out _));
        Assert.Equal(H1, s["a.zip"]);
        Assert.Equal(H2, s["b.zip"]);
    }

    [Theory]
    [InlineData("dup")]
    [InlineData("badhex")]
    [InlineData("toolong")]
    [InlineData("short")]
    [InlineData("noname")]
    public void Rejects_a_duplicate_name_a_bad_hex_length_and_a_file_over_64_KB(string kind)
    {
        var text = kind switch
        {
            "dup" => $"{H1}  a.zip\n{H2}  a.zip\n",
            "badhex" => $"{H1}0  a.zip\n",
            "short" => $"{new string('a', 63)}  a.zip\n",
            "noname" => $"{H1}  \n",
            _ => $"{H1}  {new string('a', Sha256Sums.MaxBytes)}\n",
        };
        Assert.False(Sha256Sums.TryParse(text, out var s, out var error));
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Empty(s);
    }
}
