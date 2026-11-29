namespace Marquee.Core.IO;

/// <summary>
/// A byte source that reports its network health. <see cref="StateChanged"/> is raised on a background thread (the
/// one doing the I/O), never the caller's; handlers must be quick and thread-safe, and exceptions they throw are
/// swallowed. A <see cref="SourceState.Retrying"/> can be followed at once by <see cref="SourceState.Failed"/> when the
/// give-up budget is nearly spent.
/// </summary>
public interface ISourceHealth
{
    event Action<SourceState>? StateChanged;
}
