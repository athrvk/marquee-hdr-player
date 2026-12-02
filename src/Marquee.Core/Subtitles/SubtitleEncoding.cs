using System.Text;
using System.Text.Unicode;

namespace Marquee.Core.Subtitles;

/// <summary>
/// Turns a subtitle file's bytes into UTF-8 (what FFmpeg's text demuxers and decoders expect), without a BOM:
/// a UTF-8 BOM is stripped; a UTF-16 LE or BE BOM marks UTF-16; otherwise valid UTF-8 is kept as it is, and anything else is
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
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Reencode(Encoding.Unicode, bytes[2..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Reencode(Encoding.BigEndianUnicode, bytes[2..]);
        if (Utf8.IsValid(bytes)) return raw;
        return Reencode(fallback, bytes);
    }

    private static byte[] Reencode(Encoding from, ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetBytes(from.GetString(bytes));
}
