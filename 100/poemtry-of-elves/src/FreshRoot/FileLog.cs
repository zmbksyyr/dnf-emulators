using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading;

namespace FreshRoot;

public sealed class FileLog
{
    private const long Limit = 10 * 1024 * 1024;
    private readonly string _path;
    private readonly object _gate = new();
    private readonly HashSet<string> _seen = new();
    private long _window = Environment.TickCount64;
    private int _duplicates;
    private DateTime _nextSweep;
    private Task _sweep = Task.CompletedTask;
    private readonly BlockingCollection<string> _console;
    private int _skippedConsole;
    public string Path => _path;

    public FileLog(string root) : this(root, false) { }

    internal FileLog(string root, bool backgroundConsole)
    {
        var dir = System.IO.Path.Combine(root, "log");
        Directory.CreateDirectory(dir);
        _path = System.IO.Path.Combine(dir, "server.log");
        if (backgroundConsole)
        {
            // Windows console selection and paused output pipes can block WriteLine.
            // Only the console mirror may drop lines. The log on disk stays complete.
            _console = new BlockingCollection<string>(512);
            var worker = new Thread(() =>
            {
                foreach (var line in _console.GetConsumingEnumerable())
                {
                    try { Console.WriteLine(line); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
                }
            }) { IsBackground = true, Name = "FreshRoot console mirror" };
            worker.Start();
        }
    }

    private static void Sweep(string dir)
    {
        try
        {
            foreach (var file in new DirectoryInfo(dir).EnumerateFiles("server-*.log*"))
            {
                if (!Regex.IsMatch(file.Name, @"^server-\d{8}-\d{6}-[a-f0-9]{32}\.log(\.gz)?$") ||
                    (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                try
                {
                    var stamp = file.LastWriteTimeUtc;
                    if (stamp < DateTime.UtcNow.AddDays(-7)) { file.Delete(); continue; }
                    if (file.Extension != ".log") continue;
                    string dest = file.FullName + ".gz";
                    string temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (var src = file.OpenRead())
                        using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
                            src.CopyTo(gzip);
                        File.SetLastWriteTimeUtc(temp, stamp);
                        File.Move(temp, dest);
                        file.Delete();
                    }
                    finally { File.Delete(temp); }
                }
                catch (Exception ex) { Console.Error.WriteLine("Log archive: " + ex.Message); }
            }
        }
        catch (Exception ex) { Console.Error.WriteLine("Log sweep: " + ex.Message); }
    }

    public void Write(string message) => Append(message, false);

    private void Append(string message, bool protocol)
    {
        lock (_gate)
        {
            var now = DateTime.Now;
            var tick = Environment.TickCount64;
            string prefix = $"{now:yyyy-MM-dd HH:mm:ss} ";
            string text = prefix + message;
            if (tick - _window >= 10000)
            {
                if (_skippedConsole > 0)
                {
                    text = prefix + $"DIAG console-backlog skipped={_skippedConsole}\n" + text;
                    _skippedConsole = 0;
                }
                if (_duplicates > 0) text = prefix + $"op duplicates suppressed={_duplicates}\n" + text;
                _duplicates = 0;
                _seen.Clear();
                _window = tick;
            }
            if (protocol && _seen.Count < 4096 && !_seen.Add(message)) { _duplicates++; return; }
            try
            {
                var active = new FileInfo(_path);
                if (active.Exists && active.Length > 0 &&
                    (active.Length + Encoding.UTF8.GetByteCount(text) + 1 > Limit || active.LastWriteTime.Date < now.Date))
                {
                    try
                    {
                        File.Move(_path, System.IO.Path.Combine(active.DirectoryName,
                            $"server-{active.LastWriteTime:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log"));
                        _nextSweep = DateTime.MinValue;
                    }
                    catch (IOException) { /* A reader may temporarily prevent renaming. */ }
                }
                File.AppendAllText(_path, text + "\n");
                if (now >= _nextSweep && _sweep.IsCompleted)
                {
                    _nextSweep = now.AddHours(1);
                    _sweep = Task.Run(() => Sweep(active.DirectoryName));
                }
            }
            catch (Exception ex)
            {
                if (_console == null) Console.Error.WriteLine("Log write: " + ex.Message);
                else _console.TryAdd("Log write: " + ex.Message);
            }
            if (_console == null) Console.WriteLine(text);
            else if (!_console.TryAdd(text)) _skippedConsole++;
        }
    }

    public void LogOp(string direction, string where, ushort opcode, int bodyLen, string detail = "")
    {
        Append($"op {direction} {where} opcode={opcode} body={bodyLen} {detail}".TrimEnd(), true);
    }
}
