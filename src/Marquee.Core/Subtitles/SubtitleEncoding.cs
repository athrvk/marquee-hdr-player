using System.Text;
using System.Text.Unicode;

namespace Marquee.Core.Subtitles;

/// <summary>
/// Turns a subtitle file's bytes into UTF-8 (what FFmpeg's text demuxers and decoders expect), without a BOM:
/// a UTF-8 BOM is stripped; a UTF-16 LE or BE BOM marks UTF-16; otherwise valid UTF-8 is kept as it is, and anything else is
/// read in the system ANSI code page (Windows-1252 on an English system), the usual encoding of older SRT files.
/// </summary>
public static class SubtitleEncoding
{
    private static readonly Lazy<Encoding> Ansi = new(() =>
    {
        // .NET (Core) knows only the Unicode encodings until the code-page provider is registered.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(0);
    });

    public static byte[] ToUtf8(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ReadOnlySpan<byte> bytes = raw;

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return bytes[3..].ToArray();
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Reencode(Encoding.Unicode, bytes[2..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Reencode(Encoding.BigEndianUnicode, bytes[2..]);
        if (Utf8.IsValid(bytes)) return raw;
        return Reencode(Ansi.Value, bytes);
    }

    private static byte[] Reencode(Encoding from, ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetBytes(from.GetString(bytes));
}
