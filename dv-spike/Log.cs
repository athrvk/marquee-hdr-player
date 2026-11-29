namespace DvSpike;

/// Plain-text log in dv-spike\logs\ so it can be read without the app.
static class Log
{
    static readonly object Gate = new();
    public static string FilePath { get; private set; } = "";

    public static void Init()
    {
        var dir = Path.Combine(FindProjectDir() ?? AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(dir);
        FilePath = Path.Combine(dir, $"spike_{DateTime.Now:yyyyMMdd_HHmmss}.log");
        Info($"log started, pid={Environment.ProcessId}");
    }

    static string? FindProjectDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "DvSpike.csproj"))) return d.FullName;
        return null;
    }

    public static void Section(string name) => Write("----", name);
    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERROR", msg);

    static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {msg}";
        System.Diagnostics.Debug.WriteLine(line);
        if (FilePath.Length == 0) return;
        lock (Gate) File.AppendAllText(FilePath, line + Environment.NewLine);
    }
}
