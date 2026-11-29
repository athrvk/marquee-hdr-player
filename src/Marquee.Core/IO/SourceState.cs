namespace Marquee.Core.IO;

public abstract record SourceState
{
    private SourceState() { }

    public sealed record Streaming : SourceState;

    public sealed record Retrying(int Attempt, string Reason) : SourceState;

    public sealed record Failed(string Reason) : SourceState;
}
