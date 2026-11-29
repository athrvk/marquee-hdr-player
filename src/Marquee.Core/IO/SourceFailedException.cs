namespace Marquee.Core.IO;

public sealed class SourceFailedException(string reason) : Exception(reason)
{
    public string Reason { get; } = reason;
}
