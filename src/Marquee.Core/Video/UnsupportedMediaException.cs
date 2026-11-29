namespace Marquee.Core.Video;

/// <summary>The media uses a codec or layout Marquee cannot hand to Windows.</summary>
public sealed class UnsupportedMediaException : Exception
{
    public UnsupportedMediaException(string message) : base(message) { }
}
