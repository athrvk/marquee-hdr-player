using System.Globalization;
using System.Text;

namespace Marquee.Core.Logging;

/// <summary>
/// One session's log file. Opened once (others may read it, none may delete it), every line masked and flushed as
/// written, capped in size, and never throwing: logging must not take the player down.
/// </summary>
public sealed class SessionLog : IDisposable
{
    public const long CapBytes = 10 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly string? _userProfile;
    private readonly long _capBytes;
    private FileStream? _stream;
    private long _written;
    private bool _capped;

    public SessionLog(string folder, string fileName, bool detailed, TimeProvider clock, string? userProfile)
        : this(folder, fileName, detailed, clock, userProfile, CapBytes)
    {
    }

    internal SessionLog(string folder, string fileName, bool detailed, TimeProvider clock, string? userProfile, long capBytes)
    {
        FilePath = Path.Combine(folder, fileName);
        Detailed = detailed;
        _clock = clock;
        _userProfile = userProfile;
        _capBytes = capBytes;
        try
        {
            Directory.CreateDirectory(folder);
            _stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read);
            _written = _stream.Length;
        }
        catch (Exception)
        {
            _stream = null; // no file: every write becomes a no-op
        }
    }

    public string FilePath { get; }

    public bool Detailed { get; }

    public void Info(string msg) => Write("INFO", msg);

    public void Warn(string msg) => Write("WARN", msg);

    public void Error(string msg) => Write("ERROR", msg);

    /// <summary>Written only when the session is detailed.</summary>
    public void Detail(string msg)
    {
        if (Detailed) Write("DETAIL", msg);
    }

    private void Write(string level, string msg)
    {
        try
        {
            var text = LogMasker.Mask(msg, _userProfile);
            lock (_gate)
            {
                if (_stream is null || _capped) return;
                var time = _clock.GetLocalNow().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
                var bytes = Utf8.GetBytes($"{time} {level} {text}{Environment.NewLine}");
                if (_written + bytes.Length > _capBytes)
                {
                    _capped = true;
                    bytes = Utf8.GetBytes($"{time} INFO log capped at 10 MB{Environment.NewLine}");
                }

                _stream.Write(bytes);
                _stream.Flush();
                _written += bytes.Length;
            }
        }
        catch (Exception)
        {
            // logging must never take the player down
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _stream?.Dispose(); } catch (Exception) { }
            _stream = null;
        }
    }
}
