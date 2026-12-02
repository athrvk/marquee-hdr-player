namespace Marquee.Core.Video;

/// <summary>The media uses a codec or layout Marquee cannot hand to Windows.</summary>
public sealed class UnsupportedMediaException : Exception
{
    /// <summary>The message when a file has no video or audio stream at all (a non-media local file is then unopenable).</summary>
    public const string NoStreamsMessage = "The file has no video or audio stream.";

    public UnsupportedMediaException(string message) : base(message) { }
}
