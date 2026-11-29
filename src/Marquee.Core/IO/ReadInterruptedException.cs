namespace Marquee.Core.IO;

/// <summary>
/// Thrown by <see cref="IByteSource.Read"/> when <see cref="IByteSource.InterruptRead"/> ended it early. It is not a
/// failure and not the end of the stream: the source is still usable, and the caller decides what to do next
/// (typically run a pending seek).
/// </summary>
public sealed class ReadInterruptedException() : Exception("The read was interrupted.");
