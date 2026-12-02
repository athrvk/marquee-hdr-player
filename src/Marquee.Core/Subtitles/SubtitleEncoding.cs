using System.Text;
using System.Text.Unicode;

namespace Marquee.Core.Subtitles;

/// <summary>
/// Turns a subtitle file's bytes into UTF-8 (what FFmpeg's text demuxers and decoders expect), without a BOM:
/// a UTF-8 BOM is stripped; a UTF-32 or UTF-16 BOM marks that encoding, and with no BOM so does a head of zero bytes in the pattern of one; otherwise valid UTF-8 is kept as it is, and anything else is
/// read in the system ANSI code page (Windows-1252 on an English system), the usual encoding of older SRT files. A system whose
/// ANSI code page is UTF-8 (the "Beta: Use Unicode UTF-8" setting) falls back to Windows-1252 instead: invalid UTF-8 read as
/// UTF-8 would only give replacement characters.
/// </summary>
public static class SubtitleEncoding
{
    private const int Utf8CodePage = 65001;

    // .NET (Core) knows only the Unicode encodings until the code-page provider is registered.
    private static readonly Lazy<bool> Provider = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return true;
    });

    private static readonly Lazy<Encoding> Fallback = new(() =>
    {
        _ = Provider.Value;
        return Resolve(Encoding.GetEncoding(0));
    });

    /// <summary>Windows-1252 (the code-page provider is registered first).</summary>
    internal static Encoding Windows1252
    {
        get
        {
            _ = Provider.Value;
            return Encoding.GetEncoding(1252);
        }
    }

    /// <summary>What invalid UTF-8 is read in on this machine: the system ANSI code page, or Windows-1252 when that is UTF-8.</summary>
    internal static Encoding SystemFallback => Fallback.Value;

    /// <summary>The fallback for a system ANSI code page: itself, except UTF-8, which becomes Windows-1252.</summary>
    internal static Encoding Resolve(Encoding system) => system.CodePage == Utf8CodePage ? Windows1252 : system;

    public static byte[] ToUtf8(byte[] raw) => ToUtf8(raw, SystemFallback);

    /// <summary><see cref="ToUtf8(byte[])"/> with the encoding for invalid UTF-8 given (tests pin it).</summary>
    internal static byte[] ToUtf8(byte[] raw, Encoding fallback)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(fallback);
        ReadOnlySpan<byte> bytes = raw;

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return bytes[3..].ToArray();
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0x00, 0x00])) return Reencode(Utf32Le, bytes[4..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0xFE, 0xFF])) return Reencode(Utf32Be, bytes[4..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Reencode(Encoding.Unicode, bytes[2..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Reencode(Encoding.BigEndianUnicode, bytes[2..]);
        if (DetectWithoutBom(bytes) is { } wide) return Reencode(wide, bytes);
        if (Utf8.IsValid(bytes)) return raw;
        return Reencode(fallback, bytes);
    }

    private static readonly Encoding Utf32Le = new UTF32Encoding(false, false);
    private static readonly Encoding Utf32Be = new UTF32Encoding(true, false);

    /// <summary>
    /// A wide encoding told by the zero bytes of the first 4096 bytes (<c>z[k]</c>: the share of zeros at positions = k mod 4).
    /// ASCII or Cyrillic text has a zero in the high byte of each UTF-16 unit and in three of four UTF-32 bytes.
    /// </summary>
    private static Encoding? DetectWithoutBom(ReadOnlySpan<byte> bytes)
    {
        var head = bytes[..Math.Min(bytes.Length, 4096)];
        if (head.Length < 4) return null;
        var zeros = new int[4];
        var total = new int[4];
        for (var i = 0; i < head.Length; i++)
        {
            total[i & 3]++;
            if (head[i] == 0) zeros[i & 3]++;
        }
        double Z(int k) => total[k] == 0 ? 0 : (double)zeros[k] / total[k];
        double z0 = Z(0), z1 = Z(1), z2 = Z(2), z3 = Z(3);

        if (z2 >= 0.9 && z3 >= 0.9 && z0 < 0.5) return Utf32Le;
        if (z0 >= 0.9 && z1 >= 0.9 && z3 < 0.5) return Utf32Be;

        double odd = (double)(zeros[1] + zeros[3]) / (total[1] + total[3]);
        double even = (double)(zeros[0] + zeros[2]) / (total[0] + total[2]);
        if (odd >= 0.3 && even <= 0.05) return Encoding.Unicode;
        if (even >= 0.3 && odd <= 0.05) return Encoding.BigEndianUnicode;
        return null;
    }

    private static byte[] Reencode(Encoding from, ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetBytes(from.GetString(bytes));
}
