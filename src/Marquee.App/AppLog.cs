namespace Marquee.App;

/// <summary>Plain-text log in %LOCALAPPDATA%\Marquee\logs, written only when started with --log.</summary>
static class AppLog
{
    static readonly object Gate = new();
    static string _filePath = "";

    public static string FilePath => _filePath;

    public static void Init(bool enabled)
    {
        if (!enabled) return;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Marquee", "logs");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, $"marquee_{DateTime.Now:yyyyMMdd_HHmmss}.log");
        Info($"log started, pid={Environment.ProcessId}");
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERROR", msg);

    static void Write(string level, string msg)
    {
        if (_filePath.Length == 0) return;
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {msg}";
        try
        {
            lock (Gate) File.AppendAllText(_filePath, line + Environment.NewLine);
        }
        catch (IOException) { /* logging must never take the player down */ }
    }
}
