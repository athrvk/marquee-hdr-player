namespace Marquee.Core.IO;

public sealed class FileByteSource(string path) : IByteSource
{
    private readonly FileStream _stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);

    public long Length => _stream.Length;

    public bool CanSeek => true;

    public long Position => _stream.Position;

    public int Read(Span<byte> buffer) => _stream.Read(buffer);

    public long Seek(long offset) => _stream.Seek(offset, SeekOrigin.Begin);

    /// <summary>Does nothing: a local file read never stalls, so there is nothing to interrupt.</summary>
    public void InterruptRead()
    {
    }

    public void Dispose() => _stream.Dispose();
}
