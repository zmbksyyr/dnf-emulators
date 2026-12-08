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
    /// <summary>
    /// 服务器页（类似 FinalShell）：多台服务器配置、SSH 终端、SFTP 文件管理、tar 压缩传输。
    /// SSH / SFTP 用 SSH.NET（vendor/net35/Renci.SshNet.dll）。文件管理与传输在 ServerService.Files.cs。
    /// 配置：config.json 的 ssh_servers（数组）+ ssh_active（当前选中 id）；老版本的单个 "ssh" 对象首次读取时自动迁移。
    /// </summary>
    public sealed partial class ServerService
    {
        private readonly ConfigService _config;
        private readonly object _sshLock = new object();
        private readonly object _cfgLock = new object();
        private readonly List<string> _lines = new List<string>();
        private int _lineBase; // _lines[0] 的全局序号（丢掉旧行后前端的 since 还能对上）
        private string _partial = ""; // 还没换行的当前行（提示符等）

        private static readonly Regex AnsiRegex = new Regex(
            @"\x1B\[[0-9;?<>=]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(\x07|\x1B\\)|\x1B[()][A-Za-z0-9]|\x1B[=>78DEHMc]|[\x00-\x07\x0B\x0E-\x1A\x1C-\x1F]",
            RegexOptions.Compiled);

        private SshClient _client;
        private ShellStream _shell;
        private Thread _readerThread;
        private volatile bool _connected;
        private volatile bool _starting;
        private string _connectedId = "";
        private string _connectedLabel = "";

        public ServerService(ConfigService config)
        {
            _config = config;
        }

        // ==================== 服务器配置（多台） ====================

        private static readonly string[] TextFields = { "name", "host", "user", "password", "key_path", "start_cmd", "stop_cmd", "home_dir", "snippets" };

        private JArray Profiles()
        {
            var arr = _config.RawConfig["ssh_servers"] as JArray;
            if (arr != null && arr.Count > 0) return arr;
            arr = new JArray();
            var old = _config.RawConfig["ssh"] as JObject;
            var p = NewProfile();
            if (old != null)
            {
                foreach (string k in TextFields) if (old[k] != null) p[k] = StringHelper.AsText(old[k], "");
                if (old["port"] != null) p["port"] = StringHelper.AsInt(old["port"], 22);
            }
            if (StringHelper.IsNullOrWhiteSpace(StringHelper.AsText(p["host"], "")))
                p["host"] = _config.GetString("DB_IP", "");
            if (StringHelper.IsNullOrWhiteSpace(StringHelper.AsText(p["name"], "")))
                p["name"] = StringHelper.AsText(p["host"], "") == "" ? "服务器 1" : StringHelper.AsText(p["host"], "");
            arr.Add(p);
            _config.RawConfig["ssh_servers"] = arr;
            _config.RawConfig["ssh_active"] = p["id"];
            return arr;
        }

        private static JObject NewProfile()
        {
            return new JObject
            {
                { "id", Guid.NewGuid().ToString("N").Substring(0, 8) },
                { "name", "" },
                { "host", "" },
                { "port", 22 },
                { "user", "root" },
                { "password", "" },
                { "key_path", "" },
                { "start_cmd", "cd /root && ./run" },
                { "stop_cmd", "cd /root && ./stop" },
                { "home_dir", "" },
                { "snippets", "df -h\nfree -m\nps -ef | grep df_\ntail -n 50 /home/neople/game/log/*.log" },
            };
        }

        private JObject FindProfile(string id)
        {
            foreach (JObject p in Profiles())
                if (StringHelper.AsText(p["id"], "") == id) return p;
            return null;
        }

        private JObject ActiveProfile()
        {
            var arr = Profiles();
            var p = FindProfile(StringHelper.AsText(_config.RawConfig["ssh_active"], ""));
            if (p == null)
            {
                p = (JObject)arr[0];
                _config.RawConfig["ssh_active"] = p["id"];
            }
            return p;
        }

        private bool IsConnected()
        {
            lock (_sshLock) return _connected && _client != null && _client.IsConnected;
        }

        public Dictionary<string, object> GetForm()
        {
            lock (_cfgLock)
            {
                var p = ActiveProfile();
                var servers = new List<object>();
                foreach (JObject s in Profiles())
                {
                    servers.Add(new Dictionary<string, object>
                    {
                        { "id", StringHelper.AsText(s["id"], "") },
                        { "name", StringHelper.AsText(s["name"], "") },
                        { "host", StringHelper.AsText(s["host"], "") },
                        { "port", StringHelper.AsInt(s["port"], 22) },
                        { "user", StringHelper.AsText(s["user"], "root") },
                    });
                }
                bool conn = IsConnected();
                var form = new Dictionary<string, object>
                {
                    { "id", StringHelper.AsText(p["id"], "") },
                    { "port", StringHelper.AsInt(p["port"], 22) },
                    { "connected", conn && _connectedId == StringHelper.AsText(p["id"], "") },
                    { "connected_id", conn ? _connectedId : "" },
                    { "connected_label", conn ? _connectedLabel : "" },
                    { "servers", servers },
                    { "active_id", StringHelper.AsText(p["id"], "") },
                };
                foreach (string k in TextFields) form[k] = StringHelper.AsText(p[k], "");
                if (StringHelper.IsNullOrWhiteSpace((string)form["user"])) form["user"] = "root";
                return form;
            }
        }

        public Dictionary<string, object> SaveForm(JObject payload)
        {
            if (payload == null) payload = new JObject();
            lock (_cfgLock)
            {
                string id = StringHelper.AsText(payload["id"], "");
                var p = (id != "" ? FindProfile(id) : null) ?? ActiveProfile();
                ApplyPayload(p, payload);
                _config.SaveConfig();
            }
            return GetForm();
        }

        private static void ApplyPayload(JObject p, JObject payload)
        {
            foreach (string k in TextFields)
                if (payload[k] != null) p[k] = StringHelper.AsText(payload[k], "");
            if (payload["port"] != null) p["port"] = StringHelper.AsInt(payload["port"], 22);
            if (StringHelper.IsNullOrWhiteSpace(StringHelper.AsText(p["name"], "")))
                p["name"] = StringHelper.AsText(p["host"], "");
        }

        /// <summary>新建一台服务器（可带初始字段，如复制当前那台），并设为当前。</summary>
        public Dictionary<string, object> AddProfile(JObject payload)
        {
            lock (_cfgLock)
            {
                var arr = Profiles();
                var p = NewProfile();
                if (payload != null)
                {
                    payload.Remove("id");
                    ApplyPayload(p, payload);
                }
                if (StringHelper.IsNullOrWhiteSpace(StringHelper.AsText(p["name"], "")))
                    p["name"] = "服务器 " + (arr.Count + 1);
                arr.Add(p);
                _config.RawConfig["ssh_active"] = p["id"];
                _config.SaveConfig();
            }
            return GetForm();
        }

        public Dictionary<string, object> DeleteProfile(string id)
        {
            lock (_cfgLock)
            {
                var arr = Profiles();
                if (arr.Count <= 1) throw new InvalidOperationException("至少保留一台服务器配置");
                var p = FindProfile(id);
                if (p == null) throw new InvalidOperationException("没有这台服务器");
                if (IsConnected() && _connectedId == id) throw new InvalidOperationException("这台服务器正在连接中，请先断开");
                arr.Remove(p);
                if (StringHelper.AsText(_config.RawConfig["ssh_active"], "") == id)
                    _config.RawConfig["ssh_active"] = arr[0]["id"];
                _config.SaveConfig();
            }
            return GetForm();
        }

        public Dictionary<string, object> SelectProfile(string id)
        {
            lock (_cfgLock)
            {
                if (FindProfile(id) == null) throw new InvalidOperationException("没有这台服务器");
                _config.RawConfig["ssh_active"] = id;
                _config.SaveConfig();
            }
            return GetForm();
        }

        // ==================== 连接 ====================

        private static ConnectionInfo BuildConnectionInfo(string host, int port, string user, string password, string keyPath)
        {
            if (StringHelper.IsNullOrWhiteSpace(host)) throw new ArgumentException("请填写服务器 IP");
            if (port <= 0) port = 22;
            string cleanUser = StringHelper.IsNullOrWhiteSpace(user) ? "root" : user.Trim();

            ConnectionInfo connInfo;
            if (!StringHelper.IsNullOrWhiteSpace(keyPath))
            {
                if (!File.Exists(keyPath)) throw new FileNotFoundException("私钥文件不存在: " + keyPath);
                var pk = StringHelper.IsNullOrWhiteSpace(password)
                    ? new PrivateKeyFile(keyPath)
                    : new PrivateKeyFile(keyPath, password);
                connInfo = new ConnectionInfo(host.Trim(), port, cleanUser, new PrivateKeyAuthenticationMethod(cleanUser, pk));
            }
            else
            {
                // 有些服务器只开了 keyboard-interactive（FinalShell 也会自动用密码回答）
                var kbd = new KeyboardInteractiveAuthenticationMethod(cleanUser);
                string pwd = password ?? "";
                kbd.AuthenticationPrompt += (s, e) =>
                {
                    foreach (var prompt in e.Prompts) prompt.Response = pwd;
                };
                connInfo = new ConnectionInfo(host.Trim(), port, cleanUser,
                    new PasswordAuthenticationMethod(cleanUser, pwd), kbd);
            }
            connInfo.Timeout = TimeSpan.FromSeconds(12);
            connInfo.Encoding = Encoding.UTF8;
            return connInfo;
        }

        /// <summary>兼容老接口：用传入的地址连接，并写回当前选中的服务器配置。</summary>
        public Dictionary<string, object> Connect(string host, int port, string user, string password = "", string keyPath = "")
        {
            if (StringHelper.IsNullOrWhiteSpace(host)) throw new ArgumentException("请填写服务器 IP");
            if (port <= 0) port = 22;
            string cleanUser = StringHelper.IsNullOrWhiteSpace(user) ? "root" : user.Trim();

            Disconnect();

            ConnectionInfo connInfo = BuildConnectionInfo(host, port, cleanUser, password, keyPath);

            var client = new SshClient(connInfo);
            client.KeepAliveInterval = TimeSpan.FromSeconds(25);
            try
            {
                client.Connect();
            }
            catch (Renci.SshNet.Common.SshAuthenticationException)
            {
                client.Dispose();
                throw new InvalidOperationException("登录失败：用户名或密码 / 私钥不对");
            }
            catch (System.Net.Sockets.SocketException ex)
            {
                client.Dispose();
                throw new InvalidOperationException("连不上 " + host.Trim() + ":" + port + "（" + ex.Message + "）");
            }

            var shell = client.CreateShellStream("xterm", 160, 48, 1280, 768, 64 * 1024);

            string id;
            lock (_cfgLock)
            {
                var p = ActiveProfile();
                p["host"] = host.Trim();
                p["port"] = port;
                p["user"] = cleanUser;
                p["password"] = password ?? "";
                p["key_path"] = keyPath ?? "";
                if (StringHelper.IsNullOrWhiteSpace(StringHelper.AsText(p["name"], ""))) p["name"] = host.Trim();
                id = StringHelper.AsText(p["id"], "");
                _config.SaveConfig();
            }

            string label = string.Format("{0}@{1}:{2}", cleanUser, host.Trim(), port);
            lock (_sshLock)
            {
                _client = client;
                _shell = shell;
                _connected = true;
                _starting = false;
                _connectedId = id;
                _connectedLabel = label;
            }

            AppendLine("[SSH] 已连接 " + label);
            LogService.Append("服务器已连接 " + label, "success", "server");
            _readerThread = new Thread(ReadLoop) { IsBackground = true, Name = "ssh-reader" };
            _readerThread.Start();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "connected", true },
                { "message", "已连接 " + label },
            };
        }

        public Dictionary<string, object> Disconnect()
        {
            CloseSftp();
            lock (_sshLock)
            {
                bool was = _connected;
                _connected = false;
                _starting = false;
                try { if (_shell != null) _shell.Dispose(); } catch { }
                try { if (_client != null) { if (_client.IsConnected) _client.Disconnect(); _client.Dispose(); } } catch { }
                _shell = null;
                _client = null;
                _connectedId = "";
                _connectedLabel = "";
                if (was) AppendLine("[SSH] 已断开");
            }
            return new Dictionary<string, object> { { "ok", true }, { "connected", false } };
        }

        public Dictionary<string, object> Status()
        {
            return new Dictionary<string, object>
            {
                { "connected", IsConnected() },
                { "starting", _starting },
            };
        }

        /// <summary>当前连接的 ConnectionInfo；没连就按当前选中的配置现建一个（上传 PVF 这类一次性操作用）。</summary>
        private ConnectionInfo CurrentConnectionInfo(bool allowFromForm)
        {
            lock (_sshLock)
            {
                if (_connected && _client != null && _client.IsConnected) return _client.ConnectionInfo;
            }
            if (!allowFromForm) throw new InvalidOperationException("SSH 未连接");
            var form = GetForm();
            string host = StringHelper.AsText(form["host"], "").Trim();
            if (string.IsNullOrEmpty(host))
                throw new InvalidOperationException("请先在「服务器」页面填写 SSH 连接信息");
            return BuildConnectionInfo(
                host,
                StringHelper.AsInt(form["port"], 22),
                StringHelper.AsText(form["user"], "root"),
                StringHelper.AsText(form["password"], ""),
                StringHelper.AsText(form["key_path"], ""));
        }

        // ==================== 终端 ====================

        public Dictionary<string, object> RunCmd(string cmd, int timeout = 60)
        {
            if (StringHelper.IsNullOrWhiteSpace(cmd)) return Status();
            lock (_sshLock)
            {
                if (!_connected || _shell == null || _client == null || !_client.IsConnected)
                    throw new InvalidOperationException("SSH 未连接");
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

        /// <summary>给终端发控制键：c = Ctrl+C（中断）、d = Ctrl+D、z = Ctrl+Z、q = 字母 q（退出 less / top）、enter = 回车。</summary>
        public Dictionary<string, object> SendKey(string key)
        {
            string k = (key ?? "").Trim().ToLowerInvariant();
            string data;
            switch (k)
            {
                case "c": data = "\x03"; break;
                case "d": data = "\x04"; break;
                case "z": data = "\x1A"; break;
                case "q": data = "q"; break;
                case "enter": data = "\r"; break;
                default: throw new ArgumentException("不支持的按键: " + key);
            }
            lock (_sshLock)
            {
                if (!_connected || _shell == null) throw new InvalidOperationException("SSH 未连接");
                _shell.Write(data);
                _shell.Flush();
            }
            if (k == "c") _starting = false;
            return Status();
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
                cmd = "(" + stopCmd + ") ; sleep 1 ; " + startCmd;
            }
            else
            {
                _starting = true;
                cmd = StringHelper.AsText(form["start_cmd"], "./run");
            }
            return RunCmd(cmd);
        }

        /// <summary>前端轮询：since = 上次拿到的 next。partial = 还没换行的当前行（如命令提示符）。</summary>
        public Dictionary<string, object> PollLog(int since = 0)
        {
            var slice = new List<string>();
            int next;
            string partial;
            bool reset = false;
            lock (_lines)
            {
                int total = _lineBase + _lines.Count;
                if (since > total) { since = 0; reset = true; }          // 后端重启过 / 前端序号乱了
                int start = Math.Max(0, since - _lineBase);
                if (since < _lineBase) reset = since > 0;                   // 中间有丢弃，前端应清空后重画
                for (int i = start; i < _lines.Count; i++) slice.Add(_lines[i]);
                next = total;
                partial = _partial;
            }
            bool conn = IsConnected();
            if (!conn) _starting = false;

            return new Dictionary<string, object>
            {
                { "lines", slice },
                { "next", next },
                { "partial", partial },
                { "reset", reset },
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
            ConnectionInfo connInfo = CurrentConnectionInfo(true);

            long size = new FileInfo(src).Length;
            AppendLine(string.Format("[SFTP] 开始上传 PVF: {0} -> {1} ({2})", src, targetRemote, StringHelper.FormatSize(size)));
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
            byte[] buf = new byte[16 * 1024];
            char[] chars = new char[buf.Length + 8];
            var decoder = Encoding.UTF8.GetDecoder(); // 有状态：中文被拆在两次读里也不会乱码
            var pending = new StringBuilder();
            int idleTicks = 0;
            while (_connected)
            {
                ShellStream sh;
                lock (_sshLock) sh = _shell;
                if (sh == null || !_connected) break;
                try
                {
                    if (!sh.DataAvailable)
                    {
                        Thread.Sleep(40);
                        // 一会儿没新数据：把没换行的尾巴（命令提示符、进度）作为 partial 给前端看
                        if (++idleTicks == 2) SetPartial(CleanPartial(pending.ToString()));
                        continue;
                    }
                    idleTicks = 0;
                    int n = sh.Read(buf, 0, buf.Length);
                    if (n <= 0) { Thread.Sleep(40); continue; }
                    int cn = decoder.GetChars(buf, 0, n, chars, 0);
                    pending.Append(chars, 0, cn);
                    string s = pending.ToString();
                    int lastNl = s.LastIndexOf('\n');
                    if (lastNl >= 0)
                    {
                        string complete = s.Substring(0, lastNl);
                        pending.Remove(0, lastNl + 1);
                        var lines = new List<string>();
                        foreach (string raw in complete.Split('\n')) lines.Add(CleanLine(raw));
                        AppendLines(lines, CleanPartial(pending.ToString()));
                    }
                    else if (pending.Length > 4000)
                    {
                        AppendLines(new List<string> { CleanLine(pending.ToString()) }, "");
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

        /// <summary>去掉颜色等控制码；\r 回到行首（进度条）只保留最后一段；退格删前一个字。</summary>
        private static string CleanLine(string raw)
        {
            string t = raw.TrimEnd('\r');
            int cr = t.LastIndexOf('\r');
            if (cr >= 0) t = t.Substring(cr + 1);
            if (t.IndexOf('\b') >= 0)
            {
                var sb = new StringBuilder();
                foreach (char c in t)
                {
                    if (c == '\b') { if (sb.Length > 0) sb.Length--; }
                    else sb.Append(c);
                }
                t = sb.ToString();
            }
            return AnsiRegex.Replace(t, "");
        }

        private static string CleanPartial(string raw)
        {
            return raw.Length == 0 ? "" : CleanLine(raw);
        }

        private void SetPartial(string partial)
        {
            lock (_lines) _partial = partial ?? "";
        }

        private void AppendLines(List<string> lines, string partial)
        {
            lock (_lines)
            {
                _lines.AddRange(lines);
                _partial = partial ?? "";
                TrimLines();
            }
        }

        private void AppendLine(string line)
        {
            lock (_lines)
            {
                _lines.Add(line ?? "");
                TrimLines();
            }
        }

        private void TrimLines()
        {
            if (_lines.Count > 5000)
            {
                int drop = _lines.Count - 4000;
                _lines.RemoveRange(0, drop);
                _lineBase += drop;
            }
        }
    }
}
