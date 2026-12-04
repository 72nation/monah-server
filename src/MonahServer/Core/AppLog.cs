namespace MonahServer.Core;

public enum LogLevel { Debug, Info, Warning, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Source, string Message);

/// <summary>
/// One log bus for the app, the gateway and llama-server output.
/// Keeps a ring buffer for the UI and appends to logs\monah-YYYYMMDD.log.
/// </summary>
public static class AppLog
{
    const int RingMax = 5000;
    static readonly object Lock = new();
    static readonly LinkedList<LogEntry> Ring = new();
    static StreamWriter? _file;
    static string _fileDay = "";

    public static event Action<LogEntry>? Written;

    public static void Debug(string src, string msg) => Write(LogLevel.Debug, src, msg);
    public static void Info(string src, string msg) => Write(LogLevel.Info, src, msg);
    public static void Warn(string src, string msg) => Write(LogLevel.Warning, src, msg);
    public static void Error(string src, string msg) => Write(LogLevel.Error, src, msg);

    /// <summary>Classifies a raw llama-server line ("0.00.1 W srv ...", "error: ...").</summary>
    public static void Server(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return; // llama-server pads its output with blank lines
        var lvl = LogLevel.Info;
        var t = line.TrimStart();
        if (t.StartsWith('[')) { int e = t.IndexOf(']'); if (e > 0 && e + 1 < t.Length) t = t[(e + 1)..].TrimStart(); }
        var parts = t.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[1].Length == 1)
            lvl = parts[1] switch { "W" => LogLevel.Warning, "E" => LogLevel.Error, "D" => LogLevel.Debug, _ => LogLevel.Info };
        if (t.StartsWith("error", StringComparison.OrdinalIgnoreCase)) lvl = LogLevel.Error;
        Write(lvl, "llama", line);
    }

    public static void Write(LogLevel level, string src, string msg)
    {
        var e = new LogEntry(DateTime.Now, level, src, msg);
        lock (Lock)
        {
            Ring.AddLast(e);
            while (Ring.Count > RingMax) Ring.RemoveFirst();
            try
            {
                var day = e.Time.ToString("yyyyMMdd");
                if (_file == null || day != _fileDay)
                {
                    _file?.Dispose();
                    Directory.CreateDirectory(Paths.LogDir);
                    _file = new StreamWriter(new FileStream(Path.Combine(Paths.LogDir, $"monah-{day}.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                    _fileDay = day;
                }
                _file.WriteLine($"{e.Time:HH:mm:ss.fff} {LevelTag(level)} [{src}] {msg}");
            }
            catch { }
        }
        try { Written?.Invoke(e); } catch { }
    }

    public static string LevelTag(LogLevel l) => l switch { LogLevel.Debug => "DBG", LogLevel.Warning => "WRN", LogLevel.Error => "ERR", _ => "INF" };

    public static List<LogEntry> Snapshot()
    {
        lock (Lock) return Ring.ToList();
    }

    public static void Clear()
    {
        lock (Lock) Ring.Clear();
    }

    public static void PruneFiles(int keepDays)
    {
        try
        {
            foreach (var f in Directory.GetFiles(Paths.LogDir, "*.log"))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-keepDays)) File.Delete(f);
        }
        catch { }
    }
}
