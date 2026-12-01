namespace Marquee.Core.Launch;

/// <summary>
/// Latest-wins for opens: each open takes a ticket, and an open whose ticket is no longer the latest disposes what it
/// made and stops. Thread-safe.
/// </summary>
public sealed class OpenTicket
{
    private int _latest;

    /// <summary>Takes a new ticket; every earlier ticket stops being the latest.</summary>
    public int Begin() => Interlocked.Increment(ref _latest);

    public bool IsLatest(int ticket) => Volatile.Read(ref _latest) == ticket;
}
