using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace GmTool.Core.Services
{
    /// <summary>
    /// 白屏诊断日志（EXE 同级 log\白屏诊断.log）。
    /// 写入先进内存队列，后台定时器攒批落盘：界面线程（控制台消息、Miniblink 回调）不再等磁盘。
    /// 进程退出时自动 Flush。
    /// </summary>
    public class DiagService
    {
        private const int FlushDelayMs = 300;

        private readonly object _lock = new object();
        private readonly object _fileLock = new object();
        private readonly List<string> _pending = new List<string>();
        private readonly ConfigService _config;
        private readonly string _logPath;
        private readonly Timer _timer;
        private bool _started;
        private bool _flushQueued;

        public DiagService(ConfigService config)
        {
            _config = config;
            Directory.CreateDirectory(_config.LogDir);
            _logPath = Path.Combine(_config.LogDir, "白屏诊断.log");
            _timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Flush();
            StartSession();
        }

        /// <summary>每次启动重写文件头（只写一次）。</summary>
        public void StartSession()
        {
            lock (_lock)
            {
                if (_started) return;
                _started = true;
            }
            var lines = new[]
            {
                "==== GMTOOL .NET 3.5 + Miniblink 诊断日志 ====",
                "时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                "系统: " + Environment.OSVersion.VersionString,
                "CLR: " + Environment.Version,
                "BaseRoot: " + _config.BaseRoot,
                "BaseDir: " + AppDomain.CurrentDomain.BaseDirectory,
                "node.dll 存在: " + File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "node.dll")),
                ""
            };
            lock (_fileLock)
            {
                try { File.WriteAllLines(_logPath, lines, Encoding.UTF8); }
                catch { }
            }
        }

        /// <summary>写一节：---- 标题 ---- + 若干行。</summary>
        public void Note(string section, IEnumerable<string> lines)
        {
            var outLines = new List<string> { "---- " + section + " ----" };
            if (lines != null) outLines.AddRange(lines);
            outLines.Add("");
            Enqueue(outLines);
        }

        /// <summary>前端面包屑 / 控制台消息，一行。</summary>
        public Dictionary<string, object> AppendFrontend(string text)
        {
            if (!string.IsNullOrEmpty(text)) Enqueue(new[] { text });
            return new Dictionary<string, object> { { "ok", true } };
        }

        public Dictionary<string, object> ReportClient(string payload)
        {
            Note("前端环境", new[] { payload ?? "" });
            return new Dictionary<string, object> { { "ok", true } };
        }

        /// <summary>马上把队列里的行写进文件。</summary>
        public void Flush()
        {
            string[] batch;
            lock (_lock)
            {
                _flushQueued = false;
                if (_pending.Count == 0) return;
                batch = _pending.ToArray();
                _pending.Clear();
            }
            lock (_fileLock)
            {
                try
                {
                    using (var sw = new StreamWriter(_logPath, true, Encoding.UTF8))
                    {
                        foreach (string line in batch) sw.WriteLine(line);
                    }
                }
                catch { }
            }
        }

        private void Enqueue(IEnumerable<string> lines)
        {
            lock (_lock)
            {
                _pending.AddRange(lines);
                if (_pending.Count > 5000) _pending.RemoveRange(0, _pending.Count - 5000);
                if (_flushQueued) return;
                _flushQueued = true;
            }
            try { _timer.Change(FlushDelayMs, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }
    }
}
