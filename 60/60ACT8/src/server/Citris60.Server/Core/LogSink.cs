using System.Text;

namespace Citris60.Server;

public enum LogLevel : byte
{
    Info = 0,
    Warn = 1,
    Error = 2,
}

public sealed class LogSink
{
    public sealed record Line(DateTime Stamp, LogLevel Level, string Module, string Text);

    public static LogSink Instance { get; } = new();

    private readonly object _lock = new();
    private readonly LinkedList<Line> _lines = new();
    private long _total;
    private string? _logFilePath;
    private const int MaxBufferedLines = 2000;
    private const long MaxLogBytes = 50L * 1024 * 1024;
    private const int KeepRotatedLogs = 7;
    private long _logBytes;

    public long TotalWritten => Interlocked.Read(ref _total);

    public void ConfigureFile(string logFilePath)
    {
        lock (_lock)
        {
            _logFilePath = logFilePath;
            try
            {
                string? dir = Path.GetDirectoryName(logFilePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                _logBytes = File.Exists(logFilePath) ? new FileInfo(logFilePath).Length : 0;
            }
            catch
            {
                _logBytes = 0;
                // 忽略目录创建异常
            }
        }
    }

    private void RotateFileIfNeeded(int incomingBytes)
    {
        if (string.IsNullOrEmpty(_logFilePath) || _logBytes + incomingBytes <= MaxLogBytes)
            return;
        try
        {
            string? dir = Path.GetDirectoryName(_logFilePath);
            if (string.IsNullOrEmpty(dir))
                return;
            string stem = Path.GetFileNameWithoutExtension(_logFilePath);
            string ext = Path.GetExtension(_logFilePath);
            string rotated = Path.Combine(dir, $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
            if (File.Exists(_logFilePath))
                File.Move(_logFilePath, rotated, overwrite: true);
            _logBytes = 0;

            var old = new DirectoryInfo(dir)
                .GetFiles($"{stem}_*{ext}")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(KeepRotatedLogs)
                .ToList();
            foreach (var f in old)
            {
                try { f.Delete(); }
                catch { /* 清理旧日志失败不影响写日志 */ }
            }
        }
        catch
        {
            // 轮转失败时继续追加到原文件，不中断主业务
            try { _logBytes = File.Exists(_logFilePath) ? new FileInfo(_logFilePath).Length : 0; } catch { }
        }
    }

    public void Write(LogLevel level, string module, string message)
    {
        var now = DateTime.Now;
        var entry = new Line(now, level, module, message);
        string formatted = $"[{now:yyyy-MM-dd HH:mm:ss.fff}] [{level.ToString().ToUpperInvariant()}] [{module}] {message}";

        lock (_lock)
        {
            _lines.AddLast(entry);
            while (_lines.Count > MaxBufferedLines)
                _lines.RemoveFirst();
            Interlocked.Increment(ref _total);

            if (!string.IsNullOrEmpty(_logFilePath))
            {
                try
                {
                    int incoming = Encoding.UTF8.GetByteCount(formatted) + Environment.NewLine.Length;
                    RotateFileIfNeeded(incoming);
                    string line = formatted + Environment.NewLine;
                    File.AppendAllText(_logFilePath, line, Encoding.UTF8);
                    _logBytes += incoming;
                }
                catch
                {
                    // 日志写盘失败不中断主业务
                }
            }
        }

        try
        {
            if (level == LogLevel.Error)
                Console.Error.WriteLine(formatted);
            else
                Console.WriteLine(formatted);
        }
        catch
        {
            // 无控制台句柄时忽略
        }
    }

    public List<Line> Snapshot(int maxLines = 500)
    {
        lock (_lock)
        {
            int take = Math.Min(maxLines, _lines.Count);
            var list = new List<Line>(take);
            var node = _lines.Last;
            for (int i = 0; i < take && node != null; i++, node = node.Previous)
                list.Add(node.Value);
            list.Reverse();
            return list;
        }
    }
}

public static class DnfLog
{
    public static void Info(string module, string message) => LogSink.Instance.Write(LogLevel.Info, module, message);
    public static void Warn(string module, string message) => LogSink.Instance.Write(LogLevel.Warn, module, message);
    public static void Err(string module, string message) => LogSink.Instance.Write(LogLevel.Error, module, message);
}
