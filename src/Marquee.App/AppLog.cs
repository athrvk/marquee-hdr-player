namespace Marquee.App;

/// <summary>Plain-text log in the app's log folder (<c>AppPaths.Logs</c>), written only when started with --log.</summary>
static class AppLog
{
    static readonly object Gate = new();
    static string _filePath = "";

    public static string FilePath => _filePath;

    /// <summary>Once, from Main, before any other thread logs. The first line names the folder (a WinExe has no console).</summary>
    public static void Init(string folder, bool enabled)
    {
        if (!enabled) return;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // logging must never take the player down
        }
        _filePath = Path.Combine(folder, $"marquee_{DateTime.Now:yyyyMMdd_HHmmss}.log");
        Info($"log folder: {folder}");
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
