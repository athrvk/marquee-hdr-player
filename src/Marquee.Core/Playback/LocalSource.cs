using Marquee.Core.Video;

namespace Marquee.Core.Playback;

/// <summary>Local-file checks done before a file is handed to the demuxer, so a bad file gets one clear error line.</summary>
public static class LocalSource
{
    /// <summary>True when <paramref name="location"/> is a file, i.e. not an absolute http(s) URI (the byte-source rule).</summary>
    public static bool IsLocal(string location) =>
        !Uri.TryCreate(location, UriKind.Absolute, out var uri) ||
        (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps);

    /// <summary>
    /// True when <paramref name="ex"/>, from opening <paramref name="location"/> as media, means a local file that isn't
    /// playable media (not a media file, or corrupt): the demuxer's <see cref="InvalidDataException"/>, a <see cref="NotSupportedException"/> or <see cref="EndOfStreamException"/>, or "no video or audio stream" (<see cref="UnsupportedMediaException.NoStreamsMessage"/>). Such a file gets
    /// <see cref="ErrorMessages.CantOpenFile"/> and no Retry, like a missing one. A stream's failure keeps its own line.
    /// </summary>
    public static bool IsUnopenableMedia(string location, Exception ex) =>
        IsLocal(location) &&
        (ex is InvalidDataException or NotSupportedException or EndOfStreamException ||
         ex is UnsupportedMediaException { Message: UnsupportedMediaException.NoStreamsMessage });

    /// <summary>Throws <see cref="UnopenableFileException"/> when the file is missing, is a folder, is empty, or can't be opened for reading.</summary>
    public static void Check(string path)
    {
        try
        {
            if (Directory.Exists(path)) throw new IOException("The path is a directory.");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0) throw new IOException("The file is empty.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new UnopenableFileException(path, ex);
        }
    }
}
