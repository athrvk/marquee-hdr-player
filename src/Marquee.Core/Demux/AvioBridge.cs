using System.Runtime.ExceptionServices;
using FFmpeg.AutoGen;
using Marquee.Core.IO;

namespace Marquee.Core.Demux;

/// <summary>
/// Custom AVIO context that makes FFmpeg read only through an <see cref="IByteSource"/>.
/// Managed exceptions never cross into native code: every callback catches, returns an AVERROR,
/// and remembers the exception so the managed API can rethrow it.
/// <list type="bullet">
/// <item>A failed <c>Read</c> is permanent: the exception is kept and every later read fails at once.</item>
/// <item>A failed <c>Seek</c> or <c>Length</c> is not permanent (FFmpeg may probe seeks on a non-seekable
/// stream and carry on); it is kept as <see cref="LastSeekError"/> until <see cref="ClearSeekError"/>.</item>
/// <item>An interrupted <c>Read</c> (<see cref="ReadInterruptedException"/>) is neither: it is not recorded as an error,
/// is not reported as EOF, and is latched as <see cref="Interrupted"/> until <see cref="TakeInterrupt"/>.</item>
/// </list>
/// Threading: all callbacks run on the thread that calls into FFmpeg (the demux thread).
/// </summary>
internal sealed unsafe class AvioBridge : IDisposable
{
    internal const int BufferSize = 64 * 1024;

    private const int EIO = 5;
    private const int ESPIPE = 29;
    private const int ENOSYS = 40;
    private const int SEEK_SET = 0;
    private const int SEEK_CUR = 1;
    private const int SEEK_END = 2;

    private readonly IByteSource _source;

    // Rooted for the lifetime of the AVIO context: native code holds pointers to these delegates.
    private readonly avio_alloc_context_read_packet _read;
    private readonly avio_alloc_context_seek _seek;

    private AVIOContext* _context;
    private ExceptionDispatchInfo? _readError;
    private ExceptionDispatchInfo? _seekError;
    private bool _interrupted;

    public AvioBridge(IByteSource source)
    {
        _source = source;
        _read = ReadPacket;
        _seek = SeekPacket;

        var buffer = (byte*)ffmpeg.av_malloc(BufferSize);
        if (buffer == null) throw new OutOfMemoryException("av_malloc failed for the AVIO buffer");

        _context = ffmpeg.avio_alloc_context(buffer, BufferSize, 0, null, _read, null, _seek);
        if (_context == null)
        {
            ffmpeg.av_free(buffer);
            throw new OutOfMemoryException("avio_alloc_context failed");
        }

        if (!source.CanSeek) _context->seekable = 0;
    }

    public AVIOContext* Context => _context;

    /// <summary>The permanent read failure, if any.</summary>
    public Exception? ReadError => _readError?.SourceException;

    /// <summary>The most recent seek or size failure since the last <see cref="ClearSeekError"/>.</summary>
    public Exception? LastSeekError => _seekError?.SourceException;

    public void ClearSeekError() => _seekError = null;

    /// <summary>Rethrows the read failure, if any, with its original stack trace.</summary>
    public void ThrowIfReadFailed() => _readError?.Throw();

    /// <summary>Rethrows the read failure, else the last seek failure, if any.</summary>
    public void ThrowIfFailed()
    {
        _readError?.Throw();
        _seekError?.Throw();
    }

    /// <summary>
    /// A read was interrupted (<see cref="ReadInterruptedException"/>) during the current FFmpeg call. Not a failure
    /// and not EOF: until <see cref="TakeInterrupt"/>, every callback fails fast with <c>AVERROR_EXIT</c> without touching
    /// the source, so the call unwinds at once (a demuxer may resync, i.e. seek and read again, after a failed read).
    /// </summary>
    public bool Interrupted => _interrupted;

    /// <summary>
    /// After an FFmpeg call returns: if a read was interrupted during it, clears the latch and the end-of-file/error
    /// state the failed read left on the AVIO context (FFmpeg sets both after the callback returns, and a set
    /// <c>eof_reached</c> would stop every later read), and returns true. Otherwise returns false.
    /// </summary>
    public bool TakeInterrupt()
    {
        if (!_interrupted) return false;
        _interrupted = false;
        if (_context != null)
        {
            _context->eof_reached = 0;
            if (_context->error == ffmpeg.AVERROR_EXIT) _context->error = 0;
        }

        return true;
    }

    /// <summary>Throws <see cref="ReadInterruptedException"/> if a read was interrupted (see <see cref="TakeInterrupt"/>).</summary>
    public void ThrowIfInterrupted()
    {
        if (TakeInterrupt()) throw new ReadInterruptedException();
    }

    private int ReadPacket(void* opaque, byte* buf, int bufSize)
    {
        if (_interrupted) return ffmpeg.AVERROR_EXIT;
        if (_readError != null) return ffmpeg.AVERROR(EIO);
        try
        {
            int n = _source.Read(new Span<byte>(buf, bufSize));
            return n > 0 ? n : ffmpeg.AVERROR_EOF;
        }
        catch (ReadInterruptedException)
        {
            _interrupted = true;
            return ffmpeg.AVERROR_EXIT;
        }
        catch (Exception ex)
        {
            _readError = ExceptionDispatchInfo.Capture(ex);
            return ffmpeg.AVERROR(EIO);
        }
    }

    private long SeekPacket(void* opaque, long offset, int whence)
    {
        if (_interrupted) return ffmpeg.AVERROR_EXIT;
        if (_readError != null) return ffmpeg.AVERROR(EIO);
        try
        {
            whence &= ~ffmpeg.AVSEEK_FORCE;
            if (whence == ffmpeg.AVSEEK_SIZE)
            {
                long length = _source.Length;
                return length >= 0 ? length : ffmpeg.AVERROR(ENOSYS);
            }

            if (!_source.CanSeek) return ffmpeg.AVERROR(ESPIPE);

            long target;
            switch (whence)
            {
                case SEEK_SET:
                    target = offset;
                    break;
                case SEEK_CUR:
                    target = _source.Position + offset;
                    break;
                case SEEK_END:
                    long length = _source.Length;
                    if (length < 0) return ffmpeg.AVERROR(ESPIPE);
                    target = length + offset;
                    break;
                default:
                    return ffmpeg.AVERROR(ENOSYS);
            }

            if (target < 0) return ffmpeg.AVERROR(ESPIPE);
            return _source.Seek(target);
        }
        catch (Exception ex)
        {
            _seekError = ExceptionDispatchInfo.Capture(ex);
            return ffmpeg.AVERROR(EIO);
        }
    }

    /// <summary>
    /// Frees the AVIO buffer and context. Call only after the format context using it is closed.
    /// Frees the context's current buffer, which FFmpeg may have reallocated since construction.
    /// </summary>
    public void Dispose()
    {
        if (_context == null) return;
        var ctx = _context;
        _context = null;
        ffmpeg.av_freep(&ctx->buffer);
        ffmpeg.avio_context_free(&ctx);
        GC.KeepAlive(_read);
        GC.KeepAlive(_seek);
    }
}
