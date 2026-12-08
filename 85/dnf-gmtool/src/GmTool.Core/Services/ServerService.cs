using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using GmTool.Core.Utils;
using Newtonsoft.Json.Linq;
using Renci.SshNet;

namespace GmTool.Core.Services
{
    public sealed class ServerService
    {
        private readonly ConfigService _config;
        private readonly object _sshLock = new object();
        private readonly List<string> _lines = new List<string>();
        private static readonly Regex AnsiRegex = new Regex(@"\x1B\[[0-9;?]*[A-Za-z]", RegexOptions.Compiled);

        private SshClient _client;
        private ShellStream _shell;
        private Thread _readerThread;
        private volatile bool _connected;
        private volatile bool _starting;

        public ServerService(ConfigService config)
        {
            _config = config;
        }

        public Dictionary<string, object> GetForm()
        {
            var ssh = _config.RawConfig["ssh"] as JObject ?? new JObject();
            return new Dictionary<string, object>
            {
                { "host", StringHelper.AsText(ssh["host"], _config.GetString("DB_IP", "")) },
                { "port", StringHelper.AsInt(ssh["port"], 22) },
                { "user", StringHelper.AsText(ssh["user"], "root") },
                { "password", StringHelper.AsText(ssh["password"], "") },
                { "key_path", StringHelper.AsText(ssh["key_path"], "") },
                { "start_cmd", StringHelper.AsText(ssh["start_cmd"], "/home/dxf/game && ./run") },
                { "stop_cmd", StringHelper.AsText(ssh["stop_cmd"], "/home/dxf/game && ./stop") },
                { "connected", _connected && _client != null && _client.IsConnected },
            };
        }

        public Dictionary<string, object> SaveForm(JObject payload)
        {
            if (payload == null) payload = new JObject();
            var ssh = _config.RawConfig["ssh"] as JObject ?? new JObject();
            foreach (string k in new[] { "host", "user", "password", "key_path", "start_cmd", "stop_cmd" })
            {
                if (payload[k] != null) ssh[k] = StringHelper.AsText(payload[k], "");
            }
            if (payload["port"] != null) ssh["port"] = StringHelper.AsInt(payload["port"], 22);
            _config.RawConfig["ssh"] = ssh;
            _config.SaveConfig();
            return GetForm();
        }

        private static ConnectionInfo BuildConnectionInfo(string host, int port, string user, string password, string keyPath)
        {
            if (StringHelper.IsNullOrWhiteSpace(host)) throw new ArgumentException("请填写服务器 IP");
            if (port <= 0) port = 22;
            string cleanUser = StringHelper.IsNullOrWhiteSpace(user) ? "root" : user.Trim();

            ConnectionInfo connInfo;
            if (!StringHelper.IsNullOrWhiteSpace(keyPath) && File.Exists(keyPath))
            {
                var pk = StringHelper.IsNullOrWhiteSpace(password)
                    ? new PrivateKeyFile(keyPath)
                    : new PrivateKeyFile(keyPath, password);
                connInfo = new ConnectionInfo(host.Trim(), port, cleanUser, new PrivateKeyAuthenticationMethod(cleanUser, pk));
            }
            else
            {
                connInfo = new ConnectionInfo(host.Trim(), port, cleanUser, new PasswordAuthenticationMethod(cleanUser, password ?? ""));
            }
            connInfo.Timeout = TimeSpan.FromSeconds(12);
            return connInfo;
        }

        public Dictionary<string, object> Connect(string host, int port, string user, string password = "", string keyPath = "")
        {
            if (StringHelper.IsNullOrWhiteSpace(host)) throw new ArgumentException("请填写服务器 IP");
            if (port <= 0) port = 22;
            string cleanUser = StringHelper.IsNullOrWhiteSpace(user) ? "root" : user.Trim();

            Disconnect();

            ConnectionInfo connInfo = BuildConnectionInfo(host, port, cleanUser, password, keyPath);

            var client = new SshClient(connInfo);
            client.KeepAliveInterval = TimeSpan.FromSeconds(25);
            client.Connect();

            var shell = client.CreateShellStream("xterm", 120, 40, 800, 600, 4096);

            var ssh = _config.RawConfig["ssh"] as JObject ?? new JObject();
            ssh["host"] = host.Trim();
            ssh["port"] = port;
            ssh["user"] = cleanUser;
            ssh["password"] = password ?? "";
            ssh["key_path"] = keyPath ?? "";
            _config.RawConfig["ssh"] = ssh;
            _config.SaveConfig();

            lock (_sshLock)
            {
                _client = client;
                _shell = shell;
                _connected = true;
                _starting = false;
            }

            AppendLine(string.Format("[SSH] 已连接 {0}@{1}:{2}", cleanUser, host.Trim(), port));
            _readerThread = new Thread(ReadLoop) { IsBackground = true, Name = "ssh-reader" };
            _readerThread.Start();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "connected", true },
                { "message", string.Format("已连接 {0}:{1}", host.Trim(), port) },
            };
        }

        public Dictionary<string, object> Disconnect()
        {
            lock (_sshLock)
            {
                _connected = false;
                _starting = false;
                try { if (_shell != null) _shell.Dispose(); } catch { }
                try { if (_client != null) { if (_client.IsConnected) _client.Disconnect(); _client.Dispose(); } } catch { }
                _shell = null;
                _client = null;
            }
            return new Dictionary<string, object> { { "ok", true }, { "connected", false } };
        }

        public Dictionary<string, object> Status()
        {
            bool conn;
            lock (_sshLock) conn = _connected && _client != null && _client.IsConnected;
            return new Dictionary<string, object>
            {
                { "connected", conn },
                { "starting", _starting },
            };
        }

        public Dictionary<string, object> RunCmd(string cmd, int timeout = 60)
        {
            if (StringHelper.IsNullOrWhiteSpace(cmd)) return Status();
            lock (_sshLock)
            {
                if (!_connected || _shell == null || _client == null || !_client.IsConnected)
                    throw new InvalidOperationException("SSH 未连接");
                AppendLine("$ " + cmd.Trim());
                _shell.WriteLine(cmd.Trim());
                _shell.Flush();
            }
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "running", _starting },
                { "connected", true },
            };
        }

        public Dictionary<string, object> RunScript(string kind = "start")
        {
            var form = GetForm();
            string k = (kind ?? "start").Trim().ToLowerInvariant();
            string cmd;
            if (k == "stop")
            {
                _starting = false;
                cmd = StringHelper.AsText(form["stop_cmd"], "./stop");
            }
            else if (k == "restart")
            {
                _starting = true;
                string stopCmd = StringHelper.AsText(form["stop_cmd"], "./stop");
                string startCmd = StringHelper.AsText(form["start_cmd"], "./run");
                cmd = stopCmd + " ; sleep 1 ; " + startCmd;
            }
            else
            {
                _starting = true;
                cmd = StringHelper.AsText(form["start_cmd"], "./run");
            }
            return RunCmd(cmd);
        }

        public Dictionary<string, object> PollLog(int since = 0)
        {
            var slice = new List<string>();
            int next;
            lock (_lines)
            {
                int start = Math.Max(0, Math.Min(since, _lines.Count));
                for (int i = start; i < _lines.Count; i++)
                    slice.Add(_lines[i]);
                next = _lines.Count;
            }
            bool conn;
            lock (_sshLock) conn = _connected && _client != null && _client.IsConnected;
            if (!conn) _starting = false;

            return new Dictionary<string, object>
            {
                { "lines", slice },
                { "next", next },
                { "connected", conn },
                { "starting", _starting },
            };
        }

        public Dictionary<string, object> UploadPvf(string localPath, string remotePath = "/home/neople/game/Script.pvf")
        {
            string src = (localPath ?? "").Trim();
            if (string.IsNullOrEmpty(src) || !File.Exists(src))
                throw new FileNotFoundException("请选择有效的本地 PVF 文件");

            string targetRemote = StringHelper.IsNullOrWhiteSpace(remotePath) ? "/home/neople/game/Script.pvf" : remotePath.Trim();

            ConnectionInfo connInfo = null;
            lock (_sshLock)
            {
                if (_connected && _client != null && _client.IsConnected)
                {
                    connInfo = _client.ConnectionInfo;
                }
            }
            if (connInfo == null)
            {
                var form = GetForm();
                string host = StringHelper.AsText(form["host"], "").Trim();
                if (string.IsNullOrEmpty(host))
                    throw new InvalidOperationException("请先在「服务器」页面填写 SSH 连接信息");
                connInfo = BuildConnectionInfo(
                    host,
                    StringHelper.AsInt(form["port"], 22),
                    StringHelper.AsText(form["user"], "root"),
                    StringHelper.AsText(form["password"], ""),
                    StringHelper.AsText(form["key_path"], ""));
            }

            long size = new FileInfo(src).Length;
            AppendLine(string.Format("[SFTP] 开始上传 PVF: {0} -> {1} ({2} bytes)", src, targetRemote, size));
            LogService.Append(string.Format("开始上传 PVF: {0} -> {1}", Path.GetFileName(src), targetRemote), "info", "server");

            using (var sftp = new SftpClient(connInfo))
            {
                sftp.OperationTimeout = TimeSpan.FromMinutes(10);
                sftp.Connect();
                using (var fs = File.OpenRead(src))
                {
                    sftp.UploadFile(fs, targetRemote, true, null);
                }
                sftp.Disconnect();
            }

            string msg = string.Format("上传 PVF 完成: {0} -> {1}", Path.GetFileName(src), targetRemote);
            AppendLine("[SFTP] " + msg);
            LogService.Append(msg, "success", "server");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "local_path", src },
                { "remote_path", targetRemote },
                { "bytes", size },
                { "message", msg },
            };
        }

        private void ReadLoop()
        {
            byte[] buf = new byte[4096];
            var pending = new StringBuilder();
            while (_connected)
            {
                ShellStream sh;
                lock (_sshLock) sh = _shell;
                if (sh == null || !_connected) break;
                try
                {
                    if (!sh.DataAvailable)
                    {
                        Thread.Sleep(60);
                        continue;
                    }
                    int n = sh.Read(buf, 0, buf.Length);
                    if (n <= 0)
                    {
                        Thread.Sleep(60);
                        continue;
                    }
                    string text = DecodeTerminalBytes(buf, n);
                    text = AnsiRegex.Replace(text, "").Replace("\r", "");
                    pending.Append(text);
                    string s = pending.ToString();
                    int lastNl = s.LastIndexOf('\n');
                    if (lastNl >= 0)
                    {
                        string complete = s.Substring(0, lastNl);
                        pending.Remove(0, lastNl + 1);
                        foreach (string line in complete.Split('\n'))
                            AppendLine(line);
                    }
                    else if (pending.Length > 200)
                    {
                        AppendLine(pending.ToString());
                        pending.Length = 0;
                    }
                }
                catch (Exception ex)
                {
                    if (_connected) AppendLine("[SSH 断开] " + ex.Message);
                    _connected = false;
                    _starting = false;
                    break;
                }
            }
        }

        private static string DecodeTerminalBytes(byte[] buf, int count)
        {
            string u = Encoding.UTF8.GetString(buf, 0, count);
            if (!u.Contains("\uFFFD")) return u;
            return DnfEncoding.GetEncodingByName("gbk").GetString(buf, 0, count);
        }

        private void AppendLine(string line)
        {
            lock (_lines)
            {
                _lines.Add(line ?? "");
                if (_lines.Count > 2000)
                    _lines.RemoveRange(0, _lines.Count - 1500);
            }
        }
    }
}
