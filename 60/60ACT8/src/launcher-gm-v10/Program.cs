// ACT8 一键登录器 (60ACT8 / 60ACT8.Server)
// 功能：一键开服 / 停止服务端 / 一键打开网页GM / 停止网页GM / 注册账号 / 启动游戏 / 一键双开 / 设置
// 编译：csc.exe /target:winexe /codepage:65001 /out:ACT8一键登录器.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll /r:System.Web.Extensions.dll src\Program.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Act8Launcher
{
    // ============================ 配置 ============================
    public class LauncherConfig
    {
        public string ServerExe { get; set; }
        public string DataDir { get; set; }
        public string WebRoot { get; set; }
        public string ClientDir { get; set; }
        public string ClientExe { get; set; }
        public int GamePort { get; set; }
        public int GmPort { get; set; }
        public int ControlPort { get; set; }
        public string MainAccount { get; set; }
        public string MainPassword { get; set; }
        public string SecondAccount { get; set; }
        public string SecondPassword { get; set; }
        public string ThirdAccount { get; set; }
        public string ThirdPassword { get; set; }
        public string FourthAccount { get; set; }
        public string FourthPassword { get; set; }
        public bool StartGmWithServer { get; set; }
        // 2026-12-28 云服务器（Windows Server）全自动部署 + 远程管理
        public string ServerMode { get; set; }       // "local"（默认，本机）| "cloud"（云服务器）
        public string CloudHost { get; set; }        // 云服务器公网 IP（127.0.0.1 = 本机演练）
        public string CloudUser { get; set; }        // 远程桌面管理员账号，默认 Administrator
        public string CloudPassword { get; set; }    // 远程账号密码（明文存本机 launcher-config.json）
        public string CloudRemoteDir { get; set; }   // 云端目录，默认 C:\ACT8Server
        public int RegisterPort { get; set; }        // 玩家注册口，默认 7003
        public string WebGmToken { get; set; }       // 远程网页GM访问口令（--token）
    }

    public static class ConfigStore
    {
        public static LauncherConfig Defaults(string appDir)
        {
            LauncherConfig c = new LauncherConfig();
            c.ServerExe = Path.GetFullPath(Path.Combine(appDir, "..", "Server", "60ACT8.Server.exe"));
            c.DataDir = Path.GetFullPath(Path.Combine(appDir, "..", "Server", "runtime"));
            c.WebRoot = Path.GetFullPath(Path.Combine(appDir, "..", "GM", "webroot"));
            c.ClientDir = Path.GetFullPath(Path.Combine(appDir, "..", "Client"));
            c.ClientExe = "DNF.exe";
            c.GamePort = 7001;
            c.GmPort = 6061;
            c.ControlPort = 27002;
            c.MainAccount = "";
            c.MainPassword = "";
            c.SecondAccount = "";
            c.SecondPassword = "";
            c.ThirdAccount = "";
            c.ThirdPassword = "";
            c.FourthAccount = "";
            c.FourthPassword = "";
            c.StartGmWithServer = false;
            c.ServerMode = "local";
            c.CloudHost = "";
            c.CloudUser = "Administrator";
            c.CloudPassword = "";
            c.CloudRemoteDir = @"C:\ACT8Server";
            c.RegisterPort = 7003;
            c.WebGmToken = "";
            return c;
        }

        public static LauncherConfig Load(string path, string appDir)
        {
            try
            {
                if (File.Exists(path))
                {
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    LauncherConfig c = js.Deserialize<LauncherConfig>(File.ReadAllText(path, Encoding.UTF8));
                    if (c != null) return Merge(c, Defaults(appDir));
                }
            }
            catch { }
            return Defaults(appDir);
        }

        static LauncherConfig Merge(LauncherConfig c, LauncherConfig d)
        {
            if (string.IsNullOrEmpty(c.ServerExe)) c.ServerExe = d.ServerExe;
            if (string.IsNullOrEmpty(c.DataDir)) c.DataDir = d.DataDir;
            if (string.IsNullOrEmpty(c.WebRoot)) c.WebRoot = d.WebRoot;
            if (string.IsNullOrEmpty(c.ClientDir)) c.ClientDir = d.ClientDir;
            if (string.IsNullOrEmpty(c.ClientExe)) c.ClientExe = d.ClientExe;
            if (c.GamePort <= 0) c.GamePort = d.GamePort;
            if (c.GmPort <= 0) c.GmPort = d.GmPort;
            if (c.ControlPort <= 0) c.ControlPort = d.ControlPort;
            if (c.MainAccount == null) c.MainAccount = d.MainAccount;
            if (c.MainPassword == null) c.MainPassword = d.MainPassword;
            if (c.SecondAccount == null) c.SecondAccount = d.SecondAccount;
            if (c.SecondPassword == null) c.SecondPassword = d.SecondPassword;
            if (c.ThirdAccount == null) c.ThirdAccount = d.ThirdAccount;
            if (c.ThirdPassword == null) c.ThirdPassword = d.ThirdPassword;
            if (c.FourthAccount == null) c.FourthAccount = d.FourthAccount;
            if (c.FourthPassword == null) c.FourthPassword = d.FourthPassword;
            if (string.IsNullOrEmpty(c.ServerMode)) c.ServerMode = d.ServerMode;
            if (c.CloudHost == null) c.CloudHost = d.CloudHost;
            if (string.IsNullOrEmpty(c.CloudUser)) c.CloudUser = d.CloudUser;
            if (c.CloudPassword == null) c.CloudPassword = d.CloudPassword;
            if (string.IsNullOrEmpty(c.CloudRemoteDir)) c.CloudRemoteDir = d.CloudRemoteDir;
            if (c.RegisterPort <= 0) c.RegisterPort = d.RegisterPort;
            if (c.WebGmToken == null) c.WebGmToken = d.WebGmToken;
            return c;
        }

        public static void Save(string path, LauncherConfig c)
        {
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                string json = js.Serialize(c);
                File.WriteAllText(path, Indent(json), new UTF8Encoding(false));
            }
            catch { }
        }

        static string Indent(string json)
        {
            StringBuilder sb = new StringBuilder();
            int level = 0; bool inStr = false;
            foreach (char ch in json)
            {
                if (ch == '"' && (sb.Length == 0 || sb[sb.Length - 1] != '\\')) inStr = !inStr;
                if (!inStr && (ch == '{' || ch == '[')) { level++; sb.Append(ch).Append("\r\n").Append(new string(' ', level * 2)); }
                else if (!inStr && (ch == '}' || ch == ']')) { level--; sb.Append("\r\n").Append(new string(' ', Math.Max(0, level) * 2)).Append(ch); }
                else if (!inStr && ch == ',') sb.Append(ch).Append("\r\n").Append(new string(' ', level * 2));
                else sb.Append(ch);
            }
            return sb.ToString();
        }
    }

    // ============================ 密码哈希 (与 AccountPassword.cs 完全一致) ============================
    public static class CitrisPassword
    {
        public const string Prefix = "$citris$pbkdf2-sha256$600000$";
        public const int Iterations = 600000;

        public static string Hash(string password)
        {
            byte[] salt = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(salt);
            byte[] derived = Pbkdf2Sha256(Encoding.UTF8.GetBytes(password), salt, Iterations, 32);
            return Prefix + HexUpper(salt) + "$" + HexUpper(derived);
        }

        public static byte[] Pbkdf2Sha256(byte[] password, byte[] salt, int iterations, int dkLen)
        {
            int hLen = 32;
            int blocks = (dkLen + hLen - 1) / hLen;
            byte[] result = new byte[dkLen];
            int offset = 0;
            using (HMACSHA256 hmac = new HMACSHA256(password))
            {
                for (int b = 1; b <= blocks; b++)
                {
                    byte[] saltBlock = new byte[salt.Length + 4];
                    Buffer.BlockCopy(salt, 0, saltBlock, 0, salt.Length);
                    saltBlock[salt.Length] = (byte)(b >> 24);
                    saltBlock[salt.Length + 1] = (byte)(b >> 16);
                    saltBlock[salt.Length + 2] = (byte)(b >> 8);
                    saltBlock[salt.Length + 3] = (byte)b;
                    byte[] u = hmac.ComputeHash(saltBlock);
                    byte[] t = (byte[])u.Clone();
                    for (int i = 1; i < iterations; i++)
                    {
                        u = hmac.ComputeHash(u);
                        for (int k = 0; k < t.Length; k++) t[k] ^= u[k];
                    }
                    int copy = Math.Min(hLen, dkLen - offset);
                    Buffer.BlockCopy(t, 0, result, offset, copy);
                    offset += copy;
                }
            }
            return result;
        }

        public static string HexUpper(byte[] data)
        {
            StringBuilder sb = new StringBuilder(data.Length * 2);
            for (int i = 0; i < data.Length; i++) sb.Append(data[i].ToString("X2"));
            return sb.ToString();
        }
    }

    // ============================ SQLite (winsqlite3.dll) ============================
    public class AccountRow
    {
        public string Name;
        public int CharCount;
        public long Cera;
        public int Gm;
        public string CreatedAt;
        public string LastLogin;
    }

    public static class AccountDb
    {
        const string DLL = "winsqlite3.dll";
        static readonly IntPtr SQLITE_TRANSIENT = new IntPtr(-1);
        const int SQLITE_OK = 0, SQLITE_ROW = 100, SQLITE_DONE = 101;

        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] zSql, int nByte, out IntPtr stmt, out IntPtr tail);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_bind_text(IntPtr stmt, int idx, byte[] val, int n, IntPtr destructor);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
        // sqlite3_column_text 返回 const unsigned char*（x64 下是 64 位指针），必须用 IntPtr 接收；
        // 声明成 int 会把返回值截断，ColText 读取被截断的地址时会抛 AccessViolationException。
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern long sqlite3_column_int64(IntPtr stmt, int col);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr sqlite3_errmsg(IntPtr db);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_changes(IntPtr db);

        static byte[] Utf8z(string s) { return Encoding.UTF8.GetBytes(s + "\0"); }

        static string ErrMsg(IntPtr db)
        {
            try
            {
                IntPtr p = sqlite3_errmsg(db);
                if (p == IntPtr.Zero) return "sqlite 错误";
                int len = 0;
                while (Marshal.ReadByte(p, len) != 0 && len < 512) len++;
                byte[] buf = new byte[len];
                Marshal.Copy(p, buf, 0, len);
                return Encoding.UTF8.GetString(buf);
            }
            catch { return "sqlite 错误"; }
        }

        static string ColText(IntPtr stmt, int col)
        {
            IntPtr p = sqlite3_column_text(stmt, col);
            if (p == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(p, len) != 0 && len < 4096) len++;
            byte[] buf = new byte[len];
            Marshal.Copy(p, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        static IntPtr Open(string dbPath, out string err)
        {
            err = null;
            IntPtr db;
            int rc = sqlite3_open_v2(Utf8z(dbPath), out db, 0x02 | 0x04, IntPtr.Zero); // READWRITE|CREATE
            if (rc != SQLITE_OK)
            {
                err = "打开数据库失败：" + (db != IntPtr.Zero ? ErrMsg(db) : ("rc=" + rc));
                if (db != IntPtr.Zero) sqlite3_close(db);
                return IntPtr.Zero;
            }
            sqlite3_busy_timeout(db, 5000);
            return db;
        }

        public static List<AccountRow> ListAccounts(string dbPath)
        {
            List<AccountRow> list = new List<AccountRow>();
            string err;
            IntPtr db = Open(dbPath, out err);
            if (db == IntPtr.Zero) throw new Exception(err);
            try
            {
                IntPtr stmt, tail;
                string sql = "SELECT a.account_name, COALESCE((SELECT COUNT(*) FROM characters c WHERE c.account_id=a.account_id),0), a.cera, a.gm_enabled, a.created_at, a.last_login_at FROM accounts a ORDER BY a.account_id;";
                int rc = sqlite3_prepare_v2(db, Utf8z(sql), -1, out stmt, out tail);
                if (rc != SQLITE_OK) throw new Exception(ErrMsg(db));
                try
                {
                    while (sqlite3_step(stmt) == SQLITE_ROW)
                    {
                        AccountRow r = new AccountRow();
                        r.Name = ColText(stmt, 0);
                        r.CharCount = (int)sqlite3_column_int64(stmt, 1);
                        r.Cera = sqlite3_column_int64(stmt, 2);
                        r.Gm = (int)sqlite3_column_int64(stmt, 3);
                        r.CreatedAt = ColText(stmt, 4);
                        r.LastLogin = ColText(stmt, 5);
                        list.Add(r);
                    }
                }
                finally { sqlite3_finalize(stmt); }
            }
            finally { sqlite3_close(db); }
            return list;
        }

        // 返回 (ok, message)
        public static bool Register(string dbPath, string name, string password, bool gm, out string message)
        {
            message = "";
            string err;
            IntPtr db = Open(dbPath, out err);
            if (db == IntPtr.Zero) { message = err; return false; }
            try
            {
                // 先查重
                IntPtr stmt, tail;
                int rc = sqlite3_prepare_v2(db, Utf8z("SELECT account_id FROM accounts WHERE account_name=?1;"), -1, out stmt, out tail);
                if (rc != SQLITE_OK) { message = "查询失败：" + ErrMsg(db); return false; }
                try
                {
                    sqlite3_bind_text(stmt, 1, Utf8z(name), -1, SQLITE_TRANSIENT);
                    rc = sqlite3_step(stmt);
                    if (rc == SQLITE_ROW) { message = "账号已存在：" + name; return false; }
                    if (rc != SQLITE_DONE) { message = "查询失败：" + ErrMsg(db); return false; }
                }
                finally { sqlite3_finalize(stmt); }

                string hashed = CitrisPassword.Hash(password);

                rc = sqlite3_prepare_v2(db, Utf8z("INSERT INTO accounts(account_name,password,gm_enabled,cera) VALUES(?1,?2,?3,1000000);"), -1, out stmt, out tail);
                if (rc != SQLITE_OK) { message = "写入失败：" + ErrMsg(db); return false; }
                try
                {
                    sqlite3_bind_text(stmt, 1, Utf8z(name), -1, SQLITE_TRANSIENT);
                    sqlite3_bind_text(stmt, 2, Utf8z(hashed), -1, SQLITE_TRANSIENT);
                    sqlite3_bind_text(stmt, 3, Utf8z(gm ? "1" : "0"), -1, SQLITE_TRANSIENT);
                    rc = sqlite3_step(stmt);
                    if (rc != SQLITE_DONE) { message = "注册失败：" + ErrMsg(db); return false; }
                }
                finally { sqlite3_finalize(stmt); }

                if (sqlite3_changes(db) != 1) { message = "注册失败：写入行数异常"; return false; }
                message = "注册成功：" + name + "（初始点券 1,000,000，" + (gm ? "GM 权限：是" : "GM 权限：否") + "）";
                return true;
            }
            catch (Exception ex) { message = "注册异常：" + ex.Message; return false; }
            finally { sqlite3_close(db); }
        }
    }

    // ============================ 引擎（UI 与 CLI 共用） ============================
    public static class Engine
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcessW(string app, StringBuilder cmdLine, IntPtr procAttr, IntPtr threadAttr,
            bool inheritHandles, uint creationFlags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        // 用 CreateProcessW(bInheritHandles=FALSE) 启动子进程：避免子进程继承调用方的管道句柄
        public static Process Spawn(string exe, string cmdArgs, string cwd, bool noWindow)
        {
            StringBuilder cmd = new StringBuilder();
            if (exe.IndexOf(' ') >= 0) cmd.Append('"').Append(exe).Append('"'); else cmd.Append(exe);
            if (!string.IsNullOrEmpty(cmdArgs)) cmd.Append(' ').Append(cmdArgs);
            STARTUPINFO si = new STARTUPINFO();
            si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            PROCESS_INFORMATION pi;
            uint flags = noWindow ? 0x08000000u : 0u; // CREATE_NO_WINDOW
            if (!CreateProcessW(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, cwd, ref si, out pi))
                throw new Exception("CreateProcess 失败（Win32 错误 " + Marshal.GetLastWin32Error() + "）：" + exe);
            try { return Process.GetProcessById(pi.dwProcessId); }
            finally { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); }
        }

        public static bool IsLoopbackHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            host = host.Trim();
            return host == "127.0.0.1" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "::1";
        }

        public static bool IsCloud(LauncherConfig cfg)
        {
            return cfg != null && string.Equals(cfg.ServerMode, "cloud", StringComparison.OrdinalIgnoreCase);
        }

        // 当前生效的服务器地址：云模式=CloudHost，本机模式=127.0.0.1
        public static string ActiveHost(LauncherConfig cfg)
        {
            if (IsCloud(cfg) && !string.IsNullOrEmpty(cfg.CloudHost) && cfg.CloudHost.Trim().Length > 0) return cfg.CloudHost.Trim();
            return "127.0.0.1";
        }

        public static bool PortOpenHost(string host, int port, int timeoutMs)
        {
            try
            {
                using (TcpClient c = new TcpClient())
                {
                    IAsyncResult ar = c.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        public static bool PortOpen(int port, int timeoutMs)
        {
            return PortOpenHost("127.0.0.1", port, timeoutMs);
        }

        public static bool WaitPort(int port, bool wantOpen, int timeoutMs)
        {
            return WaitPortHost("127.0.0.1", port, wantOpen, timeoutMs);
        }

        public static bool WaitPortHost(string host, int port, bool wantOpen, int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                if (PortOpenHost(host, port, 150) == wantOpen) return true;
                Thread.Sleep(250); waited += 250;
            }
            return PortOpenHost(host, port, 150) == wantOpen;
        }

        // 远程网页GM HTTP API（带 X-ACT8-Token 访问口令）；失败返回 null 并写 error
        public static string CloudApi(LauncherConfig cfg, string method, string path, string jsonBody, out string error, int timeoutMs = 12000)
        {
            error = "";
            try
            {
                string host = (cfg.CloudHost ?? "").Trim();
                string url = "http://" + host + ":" + cfg.GmPort + path;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method;
                req.Timeout = timeoutMs; req.ReadWriteTimeout = timeoutMs;
                req.Proxy = null; // 直连云地址，绕过系统代理
                req.KeepAlive = false;
                req.Headers["X-ACT8-Token"] = cfg.WebGmToken ?? "";
                if (jsonBody != null)
                {
                    byte[] data = Encoding.UTF8.GetBytes(jsonBody);
                    req.ContentType = "application/json; charset=utf-8";
                    req.ContentLength = data.Length;
                    using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException wex)
            {
                try
                {
                    if (wex.Response != null)
                    {
                        using (WebResponse r = wex.Response)
                        using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                        {
                            string body = sr.ReadToEnd();
                            error = "HTTP " + (int)((HttpWebResponse)r).StatusCode + " " + body;
                            return null;
                        }
                    }
                }
                catch { }
                error = wex.Message;
                return null;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        public static Process StartServer(LauncherConfig cfg)
        {
            string stopFile = Path.Combine(cfg.DataDir, "stop.request");
            try { if (File.Exists(stopFile)) File.Delete(stopFile); } catch { }
            return Spawn(cfg.ServerExe, "--serve --data-dir \"" + cfg.DataDir + "\"", cfg.DataDir, true);
        }

        public static bool StopServer(LauncherConfig cfg, Action<string> log)
        {
            if (!PortOpen(cfg.GamePort, 150)) { log("服务端当前未运行"); return true; }
            string stopFile = Path.Combine(cfg.DataDir, "stop.request");
            File.WriteAllText(stopFile, "stop", new UTF8Encoding(false));
            log("已写入 stop.request，等待服务端退出…");
            bool stopped = WaitPort(cfg.GamePort, false, 15000);
            if (stopped) log("服务端已停止（stop.request 生效）");
            else
            {
                int n = KillByCmdline("--serve", log);
                WaitPort(cfg.GamePort, false, 5000);
                if (n > 0) log("stop.request 超时，已强制结束 --serve 进程 " + n + " 个");
                else log("服务端停止失败：端口 " + cfg.GamePort + " 仍在监听");
            }
            try { if (File.Exists(stopFile)) File.Delete(stopFile); } catch { }
            return !PortOpen(cfg.GamePort, 150);
        }

        public static Process StartGm(LauncherConfig cfg)
        {
            string args = "--webgm --no-browser --data-dir \"" + cfg.DataDir + "\" --port " + cfg.GmPort + " --web-root \"" + cfg.WebRoot + "\"";
            return Spawn(cfg.ServerExe, args, Path.GetDirectoryName(cfg.WebRoot.TrimEnd('\\')), true);
        }

        public static int StopGm(LauncherConfig cfg, Action<string> log)
        {
            if (!PortOpen(cfg.GmPort, 150)) { log("网页GM 当前未运行"); return 0; }
            int n = KillByCmdline("--webgm", log);
            WaitPort(cfg.GmPort, false, 5000);
            log("已结束网页GM 进程 " + n + " 个");
            return n;
        }

        public static int KillByCmdline(string flag, Action<string> log)
        {
            int n = 0;
            try
            {
                using (ManagementObjectSearcher q = new ManagementObjectSearcher("SELECT ProcessId,CommandLine FROM Win32_Process WHERE Name='60ACT8.Server.exe'"))
                {
                    foreach (ManagementBaseObject mo in q.Get())
                    {
                        string cmd = Convert.ToString(mo["CommandLine"]) ?? "";
                        if (cmd.IndexOf(flag, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            int pid = Convert.ToInt32(mo["ProcessId"]);
                            try { Process.GetProcessById(pid).Kill(); n++; } catch { }
                        }
                    }
                }
            }
            catch (Exception ex) { log("枚举服务端进程失败：" + ex.Message); }
            return n;
        }

        public static Process LaunchGame(LauncherConfig cfg, string account, string password)
        {
            string exeName = string.IsNullOrEmpty(cfg.ClientExe) ? "DNF.exe" : cfg.ClientExe;
            string exe = Path.Combine(cfg.ClientDir, exeName);
            string host = ActiveHost(cfg);
            string args = string.Format("99?{0}?{1}?{2}?{3}?0?0?0?0?0?0?0?0?0?0?0?0", host, cfg.GamePort, account, password);
            return Spawn(exe, args, cfg.ClientDir, false);
        }

        public static bool WaitMainWindow(Process p, int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                if (p.HasExited) return false;
                p.Refresh();
                if (p.MainWindowHandle != IntPtr.Zero) return true;
                Thread.Sleep(300); waited += 300;
            }
            return false;
        }

        public static string DbPath(LauncherConfig cfg) { return Path.Combine(cfg.DataDir, "dnf_60act8.sqlite"); }
        public static string GmUrl(LauncherConfig cfg)
        {
            if (IsCloud(cfg) && !string.IsNullOrEmpty(cfg.CloudHost))
            {
                string tok = string.IsNullOrEmpty(cfg.WebGmToken) ? "" : "?token=" + Uri.EscapeDataString(cfg.WebGmToken);
                return "http://" + cfg.CloudHost.Trim() + ":" + cfg.GmPort + "/" + tok;
            }
            return "http://127.0.0.1:" + cfg.GmPort + "/";
        }
    }

    // ============================ 自动过屏：选频道 / 选角色屏兜底（T8，2026-12-27 6号） ============================
    // 背景：客户端启动后必然停在「选择频道」屏（底部绿按钮「游戏开始」，要点它进频道），接着「选择角色」屏
    //       （同样点「游戏开始」）；长跑回归里约 2/10 次启动停在选频屏没人点（不是崩溃/不是死锁）。
    // 做法：截图分类（阈值与 phase8\s292_bg.py 的 classify 完全一致，PrintWindow+GetDIBits 取像素）+
    //       PostMessage 后台点击（不抢焦点，与 qolh.click 同一套 WM_LBUTTONDOWN/UP）：
    //       chan（选频屏）→ 点 (317,447)；char（选角屏）→ 点 (317,455)（两屏按钮都在底部同一位置）；
    //       点过「游戏开始」后看到连续 2 次 load（加载屏）即认为已进城，退出。
    //       注意：城镇/副本画面也会被 classify 判成 chan（绿地多），所以只在“尚未点过游戏开始”时才点 chan。
    public static class AutoPilot
    {
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr bm);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
        }

        public static IntPtr FindGameWindow(int pid)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint p; GetWindowThreadProcessId(h, out p);
                if ((int)p != pid || !IsWindowVisible(h)) return true;
                StringBuilder sb = new StringBuilder(64);
                GetWindowTextW(h, sb, 64);
                if (sb.ToString() == "地下城与勇士") { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        static string Classify(IntPtr h, out int mg, out int bg)
        {
            mg = 0; bg = 0;
            RECT r;
            if (!GetWindowRect(h, out r)) return "none";
            int w = r.R - r.L, ht = r.B - r.T;
            if (w <= 0 || ht <= 0 || w > 4096 || ht > 4096) return "none";
            IntPtr sdc = GetWindowDC(h);
            IntPtr mdc = CreateCompatibleDC(sdc);
            IntPtr bmp = CreateCompatibleBitmap(sdc, w, ht);
            IntPtr old = SelectObject(mdc, bmp);
            bool ok = PrintWindow(h, mdc, 2);
            byte[] buf = new byte[w * ht * 4];
            BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
            bi.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bi.biWidth = w; bi.biHeight = -ht; bi.biPlanes = 1; bi.biBitCount = 32; bi.biCompression = 0;
            int lines = GetDIBits(mdc, bmp, 0, (uint)ht, buf, ref bi, 0);
            SelectObject(mdc, old); DeleteObject(bmp); DeleteDC(mdc); ReleaseDC(h, sdc);
            if (!ok || lines == 0) return "none";
            for (int y = (int)(ht * .12); y < (int)(ht * .72); y += 3)
            {
                for (int x = (int)(w * .20); x < (int)(w * .95); x += 3)
                {
                    int i = (y * w + x) * 4;
                    int b = buf[i], g = buf[i + 1], rr = buf[i + 2];
                    if (g > 130 && g > rr + 50 && g > b + 20) mg++;
                }
            }
            for (int y = (int)(ht * .80); y < (int)(ht * .98); y += 3)
            {
                for (int x = (int)(w * .38); x < (int)(w * .62); x += 3)
                {
                    int i = (y * w + x) * 4;
                    int b = buf[i], g = buf[i + 1], rr = buf[i + 2];
                    if (g > 140 && g > rr + 60 && g > b + 30) bg++;
                }
            }
            return mg > 120 ? "chan" : (bg > 120 ? "char" : "load");
        }

        static void Click(IntPtr h, int x, int y)
        {
            IntPtr lp = (IntPtr)((y << 16) | (x & 0xFFFF));
            PostMessageW(h, 0x0201, (IntPtr)1, lp); Thread.Sleep(70);
            PostMessageW(h, 0x0202, IntPtr.Zero, lp);
        }

        // 单窗口状态机：chan→点进入频道；char→点游戏开始；点过后见连续 load → 已进城 ok=true
        public static bool Run(Process p, Action<string> log, int maxSec)
        {
            int pid = p.Id;
            DateTime t0 = DateTime.Now, lastClick = DateTime.MinValue;
            IntPtr h = IntPtr.Zero;
            int charClicks = 0, loadStreak = 0, chanClicks = 0;
            bool saidChan = false, saidChar = false;
            string lastTag = "";
            while ((DateTime.Now - t0).TotalSeconds < maxSec)
            {
                if (p.HasExited) { log("PID " + pid + " 自动过屏失败：进程已退出"); return false; }
                if (h == IntPtr.Zero)
                {
                    h = FindGameWindow(pid);
                    if (h == IntPtr.Zero) { Thread.Sleep(400); continue; }
                }
                int mg, bg;
                string tag = Classify(h, out mg, out bg);
                if (tag == "none") { Thread.Sleep(400); continue; }
                lastTag = tag;
                loadStreak = (tag == "load") ? loadStreak + 1 : 0;
                if (charClicks == 0 && tag == "chan")
                {
                    chanClicks++;
                    if (!saidChan) { saidChan = true; log("PID " + pid + " 选频屏 → 点「游戏开始」"); }
                    if (lastClick == DateTime.MinValue || (DateTime.Now - lastClick).TotalSeconds >= 3.5)
                    {
                        Click(h, 317, 447); lastClick = DateTime.Now;
                    }
                }
                else if (charClicks == 0 && tag == "char")
                {
                    if (!saidChar) { saidChar = true; log("PID " + pid + " 选角屏 → 点「游戏开始」"); }
                    if (lastClick == DateTime.MinValue || (DateTime.Now - lastClick).TotalSeconds >= 4.0)
                    {
                        Click(h, 317, 455); lastClick = DateTime.Now; charClicks++; loadStreak = 0;
                    }
                }
                else if (charClicks > 0 && tag == "load")
                {
                    if (loadStreak >= 2)
                    {
                        log("PID " + pid + " 自动过屏完成：已进城（" + (DateTime.Now - t0).TotalSeconds.ToString("F1") + "s，选频点击 " + chanClicks + " 次，选角点击 " + charClicks + " 次）");
                        return true;
                    }
                }
                else if (charClicks > 0 && tag == "char" && (DateTime.Now - lastClick).TotalSeconds >= 6.0)
                {
                    charClicks++;
                    Click(h, 317, 455); lastClick = DateTime.Now; loadStreak = 0;   // 6s 还在选角屏：补点一次
                }
                Thread.Sleep(450);
            }
            log("PID " + pid + " 自动过屏超时 " + maxSec + "s（最后画面 " + lastTag + "，选频点击 " + chanClicks + " 次，选角点击 " + charClicks + " 次）");
            return false;
        }
    }

// ============================ 管家控制口 API / qol.ini ============================
    public class AvatarItem { public int Slot; public uint Key; public int Rare; public string Name = ""; }
    public class PetItem { public int Slot; public uint Key; public int Rarity; public int Egg; public int Hatched; public string Name = ""; }
    public class AvatarListData { public bool Ok; public string Error = ""; public int Skipped, Eyes, Souls, RareCount, HighCount, LowCount; public List<AvatarItem> Items = new List<AvatarItem>(); }
    public class PetListData { public bool Ok; public string Error = ""; public int Skipped, Souls, RareCount, HighCount; public List<PetItem> Items = new List<PetItem>(); }
    public class QolActionResult { public bool Ok; public string Error = ""; }

    public static class QolApi
    {
        public static bool ValidAccount(string acc)
        {
            return Regex.IsMatch(acc ?? "", "^[A-Za-z0-9_]{2,20}$");
        }

        static string JsStr(string s) { return new JavaScriptSerializer().Serialize(s ?? ""); }

        // 与内辅 net_req 一致：向 27002 控制口发送一行 UTF-8 JSON，读回到换行为止
        public static string Request(LauncherConfig cfg, string json, out string err)
        {
            err = null;
            TcpClient c = new TcpClient();
            try
            {
                IAsyncResult ar = c.BeginConnect("127.0.0.1", cfg.ControlPort, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(1200)) { err = "控制口 " + cfg.ControlPort + " 连接超时（服务端未启动？）"; return null; }
                c.EndConnect(ar);
                c.SendTimeout = 2000; c.ReceiveTimeout = 2500;
                NetworkStream ns = c.GetStream();
                byte[] req = Encoding.UTF8.GetBytes(json + "\n");
                ns.Write(req, 0, req.Length);
                MemoryStream ms = new MemoryStream();
                byte[] buf = new byte[8192];
                int total = 0;
                while (total < 1048576)
                {
                    int n = 0;
                    try { n = ns.Read(buf, 0, buf.Length); } catch (IOException) { break; }
                    if (n <= 0) break;
                    int scanFrom = (int)ms.Length;
                    ms.Write(buf, 0, n);
                    total += n;
                    byte[] all = ms.GetBuffer();
                    bool nl = false;
                    for (int i = scanFrom; i < total; i++) if (all[i] == (byte)'\n') { nl = true; break; }
                    if (nl) break;
                }
                string s = Encoding.UTF8.GetString(ms.ToArray());
                int nl2 = s.IndexOf('\n');
                if (nl2 >= 0) s = s.Substring(0, nl2);
                s = s.Trim();
                if (s.Length == 0) { err = "控制口无返回"; return null; }
                return s;
            }
            catch (Exception ex) { err = "连接控制口失败：" + ex.Message; return null; }
            finally { try { c.Close(); } catch { } }
        }

        public static Dictionary<string, object> ParseObj(string s)
        {
            try { return new JavaScriptSerializer().DeserializeObject(s) as Dictionary<string, object>; }
            catch { return null; }
        }

        public static bool IsOk(Dictionary<string, object> d)
        {
            object v;
            if (d == null || !d.TryGetValue("ok", out v) || v == null) return false;
            if (v is bool) return (bool)v;
            return v.ToString().Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        public static int GetInt(Dictionary<string, object> d, string k, int def)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
            try
            {
                if (v is int) return (int)v;
                if (v is long) return (int)(long)v;
                if (v is bool) return ((bool)v) ? 1 : 0;
                int n;
                if (int.TryParse(v.ToString(), out n)) return n;
                return Convert.ToInt32(v);
            }
            catch { return def; }
        }

        public static string GetStr(Dictionary<string, object> d, string k)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) return "";
            return v.ToString();
        }

        static string ErrorOf(Dictionary<string, object> d, string raw)
        {
            string e = GetStr(d, "error");
            if (e.Length == 0) e = GetStr(d, "message");
            if (e.Length == 0) e = GetStr(d, "msg");
            if (e.Length > 0) return e;
            if (raw == null) return "服务端无响应";
            return raw.Length > 140 ? raw.Substring(0, 140) : raw;
        }

        static QolActionResult ActionResult(string raw, string err)
        {
            QolActionResult r = new QolActionResult();
            if (raw == null) { r.Error = err ?? "服务端无响应"; return r; }
            Dictionary<string, object> d = ParseObj(raw);
            if (d == null) { r.Error = "控制口返回不是 JSON：" + (raw.Length > 100 ? raw.Substring(0, 100) : raw); return r; }
            if (IsOk(d)) { r.Ok = true; return r; }
            r.Error = ErrorOf(d, raw);
            return r;
        }

        static bool ActionPrecheck(LauncherConfig cfg, string account, out string err)
        {
            err = null;
            if (!ValidAccount(account)) { err = "账号格式无效（2~20 位字母/数字/下划线）"; return false; }
            if (!Engine.PortOpen(cfg.ControlPort, 200)) { err = "控制口 " + cfg.ControlPort + " 未监听（服务端未启动？）"; return false; }
            return true;
        }

        public static AvatarListData FetchAvatars(LauncherConfig cfg, string account)
        {
            AvatarListData r = new AvatarListData();
            if (!ValidAccount(account)) { r.Error = "账号格式无效（2~20 位字母/数字/下划线）"; return r; }
            if (!Engine.PortOpen(cfg.ControlPort, 200)) { r.Error = "控制口 " + cfg.ControlPort + " 未监听（服务端未启动？）"; return r; }
            string err;
            string raw = Request(cfg, "{\"op\":\"qol\",\"sub\":\"avatar_list\",\"account_name\":" + JsStr(account) + "}", out err);
            if (raw == null) { r.Error = err ?? "服务端无响应"; return r; }
            Dictionary<string, object> d = ParseObj(raw);
            if (d == null) { r.Error = "控制口返回不是 JSON"; return r; }
            if (!IsOk(d)) { r.Error = ErrorOf(d, raw); return r; }
            r.Ok = true;
            r.Skipped = GetInt(d, "skipped", 0);
            r.Eyes = GetInt(d, "eyes", 0);
            r.Souls = GetInt(d, "souls", 0);
            r.RareCount = GetInt(d, "disj_rare", 0);
            r.HighCount = GetInt(d, "disj_high", 0);
            r.LowCount = GetInt(d, "disj_low", 0);
            string avatars = GetStr(d, "avatars");
            if (avatars.Length > 0)
            {
                string[] rows = avatars.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < rows.Length; i++)
                {
                    string[] f = rows[i].Split(new char[] { '|' }, 4);
                    if (f.Length < 4) continue;
                    int slot, rare; uint key;
                    if (!int.TryParse(f[0].Trim(), out slot)) continue;
                    if (!uint.TryParse(f[1].Trim(), out key)) continue;
                    if (!int.TryParse(f[2].Trim(), out rare)) continue;
                    AvatarItem it = new AvatarItem();
                    it.Slot = slot; it.Key = key; it.Rare = rare; it.Name = f[3].Trim();
                    r.Items.Add(it);
                }
            }
            return r;
        }

        public static PetListData FetchPets(LauncherConfig cfg, string account)
        {
            PetListData r = new PetListData();
            if (!ValidAccount(account)) { r.Error = "账号格式无效（2~20 位字母/数字/下划线）"; return r; }
            if (!Engine.PortOpen(cfg.ControlPort, 200)) { r.Error = "控制口 " + cfg.ControlPort + " 未监听（服务端未启动？）"; return r; }
            string err;
            string raw = Request(cfg, "{\"op\":\"qol\",\"sub\":\"pet_list\",\"account_name\":" + JsStr(account) + "}", out err);
            if (raw == null) { r.Error = err ?? "服务端无响应"; return r; }
            Dictionary<string, object> d = ParseObj(raw);
            if (d == null) { r.Error = "控制口返回不是 JSON"; return r; }
            if (!IsOk(d)) { r.Error = ErrorOf(d, raw); return r; }
            r.Ok = true;
            r.Skipped = GetInt(d, "skipped", 0);
            r.Souls = GetInt(d, "souls", 0);
            r.RareCount = GetInt(d, "rare_n", 0);
            r.HighCount = GetInt(d, "high_n", 0);
            string pets = GetStr(d, "pets");
            if (pets.Length > 0)
            {
                string[] rows = pets.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < rows.Length; i++)
                {
                    string[] f = rows[i].Split(new char[] { '|' }, 6);
                    if (f.Length < 6) continue;
                    int slot, rarity, egg, hatched; uint key;
                    if (!int.TryParse(f[0].Trim(), out slot)) continue;
                    if (!uint.TryParse(f[1].Trim(), out key)) continue;
                    if (!int.TryParse(f[2].Trim(), out rarity)) continue;
                    if (!int.TryParse(f[3].Trim(), out egg)) continue;
                    if (!int.TryParse(f[4].Trim(), out hatched)) continue;
                    PetItem it = new PetItem();
                    it.Slot = slot; it.Key = key; it.Rarity = rarity; it.Egg = egg; it.Hatched = hatched; it.Name = f[5].Trim();
                    r.Items.Add(it);
                }
            }
            return r;
        }

        public static QolActionResult AvatarDisjoint(LauncherConfig cfg, string account, AvatarItem it)
        {
            string err;
            if (!ActionPrecheck(cfg, account, out err)) { QolActionResult r = new QolActionResult(); r.Error = err; return r; }
            string raw = Request(cfg, "{\"op\":\"qol\",\"sub\":\"avatar_disjoint\",\"account_name\":" + JsStr(account) +
                ",\"slot\":" + it.Slot + ",\"key\":" + it.Key + "}", out err);
            return ActionResult(raw, err);
        }

        public static QolActionResult AvatarBulk(LauncherConfig cfg, string account, string mode)
        {
            string err;
            if (!ActionPrecheck(cfg, account, out err)) { QolActionResult r = new QolActionResult(); r.Error = err; return r; }
            string raw = Request(cfg, "{\"op\":\"qol\",\"sub\":\"avatar_bulk\",\"account_name\":" + JsStr(account) + ",\"mode\":" + JsStr(mode) + "}", out err);
            return ActionResult(raw, err);
        }

        public static QolActionResult PetConvert(LauncherConfig cfg, string account, PetItem it)
        {
            string err;
            if (!ActionPrecheck(cfg, account, out err)) { QolActionResult r = new QolActionResult(); r.Error = err; return r; }
            string raw = Request(cfg, "{\"op\":\"qol\",\"sub\":\"pet_convert\",\"account_name\":" + JsStr(account) +
                ",\"slot\":" + it.Slot + ",\"key\":" + it.Key + "}", out err);
            return ActionResult(raw, err);
        }

        public static QolActionResult PetBulk(LauncherConfig cfg, string account, string mode)
        {
            string err;
            if (!ActionPrecheck(cfg, account, out err)) { QolActionResult r = new QolActionResult(); r.Error = err; return r; }
            string raw = Request(cfg, "{\"op\":\"qol\",\"sub\":\"pet_bulk\",\"account_name\":" + JsStr(account) + ",\"mode\":" + JsStr(mode) + "}", out err);
            return ActionResult(raw, err);
        }

        // 与 act8qol.c vk_name 保持一致的按键显示名
        public static string VkName(int vk)
        {
            if (vk <= 0) return "未设置";
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x7B) return "F" + (vk - 0x70 + 1);
            if (vk >= 0x60 && vk <= 0x69) return "小键盘" + (vk - 0x60);
            switch (vk)
            {
                case 0x20: return "空格";
                case 0x25: return "←"; case 0x26: return "↑"; case 0x27: return "→"; case 0x28: return "↓";
                case 0x10: return "Shift"; case 0xA0: return "左Shift"; case 0xA1: return "右Shift";
                case 0x11: return "Ctrl"; case 0xA2: return "左Ctrl"; case 0xA3: return "右Ctrl";
                case 0x12: return "Alt"; case 0xA4: return "左Alt"; case 0xA5: return "右Alt";
                case 0x09: return "Tab";
                case 0x24: return "Home"; case 0x23: return "End"; case 0x2E: return "Del"; case 0x2D: return "Ins";
                case 0x21: return "PgUp"; case 0x22: return "PgDn";
                case 0x08: return "退格"; case 0x0D: return "回车"; case 0x1B: return "Esc";
                case 0x14: return "Caps"; case 0x90: return "NumLock"; case 0x91: return "ScrLock";
                case 0x2C: return "截屏"; case 0x13: return "Pause";
                case 0x5B: return "左Win"; case 0x5C: return "右Win"; case 0x5D: return "菜单键";
                case 0x6A: return "小键盘*"; case 0x6B: return "小键盘+"; case 0x6D: return "小键盘-";
                case 0x6E: return "小键盘."; case 0x6F: return "小键盘/"; case 0x6C: return "小键盘,";
                case 0xBA: return ";"; case 0xBB: return "="; case 0xBC: return ","; case 0xBD: return "-";
                case 0xBE: return "."; case 0xBF: return "/"; case 0xC0: return "`";
                case 0xDB: return "["; case 0xDC: return "\\"; case 0xDD: return "]"; case 0xDE: return "'";
                case 0xE2: return "<";
            }
            return "按键#" + vk;
        }
    }

    // 按行读写 GBK qol.ini，保留其它段落与键值原样
    public class QolIni
    {
        List<string> _lines = new List<string>();

        public static QolIni Load(string path)
        {
            QolIni d = new QolIni();
            string t = File.ReadAllText(path, Encoding.GetEncoding(936));
            t = t.Replace("\r\n", "\n").Replace('\r', '\n');
            d._lines.AddRange(t.Split('\n'));
            if (d._lines.Count > 0 && d._lines[d._lines.Count - 1].Length == 0) d._lines.RemoveAt(d._lines.Count - 1);
            return d;
        }

        static string SecName(string line)
        {
            string t = (line ?? "").Trim();
            if (t.Length >= 2 && t[0] == '[' && t[t.Length - 1] == ']') return t.Substring(1, t.Length - 2).Trim();
            return null;
        }

        public string Get(string section, string key, string def)
        {
            string cur = null;
            for (int i = 0; i < _lines.Count; i++)
            {
                string t = _lines[i].Trim();
                if (t.Length == 0 || t[0] == ';' || t[0] == '#') continue;
                string sec = SecName(t);
                if (sec != null) { cur = sec; continue; }
                if (cur == null || !string.Equals(cur, section, StringComparison.OrdinalIgnoreCase)) continue;
                int eq = t.IndexOf('=');
                if (eq <= 0) continue;
                if (string.Equals(t.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                    return t.Substring(eq + 1).Trim();
            }
            return def;
        }

        public void Set(string section, string key, string val)
        {
            int start = -1, end = -1;
            for (int i = 0; i < _lines.Count; i++)
            {
                string sec = SecName(_lines[i]);
                if (sec == null) continue;
                if (start >= 0) { end = i; break; }
                if (string.Equals(sec, section, StringComparison.OrdinalIgnoreCase)) start = i;
            }
            if (start < 0)
            {
                if (_lines.Count > 0 && _lines[_lines.Count - 1].Trim().Length > 0) _lines.Add("");
                _lines.Add("[" + section + "]");
                _lines.Add(key + "=" + val);
                return;
            }
            if (end < 0) end = _lines.Count;
            for (int i = start + 1; i < end; i++)
            {
                string t = _lines[i].Trim();
                if (t.Length == 0 || t[0] == ';' || t[0] == '#') continue;
                int eq = t.IndexOf('=');
                if (eq <= 0) continue;
                if (string.Equals(t.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                {
                    _lines[i] = key + "=" + val;
                    return;
                }
            }
            int ins = end;
            while (ins > start + 1 && _lines[ins - 1].Trim().Length == 0) ins--;
            _lines.Insert(ins, key + "=" + val);
        }

        public void Save(string path)
        {
            File.WriteAllText(path, string.Join("\r\n", _lines.ToArray()) + "\r\n", Encoding.GetEncoding(936));
        }
    }

    // ============================ CLI 自测模式 ============================
    public static class Cli
    {
        public static int Run(string[] args, LauncherConfig cfg, string cfgPath, string appDir)
        {
            try
            {
                StreamWriter sw = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
                sw.AutoFlush = true;
                Console.SetOut(sw);
            }
            catch { }
            string cmd = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
            Action<string> log = delegate(string s) { Console.WriteLine(s); };
            try
            {
                switch (cmd)
                {
                    case "status":
                        {
                            string shost = Engine.ActiveHost(cfg);
                            Console.WriteLine("mode={0} host={1} server={2} gm={3} register={4}",
                                Engine.IsCloud(cfg) ? "cloud" : "local", shost,
                                Engine.PortOpenHost(shost, cfg.GamePort, 300) ? 1 : 0,
                                Engine.PortOpenHost(shost, cfg.GmPort, 300) ? 1 : 0,
                                Engine.PortOpenHost(shost, cfg.RegisterPort, 300) ? 1 : 0);
                            return 0;
                        }
                    case "cloud-deploy":
                        {
                            bool ok = CloudDeploy.Deploy(cfg, log);
                            ConfigStore.Save(cfgPath, cfg);
                            Console.WriteLine(ok ? "CLOUD_DEPLOY_OK" : "CLOUD_DEPLOY_FAIL");
                            return ok ? 0 : 1;
                        }
                    case "cloud-stop":
                        return CloudDeploy.StopServer(cfg, log) ? 0 : 1;
                    case "cloud-stop-gm":
                        return CloudDeploy.StopGm(cfg, log) ? 0 : 1;
                    case "cloud-register":
                        if (args.Length < 4) { Console.WriteLine("usage: --cli cloud-register <name> <password> [gm]"); return 2; }
                        {
                            string cmsg;
                            bool cok = CloudDeploy.RegisterAccount(cfg, args[2], args[3], args.Length > 4 && args[4] == "1", out cmsg);
                            Console.WriteLine(cmsg);
                            return cok ? 0 : 1;
                        }
                    case "cloud-accounts":
                        {
                            string cerr;
                            List<AccountRow> crows = CloudDeploy.FetchAccounts(cfg, out cerr);
                            if (crows == null) { Console.WriteLine("ERR " + cerr); return 1; }
                            foreach (AccountRow r in crows)
                                Console.WriteLine("{0}\tchars={1}\tcera={2}\tgm={3}\tcreated={4}\tlast={5}", r.Name, r.CharCount, r.Cera, r.Gm, r.CreatedAt, r.LastLogin);
                            return 0;
                        }
                    case "accounts":
                        foreach (AccountRow r in AccountDb.ListAccounts(Engine.DbPath(cfg)))
                            Console.WriteLine("{0}\tchars={1}\tcera={2}\tgm={3}\tcreated={4}\tlast={5}", r.Name, r.CharCount, r.Cera, r.Gm, r.CreatedAt, r.LastLogin);
                        return 0;
                    case "register":
                        if (args.Length < 4) { Console.WriteLine("usage: --cli register <name> <password> [gm]"); return 2; }
                        {
                            string msg;
                            bool ok = AccountDb.Register(Engine.DbPath(cfg), args[2], args[3], args.Length > 4 && args[4] == "1", out msg);
                            Console.WriteLine(msg);
                            return ok ? 0 : 1;
                        }
                    case "start-server":
                        if (Engine.PortOpen(cfg.GamePort, 150)) { Console.WriteLine("already running"); return 0; }
                        if (!File.Exists(cfg.ServerExe)) { Console.WriteLine("ERR server exe not found: " + cfg.ServerExe); return 1; }
                        {
                            Process p = Engine.StartServer(cfg);
                            Console.WriteLine("pid=" + p.Id);
                            bool ok = Engine.WaitPort(cfg.GamePort, true, 20000);
                            Console.WriteLine(ok ? "server=ready" : "server=timeout");
                            return ok ? 0 : 1;
                        }
                    case "stop-server":
                        return Engine.StopServer(cfg, log) ? 0 : 1;
                    case "open-gm":
                        if (Engine.PortOpen(cfg.GmPort, 150)) { Console.WriteLine("gm=already " + Engine.GmUrl(cfg)); return 0; }
                        {
                            Process p = Engine.StartGm(cfg);
                            Console.WriteLine("pid=" + p.Id);
                            bool ok = Engine.WaitPort(cfg.GmPort, true, 15000);
                            Console.WriteLine(ok ? "gm=ready " + Engine.GmUrl(cfg) : "gm=timeout");
                            return ok ? 0 : 1;
                        }
                    case "stop-gm":
                        Engine.StopGm(cfg, log);
                        return 0;
                    case "play":
                        if (args.Length < 4) { Console.WriteLine("usage: --cli play <account> <password>"); return 2; }
                        {
                            Process p = Engine.LaunchGame(cfg, args[2], args[3]);
                            Console.WriteLine("pid=" + p.Id);
                            return 0;
                        }
                    case "dual":
                        {
                            string a1 = args.Length > 2 ? args[2] : cfg.MainAccount;
                            string p1 = args.Length > 3 ? args[3] : cfg.MainPassword;
                            string a2 = args.Length > 4 ? args[4] : cfg.SecondAccount;
                            string p2 = args.Length > 5 ? args[5] : cfg.SecondPassword;
                            Process p1p = Engine.LaunchGame(cfg, a1, p1);
                            Console.WriteLine("inst1 pid=" + p1p.Id + " account=" + a1);
                            bool w1 = Engine.WaitMainWindow(p1p, 25000);
                            Console.WriteLine("inst1 window=" + (w1 ? "ok" : "none") + " exited=" + p1p.HasExited);
                            Thread.Sleep(3000);
                            Process p2p = Engine.LaunchGame(cfg, a2, p2);
                            Console.WriteLine("inst2 pid=" + p2p.Id + " account=" + a2);
                            bool w2 = Engine.WaitMainWindow(p2p, 25000);
                            Thread.Sleep(1500);
                            Console.WriteLine("inst2 window=" + (w2 ? "ok" : "none") + " exited=" + p2p.HasExited);
                            Console.WriteLine("RESULT " + ((!p1p.HasExited && !p2p.HasExited) ? "DUAL_OK" : "DUAL_FAIL"));
                            return (!p1p.HasExited && !p2p.HasExited) ? 0 : 1;
                        }
                    case "quad":
                        {
                            // s316-C：一键4开（命令行版，与界面【一键4开】同一路径：主→副→三号→四号，各等窗口出现后再起下一个）
                            string qa1 = args.Length > 2 ? args[2] : cfg.MainAccount;
                            string qp1 = args.Length > 3 ? args[3] : cfg.MainPassword;
                            string qa2 = args.Length > 4 ? args[4] : cfg.SecondAccount;
                            string qp2 = args.Length > 5 ? args[5] : cfg.SecondPassword;
                            string qa3 = args.Length > 6 ? args[6] : cfg.ThirdAccount;
                            string qp3 = args.Length > 7 ? args[7] : cfg.ThirdPassword;
                            string qa4 = args.Length > 8 ? args[8] : cfg.FourthAccount;
                            string qp4 = args.Length > 9 ? args[9] : cfg.FourthPassword;
                            string[] qa = new string[] { qa1, qa2, qa3, qa4 };
                            string[] qp = new string[] { qp1, qp2, qp3, qp4 };
                            Process[] qps = new Process[4];
                            for (int qi = 0; qi < 4; qi++)
                            {
                                qps[qi] = Engine.LaunchGame(cfg, qa[qi], qp[qi]);
                                Console.WriteLine("inst" + (qi + 1) + " pid=" + qps[qi].Id + " account=" + qa[qi]);
                                bool qw = Engine.WaitMainWindow(qps[qi], 25000);
                                Console.WriteLine("inst" + (qi + 1) + " window=" + (qw ? "ok" : "none") + " exited=" + qps[qi].HasExited);
                                if (qi < 3) Thread.Sleep(3000);
                            }
                            int qAlive = 0;
                            for (int qi = 0; qi < 4; qi++) if (!qps[qi].HasExited) qAlive++;
                            Console.WriteLine("RESULT " + (qAlive == 4 ? "QUAD_OK" : "QUAD_FAIL") + " alive=" + qAlive + "/4 pids=" + qps[0].Id + "," + qps[1].Id + "," + qps[2].Id + "," + qps[3].Id);
                            return qAlive == 4 ? 0 : 1;
                        }
                    case "pilot":
                        {
                            // s327（T8）：自动过选频/选角屏。用法：--cli pilot [pid ...]（不给 pid 则取全部 DNF 进程）
                            List<int> ppids = new List<int>();
                            for (int pi = 2; pi < args.Length; pi++) { int v; if (int.TryParse(args[pi], out v)) ppids.Add(v); }
                            if (ppids.Count == 0) { foreach (Process dp in Process.GetProcessesByName("DNF")) ppids.Add(dp.Id); }
                            if (ppids.Count == 0) { Console.WriteLine("pilot: no DNF process"); return 1; }
                            int pn = ppids.Count;
                            bool[] pok = new bool[pn];
                            Thread[] pth = new Thread[pn];
                            for (int pi = 0; pi < pn; pi++)
                            {
                                int idx = pi;
                                pth[pi] = new Thread(delegate()
                                {
                                    int pid2 = ppids[idx];
                                    try
                                    {
                                        Process pp2 = Process.GetProcessById(pid2);
                                        pok[idx] = AutoPilot.Run(pp2, delegate(string m) { Console.WriteLine("pilot " + m); }, 120);
                                    }
                                    catch (Exception ex) { Console.WriteLine("pilot pid=" + pid2 + " err=" + ex.Message); }
                                });
                                pth[pi].IsBackground = true; pth[pi].Start();
                            }
                            for (int pi = 0; pi < pn; pi++) pth[pi].Join();
                            int pOk = 0;
                            for (int pi = 0; pi < pn; pi++) { if (pok[pi]) pOk++; Console.WriteLine("pilot pid=" + ppids[pi] + " result=" + (pok[pi] ? "ok" : "fail")); }
                            return pOk == pn ? 0 : 1;
                        }
                    case "qol-avatar":
                        if (args.Length < 3) { Console.WriteLine("usage: --cli qol-avatar <account>"); return 2; }
                        {
                            AvatarListData d = QolApi.FetchAvatars(cfg, args[2]);
                            if (!d.Ok) { Console.WriteLine("ok=0 err=" + d.Error); return 1; }
                            Console.WriteLine("ok=1 n={0} skipped={1} rare={2} high={3} low={4} eyes={5} souls={6}",
                                d.Items.Count, d.Skipped, d.RareCount, d.HighCount, d.LowCount, d.Eyes, d.Souls);
                            for (int i = 0; i < d.Items.Count && i < 8; i++)
                                Console.WriteLine("  slot={0} key={1} rare={2} name={3}", d.Items[i].Slot, d.Items[i].Key, d.Items[i].Rare, d.Items[i].Name);
                            return 0;
                        }
                    case "qol-pet":
                        if (args.Length < 3) { Console.WriteLine("usage: --cli qol-pet <account>"); return 2; }
                        {
                            PetListData d = QolApi.FetchPets(cfg, args[2]);
                            if (!d.Ok) { Console.WriteLine("ok=0 err=" + d.Error); return 1; }
                            Console.WriteLine("ok=1 n={0} skipped={1} rare={2} high={3} souls={4}",
                                d.Items.Count, d.Skipped, d.RareCount, d.HighCount, d.Souls);
                            for (int i = 0; i < d.Items.Count && i < 8; i++)
                                Console.WriteLine("  slot={0} key={1} rarity={2} egg={3} hatched={4} name={5}", d.Items[i].Slot, d.Items[i].Key, d.Items[i].Rarity, d.Items[i].Egg, d.Items[i].Hatched, d.Items[i].Name);
                            return 0;
                        }
                    default:
                        Console.WriteLine("usage: --cli status|accounts|register <name> <pwd> [gm]|start-server|stop-server|open-gm|stop-gm|play <acc> <pwd>|dual [a1 p1 a2 p2]|quad [a1 p1 a2 p2 a3 p3 a4 p4]|pilot [pid ...]|qol-avatar <acc>|qol-pet <acc>|cloud-deploy|cloud-stop|cloud-stop-gm|cloud-register <name> <pwd> [gm]|cloud-accounts");
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERR " + ex.Message);
                return 1;
            }
        }
    }

    // ============================ 主窗体 ============================
    // ============================ 美化控件（暗夜金主题） ============================
    static class Lz
    {
        public static Color Hex(int rgb) { return Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF); }
        public static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 0.01f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
        public static void FillRound(Graphics g, RectangleF r, float rad, Color c)
        {
            using (GraphicsPath p = Round(r, rad)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }
        public static void GradRound(Graphics g, RectangleF r, float rad, Color c1, Color c2)
        {
            using (GraphicsPath p = Round(r, rad))
            using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), c1, c2, 90f))
                g.FillPath(b, p);
        }
        public static void StrokeRound(Graphics g, RectangleF r, float rad, Color c, float w)
        {
            using (GraphicsPath p = Round(r, rad)) using (Pen pen = new Pen(c, w)) g.DrawPath(pen, p);
        }
        public static void DrawText(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment h, StringAlignment v)
        {
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = h; sf.LineAlignment = v;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                using (SolidBrush b = new SolidBrush(c)) g.DrawString(s, f, b, r, sf);
            }
        }
    }

    public class LzBtn : Control
    {
        public enum BtnKind { Primary, Normal, Tab }
        public BtnKind Kind = BtnKind.Normal;
        public bool Active;
        bool _hover, _down;

        public LzBtn()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            TabStop = false;
        }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            if (Kind == BtnKind.Tab)
            {
                Color tc = Active ? Lz.Hex(0xF4D68C) : (_hover ? Lz.Hex(0xCBD8EC) : Lz.Hex(0x8A99B3));
                using (Font f = new Font("Microsoft YaHei UI", Active ? 10.5f : 10f, (Active || _hover) ? FontStyle.Bold : FontStyle.Regular))
                    Lz.DrawText(g, Text, f, tc, new RectangleF(0, 0, Width, Height - 4), StringAlignment.Center, StringAlignment.Center);
                if (Active)
                {
                    using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(Width * 0.22f, Height - 4, Width * 0.56f, 3), Lz.Hex(0xF0C26A), Lz.Hex(0x9A6A20), 0f))
                    using (GraphicsPath gp = Lz.Round(new RectangleF(Width * 0.22f, Height - 4, Width * 0.56f, 3), 1.5f))
                        g.FillPath(lb, gp);
                }
                return;
            }
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color tcol;
            if (!Enabled)
            {
                Lz.FillRound(g, r, 6, Lz.Hex(0x141D2C));
                Lz.StrokeRound(g, r, 6, Lz.Hex(0x243149), 1f);
                tcol = Lz.Hex(0x5A6678);
            }
            else if (Kind == BtnKind.Primary)
            {
                Color c1 = _down ? Lz.Hex(0xB97F25) : (_hover ? Lz.Hex(0xFFDD8E) : Lz.Hex(0xE9B455));
                Color c2 = _down ? Lz.Hex(0x8A5A16) : (_hover ? Lz.Hex(0xD79C38) : Lz.Hex(0xB97C25));
                Lz.GradRound(g, r, 6, c1, c2);
                Lz.StrokeRound(g, r, 6, Lz.Hex(0xFFE7AE), 1f);
                tcol = Lz.Hex(0x2A1704);
            }
            else
            {
                Color c1 = _down ? Lz.Hex(0x15243D) : (_hover ? Lz.Hex(0x2B446B) : Lz.Hex(0x1B2C47));
                Color c2 = _down ? Lz.Hex(0x0D1729) : (_hover ? Lz.Hex(0x1E3253) : Lz.Hex(0x111D32));
                Lz.GradRound(g, r, 6, c1, c2);
                Lz.StrokeRound(g, r, 6, _hover ? Lz.Hex(0x628DC8) : Lz.Hex(0x36517B), 1f);
                tcol = Lz.Hex(0xDDE7F6);
            }
            using (Font f = new Font("Microsoft YaHei UI", 9.5f, Kind == BtnKind.Primary ? FontStyle.Bold : FontStyle.Regular))
                Lz.DrawText(g, Text, f, tcol, r, StringAlignment.Center, StringAlignment.Center);
        }
    }

    public class LzCheck : Control
    {
        bool _checked;
        public event EventHandler CheckedChanged;
        public bool Checked { get { return _checked; } set { if (_checked != value) { _checked = value; OnCheckedChanged(); } } }
        public LzCheck()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            TabStop = false;
        }
        void OnCheckedChanged() { Invalidate(); if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty); }
        protected override void OnClick(EventArgs e) { _checked = !_checked; OnCheckedChanged(); base.OnClick(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            RectangleF box = new RectangleF(0.5f, (Height - 18) / 2f, 18, 18);
            if (_checked) Lz.GradRound(g, box, 3.5f, Lz.Hex(0xF3CB78), Lz.Hex(0xB37C28));
            else { Lz.FillRound(g, box, 3.5f, Lz.Hex(0x0A1322)); Lz.StrokeRound(g, box, 3.5f, Lz.Hex(0x4C6489), 1f); }
            if (_checked)
            {
                using (Pen p = new Pen(Lz.Hex(0x2A1704), 2.2f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawLines(p, new PointF[] { new PointF(4.5f, 9.5f), new PointF(8.2f, 13.2f), new PointF(14.2f, 5.2f) });
                }
            }
            using (Font f = new Font("Microsoft YaHei UI", 9f))
                Lz.DrawText(g, Text, f, Enabled ? Lz.Hex(0xD7E3F4) : Lz.Hex(0x5A6678), new RectangleF(24, 0, Width - 24, Height), StringAlignment.Near, StringAlignment.Center);
        }
    }

    public class LzCard : Panel
    {
        public string Caption = "";
        public LzCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Lz.Hex(0x0C1424);
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Lz.Hex(0x080E1A));
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Lz.FillRound(g, r, 10f, Lz.Hex(0x0C1424));
            Lz.StrokeRound(g, r, 10f, Lz.Hex(0x27395A), 1f);
            if (Caption.Length > 0)
            {
                using (SolidBrush b = new SolidBrush(Lz.Hex(0xE9C881))) g.FillRectangle(b, 14, 15, 4, 16);
                using (Font f = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold))
                    Lz.DrawText(g, Caption, f, Lz.Hex(0xE9C881), new RectangleF(26, 9, Width - 40, 28), StringAlignment.Near, StringAlignment.Center);
                using (Pen p = new Pen(Lz.Hex(0x22334F), 1f)) g.DrawLine(p, 16, 36, Width - 16, 36);
            }
        }
    }

    public class BannerBox : Control
    {
        Image _img;
        public Image Image { get { return _img; } set { _img = value; Invalidate(); } }
        public BannerBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Lz.Hex(0x080E1A));
            if (_img != null)
            {
                float sw = _img.Width, sh = _img.Height, tw = Width, th = Height;
                float sc = Math.Max(tw / sw, th / sh);
                float cw = tw / sc, ch = th / sc;
                float sx = (sw - cw) / 2f, sy = (sh - ch) / 2f;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(_img, new RectangleF(0, 0, tw, th), new RectangleF(sx, sy, cw, ch), GraphicsUnit.Pixel);
            }
            RectangleF rr = new RectangleF(Width * 0.42f, 0, Width * 0.58f + 1, Height);
            using (LinearGradientBrush gb = new LinearGradientBrush(rr, Color.FromArgb(0, 6, 11, 22), Color.FromArgb(225, 6, 11, 22), 0f))
                g.FillRectangle(gb, rr);
            RectangleF rt0 = new RectangleF(0, 0, Width, 34);
            using (LinearGradientBrush gb = new LinearGradientBrush(new RectangleF(0, 0, Width, 35), Color.FromArgb(150, 4, 8, 16), Color.FromArgb(0, 4, 8, 16), 90f))
                g.FillRectangle(gb, rt0);
            RectangleF rb = new RectangleF(0, Height - 56, Width, 56);
            using (LinearGradientBrush gb = new LinearGradientBrush(new RectangleF(0, Height - 56, Width, 57), Color.FromArgb(0, 8, 14, 26), Lz.Hex(0x080E1A), 90f))
                g.FillRectangle(gb, rb);
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Far;
                sf.LineAlignment = StringAlignment.Center;
                RectangleF rTitle = new RectangleF(Width - 480, 20, 452, 64);
                using (Font f1 = new Font("Microsoft YaHei UI", 30f, FontStyle.Bold))
                {
                    using (SolidBrush sh = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
                        g.DrawString("60ACT8", f1, sh, new RectangleF(rTitle.X + 3, rTitle.Y + 3, rTitle.Width, rTitle.Height), sf);
                    using (SolidBrush tb = new SolidBrush(Lz.Hex(0xF4D588)))
                        g.DrawString("60ACT8", f1, tb, rTitle, sf);
                }
                using (Font f2 = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold))
                using (SolidBrush tb = new SolidBrush(Lz.Hex(0xDCE8F8)))
                    g.DrawString("一键登录器", f2, tb, new RectangleF(Width - 480, 82, 452, 30), sf);
                using (Font f3 = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular))
                using (SolidBrush tb = new SolidBrush(Lz.Hex(0x9DB3D3)))
                    g.DrawString("经典 60 版本 · 暗夜降临  |  一键开服 · 注册 · 网页GM · 双开 · 内辅 OP·105度", f3, tb, new RectangleF(Width - 700, 112, 672, 22), sf);
            }
            RectangleF rl = new RectangleF(0, Height - 2, Width, 2);
            using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(-1, Height - 2, Width + 2, 2), Lz.Hex(0xE8BE6A), Lz.Hex(0xE8BE6A), 0f))
            {
                ColorBlend cb = new ColorBlend(3);
                cb.Colors = new Color[] { Color.FromArgb(0, 160, 110, 40), Lz.Hex(0xE8BE6A), Color.FromArgb(0, 160, 110, 40) };
                cb.Positions = new float[] { 0f, 0.5f, 1f };
                lb.InterpolationColors = cb;
                g.FillRectangle(lb, rl);
            }
        }
    }

// ============================ 管家弹窗（连发 / 时装分解 / 宠物分解） ============================
    public static class QolUi
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int l, r, t, b; }
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
        [DllImport("dwmapi.dll")]
        static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idlist);

        public static readonly Font FBody = new Font("Microsoft YaHei UI", 9f);
        public static readonly Font FBold = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        public static readonly Font FSmall = new Font("Microsoft YaHei UI", 8.3f);
        public static readonly Font FH2 = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
        public static readonly Font FList = new Font("Microsoft YaHei UI", 8.6f);

        public static readonly Color CText = Lz.Hex(0xE3ECF9);
        public static readonly Color CDim = Lz.Hex(0x9DB0CC);
        public static readonly Color CGray = Lz.Hex(0x8A9CB6);
        public static readonly Color CGold = Lz.Hex(0xFFE2A0);
        public static readonly Color CRed = Lz.Hex(0xFF6E6E);
        public static readonly Color CGreen = Lz.Hex(0x60DC96);
        public static readonly Color CRare = Lz.Hex(0xFFB0E0);
        public static readonly Color CRareText = Lz.Hex(0xFFD6F0);
        public static readonly Color CBlue = Lz.Hex(0xA8CEFF);

        public static void StyleForm(Form f, string title, int w, int h)
        {
            f.Text = title;
            f.Font = FBody;
            f.AutoScaleMode = AutoScaleMode.None;
            f.StartPosition = FormStartPosition.CenterParent;
            f.ClientSize = new Size(w, h);
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.ShowInTaskbar = false;
            f.BackColor = Lz.Hex(0x080E1A);
            f.HandleCreated += delegate { ApplyDarkTitle(f); };
            f.Shown += delegate { ApplyDarkTitle(f); };
        }

        static void ApplyDarkTitle(Form f)
        {
            try
            {
                int v = 1;
                int hr = DwmSetWindowAttribute(f.Handle, 20, ref v, 4);
                if (hr != 0) hr = DwmSetWindowAttribute(f.Handle, 19, ref v, 4);
                MARGINS m = new MARGINS();
                m.l = 0; m.r = 0; m.t = 0; m.b = 1;
                DwmExtendFrameIntoClientArea(f.Handle, ref m);
            }
            catch { }
        }

        public static void DarkScroll(Control c)
        {
            c.HandleCreated += delegate
            {
                try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { }
            };
        }

        public static Label Lbl(Control parent, string text, int x, int y, int w, int h, Color color, Font font)
        {
            Label l = new Label();
            l.Text = text; l.AutoSize = false;
            l.Location = new Point(x, y); l.Size = new Size(w, h);
            l.BackColor = parent.BackColor; l.ForeColor = color;
            l.Font = font ?? FBody;
            l.TextAlign = ContentAlignment.MiddleLeft;
            parent.Controls.Add(l);
            return l;
        }

        public static LzBtn Btn(Control parent, string text, int x, int y, int w, int h, LzBtn.BtnKind kind, EventHandler onClick)
        {
            LzBtn b = new LzBtn();
            b.Kind = kind; b.Text = text;
            b.Location = new Point(x, y); b.Size = new Size(w, h);
            b.BackColor = parent.BackColor;
            b.Click += onClick;
            parent.Controls.Add(b);
            return b;
        }

        public static TextBox Tb(Control parent, string text, int x, int y, int w, int h)
        {
            TextBox tb = new TextBox();
            tb.Text = text;
            tb.Location = new Point(x, y); tb.Size = new Size(w, h);
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.BackColor = Lz.Hex(0x081120);
            tb.ForeColor = Lz.Hex(0xE8F0FC);
            tb.Font = new Font("Microsoft YaHei UI", 9.5f);
            parent.Controls.Add(tb);
            return tb;
        }

        public static ComboBox AccountCombo(Control parent, LauncherConfig cfg, int x, int y, int w)
        {
            ComboBox cb = new ComboBox();
            cb.Location = new Point(x, y); cb.Size = new Size(w, 26);
            cb.DropDownStyle = ComboBoxStyle.DropDown;
            cb.FlatStyle = FlatStyle.Flat;
            cb.BackColor = Lz.Hex(0x081120);
            cb.ForeColor = Lz.Hex(0xE8F0FC);
            cb.Font = new Font("Microsoft YaHei UI", 9.5f);
            cb.DrawMode = DrawMode.OwnerDrawFixed;
            cb.ItemHeight = 20;
            cb.DrawItem += delegate(object s, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                ComboBox c = (ComboBox)s;
                bool sel = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
                using (SolidBrush b = new SolidBrush(sel ? Lz.Hex(0x28486F) : Lz.Hex(0x0A1528))) e.Graphics.FillRectangle(b, e.Bounds);
                using (SolidBrush b = new SolidBrush(Lz.Hex(0xE8F0FC)))
                    e.Graphics.DrawString(c.Items[e.Index].ToString(), e.Font, b, e.Bounds.X + 2, e.Bounds.Y + 2);
            };
            List<string> names = new List<string>();
            AddName(names, cfg.MainAccount);
            AddName(names, cfg.SecondAccount);
            try { foreach (AccountRow r in AccountDb.ListAccounts(Engine.DbPath(cfg))) AddName(names, r.Name); } catch { }
            for (int i = 0; i < names.Count; i++) cb.Items.Add(names[i]);
            if (!string.IsNullOrEmpty(cfg.MainAccount)) cb.Text = cfg.MainAccount;
            else if (cb.Items.Count > 0) cb.Text = cb.Items[0].ToString();
            parent.Controls.Add(cb);
            return cb;
        }

        static void AddName(List<string> list, string n)
        {
            if (string.IsNullOrEmpty(n)) return;
            for (int i = 0; i < list.Count; i++) if (string.Equals(list[i], n, StringComparison.OrdinalIgnoreCase)) return;
            list.Add(n);
        }

        // 暗夜主题列表（自绘表头/行，行高 30，用于装扮/宠物列表）
        public static void StyleList(ListView lv)
        {
            lv.View = View.Details;
            lv.FullRowSelect = true; lv.MultiSelect = false;
            lv.HideSelection = false; lv.BorderStyle = BorderStyle.None;
            lv.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            lv.BackColor = Lz.Hex(0x0A1322);
            lv.ForeColor = Lz.Hex(0xD3DFF1);
            lv.Font = FList;
            lv.OwnerDraw = true;
            ImageList il = new ImageList();
            il.ImageSize = new Size(1, 30);
            il.ColorDepth = ColorDepth.Depth32Bit;
            il.Images.Add(new Bitmap(1, 30));
            lv.SmallImageList = il;
            lv.Tag = il;
            lv.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                using (SolidBrush b = new SolidBrush(Lz.Hex(0x142440))) e.Graphics.FillRectangle(b, e.Bounds);
                using (Pen p = new Pen(Lz.Hex(0x3A5680))) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                using (Font f = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold))
                    TextRenderer.DrawText(e.Graphics, e.Header.Text, f, new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height), Lz.Hex(0xA9C1E4), TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            };
            lv.DrawItem += delegate(object s, DrawListViewItemEventArgs e) { e.DrawDefault = false; };
            lv.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
            {
                bool sel = e.Item.Selected;
                Color bg = sel ? Lz.Hex(0x22406B) : ((e.ItemIndex % 2 == 0) ? Lz.Hex(0x0B1526) : Lz.Hex(0x0E1A2E));
                using (SolidBrush b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
                if (sel && e.ColumnIndex == 0)
                    using (SolidBrush b = new SolidBrush(Lz.Hex(0xE8BE6A))) e.Graphics.FillRectangle(b, new Rectangle(e.Bounds.X, e.Bounds.Y, 3, e.Bounds.Height));
                using (Pen p = new Pen(Lz.Hex(0x17283F))) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                Color fg = sel ? Lz.Hex(0xFFF3D6) : (e.SubItem.ForeColor.IsEmpty ? Lz.Hex(0xD3DFF1) : e.SubItem.ForeColor);
                using (Font f = new Font("Microsoft YaHei UI", 8.6f, e.ColumnIndex == 1 ? FontStyle.Bold : FontStyle.Regular))
                    TextRenderer.DrawText(e.Graphics, e.SubItem.Text, f, new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height), fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            };
            DarkScroll(lv);
        }

        // 让最后一列铺满列表宽度，避免列表头右侧露出系统白色空白区
        public static void SyncListColumns(ListView lv)
        {
            if (lv == null || lv.Columns.Count == 0) return;
            int used = 0;
            for (int i = 0; i < lv.Columns.Count - 1; i++) used += lv.Columns[i].Width;
            int w = lv.ClientSize.Width - used;
            if (w < 100) w = 100;
            if (lv.Columns[lv.Columns.Count - 1].Width != w) lv.Columns[lv.Columns.Count - 1].Width = w;
        }

        public static void Ui(Form f, Action a)
        {
            try
            {
                if (f.IsDisposed || f.Disposing) return;
                if (f.InvokeRequired) f.BeginInvoke(a);
                else a();
            }
            catch { }
        }
    }

    // ---------- FPS 计数板（顶置小窗：读取内辅每秒写入的 qol_fps.txt） ----------
    public class FpsBoardForm : Form
    {
        [DllImport("user32.dll")]
        static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        LauncherConfig _cfg;
        Action<string> _log;
        System.Windows.Forms.Timer _timer;
        Label _lblVal, _lblUnit, _lblStatus;
        int _lastFps = -1;

        public FpsBoardForm(LauncherConfig cfg, Action<string> log)
        {
            _cfg = cfg; _log = log;
            Text = "FPS 计数板";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(236, 92);
            BackColor = Lz.Hex(0x070C16);
            Font = QolUi.FBody;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 24, wa.Top + 24);

            Label title = new Label();
            title.Text = "FPS 计数板"; title.AutoSize = false;
            title.Location = new Point(14, 8); title.Size = new Size(96, 20);
            title.ForeColor = QolUi.CGold; title.Font = QolUi.FSmall; title.BackColor = BackColor;
            title.MouseDown += DragStart; title.MouseMove += delegate { };
            Controls.Add(title);

            Label close = new Label();
            close.Text = "×"; close.AutoSize = false;
            close.Location = new Point(206, 5); close.Size = new Size(22, 22);
            close.TextAlign = ContentAlignment.MiddleCenter;
            close.ForeColor = QolUi.CDim; close.Font = QolUi.FBold; close.BackColor = BackColor;
            close.MouseEnter += delegate { close.ForeColor = QolUi.CGold; };
            close.MouseLeave += delegate { close.ForeColor = QolUi.CDim; };
            close.Click += delegate { Close(); };
            Controls.Add(close);

            _lblVal = new Label();
            _lblVal.Text = "--"; _lblVal.AutoSize = false;
            _lblVal.Location = new Point(16, 30); _lblVal.Size = new Size(132, 50);
            _lblVal.ForeColor = QolUi.CGold; _lblVal.Font = new Font("Consolas", 27f, FontStyle.Bold);
            _lblVal.BackColor = BackColor; _lblVal.TextAlign = ContentAlignment.MiddleLeft;
            _lblVal.MouseDown += DragStart;
            Controls.Add(_lblVal);

            _lblUnit = new Label();
            _lblUnit.Text = "FPS"; _lblUnit.AutoSize = false;
            _lblUnit.Location = new Point(146, 50); _lblUnit.Size = new Size(40, 22);
            _lblUnit.ForeColor = QolUi.CDim; _lblUnit.Font = QolUi.FBold; _lblUnit.BackColor = BackColor;
            _lblUnit.MouseDown += DragStart;
            Controls.Add(_lblUnit);

            _lblStatus = new Label();
            _lblStatus.Text = "等待游戏…"; _lblStatus.AutoSize = false;
            _lblStatus.Location = new Point(100, 10); _lblStatus.Size = new Size(100, 16);
            _lblStatus.TextAlign = ContentAlignment.MiddleRight;
            _lblStatus.ForeColor = QolUi.CGray; _lblStatus.Font = new Font("Microsoft YaHei UI", 7.6f);
            _lblStatus.BackColor = BackColor;
            _lblStatus.MouseDown += DragStart;
            Controls.Add(_lblStatus);

            MouseDown += DragStart;

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 300;
            _timer.Tick += delegate { Poll(); };
            _timer.Start();
            Shown += delegate { Poll(); };
            FormClosed += delegate
            {
                try { _timer.Stop(); _timer.Dispose(); } catch { }
            };
        }

        void DragStart(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, 0xA1, 0x2, 0);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(Lz.Hex(0xB08A4E), 1))
                e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            using (Pen p = new Pen(Lz.Hex(0x1E2C44), 1))
                e.Graphics.DrawLine(p, 1, 29, Width - 2, 29);
            using (SolidBrush b = new SolidBrush(Lz.Hex(0xC89A50)))
            {
                e.Graphics.FillRectangle(b, 0, 0, 3, Height);
                e.Graphics.FillRectangle(b, 0, Height - 2, Width, 2);
            }
        }

        void Poll()
        {
            int fps = -1;
            bool fresh = false;
            try
            {
                string path = Path.Combine(_cfg.ClientDir ?? "", "qol_fps.txt");
                if (File.Exists(path))
                {
                    string s = null;
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (StreamReader sr = new StreamReader(fs, Encoding.ASCII))
                        s = sr.ReadLine();
                    if (!string.IsNullOrEmpty(s))
                    {
                        string[] parts = s.Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        uint tick; int v;
                        if (parts.Length >= 2 && uint.TryParse(parts[0], out tick) && int.TryParse(parts[1], out v))
                        {
                            fps = v;
                            uint age = unchecked((uint)Environment.TickCount - tick);
                            fresh = age <= 3500;
                        }
                    }
                }
            }
            catch { }
            if (fresh && fps >= 0)
            {
                string ns = fps.ToString();
                if (_lblVal.Text != ns)
                {
                    _lblVal.Text = ns;
                    _lblVal.ForeColor = QolUi.CGold;
                }
                if (_lblStatus.Text != "实时 · 游戏内")
                {
                    _lblStatus.Text = "实时 · 游戏内";
                    _lblStatus.ForeColor = QolUi.CGreen;
                }
                if (fps != _lastFps)
                {
                    _lastFps = fps;
                    if (_log != null) _log("FPS 计数板：" + fps);
                }
            }
            else
            {
                if (_lblVal.Text != "--") _lblVal.Text = "--";
                if (_lblStatus.Text != "等待游戏…")
                {
                    _lblStatus.Text = "等待游戏…";
                    _lblStatus.ForeColor = QolUi.CGray;
                }
            }
        }
    }

    // ---------- 连发设置弹窗 ----------
    public class TurboForm : Form
    {
        LauncherConfig _cfg;
        Action<string> _log;
        string _iniPath;
        LzCheck _chkEnable;
        const int SLOTS = 12;
        LzBtn[] _vkBtn = new LzBtn[SLOTS];
        LzBtn[] _clrBtn = new LzBtn[SLOTS];
        TextBox[] _msTb = new TextBox[SLOTS];
        int[] _vk = new int[SLOTS];
        int[] _ms = new int[SLOTS];
        int _capture = -1;
        Label _lblStatus;
        LzBtn _btnReload, _btnSave;

        public TurboForm(LauncherConfig cfg, Action<string> log)
        {
            _cfg = cfg; _log = log;
            _iniPath = Path.Combine(cfg.ClientDir ?? "", "qol.ini");
            QolUi.StyleForm(this, "管家 · 连发设置", 800, 600);
            KeyPreview = true;
            BuildUi();
            LoadIni();
        }

        void BuildUi()
        {
            LzCard card = new LzCard();
            card.Caption = "连发设置 · qol.ini";
            card.Location = new Point(14, 12); card.Size = new Size(772, 478);
            Controls.Add(card);

            _chkEnable = new LzCheck();
            _chkEnable.Text = "启用连发（turbo_enable）";
            _chkEnable.Location = new Point(20, 46); _chkEnable.Size = new Size(250, 24);
            _chkEnable.BackColor = card.BackColor;
            card.Controls.Add(_chkEnable);
            QolUi.Lbl(card, "客户端启动时读取；保存后需重启游戏客户端生效", 300, 46, 452, 24, QolUi.CGray, QolUi.FSmall);

            for (int c = 0; c < 2; c++)
            {
                int x0 = 20 + c * 382;
                QolUi.Lbl(card, "槽位", x0, 76, 52, 20, QolUi.CDim, QolUi.FSmall);
                QolUi.Lbl(card, "连发热键（点按钮后按键盘）", x0 + 56, 76, 204, 20, QolUi.CDim, QolUi.FSmall);
                QolUi.Lbl(card, "间隔(毫秒/击)", x0 + 266, 76, 100, 20, QolUi.CDim, QolUi.FSmall);
            }

            for (int i = 0; i < SLOTS; i++)
            {
                int slot = i;
                int x0 = 20 + (i / 6) * 382;
                int y = 100 + (i % 6) * 46;
                QolUi.Lbl(card, "槽位 " + (i + 1), x0, y, 54, 32, QolUi.CText, QolUi.FBody);
                _vkBtn[i] = QolUi.Btn(card, "未设置", x0 + 56, y, 146, 32, LzBtn.BtnKind.Normal, delegate { BeginCapture(slot); });
                _clrBtn[i] = QolUi.Btn(card, "清除", x0 + 208, y, 50, 32, LzBtn.BtnKind.Normal, delegate { ClearSlot(slot); });
                _msTb[i] = QolUi.Tb(card, "100", x0 + 266, y + 2, 56, 28);
                _msTb[i].TextAlign = HorizontalAlignment.Center;
                _msTb[i].MaxLength = 4;
                QolUi.Lbl(card, "ms", x0 + 328, y, 28, 32, QolUi.CGray, QolUi.FSmall);
            }

            Label info = QolUi.Lbl(card,
                "· 12 键位（左 1–6 / 右 7–12）；支持 F1–F12、字母、数字、符号、方向键、小键盘等；不支持 Ctrl / Shift / Alt 组合键。\r\n" +
                "· 勾选「启用连发」后，已绑定热键的槽位在游戏窗口内按住即自动连点（间隔越小越快）。\r\n" +
                "· 写入 [action] turbo_enable 与 [turbo] slot0..11_vk / slot0..11_ms / slot0..11_on。\r\n" +
                "· 配置文件：" + _iniPath,
                20, 374, 732, 92, QolUi.CDim, QolUi.FSmall);
            info.TextAlign = ContentAlignment.TopLeft;

            _lblStatus = QolUi.Lbl(this, "就绪", 24, 504, 752, 28, QolUi.CGray, QolUi.FSmall);
            _btnReload = QolUi.Btn(this, "重新读取", 532, 544, 112, 36, LzBtn.BtnKind.Normal, delegate { _capture = -1; LoadIni(); });
            _btnSave = QolUi.Btn(this, "保存配置", 654, 544, 124, 36, LzBtn.BtnKind.Primary, delegate { SaveIni(); });
        }

        void LoadIni()
        {
            if (!File.Exists(_iniPath))
            {
                SetStatus("未找到 qol.ini：" + _iniPath + "（请到【设置】页确认客户端目录）", QolUi.CRed);
                for (int i = 0; i < SLOTS; i++) { _vk[i] = 0; _ms[i] = 100; RefreshSlotUi(i); }
                _chkEnable.Checked = false;
                return;
            }
            try
            {
                QolIni ini = QolIni.Load(_iniPath);
                _chkEnable.Checked = ini.Get("action", "turbo_enable", "0") == "1";
                for (int i = 0; i < SLOTS; i++)
                {
                    int v, ms;
                    if (!int.TryParse(ini.Get("turbo", "slot" + i + "_vk", "0"), out v)) v = 0;
                    if (v < 0 || v > 254) v = 0;
                    if (!int.TryParse(ini.Get("turbo", "slot" + i + "_ms", "100"), out ms)) ms = 100;
                    if (ms < 1) ms = 1; if (ms > 2000) ms = 2000;
                    _vk[i] = v; _ms[i] = ms;
                    RefreshSlotUi(i);
                }
                SetStatus("已读取 " + _iniPath, QolUi.CGray);
            }
            catch (Exception ex)
            {
                SetStatus("读取 qol.ini 失败：" + ex.Message, QolUi.CRed);
            }
        }

        void RefreshSlotUi(int i)
        {
            _vkBtn[i].Text = _vk[i] > 0 ? QolApi.VkName(_vk[i]) : "点击设置";
            _clrBtn[i].Enabled = _vk[i] > 0;
            _msTb[i].Text = _ms[i].ToString();
        }

        static bool IsModifierVk(int vk)
        {
            return vk == 16 || vk == 17 || vk == 18 || vk == 91 || vk == 92 || (vk >= 160 && vk <= 165);
        }

        void BeginCapture(int slot)
        {
            _capture = slot;
            _vkBtn[slot].Text = "请按键…";
            SetStatus("请按下要绑定到槽位 " + (slot + 1) + " 的按键（Esc 也可作为热键；不支持修饰键组合）", QolUi.CGold);
            Focus();
        }

        void ClearSlot(int slot)
        {
            if (_capture == slot) _capture = -1;
            _vk[slot] = 0;
            RefreshSlotUi(slot);
            SetStatus("已清除槽位 " + (slot + 1) + " 的热键（尚未保存）", QolUi.CGray);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_capture >= 0)
            {
                int vk = e.KeyValue & 0xFF;
                e.Handled = true; e.SuppressKeyPress = true;
                if (vk < 8 || vk > 254) return;
                if (IsModifierVk(vk))
                {
                    SetStatus("请按单个普通按键（不支持 Ctrl / Shift / Alt / Win 等修饰键）", QolUi.CGold);
                    return;
                }
                if (e.Control || e.Alt || e.Shift)
                {
                    SetStatus("不支持修饰键组合，请松开 Ctrl / Shift / Alt 后单按一个键", QolUi.CGold);
                    return;
                }
                int slot = _capture;
                _capture = -1;
                _vk[slot] = vk;
                _vkBtn[slot].Text = QolApi.VkName(vk);
                _clrBtn[slot].Enabled = true;
                _chkEnable.Checked = true;
                SetStatus("槽位 " + (slot + 1) + " 已绑定 " + QolApi.VkName(vk) + "（尚未保存）", QolUi.CGold);
                return;
            }
            base.OnKeyDown(e);
        }

        void SaveIni()
        {
            if (_capture >= 0)
            {
                SetStatus("当前正在等待按键捕获；请先按下一个键，或点【清除】后再保存", QolUi.CGold);
                return;
            }
            if (!File.Exists(_iniPath))
            {
                string m = "未找到 qol.ini：\r\n" + _iniPath + "\r\n请先到【设置】页确认客户端目录。";
                SetStatus("未找到 qol.ini，未保存", QolUi.CRed);
                MessageBox.Show(this, m, "保存连发配置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            int[] ms = new int[SLOTS];
            for (int i = 0; i < SLOTS; i++)
            {
                if (!int.TryParse(_msTb[i].Text.Trim(), out ms[i]) || ms[i] < 1 || ms[i] > 2000)
                {
                    SetStatus("槽位 " + (i + 1) + " 的间隔需为 1~2000 的整数（毫秒）", QolUi.CRed);
                    _msTb[i].Focus(); _msTb[i].SelectAll();
                    return;
                }
            }
            try
            {
                QolIni ini = QolIni.Load(_iniPath);
                ini.Set("action", "turbo_enable", _chkEnable.Checked ? "1" : "0");
                int bound = 0;
                for (int i = 0; i < SLOTS; i++)
                {
                    ini.Set("turbo", "slot" + i + "_vk", _vk[i].ToString());
                    ini.Set("turbo", "slot" + i + "_ms", ms[i].ToString());
                    ini.Set("turbo", "slot" + i + "_on", _vk[i] > 0 ? "1" : "0");
                    if (_vk[i] > 0) bound++;
                }
                ini.Save(_iniPath);
                string msg = "已保存到 qol.ini（启用=" + (_chkEnable.Checked ? "1" : "0") + "，已绑定 " + bound + " 个槽位）；重启游戏客户端后生效";
                SetStatus(msg, _chkEnable.Checked && bound == 0 ? QolUi.CGold : QolUi.CGreen);
                if (_log != null) _log("连发配置已写入 " + _iniPath + "（" + msg + "）");
            }
            catch (Exception ex)
            {
                SetStatus("保存失败：" + ex.Message, QolUi.CRed);
                MessageBox.Show(this, "保存 qol.ini 失败：\r\n" + ex.Message, "保存连发配置", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void SetStatus(string text, Color c)
        {
            _lblStatus.Text = text;
            _lblStatus.ForeColor = c;
        }
    }

    // ---------- 时装分解弹窗 ----------
    public class AvatarDisjointForm : Form
    {
        const int PAGE = 12;
        LauncherConfig _cfg;
        Action<string> _log;
        AvatarListData _data = new AvatarListData();
        int _page = 0, _sel = -1, _seq = 0;
        bool _busy = false, _filling = false;
        ComboBox _cbAcc;
        ListView _lv;
        Label _lblSummary, _lblPage, _lblStatus, _lblSel, _lblEyes;
        LzBtn _btnRefresh, _btnPrev, _btnNext, _btnSel, _btnRare, _btnHigh, _btnLow;

        public AvatarDisjointForm(LauncherConfig cfg, Action<string> log)
        {
            _cfg = cfg; _log = log;
            QolUi.StyleForm(this, "管家 · 时装分解", 960, 630);
            BuildUi();
            Shown += delegate { RefreshAsync(); };
        }

        void BuildUi()
        {
            LzCard left = new LzCard();
            left.Caption = "装扮栏 · 可分解";
            left.Location = new Point(14, 12); left.Size = new Size(580, 604);
            Controls.Add(left);

            QolUi.Lbl(left, "账号", 16, 44, 36, 26, QolUi.CText, QolUi.FBody);
            _cbAcc = QolUi.AccountCombo(left, _cfg, 54, 44, 172);
            _cbAcc.SelectedIndexChanged += delegate { RefreshAsync(); };
            _btnRefresh = QolUi.Btn(left, "刷新", 484, 42, 80, 30, LzBtn.BtnKind.Normal, delegate { RefreshAsync(); });
            _lblSummary = QolUi.Lbl(left, "尚未读取，点【刷新】读取可分解装扮", 16, 78, 544, 20, QolUi.CGray, QolUi.FSmall);

            _lv = new ListView();
            _lv.Location = new Point(14, 102); _lv.Size = new Size(552, 404);
            QolUi.StyleList(_lv);
            _lv.Columns.Add("位置", 54);
            _lv.Columns.Add("类型", 92);
            _lv.Columns.Add("装扮名称", 406);
            _lv.Resize += delegate { QolUi.SyncListColumns(_lv); };
            _lv.SelectedIndexChanged += delegate
            {
                if (_filling) return;
                _sel = _lv.SelectedIndices.Count > 0 ? _page * PAGE + _lv.SelectedIndices[0] : -1;
                UpdateSelUi();
            };
            left.Controls.Add(_lv);

            _btnPrev = QolUi.Btn(left, "▲ 上页", 16, 516, 92, 28, LzBtn.BtnKind.Normal, delegate { ChangePage(-1); });
            _btnNext = QolUi.Btn(left, "▼ 下页", 114, 516, 92, 28, LzBtn.BtnKind.Normal, delegate { ChangePage(1); });
            _lblPage = QolUi.Lbl(left, "第 1 / 1 页 · 共 0 件", 214, 516, 346, 28, QolUi.CGold, QolUi.FSmall);
            _lblPage.TextAlign = ContentAlignment.MiddleRight;
            _lblStatus = QolUi.Lbl(left, "就绪", 16, 552, 544, 22, QolUi.CGray, QolUi.FSmall);
            QolUi.Lbl(left, "· 列表为服务器实时快照；分解提交后会自动刷新列表", 16, 580, 544, 18, QolUi.CGray, QolUi.FSmall);

            LzCard right = new LzCard();
            right.Caption = "时装分解 · 奖励规则";
            right.Location = new Point(602, 12); right.Size = new Size(344, 604);
            Controls.Add(right);

            QolUi.Lbl(right, "分解消耗该装扮，奖励宇宙之眼 + 灿烂的宇宙灵魂", 20, 40, 308, 20, QolUi.CDim, QolUi.FSmall);
            QolUi.Lbl(right, "【稀有装扮】", 20, 64, 300, 22, QolUi.CRare, QolUi.FBold);
            Label r1 = QolUi.Lbl(right, "80%：20~30 宇宙之眼 + 3 灿烂灵魂\r\n15%：30~40 宇宙之眼 + 4 灿烂灵魂\r\n5%：  40~50 宇宙之眼 + 4 灿烂灵魂",
                20, 86, 308, 58, QolUi.CText, QolUi.FSmall);
            r1.TextAlign = ContentAlignment.TopLeft;
            QolUi.Lbl(right, "【其他装扮】", 20, 148, 300, 22, QolUi.CBlue, QolUi.FBold);
            Label r2 = QolUi.Lbl(right, "80%：10~20 宇宙之眼 + 1 灿烂灵魂\r\n15%：20~25 宇宙之眼 + 2 灿烂灵魂\r\n5%：  25~30 宇宙之眼 + 3 灿烂灵魂",
                20, 170, 308, 58, QolUi.CText, QolUi.FSmall);
            r2.TextAlign = ContentAlignment.TopLeft;

            _lblEyes = QolUi.Lbl(right, "当前拥有：宇宙之眼 ×—\r\n灿烂的宇宙灵魂 ×—", 20, 234, 308, 44, QolUi.CGold, QolUi.FBody);
            _lblEyes.TextAlign = ContentAlignment.TopLeft;
            _lblSel = QolUi.Lbl(right, "已选：请在左侧点选一件装扮", 20, 282, 308, 64, QolUi.CGray, QolUi.FSmall);
            _lblSel.TextAlign = ContentAlignment.TopLeft;

            _btnSel = QolUi.Btn(right, "分解选中装扮", 22, 356, 300, 36, LzBtn.BtnKind.Primary, delegate { OnSelClick(); });
            _btnRare = QolUi.Btn(right, "一键分解稀有装扮（0 件）", 22, 400, 300, 34, LzBtn.BtnKind.Normal, delegate { OnBulkClick(1); });
            _btnHigh = QolUi.Btn(right, "一键分解高级装扮（0 件）", 22, 438, 300, 34, LzBtn.BtnKind.Normal, delegate { OnBulkClick(2); });
            _btnLow = QolUi.Btn(right, "一键分解普通装扮（0 件）", 22, 476, 300, 34, LzBtn.BtnKind.Normal, delegate { OnBulkClick(3); });
            Label note = QolUi.Lbl(right, "· 一键操作均需二次确认；执行结果见游戏聊天栏", 20, 520, 308, 38, QolUi.CGray, QolUi.FSmall);
            note.TextAlign = ContentAlignment.TopLeft;

            UpdateButtons();
            UpdateSelUi();
        }

        void RefreshAsync()
        {
            if (_busy) return;
            string acc = _cbAcc.Text.Trim();
            if (!QolApi.ValidAccount(acc))
            {
                SetStatus("账号格式无效（2~20 位字母/数字/下划线）", QolUi.CRed);
                return;
            }
            _busy = true; _seq++; int seq = _seq;
            _lblSummary.Text = "读取中…"; _lblSummary.ForeColor = QolUi.CGold;
            SetStatus("正在读取账号 " + acc + " 的装扮栏…", QolUi.CGold);
            UpdateButtons();
            Task.Run(delegate
            {
                AvatarListData d = QolApi.FetchAvatars(_cfg, acc);
                QolUi.Ui(this, delegate
                {
                    if (seq != _seq || IsDisposed) return;
                    _busy = false;
                    ApplyData(d, acc);
                });
            });
        }

        void ApplyData(AvatarListData d, string acc)
        {
            if (!d.Ok)
            {
                _data = new AvatarListData();
                _page = 0; _sel = -1;
                _filling = true; _lv.Items.Clear(); _filling = false;
                _lblSummary.Text = "读取失败：" + d.Error;
                _lblSummary.ForeColor = QolUi.CRed;
                _lblEyes.Text = "当前拥有：—";
                _lblPage.Text = "第 1 / 1 页 · 共 0 件";
                SetStatus("读取失败：" + d.Error, QolUi.CRed);
                if (_log != null) _log("时装分解：读取失败 - " + d.Error);
                UpdateSelUi(); UpdateButtons();
                return;
            }
            _data = d; _page = 0; _sel = -1;
            FillPage();
            _lblSummary.Text = "可分解 " + d.Items.Count + " 件 · 已过滤 " + d.Skipped + " 件（锁定 / 不可分解已过滤）";
            _lblSummary.ForeColor = QolUi.CDim;
            _lblEyes.Text = "当前拥有：宇宙之眼 ×" + d.Eyes + "\r\n灿烂的宇宙灵魂 ×" + d.Souls;
            SetStatus("已刷新 · 账号 " + acc + " · " + d.Items.Count + " 件可分解", QolUi.CGreen);
            UpdateSelUi(); UpdateButtons();
        }

        void FillPage()
        {
            _filling = true;
            _lv.BeginUpdate();
            _lv.Items.Clear();
            int pages = Math.Max(1, (_data.Items.Count + PAGE - 1) / PAGE);
            if (_page >= pages) _page = pages - 1;
            if (_page < 0) _page = 0;
            for (int i = _page * PAGE; i < _data.Items.Count && i < (_page + 1) * PAGE; i++)
            {
                AvatarItem it = _data.Items[i];
                ListViewItem row = new ListViewItem(new string[] { it.Slot.ToString("00"), it.Rare != 0 ? "稀有装扮" : "普通装扮", it.Name }, 0);
                row.UseItemStyleForSubItems = false;
                row.SubItems[1].ForeColor = it.Rare != 0 ? QolUi.CRare : QolUi.CBlue;
                row.SubItems[2].ForeColor = it.Rare != 0 ? QolUi.CRareText : QolUi.CText;
                _lv.Items.Add(row);
            }
            _lv.EndUpdate();
            _filling = false;
            int pages2 = Math.Max(1, (_data.Items.Count + PAGE - 1) / PAGE);
            _lblPage.Text = "第 " + (_page + 1) + " / " + pages2 + " 页 · 共 " + _data.Items.Count + " 件";
        }

        void ChangePage(int delta)
        {
            if (_busy) return;
            int pages = Math.Max(1, (_data.Items.Count + PAGE - 1) / PAGE);
            int np = _page + delta;
            if (np < 0) np = 0; if (np >= pages) np = pages - 1;
            if (np == _page) return;
            _page = np; _sel = -1;
            FillPage();
            UpdateSelUi(); UpdateButtons();
        }

        void UpdateSelUi()
        {
            bool has = _sel >= 0 && _sel < _data.Items.Count;
            if (has)
            {
                AvatarItem it = _data.Items[_sel];
                string kind = it.Rare != 0 ? "稀有装扮" : "普通装扮";
                string reward = it.Rare != 0 ? "20~50 宇宙之眼 + 3~4 灿烂灵魂" : "10~30 宇宙之眼 + 1~3 灿烂灵魂";
                _lblSel.Text = "已选：[" + it.Slot.ToString("00") + "] " + it.Name + "\r\n类型：" + kind + "\r\n奖励：" + reward;
                _lblSel.ForeColor = Lz.Hex(0xFFE7AE);
            }
            else
            {
                _lblSel.Text = "已选：请在左侧点选一件装扮";
                _lblSel.ForeColor = QolUi.CGray;
            }
            UpdateButtons();
        }

        void UpdateButtons()
        {
            _btnRefresh.Enabled = !_busy;
            _cbAcc.Enabled = !_busy;
            _lv.Enabled = !_busy;
            _btnSel.Enabled = !_busy && _sel >= 0 && _sel < _data.Items.Count;
            _btnRare.Enabled = !_busy && _data.Ok && _data.RareCount > 0;
            _btnHigh.Enabled = !_busy && _data.Ok && _data.HighCount > 0;
            _btnLow.Enabled = !_busy && _data.Ok && _data.LowCount > 0;
            _btnPrev.Enabled = !_busy && _page > 0;
            _btnNext.Enabled = !_busy && (_page + 1) * PAGE < _data.Items.Count;
            _btnRare.Text = "一键分解稀有装扮（" + _data.RareCount + " 件）";
            _btnHigh.Text = "一键分解高级装扮（" + _data.HighCount + " 件）";
            _btnLow.Text = "一键分解普通装扮（" + _data.LowCount + " 件）";
            _btnRare.Invalidate(); _btnHigh.Invalidate(); _btnLow.Invalidate();
        }

        void OnSelClick()
        {
            if (_busy || _sel < 0 || _sel >= _data.Items.Count) return;
            AvatarItem it = _data.Items[_sel];
            string reward = it.Rare != 0 ? "20~50 宇宙之眼 + 3~4 灿烂的宇宙灵魂" : "10~30 宇宙之眼 + 1~3 灿烂的宇宙灵魂";
            string msg = "确认分解该装扮？\r\n\r\n· 分解对象：[" + it.Slot.ToString("00") + "] " + it.Name +
                "\r\n· 奖励：" + reward + "\r\n· 分解后该装扮将被消耗，不可撤销";
            if (MessageBox.Show(this, msg, "确认分解", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            SubmitAsync("分解选中[" + it.Slot.ToString("00") + "] " + it.Name, delegate { return QolApi.AvatarDisjoint(_cfg, _cbAcc.Text.Trim(), it); });
        }

        void OnBulkClick(int mode)
        {
            if (_busy) return;
            string modeName, label, reward, title;
            int cnt;
            if (mode == 1)
            {
                modeName = "disj_rare"; label = "稀有装扮"; cnt = _data.RareCount;
                reward = "每件：20~50 宇宙之眼 + 3~4 灿烂的宇宙灵魂（80/15/5 档）";
                title = "确认一键分解稀有装扮？";
            }
            else if (mode == 2)
            {
                modeName = "disj_high"; label = "高级装扮"; cnt = _data.HighCount;
                reward = "每件：10~30 宇宙之眼 + 1~3 灿烂的宇宙灵魂（80/15/5 档）";
                title = "确认一键分解高级装扮？";
            }
            else
            {
                modeName = "disj_normal"; label = "普通装扮"; cnt = _data.LowCount;
                reward = "每件：10~30 宇宙之眼 + 1~3 灿烂的宇宙灵魂（80/15/5 档）";
                title = "确认一键分解普通装扮？";
            }
            if (cnt <= 0) return;
            string msg = title + "\r\n\r\n· 对象：装扮栏中全部 " + cnt + " 件可分解的" + label +
                "\r\n· " + reward + "\r\n· 处理后这些装扮直接消失，不可撤销";
            if (MessageBox.Show(this, msg, "确认一键分解", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            string modeCopy = modeName, labelCopy = label;
            SubmitAsync("一键分解" + labelCopy + "（" + cnt + " 件）", delegate { return QolApi.AvatarBulk(_cfg, _cbAcc.Text.Trim(), modeCopy); });
        }

        void SubmitAsync(string what, Func<QolActionResult> fn)
        {
            string acc = _cbAcc.Text.Trim();
            _busy = true; UpdateButtons();
            SetStatus("正在提交：" + what + " …", QolUi.CGold);
            Task.Run(delegate
            {
                QolActionResult r = fn();
                QolUi.Ui(this, delegate
                {
                    if (IsDisposed) return;
                    if (!r.Ok)
                    {
                        _busy = false; UpdateButtons();
                        string m = "提交失败：" + r.Error;
                        SetStatus(m, QolUi.CRed);
                        if (_log != null) _log("时装分解：" + what + "失败 - " + r.Error);
                        MessageBox.Show(this, m, "提交失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (_log != null) _log("时装分解：" + what + "已提交（账号 " + acc + "），等待结果并刷新列表");
                    SetStatus("已提交，奖励结果见游戏聊天栏；正在刷新列表…", QolUi.CGold);
                    Task.Run(delegate
                    {
                        Thread.Sleep(1700);
                        QolUi.Ui(this, delegate
                        {
                            if (IsDisposed) return;
                            _busy = false;
                            RefreshAsync();
                        });
                    });
                });
            });
        }

        void SetStatus(string text, Color c)
        {
            _lblStatus.Text = text;
            _lblStatus.ForeColor = c;
        }
    }

    // ---------- 宠物分解（游戏内称「宠物转化」）弹窗 ----------
    public class PetConvertForm : Form
    {
        const int PAGE = 12;
        LauncherConfig _cfg;
        Action<string> _log;
        PetListData _data = new PetListData();
        int _page = 0, _sel = -1, _seq = 0;
        bool _busy = false, _filling = false;
        ComboBox _cbAcc;
        ListView _lv;
        Label _lblSummary, _lblPage, _lblStatus, _lblSel, _lblSouls;
        LzBtn _btnRefresh, _btnPrev, _btnNext, _btnSel, _btnRare, _btnHigh;

        public PetConvertForm(LauncherConfig cfg, Action<string> log)
        {
            _cfg = cfg; _log = log;
            QolUi.StyleForm(this, "管家 · 宠物分解（宠物转化）", 960, 630);
            BuildUi();
            Shown += delegate { RefreshAsync(); };
        }

        static string KindText(PetItem it)
        {
            bool rare = it.Rarity >= 2;
            if (rare) return it.Egg != 0 ? "稀有·宠物蛋" : "稀有·宠物";
            return it.Egg != 0 ? "高级·宠物蛋" : "高级·宠物";
        }

        static string RangeShort(PetItem it)
        {
            bool rare = it.Rarity >= 2, egg = it.Egg != 0;
            if (rare && egg) return "80% 10~12 / 20% 13~15";
            if (rare) return "80% 8~10 / 20% 11~13";
            if (egg) return "80% 5~7 / 20% 8~10";
            return "80% 3~5 / 20% 6~8";
        }

        static string RangeText(PetItem it)
        {
            bool rare = it.Rarity >= 2, egg = it.Egg != 0;
            if (rare && egg) return "10~15 灿烂的宇宙灵魂（80% 10~12 / 20% 13~15）";
            if (rare) return "8~13 灿烂的宇宙灵魂（80% 8~10 / 20% 11~13）";
            if (egg) return "5~10 灿烂的宇宙灵魂（80% 5~7 / 20% 8~10）";
            return "3~8 灿烂的宇宙灵魂（80% 3~5 / 20% 6~8）";
        }

        void BuildUi()
        {
            LzCard left = new LzCard();
            left.Caption = "宠物栏 · 可分解（转化）";
            left.Location = new Point(14, 12); left.Size = new Size(580, 604);
            Controls.Add(left);

            QolUi.Lbl(left, "账号", 16, 44, 36, 26, QolUi.CText, QolUi.FBody);
            _cbAcc = QolUi.AccountCombo(left, _cfg, 54, 44, 172);
            _cbAcc.SelectedIndexChanged += delegate { RefreshAsync(); };
            _btnRefresh = QolUi.Btn(left, "刷新", 484, 42, 80, 30, LzBtn.BtnKind.Normal, delegate { RefreshAsync(); });
            _lblSummary = QolUi.Lbl(left, "尚未读取，点【刷新】读取可分解宠物", 16, 78, 544, 20, QolUi.CGray, QolUi.FSmall);

            _lv = new ListView();
            _lv.Location = new Point(14, 102); _lv.Size = new Size(552, 404);
            QolUi.StyleList(_lv);
            _lv.Columns.Add("位置", 54);
            _lv.Columns.Add("类型", 118);
            _lv.Columns.Add("宠物名称", 380);
            _lv.Resize += delegate { QolUi.SyncListColumns(_lv); };
            _lv.SelectedIndexChanged += delegate
            {
                if (_filling) return;
                _sel = _lv.SelectedIndices.Count > 0 ? _page * PAGE + _lv.SelectedIndices[0] : -1;
                UpdateSelUi();
            };
            left.Controls.Add(_lv);

            _btnPrev = QolUi.Btn(left, "▲ 上页", 16, 516, 92, 28, LzBtn.BtnKind.Normal, delegate { ChangePage(-1); });
            _btnNext = QolUi.Btn(left, "▼ 下页", 114, 516, 92, 28, LzBtn.BtnKind.Normal, delegate { ChangePage(1); });
            _lblPage = QolUi.Lbl(left, "第 1 / 1 页 · 共 0 只", 214, 516, 346, 28, QolUi.CGold, QolUi.FSmall);
            _lblPage.TextAlign = ContentAlignment.MiddleRight;
            _lblStatus = QolUi.Lbl(left, "就绪", 16, 552, 544, 22, QolUi.CGray, QolUi.FSmall);
            QolUi.Lbl(left, "· 限时 / 胶囊 / 已锁定 / 无法识别的宠物已自动过滤；提交后自动刷新", 16, 580, 544, 18, QolUi.CGray, QolUi.FSmall);

            LzCard right = new LzCard();
            right.Caption = "宠物分解 · 奖励规则";
            right.Location = new Point(602, 12); right.Size = new Size(344, 604);
            Controls.Add(right);

            QolUi.Lbl(right, "游戏内称「宠物转化」：消耗宠物，换取灿烂的宇宙灵魂", 20, 40, 308, 20, QolUi.CDim, QolUi.FSmall);
            QolUi.Lbl(right, "【稀有宠物蛋】", 20, 64, 300, 20, QolUi.CRare, QolUi.FBold);
            QolUi.Lbl(right, "80%：10~12　/　20%：13~15", 20, 84, 308, 18, QolUi.CText, QolUi.FSmall);
            QolUi.Lbl(right, "【稀有宠物】", 20, 106, 300, 20, QolUi.CRare, QolUi.FBold);
            QolUi.Lbl(right, "80%：8~10　/　20%：11~13", 20, 126, 308, 18, QolUi.CText, QolUi.FSmall);
            QolUi.Lbl(right, "【高级宠物蛋】", 20, 148, 300, 20, QolUi.CBlue, QolUi.FBold);
            QolUi.Lbl(right, "80%：5~7　/　20%：8~10", 20, 168, 308, 18, QolUi.CText, QolUi.FSmall);
            QolUi.Lbl(right, "【高级宠物】", 20, 190, 300, 20, QolUi.CBlue, QolUi.FBold);
            QolUi.Lbl(right, "80%：3~5　/　20%：6~8", 20, 210, 308, 18, QolUi.CText, QolUi.FSmall);
            QolUi.Lbl(right, "※ 名称不含「宠物蛋」按宠物档（蛋档 -2）", 20, 232, 308, 18, QolUi.CGray, QolUi.FSmall);
            _lblSouls = QolUi.Lbl(right, "当前拥有：灿烂的宇宙灵魂 ×—", 20, 254, 308, 22, QolUi.CGold, QolUi.FBody);
            _lblSel = QolUi.Lbl(right, "已选：请在左侧点选一只宠物", 20, 282, 308, 72, QolUi.CGray, QolUi.FSmall);
            _lblSel.TextAlign = ContentAlignment.TopLeft;

            _btnSel = QolUi.Btn(right, "分解选中宠物", 22, 362, 300, 36, LzBtn.BtnKind.Primary, delegate { OnSelClick(); });
            _btnRare = QolUi.Btn(right, "一键分解稀有宠物（0 只）", 22, 408, 300, 34, LzBtn.BtnKind.Normal, delegate { OnBulkClick(1); });
            _btnHigh = QolUi.Btn(right, "一键分解高级宠物（0 只）", 22, 446, 300, 34, LzBtn.BtnKind.Normal, delegate { OnBulkClick(2); });
            Label note = QolUi.Lbl(right, "· 一键操作均需二次确认；执行结果见游戏聊天栏", 20, 492, 308, 38, QolUi.CGray, QolUi.FSmall);
            note.TextAlign = ContentAlignment.TopLeft;

            UpdateButtons();
            UpdateSelUi();
        }

        void RefreshAsync()
        {
            if (_busy) return;
            string acc = _cbAcc.Text.Trim();
            if (!QolApi.ValidAccount(acc))
            {
                SetStatus("账号格式无效（2~20 位字母/数字/下划线）", QolUi.CRed);
                return;
            }
            _busy = true; _seq++; int seq = _seq;
            _lblSummary.Text = "读取中…"; _lblSummary.ForeColor = QolUi.CGold;
            SetStatus("正在读取账号 " + acc + " 的宠物栏…", QolUi.CGold);
            UpdateButtons();
            Task.Run(delegate
            {
                PetListData d = QolApi.FetchPets(_cfg, acc);
                QolUi.Ui(this, delegate
                {
                    if (seq != _seq || IsDisposed) return;
                    _busy = false;
                    ApplyData(d, acc);
                });
            });
        }

        void ApplyData(PetListData d, string acc)
        {
            if (!d.Ok)
            {
                _data = new PetListData();
                _page = 0; _sel = -1;
                _filling = true; _lv.Items.Clear(); _filling = false;
                _lblSummary.Text = "读取失败：" + d.Error;
                _lblSummary.ForeColor = QolUi.CRed;
                _lblSouls.Text = "当前拥有：灿烂的宇宙灵魂 ×—";
                _lblPage.Text = "第 1 / 1 页 · 共 0 只";
                SetStatus("读取失败：" + d.Error, QolUi.CRed);
                if (_log != null) _log("宠物分解：读取失败 - " + d.Error);
                UpdateSelUi(); UpdateButtons();
                return;
            }
            _data = d; _page = 0; _sel = -1;
            FillPage();
            _lblSummary.Text = "可分解 " + d.Items.Count + " 只 · 已过滤 " + d.Skipped + " 只（限时 / 胶囊 / 锁定已过滤）";
            _lblSummary.ForeColor = QolUi.CDim;
            _lblSouls.Text = "当前拥有：灿烂的宇宙灵魂 ×" + d.Souls;
            SetStatus("已刷新 · 账号 " + acc + " · " + d.Items.Count + " 只可分解", QolUi.CGreen);
            UpdateSelUi(); UpdateButtons();
        }

        void FillPage()
        {
            _filling = true;
            _lv.BeginUpdate();
            _lv.Items.Clear();
            int pages = Math.Max(1, (_data.Items.Count + PAGE - 1) / PAGE);
            if (_page >= pages) _page = pages - 1;
            if (_page < 0) _page = 0;
            for (int i = _page * PAGE; i < _data.Items.Count && i < (_page + 1) * PAGE; i++)
            {
                PetItem it = _data.Items[i];
                Color kc = it.Rarity >= 2 ? QolUi.CRare : QolUi.CBlue;
                ListViewItem row = new ListViewItem(new string[] { it.Slot.ToString("00"), KindText(it), it.Name }, 0);
                row.UseItemStyleForSubItems = false;
                row.SubItems[1].ForeColor = kc;
                row.SubItems[2].ForeColor = it.Rarity >= 2 ? QolUi.CRareText : QolUi.CText;
                _lv.Items.Add(row);
            }
            _lv.EndUpdate();
            _filling = false;
            int pages2 = Math.Max(1, (_data.Items.Count + PAGE - 1) / PAGE);
            _lblPage.Text = "第 " + (_page + 1) + " / " + pages2 + " 页 · 共 " + _data.Items.Count + " 只";
        }

        void ChangePage(int delta)
        {
            if (_busy) return;
            int pages = Math.Max(1, (_data.Items.Count + PAGE - 1) / PAGE);
            int np = _page + delta;
            if (np < 0) np = 0; if (np >= pages) np = pages - 1;
            if (np == _page) return;
            _page = np; _sel = -1;
            FillPage();
            UpdateSelUi(); UpdateButtons();
        }

        void UpdateSelUi()
        {
            bool has = _sel >= 0 && _sel < _data.Items.Count;
            if (has)
            {
                PetItem it = _data.Items[_sel];
                _lblSel.Text = "已选：[" + it.Slot.ToString("00") + "] " + it.Name + "\r\n类型：" + KindText(it) + "\r\n奖励：" + RangeShort(it) + " 灿烂灵魂";
                _lblSel.ForeColor = Lz.Hex(0xFFE7AE);
            }
            else
            {
                _lblSel.Text = "已选：请在左侧点选一只宠物";
                _lblSel.ForeColor = QolUi.CGray;
            }
            UpdateButtons();
        }

        void UpdateButtons()
        {
            _btnRefresh.Enabled = !_busy;
            _cbAcc.Enabled = !_busy;
            _lv.Enabled = !_busy;
            _btnSel.Enabled = !_busy && _sel >= 0 && _sel < _data.Items.Count;
            _btnRare.Enabled = !_busy && _data.Ok && _data.RareCount > 0;
            _btnHigh.Enabled = !_busy && _data.Ok && _data.HighCount > 0;
            _btnPrev.Enabled = !_busy && _page > 0;
            _btnNext.Enabled = !_busy && (_page + 1) * PAGE < _data.Items.Count;
            _btnRare.Text = "一键分解稀有宠物（" + _data.RareCount + " 只）";
            _btnHigh.Text = "一键分解高级宠物（" + _data.HighCount + " 只）";
            _btnRare.Invalidate(); _btnHigh.Invalidate();
        }

        void OnSelClick()
        {
            if (_busy || _sel < 0 || _sel >= _data.Items.Count) return;
            PetItem it = _data.Items[_sel];
            string msg = "确认分解该宠物？\r\n\r\n· 分解对象：[" + it.Slot.ToString("00") + "] " + it.Name + "（" + KindText(it) + "）" +
                "\r\n· 奖励：" + RangeText(it) + "\r\n· 分解后该宠物将被消耗，不可撤销";
            if (MessageBox.Show(this, msg, "确认分解", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            SubmitAsync("分解选中[" + it.Slot.ToString("00") + "] " + it.Name, delegate { return QolApi.PetConvert(_cfg, _cbAcc.Text.Trim(), it); });
        }

        void OnBulkClick(int mode)
        {
            if (_busy) return;
            string modeName, label, range, title;
            int cnt;
            if (mode == 1)
            {
                modeName = "rare"; label = "稀有宠物"; cnt = _data.RareCount;
                range = "每只：稀有宠物蛋 10~15、稀有宠物 8~13 灿烂灵魂（80/20 档）";
                title = "确认一键分解稀有宠物？";
            }
            else
            {
                modeName = "high"; label = "高级宠物"; cnt = _data.HighCount;
                range = "每只：高级宠物蛋 5~10、高级宠物 3~8 灿烂灵魂（80/20 档）";
                title = "确认一键分解高级宠物？";
            }
            if (cnt <= 0) return;
            string msg = title + "\r\n\r\n· 对象：宠物栏中全部 " + cnt + " 只可分解的" + label +
                "\r\n· " + range + "\r\n· 处理后这些宠物直接消失，不可撤销";
            if (MessageBox.Show(this, msg, "确认一键分解", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            string modeCopy = modeName, labelCopy = label;
            SubmitAsync("一键分解" + labelCopy + "（" + cnt + " 只）", delegate { return QolApi.PetBulk(_cfg, _cbAcc.Text.Trim(), modeCopy); });
        }

        void SubmitAsync(string what, Func<QolActionResult> fn)
        {
            string acc = _cbAcc.Text.Trim();
            _busy = true; UpdateButtons();
            SetStatus("正在提交：" + what + " …", QolUi.CGold);
            Task.Run(delegate
            {
                QolActionResult r = fn();
                QolUi.Ui(this, delegate
                {
                    if (IsDisposed) return;
                    if (!r.Ok)
                    {
                        _busy = false; UpdateButtons();
                        string m = "提交失败：" + r.Error;
                        SetStatus(m, QolUi.CRed);
                        if (_log != null) _log("宠物分解：" + what + "失败 - " + r.Error);
                        MessageBox.Show(this, m, "提交失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (_log != null) _log("宠物分解：" + what + "已提交（账号 " + acc + "），等待结果并刷新列表");
                    SetStatus("已提交，奖励结果见游戏聊天栏；正在刷新列表…", QolUi.CGold);
                    Task.Run(delegate
                    {
                        Thread.Sleep(1700);
                        QolUi.Ui(this, delegate
                        {
                            if (IsDisposed) return;
                            _busy = false;
                            RefreshAsync();
                        });
                    });
                });
            });
        }

        void SetStatus(string text, Color c)
        {
            _lblStatus.Text = text;
            _lblStatus.ForeColor = c;
        }
    }

// ---------- 图鉴词典弹窗（s276c：由管家移植到一键登录器） ----------
    public class CatEq
    {
        public int Id, Lv, Rarity, Dura, Weight, Price, Grade;
        public string Name = "", Part = "", Job = "", Mat = "", Attrs = "";
    }

    public class CatColl
    {
        public int Id, Rarity;
        public string Name = "", Slots = "", Attrs = "";
    }

    public class CatalogDetailPanel : Panel
    {
        string _title = "", _rarName = "", _meta1 = "", _meta2 = "", _section = "", _empty = "";
        Color _rarColor = Color.Empty;
        List<string> _attrs = new List<string>();
        bool _has;
        static readonly Color CText = Lz.Hex(0xE3ECF9);
        static readonly Color CDim = Lz.Hex(0x9DB0CC);
        static readonly Color CGold = Lz.Hex(0xFFE2A0);

        public CatalogDetailPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Lz.Hex(0x0A1322);
        }

        public void ShowEq(CatEq r)
        {
            _has = true;
            _title = r.Name;
            _rarName = CatalogForm.RarName(r.Rarity);
            _rarColor = CatalogForm.RarityColor(r.Rarity);
            _meta1 = "ID " + r.Id + " · 部位 " + r.Part + " · 等级 " + (r.Lv > 0 ? r.Lv.ToString() : "—");
            double kg = r.Weight / 1000.0;
            _meta2 = "职业 " + r.Job + " · 耐久 " + r.Dura + " · 重量 " + kg.ToString("0.0") + "kg · 售价 " + r.Price;
            _section = "装备属性（品级基准值）";
            SetAttrs(r.Attrs);
            Invalidate();
        }

        public void ShowColl(CatColl r, bool card)
        {
            _has = true;
            _title = r.Name;
            _rarName = CatalogForm.RarName(r.Rarity);
            _rarColor = CatalogForm.RarityColor(r.Rarity);
            _meta1 = "ID " + r.Id;
            _meta2 = (card && !string.IsNullOrEmpty(r.Slots)) ? ("可附魔部位 " + r.Slots) : "";
            _section = card ? "卡片附魔属性" : "宠物属性";
            SetAttrs(r.Attrs);
            Invalidate();
        }

        public void ShowEmpty(string msg)
        {
            _has = false;
            _empty = msg;
            _attrs.Clear();
            Invalidate();
        }

        // 去掉 qol_db.txt 里未翻译的 explain_xxxxx 占位键，列表预览与详情共用
        public static string CleanAttrs(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string[] parts = s.Split(new char[] { ';', '；', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            List<string> keep = new List<string>();
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim();
                if (t.Length == 0) continue;
                if (t.StartsWith("explain_", StringComparison.OrdinalIgnoreCase)) continue;
                keep.Add(t);
            }
            return string.Join("；", keep.ToArray());
        }

        void SetAttrs(string s)
        {
            _attrs.Clear();
            if (string.IsNullOrEmpty(s)) return;
            string[] parts = s.Split(new char[] { ';', '；', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim();
                if (t.Length == 0) continue;
                if (t.StartsWith("explain_", StringComparison.OrdinalIgnoreCase)) continue;
                _attrs.Add(t);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            using (Pen p = new Pen(Lz.Hex(0xB08A4E), 1))
                g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            using (Pen p = new Pen(Lz.Hex(0x2A3F5E), 1))
                g.DrawRectangle(p, 3, 3, Width - 7, Height - 7);

            if (!_has)
            {
                using (Font tf = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold))
                    TextRenderer.DrawText(g, "图鉴详情", tf, new Rectangle(18, 16, Width - 36, 26), CGold, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                using (Font f = new Font("Microsoft YaHei UI", 9f))
                    TextRenderer.DrawText(g, string.IsNullOrEmpty(_empty) ? "请在左侧选择一项" : _empty, f,
                        new Rectangle(18, Height / 2 - 20, Width - 36, 40), CDim,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }

            Color titleCol = _rarColor.IsEmpty ? CText : _rarColor;
            using (Font tf = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold))
                TextRenderer.DrawText(g, _title, tf, new Rectangle(18, 16, Width - 36, 28), titleCol,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            // 品级徽章
            Rectangle badge = new Rectangle(18, 52, 76, 22);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(46, titleCol)))
                g.FillRectangle(b, badge);
            using (Pen p = new Pen(titleCol, 1))
                g.DrawRectangle(p, badge.X, badge.Y, badge.Width - 1, badge.Height - 1);
            using (Font bf = new Font("Microsoft YaHei UI", 8.6f, FontStyle.Bold))
                TextRenderer.DrawText(g, _rarName, bf, badge, titleCol, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            using (Font mf = new Font("Microsoft YaHei UI", 9f))
            {
                TextRenderer.DrawText(g, _meta1, mf, new Rectangle(18, 84, Width - 36, 22), CText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                if (!string.IsNullOrEmpty(_meta2))
                    TextRenderer.DrawText(g, _meta2, mf, new Rectangle(18, 108, Width - 36, 22), CDim,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            using (Pen p = new Pen(Lz.Hex(0x33496A), 1))
                g.DrawLine(p, 16, 138, Width - 16, 138);
            using (Font sf = new Font("Microsoft YaHei UI", 9.6f, FontStyle.Bold))
                TextRenderer.DrawText(g, _section, sf, new Rectangle(18, 146, Width - 36, 24), CGold,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            GraphicsState st = g.Save();
            g.SetClip(new Rectangle(4, 172, Width - 8, Height - 178));
            int y = 178;
            using (Font af = new Font("Microsoft YaHei UI", 9f))
            using (SolidBrush dot = new SolidBrush(Lz.Hex(0xE9B455)))
            {
                for (int i = 0; i < _attrs.Count; i++)
                {
                    string line = _attrs[i];
                    g.FillRectangle(dot, 20, y + 7, 5, 5);
                    Size sz = TextRenderer.MeasureText(g, line, af, new Size(Width - 52, 2000),
                        TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
                    int h = Math.Max(21, sz.Height + 2);
                    TextRenderer.DrawText(g, line, af, new Rectangle(32, y, Width - 52, h), CText,
                        TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.TextBoxControl);
                    y += h + 5;
                    if (y > Height - 12) break;
                }
            }
            g.Restore(st);
        }
    }

    public class CatalogForm : Form
    {
        LauncherConfig _cfg;
        Action<string> _log;
        List<CatEq> _eq = new List<CatEq>();
        List<CatColl> _cards = new List<CatColl>();
        List<CatColl> _pets = new List<CatColl>();
        List<int> _eqView = new List<int>();
        List<int> _cardView = new List<int>();
        List<int> _petView = new List<int>();
        List<string> _mats = new List<string>();
        bool _loading;
        int _page = 0;
        bool _dbOk;

        static readonly string[] RarNames = { "全部", "普通", "高级", "稀有", "神器", "史诗", "勇者" };
        static readonly string[] PartNames = { "全部", "武器", "上衣", "下装", "鞋", "护肩", "腰带", "戒指", "项链", "手镯", "称号", "异界·红", "异界·蓝", "异界·绿" };

        LzBtn _tabEq, _tabCard, _tabPet, _btnRefresh;
        Label _lblCount, _lblEmpty, _lblInfo, _lblSrc;
        Panel _pnlEq, _pnlColl;
        TextBox _tbEqName, _tbEqLv0, _tbEqLv1, _tbName;
        ComboBox _cbPart, _cbEqRar, _cbMat, _cbRar;
        ListView _lv;
        CatalogDetailPanel _detail;

        public static string RarName(int rarity)
        {
            if (rarity < 0 || rarity >= 6) return "—";
            return RarNames[rarity + 1];
        }

        public static Color RarityColor(int rarity)
        {
            switch (rarity)
            {
                case 0: return Color.FromArgb(240, 240, 240);
                case 1: return Color.FromArgb(84, 170, 255);
                case 2: return Color.FromArgb(196, 112, 255);
                case 3: return Color.FromArgb(255, 132, 200);
                case 4: return Color.FromArgb(255, 200, 64);
                case 5: return Color.FromArgb(255, 84, 72);
            }
            return Color.FromArgb(200, 200, 200);
        }

        public CatalogForm(LauncherConfig cfg, Action<string> log)
        {
            _cfg = cfg; _log = log;
            QolUi.StyleForm(this, "图鉴词典 · 60ACT8", 1130, 700);

            _tabEq = QolUi.Btn(this, "装备", 14, 10, 92, 32, LzBtn.BtnKind.Tab, delegate { SetPage(0); });
            _tabCard = QolUi.Btn(this, "卡片", 110, 10, 92, 32, LzBtn.BtnKind.Tab, delegate { SetPage(1); });
            _tabPet = QolUi.Btn(this, "宠物", 206, 10, 92, 32, LzBtn.BtnKind.Tab, delegate { SetPage(2); });
            _tabEq.Active = true;

            _lblCount = QolUi.Lbl(this, "", 700, 14, 300, 24, QolUi.CGold, QolUi.FBody);
            _lblCount.TextAlign = ContentAlignment.MiddleRight;

            _btnRefresh = QolUi.Btn(this, "刷新数据", 1018, 12, 96, 28, LzBtn.BtnKind.Normal, delegate { LoadDb(); ApplyFilters(); });

            Panel line = new Panel();
            line.Location = new Point(14, 47); line.Size = new Size(1102, 1);
            line.BackColor = Lz.Hex(0x2A3F5E);
            Controls.Add(line);

            // 装备筛选行
            _pnlEq = new Panel();
            _pnlEq.Location = new Point(14, 54); _pnlEq.Size = new Size(1100, 34);
            _pnlEq.BackColor = BackColor;
            Controls.Add(_pnlEq);
            QolUi.Lbl(_pnlEq, "名称", 0, 4, 36, 24, QolUi.CGold, QolUi.FBody);
            _tbEqName = QolUi.Tb(_pnlEq, "", 38, 3, 150, 24);
            _tbEqName.MaxLength = 32;
            QolUi.Lbl(_pnlEq, "部位", 200, 4, 36, 24, QolUi.CGold, QolUi.FBody);
            _cbPart = MakeCombo(_pnlEq, 240, 3, 84);
            QolUi.Lbl(_pnlEq, "等级", 336, 4, 36, 24, QolUi.CGold, QolUi.FBody);
            _tbEqLv0 = QolUi.Tb(_pnlEq, "", 374, 3, 40, 24); _tbEqLv0.MaxLength = 3;
            QolUi.Lbl(_pnlEq, "~", 416, 4, 14, 24, QolUi.CGold, QolUi.FBody).TextAlign = ContentAlignment.MiddleCenter;
            _tbEqLv1 = QolUi.Tb(_pnlEq, "", 432, 3, 40, 24); _tbEqLv1.MaxLength = 3;
            QolUi.Lbl(_pnlEq, "品级", 484, 4, 36, 24, QolUi.CGold, QolUi.FBody);
            _cbEqRar = MakeCombo(_pnlEq, 524, 3, 72);
            QolUi.Lbl(_pnlEq, "材质", 608, 4, 36, 24, QolUi.CGold, QolUi.FBody);
            _cbMat = MakeCombo(_pnlEq, 648, 3, 96);
            QolUi.Btn(_pnlEq, "重置", 756, 2, 64, 26, LzBtn.BtnKind.Normal, delegate { ResetEqFilter(); });

            _cbPart.Items.AddRange(PartNames);
            _cbEqRar.Items.AddRange(RarNames);
            _cbPart.SelectedIndex = 0;
            _cbEqRar.SelectedIndex = 0;

            // 卡片 / 宠物筛选行
            _pnlColl = new Panel();
            _pnlColl.Location = new Point(14, 54); _pnlColl.Size = new Size(1100, 34);
            _pnlColl.BackColor = BackColor; _pnlColl.Visible = false;
            Controls.Add(_pnlColl);
            QolUi.Lbl(_pnlColl, "名称", 0, 4, 36, 24, QolUi.CGold, QolUi.FBody);
            _tbName = QolUi.Tb(_pnlColl, "", 38, 3, 220, 24); _tbName.MaxLength = 32;
            QolUi.Lbl(_pnlColl, "品级", 272, 4, 36, 24, QolUi.CGold, QolUi.FBody);
            _cbRar = MakeCombo(_pnlColl, 312, 3, 72);
            _cbRar.Items.AddRange(RarNames);
            _cbRar.SelectedIndex = 0;
            QolUi.Btn(_pnlColl, "重置", 396, 2, 64, 26, LzBtn.BtnKind.Normal, delegate { ResetCollFilter(); });

            _lv = new ListView();
            _lv.Location = new Point(14, 94);
            _lv.Size = new Size(770, 556);
            QolUi.StyleList(_lv);
            _lv.SelectedIndexChanged += delegate { OnListSelChanged(); };
            Controls.Add(_lv);
            QolUi.DarkScroll(_lv);

            _lblEmpty = new Label();
            _lblEmpty.Location = new Point(14, 320); _lblEmpty.Size = new Size(770, 40);
            _lblEmpty.BackColor = Lz.Hex(0x0A1322); _lblEmpty.ForeColor = QolUi.CDim;
            _lblEmpty.Font = QolUi.FBody; _lblEmpty.TextAlign = ContentAlignment.MiddleCenter;
            _lblEmpty.Visible = false;
            Controls.Add(_lblEmpty);
            _lblEmpty.BringToFront();

            _detail = new CatalogDetailPanel();
            _detail.Location = new Point(798, 94);
            _detail.Size = new Size(318, 556);
            Controls.Add(_detail);
            _detail.ShowEmpty("请在左侧选择一件装备");

            _lblInfo = QolUi.Lbl(this, "", 14, 662, 600, 22, QolUi.CGold, QolUi.FSmall);
            _lblSrc = QolUi.Lbl(this, "数据源：客户端目录 qol_db.txt（与游戏内管家图鉴同源）", 620, 662, 496, 22, QolUi.CGray, QolUi.FSmall);
            _lblSrc.TextAlign = ContentAlignment.MiddleRight;

            _tbEqName.TextChanged += delegate { if (!_loading) ApplyFilters(); };
            _tbEqLv0.TextChanged += delegate { if (!_loading) ApplyFilters(); };
            _tbEqLv1.TextChanged += delegate { if (!_loading) ApplyFilters(); };
            _cbPart.SelectedIndexChanged += delegate { if (!_loading) ApplyFilters(); };
            _cbEqRar.SelectedIndexChanged += delegate { if (!_loading) ApplyFilters(); };
            _cbMat.SelectedIndexChanged += delegate { if (!_loading) ApplyFilters(); };
            _tbName.TextChanged += delegate { if (!_loading) ApplyFilters(); };
            _cbRar.SelectedIndexChanged += delegate { if (!_loading) ApplyFilters(); };

            _tbEqLv0.KeyPress += DigitsOnly;
            _tbEqLv1.KeyPress += DigitsOnly;

            Shown += delegate { _lv.Focus(); };
            LoadDb();
            SetPage(0);
        }

        static void DigitsOnly(object s, KeyPressEventArgs e)
        {
            if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true;
        }

        ComboBox MakeCombo(Control parent, int x, int y, int w)
        {
            ComboBox cb = new ComboBox();
            cb.Location = new Point(x, y); cb.Size = new Size(w, 24);
            // 注意：DropDownList + FlatStyle.Flat 的闭合框会被系统绘成白底且不受 BackColor 控制，
            // 所以这里用 DropDown 并把键盘输入全部吞掉，等效只读下拉（外观保持暗夜金主题）。
            cb.DropDownStyle = ComboBoxStyle.DropDown;
            cb.FlatStyle = FlatStyle.Flat;
            cb.BackColor = Lz.Hex(0x081120);
            cb.ForeColor = Lz.Hex(0xE8F0FC);
            cb.Font = QolUi.FBody;
            cb.KeyPress += delegate(object s, KeyPressEventArgs e) { e.Handled = true; };
            cb.LostFocus += delegate(object s, EventArgs e)
            {
                ComboBox c = (ComboBox)s;
                if (c.SelectedIndex >= 0) c.Text = c.Items[c.SelectedIndex].ToString();
            };
            cb.DrawMode = DrawMode.OwnerDrawFixed;
            cb.ItemHeight = 20;
            cb.DrawItem += delegate(object s, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                ComboBox c = (ComboBox)s;
                bool sel = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
                using (SolidBrush b = new SolidBrush(sel ? Lz.Hex(0x28486F) : Lz.Hex(0x0A1528))) e.Graphics.FillRectangle(b, e.Bounds);
                using (SolidBrush b = new SolidBrush(Lz.Hex(0xE8F0FC)))
                    e.Graphics.DrawString(c.Items[e.Index].ToString(), e.Font, b, e.Bounds.X + 2, e.Bounds.Y + 1);
            };
            parent.Controls.Add(cb);
            return cb;
        }

        static int PI(string s)
        {
            int v;
            return int.TryParse(s, out v) ? v : 0;
        }

        void LoadDb()
        {
            _loading = true;
            _eq.Clear(); _cards.Clear(); _pets.Clear(); _mats.Clear(); _dbOk = false;
            string path = Path.Combine(_cfg.ClientDir ?? "", "qol_db.txt");
            try
            {
                if (File.Exists(path))
                {
                    Encoding enc = Encoding.GetEncoding(936);
                    string[] lines = File.ReadAllLines(path, enc);
                    int sect = 0;
                    for (int li = 0; li < lines.Length; li++)
                    {
                        string line = lines[li];
                        if (line.StartsWith("#"))
                        {
                            if (line.StartsWith("#EQ")) sect = 1;
                            else if (line.StartsWith("#CARD")) sect = 2;
                            else if (line.StartsWith("#PET")) sect = 3;
                            else sect = 0;
                            continue;
                        }
                        if (line.Length == 0) continue;
                        string[] f = line.Split('|');
                        if (sect == 1 && f.Length >= 12)
                        {
                            CatEq r = new CatEq();
                            r.Id = PI(f[0]); r.Name = f[1]; r.Part = f[2]; r.Lv = PI(f[3]); r.Rarity = PI(f[4]);
                            r.Job = f[5]; r.Mat = f[6]; r.Dura = PI(f[7]); r.Weight = PI(f[8]); r.Price = PI(f[9]); r.Grade = PI(f[10]);
                            r.Attrs = string.Join("|", f, 11, f.Length - 11);
                            if (r.Name.Length > 0) _eq.Add(r);
                        }
                        else if (sect == 2 && f.Length >= 5)
                        {
                            CatColl r = new CatColl();
                            r.Id = PI(f[0]); r.Name = f[1]; r.Rarity = PI(f[2]); r.Slots = f[3];
                            r.Attrs = string.Join("|", f, 4, f.Length - 4);
                            if (r.Name.Length > 0) _cards.Add(r);
                        }
                        else if (sect == 3 && f.Length >= 4)
                        {
                            CatColl r = new CatColl();
                            r.Id = PI(f[0]); r.Name = f[1]; r.Rarity = PI(f[2]);
                            r.Attrs = string.Join("|", f, 3, f.Length - 3);
                            if (r.Name.Length > 0) _pets.Add(r);
                        }
                    }
                    _dbOk = true;
                    // 材质下拉（按装备出现顺序去重）
                    _mats.Add("全部");
                    for (int i = 0; i < _eq.Count; i++)
                    {
                        string m = _eq[i].Mat;
                        if (string.IsNullOrEmpty(m)) continue;
                        if (!_mats.Contains(m)) _mats.Add(m);
                    }
                    _cbMat.Items.Clear();
                    for (int i = 0; i < _mats.Count; i++) _cbMat.Items.Add(_mats[i]);
                    if (_cbMat.Items.Count > 0) _cbMat.SelectedIndex = 0;
                    if (_log != null) _log("图鉴词典：已加载 " + path + "（装备 " + _eq.Count + " / 卡片 " + _cards.Count + " / 宠物 " + _pets.Count + "）");
                }
                else
                {
                    _cbMat.Items.Clear(); _cbMat.Items.Add("全部"); _cbMat.SelectedIndex = 0;
                    if (_log != null) _log("图鉴词典：未找到 " + path);
                }
            }
            catch (Exception ex)
            {
                _dbOk = false;
                if (_log != null) _log("图鉴词典读取失败：" + ex.Message);
            }
            _loading = false;
        }

        void ResetEqFilter()
        {
            _loading = true;
            _tbEqName.Text = ""; _tbEqLv0.Text = ""; _tbEqLv1.Text = "";
            _cbPart.SelectedIndex = 0; _cbEqRar.SelectedIndex = 0;
            if (_cbMat.Items.Count > 0) _cbMat.SelectedIndex = 0;
            _loading = false;
            ApplyFilters();
        }

        void ResetCollFilter()
        {
            _loading = true;
            _tbName.Text = "";
            _cbRar.SelectedIndex = 0;
            _loading = false;
            ApplyFilters();
        }

        void ApplyFilters()
        {
            if (_loading) return;
            _loading = true;
            _lv.BeginUpdate();
            _lv.Items.Clear();
            if (_page == 0)
            {
                _eqView.Clear();
                string kw = (_tbEqName.Text ?? "").Trim();
                int lv0 = PI((_tbEqLv0.Text ?? "").Trim());
                int lv1 = PI((_tbEqLv1.Text ?? "").Trim());
                int part = Math.Max(0, _cbPart.SelectedIndex);
                int rar = Math.Max(0, _cbEqRar.SelectedIndex);
                int mat = Math.Max(0, _cbMat.SelectedIndex);
                for (int i = 0; i < _eq.Count; i++)
                {
                    CatEq r = _eq[i];
                    if (kw.Length > 0 && r.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (part > 0 && r.Part != PartNames[part]) continue;
                    if (rar > 0 && r.Rarity != rar - 1) continue;
                    if (mat > 0 && mat < _mats.Count && r.Mat != _mats[mat]) continue;
                    if (lv0 > 0 && r.Lv < lv0) continue;
                    if (lv1 > 0 && r.Lv > lv1) continue;
                    _eqView.Add(i);
                }
                for (int k = 0; k < _eqView.Count; k++)
                {
                    CatEq r = _eq[_eqView[k]];
                    ListViewItem it = new ListViewItem(r.Name);
                    it.SubItems.Add(r.Part);
                    it.SubItems.Add(r.Lv > 0 ? r.Lv.ToString() : "—");
                    it.SubItems.Add(RarName(r.Rarity));
                    it.SubItems.Add(r.Mat);
                    it.SubItems.Add(r.Job);
                    it.UseItemStyleForSubItems = false;
                    Color rc = RarityColor(r.Rarity);
                    it.SubItems[0].ForeColor = rc;
                    it.SubItems[3].ForeColor = rc;
                    _lv.Items.Add(it);
                }
                _lblCount.Text = "图鉴词典 · 装备 " + _eq.Count + " 件";
                _lblInfo.Text = "共 " + _eq.Count + " 件 · 筛出 " + _eqView.Count + " 件";
                FillEmpty(_eqView.Count, "没有符合条件的装备", "请在左侧选择一件装备");
            }
            else
            {
                List<CatColl> rows = _page == 1 ? _cards : _pets;
                List<int> view = _page == 1 ? _cardView : _petView;
                view.Clear();
                string kw = (_tbName.Text ?? "").Trim();
                int rar = Math.Max(0, _cbRar.SelectedIndex);
                for (int i = 0; i < rows.Count; i++)
                {
                    CatColl r = rows[i];
                    if (kw.Length > 0 && r.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (rar > 0 && r.Rarity != rar - 1) continue;
                    view.Add(i);
                }
                for (int k = 0; k < view.Count; k++)
                {
                    CatColl r = rows[view[k]];
                    ListViewItem it = new ListViewItem(r.Name);
                    it.SubItems.Add(RarName(r.Rarity));
                    it.SubItems.Add(CatalogDetailPanel.CleanAttrs(r.Attrs));
                    it.UseItemStyleForSubItems = false;
                    Color rc = RarityColor(r.Rarity);
                    it.SubItems[0].ForeColor = rc;
                    it.SubItems[1].ForeColor = rc;
                    _lv.Items.Add(it);
                }
                if (_page == 1)
                {
                    _lblCount.Text = "图鉴词典 · 卡片 " + _cards.Count + " 张";
                    _lblInfo.Text = "共 " + _cards.Count + " 张 · 筛出 " + _cardView.Count + " 张";
                    FillEmpty(_cardView.Count, "没有符合条件的卡片", "请在左侧选择一张卡片");
                }
                else
                {
                    _lblCount.Text = "图鉴词典 · 宠物 " + _pets.Count + " 只";
                    _lblInfo.Text = "共 " + _pets.Count + " 只 · 筛出 " + _petView.Count + " 只";
                    FillEmpty(_petView.Count, "没有符合条件的宠物", "请在左侧选择一只宠物");
                }
            }
            _lv.EndUpdate();
            _loading = false;
            if (_lv.Items.Count > 0)
            {
                _lv.Items[0].Selected = true;
                _lv.Items[0].Focused = true;
                _lv.EnsureVisible(0);
                OnListSelChanged();
            }
            else
            {
                int cnt = _page == 0 ? _eqView.Count : (_page == 1 ? _cardView.Count : _petView.Count);
                string msg = !_dbOk ? "未找到 qol_db.txt（应与 DNF.exe 同目录）" :
                    (_page == 0 ? "请在左侧选择一件装备" : (_page == 1 ? "请在左侧选择一张卡片" : "请在左侧选择一只宠物"));
                if (cnt == 0 && _dbOk) msg = _page == 0 ? "没有符合条件的装备" : (_page == 1 ? "没有符合条件的卡片" : "没有符合条件的宠物");
                _detail.ShowEmpty(msg);
            }
        }

        void FillEmpty(int viewCount, string emptyText, string detailHint)
        {
            if (_lv.Items.Count == 0)
            {
                _lblEmpty.Text = !_dbOk ? "未找到 qol_db.txt（应与 DNF.exe 同目录）" : emptyText;
                _lblEmpty.Visible = true;
                _detail.ShowEmpty(!_dbOk ? "未找到 qol_db.txt（应与 DNF.exe 同目录）" : detailHint);
            }
            else
            {
                _lblEmpty.Visible = false;
            }
        }

        void SetPage(int p)
        {
            _page = p;
            _tabEq.Active = (p == 0);
            _tabCard.Active = (p == 1);
            _tabPet.Active = (p == 2);
            _tabEq.Invalidate(); _tabCard.Invalidate(); _tabPet.Invalidate();
            _pnlEq.Visible = (p == 0);
            _pnlColl.Visible = (p != 0);
            _lv.Columns.Clear();
            if (p == 0)
            {
                _lv.Columns.Add("名称", 300);
                _lv.Columns.Add("部位", 72);
                _lv.Columns.Add("等级", 54);
                _lv.Columns.Add("品级", 64);
                _lv.Columns.Add("材质", 100);
                _lv.Columns.Add("职业", 150);
            }
            else
            {
                _lv.Columns.Add("名称", 330);
                _lv.Columns.Add("品级", 66);
                _lv.Columns.Add("属性预览", 352);
            }
            ApplyFilters();
            _lv.Focus();
        }

        void OnListSelChanged()
        {
            if (_loading) return;
            if (_lv.SelectedIndices.Count == 0) return;
            int idx = _lv.SelectedIndices[0];
            if (_page == 0)
            {
                if (idx < 0 || idx >= _eqView.Count) return;
                _detail.ShowEq(_eq[_eqView[idx]]);
            }
            else if (_page == 1)
            {
                if (idx < 0 || idx >= _cardView.Count) return;
                _detail.ShowColl(_cards[_cardView[idx]], true);
            }
            else
            {
                if (idx < 0 || idx >= _petView.Count) return;
                _detail.ShowColl(_pets[_petView[idx]], false);
            }
        }
    }

    public class MainForm : Form
    {
        LauncherConfig _cfg;
        string _cfgPath;
        string _appDir;
        string _logPath;

        System.Windows.Forms.Timer _timer;
        bool _busy;

        LzBtn _tabStart, _tabSettings;
        Panel _host, _pageStart, _pageSettings;

        Label _lblSrv, _lblGm, _lblCtrl, _lblDb;
        LzBtn _btnStartSrv, _btnStopSrv, _btnOpenGm, _btnStopGm;
        LzCheck _chkAutoGm;

        TextBox _tbRegUser, _tbRegPwd;
        LzCheck _chkRegGm;
        LzBtn _btnReg;
        Label _lblRegHint;
        ComboBox _cbMain, _cbSecond, _cbThird, _cbFourth;
        TextBox _tbMainPwd, _tbSecondPwd, _tbThirdPwd, _tbFourthPwd;
        LzBtn _btnPlay, _btnDual, _btnQuad;
        ListView _lvAccounts;
        TextBox _tbLog;
        FpsBoardForm _fpsBoard;
        CatalogForm _catalog;

        TextBox _tbServerExe, _tbDataDir, _tbWebRoot, _tbClientDir, _tbClientExe, _tbGamePort, _tbGmPort;
        LzBtn _btnSaveCfg;
        // —— 云服务器模式（2026-12-28） ——
        Label _lblHint1;
        LzCheck _chkCloud;
        TextBox _tbCloudHost, _tbCloudUser, _tbCloudPwd, _tbCloudDir, _tbRegPort, _tbToken;
        LzBtn _btnGenToken;
        volatile bool _refreshing;

        List<LzBtn> _actionButtons = new List<LzBtn>();
        Font _uiFont = new Font("Microsoft YaHei UI", 9.5F);
        Font _logFont = new Font("Microsoft YaHei UI", 8.5F);
        Color _cGreen = Color.FromArgb(72, 214, 130);
        Color _cGray = Color.FromArgb(138, 156, 182);
        Color _cRed = Color.FromArgb(255, 110, 110);
        Color _cText = Color.FromArgb(215, 227, 244);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        public MainForm(LauncherConfig cfg, string cfgPath, string appDir)
        {
            _cfg = cfg; _cfgPath = cfgPath; _appDir = appDir;
            _logPath = Path.Combine(appDir, "launcher.log");
            BuildUi();
            LoadCfgToUi();
            RefreshAccounts();
            RefreshStatus();
            Log("登录器就绪。配置：" + _cfgPath);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int l, r, t, b; }
        [DllImport("dwmapi.dll")]
        static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idlist);

        void DarkScroll(Control c)
        {
            c.HandleCreated += delegate
            {
                try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { }
            };
        }

        void ApplyDarkTitle()
        {
            try
            {
                int v = 1;
                int hr = DwmSetWindowAttribute(this.Handle, 20, ref v, 4);
                if (hr != 0) hr = DwmSetWindowAttribute(this.Handle, 19, ref v, 4);
                MARGINS mm = new MARGINS();
                mm.l = 0; mm.r = 0; mm.t = 0; mm.b = 1;
                DwmExtendFrameIntoClientArea(this.Handle, ref mm);
            }
            catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDarkTitle();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyDarkTitle();
        }

        // ---------- UI 构建 ----------
        void BuildUi()
        {
            Text = "ACT8 一键登录器 · 60ACT8";
            Font = _uiFont;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1000, 940);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Lz.Hex(0x080E1A);
            DoubleBuffered = true;
            try { Icon = new Icon(Path.Combine(_appDir, "launcher.ico")); } catch { }

            BannerBox banner = new BannerBox();
            banner.Location = new Point(0, 0);
            banner.Size = new Size(1000, 190);
            banner.BackColor = BackColor;
            string bp = Path.Combine(_appDir, "banner.png");
            if (File.Exists(bp))
            {
                try
                {
                    using (FileStream fs = new FileStream(bp, FileMode.Open, FileAccess.Read))
                    using (Image tmp = Image.FromStream(fs))
                        banner.Image = new Bitmap(tmp);
                }
                catch { }
            }
            Controls.Add(banner);

            _tabStart = new LzBtn(); _tabStart.Kind = LzBtn.BtnKind.Tab; _tabStart.Text = "启动"; _tabStart.Active = true;
            _tabStart.Location = new Point(24, 198); _tabStart.Size = new Size(92, 34); _tabStart.BackColor = BackColor;
            _tabStart.Click += delegate { ShowPage(0); };
            Controls.Add(_tabStart);
            _tabSettings = new LzBtn(); _tabSettings.Kind = LzBtn.BtnKind.Tab; _tabSettings.Text = "设置";
            _tabSettings.Location = new Point(122, 198); _tabSettings.Size = new Size(92, 34); _tabSettings.BackColor = BackColor;
            _tabSettings.Click += delegate { ShowPage(1); };
            Controls.Add(_tabSettings);

            _host = new Panel();
            _host.Location = new Point(14, 236);
            _host.Size = new Size(972, 692);
            _host.BackColor = BackColor;
            Controls.Add(_host);

            _pageStart = new Panel();
            _pageStart.Location = new Point(0, 0); _pageStart.Size = _host.Size; _pageStart.BackColor = BackColor;
            _host.Controls.Add(_pageStart);
            _pageSettings = new Panel();
            _pageSettings.Location = new Point(0, 0); _pageSettings.Size = _host.Size; _pageSettings.BackColor = BackColor;
            _pageSettings.Visible = false;
            _pageSettings.AutoScroll = true;
            _host.Controls.Add(_pageSettings);

            BuildTabStart(_pageStart);
            BuildTabSettings(_pageSettings);

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 1200;
            _timer.Tick += delegate { RefreshStatus(); };
            _timer.Start();
        }

        void ShowPage(int i)
        {
            _pageStart.Visible = (i == 0);
            _pageSettings.Visible = (i == 1);
            _tabStart.Active = (i == 0);
            _tabSettings.Active = (i == 1);
            _tabStart.Invalidate(); _tabSettings.Invalidate();
        }

        Label AddLabel(Control parent, string text, int x, int y, int w, int h, Color? color)
        {
            Label l = new Label();
            l.Text = text; l.AutoSize = false;
            l.Location = new Point(x, y); l.Size = new Size(w, h);
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.BackColor = parent.BackColor;
            l.ForeColor = color.HasValue ? color.Value : _cText;
            parent.Controls.Add(l);
            return l;
        }

        LzCard AddCard(Control parent, string title, int x, int y, int w, int h)
        {
            LzCard c = new LzCard();
            c.Caption = title;
            c.Location = new Point(x, y); c.Size = new Size(w, h);
            parent.Controls.Add(c);
            return c;
        }

        LzBtn AddBtn(Control parent, string text, int x, int y, int w, int h, LzBtn.BtnKind kind, EventHandler onClick)
        {
            LzBtn b = new LzBtn();
            b.Kind = kind; b.Text = text;
            b.Location = new Point(x, y); b.Size = new Size(w, h);
            b.BackColor = parent.BackColor;
            b.Click += onClick;
            parent.Controls.Add(b);
            _actionButtons.Add(b);
            return b;
        }

        TextBox AddTb(Control parent, int x, int y, int w, int h)
        {
            TextBox tb = new TextBox();
            tb.Location = new Point(x, y); tb.Size = new Size(w, h);
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.BackColor = Lz.Hex(0x081120);
            tb.ForeColor = Lz.Hex(0xE8F0FC);
            tb.Font = new Font("Microsoft YaHei UI", 9.5F);
            parent.Controls.Add(tb);
            return tb;
        }

        ComboBox AddCb(Control parent, int x, int y, int w)
        {
            ComboBox cb = new ComboBox();
            cb.Location = new Point(x, y); cb.Size = new Size(w, 26);
            cb.DropDownStyle = ComboBoxStyle.DropDown;
            cb.FlatStyle = FlatStyle.Flat;
            cb.BackColor = Lz.Hex(0x081120);
            cb.ForeColor = Lz.Hex(0xE8F0FC);
            cb.Font = new Font("Microsoft YaHei UI", 9.5F);
            cb.DrawMode = DrawMode.OwnerDrawFixed;
            cb.ItemHeight = 20;
            cb.DrawItem += delegate(object s, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                ComboBox c = (ComboBox)s;
                bool sel = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
                using (SolidBrush b = new SolidBrush(sel ? Lz.Hex(0x28486F) : Lz.Hex(0x0A1528))) e.Graphics.FillRectangle(b, e.Bounds);
                using (SolidBrush b = new SolidBrush(Lz.Hex(0xE8F0FC)))
                    e.Graphics.DrawString(c.Items[e.Index].ToString(), e.Font, b, e.Bounds.X + 2, e.Bounds.Y + 2);
            };
            parent.Controls.Add(cb);
            return cb;
        }

        void BuildTabStart(Panel tp)
        {
            // —— 状态行 ——
            _lblSrv = AddLabel(tp, "", 8, 0, 300, 24, _cGray);
            _lblGm = AddLabel(tp, "", 312, 0, 330, 24, _cGray);
            _lblCtrl = AddLabel(tp, "", 648, 0, 310, 24, _cGray);
            _lblDb = AddLabel(tp, "", 8, 24, 950, 18, _cGray);
            _lblDb.Font = _logFont;

            // —— 服务端 / 网页 GM ——
            LzCard g1 = AddCard(tp, "服务端 / 网页 GM", 0, 46, 972, 112);
            _btnStartSrv = AddBtn(g1, "一键开服", 14, 44, 126, 36, LzBtn.BtnKind.Primary, delegate { StartServerAsync(); });
            _btnStopSrv = AddBtn(g1, "停止服务端", 148, 44, 118, 36, LzBtn.BtnKind.Normal, delegate { StopServerAsync(); });
            _btnOpenGm = AddBtn(g1, "一键打开GM", 274, 44, 126, 36, LzBtn.BtnKind.Primary, delegate { OpenGmAsync(); });
            _btnStopGm = AddBtn(g1, "停止网页GM", 408, 44, 118, 36, LzBtn.BtnKind.Normal, delegate { StopGmAsync(); });
            _chkAutoGm = new LzCheck();
            _chkAutoGm.Text = "开服时同时启动网页GM";
            _chkAutoGm.Location = new Point(544, 51); _chkAutoGm.Size = new Size(250, 22);
            _chkAutoGm.BackColor = g1.BackColor;
            g1.Controls.Add(_chkAutoGm);
            Label hint1 = AddLabel(g1, "开服 = 60ACT8.Server.exe --serve；网页GM = --webgm + 浏览器打开 http://127.0.0.1:" + _cfg.GmPort + "/", 14, 86, 944, 18, _cGray);
            hint1.Font = _logFont;
            _lblHint1 = hint1;

            // —— 账号与角色 ——
            LzCard g2 = AddCard(tp, "账号与角色", 0, 164, 972, 272);

            AddLabel(g2, "账号", 14, 44, 38, 26, _cText);
            _tbRegUser = AddTb(g2, 54, 44, 112, 26);
            _tbRegUser.MaxLength = 20;
            AddLabel(g2, "密码", 176, 44, 38, 26, _cText);
            _tbRegPwd = AddTb(g2, 216, 44, 112, 26);
            _tbRegPwd.MaxLength = 32; _tbRegPwd.PasswordChar = '*';
            _chkRegGm = new LzCheck();
            _chkRegGm.Text = "GM 权限"; _chkRegGm.Location = new Point(338, 46); _chkRegGm.Size = new Size(96, 22);
            _chkRegGm.BackColor = g2.BackColor;
            g2.Controls.Add(_chkRegGm);
            _btnReg = AddBtn(g2, "注册账号", 440, 41, 96, 32, LzBtn.BtnKind.Normal, delegate { RegisterAsync(); });
            _lblRegHint = AddLabel(g2, "2~20 位字母/数字/下划线，初始点券 100 万", 546, 41, 410, 32, _cGray);
            _lblRegHint.Font = _logFont;

            // 主账号
            AddLabel(g2, "主账号", 14, 78, 52, 26, _cText);
            _cbMain = AddCb(g2, 68, 78, 150);
            AddLabel(g2, "密码", 228, 78, 38, 26, _cText);
            _tbMainPwd = AddTb(g2, 266, 78, 112, 26);
            _tbMainPwd.PasswordChar = '*';
            _btnPlay = AddBtn(g2, "启动游戏", 394, 74, 124, 36, LzBtn.BtnKind.Primary, delegate { PlayAsync(1); });

            // 副账号
            AddLabel(g2, "副账号", 14, 116, 52, 26, _cText);
            _cbSecond = AddCb(g2, 68, 116, 150);
            AddLabel(g2, "密码", 228, 116, 38, 26, _cText);
            _tbSecondPwd = AddTb(g2, 266, 116, 112, 26);
            _tbSecondPwd.PasswordChar = '*';
            _btnDual = AddBtn(g2, "一键双开", 394, 112, 124, 36, LzBtn.BtnKind.Primary, delegate { PlayAsync(2); });

            // 三号账号（一键4开 第 3 个）
            AddLabel(g2, "三号", 540, 78, 44, 26, _cText);
            _cbThird = AddCb(g2, 586, 78, 110);
            AddLabel(g2, "密码", 700, 78, 38, 26, _cText);
            _tbThirdPwd = AddTb(g2, 740, 78, 86, 26);
            _tbThirdPwd.PasswordChar = '*';

            // 四号账号（一键4开 第 4 个）
            AddLabel(g2, "四号", 540, 116, 44, 26, _cText);
            _cbFourth = AddCb(g2, 586, 116, 110);
            AddLabel(g2, "密码", 700, 116, 38, 26, _cText);
            _tbFourthPwd = AddTb(g2, 740, 116, 86, 26);
            _tbFourthPwd.PasswordChar = '*';
            _btnQuad = AddBtn(g2, "一键4开", 838, 112, 116, 36, LzBtn.BtnKind.Primary, delegate { PlayAsync(4); });

            AddLabel(g2, "提示：一键双开 = 主/副账号各起一个客户端；一键4开 = 主 → 副 → 三号 → 四号 依次启动（每起一个都等前一个窗口出现后再起下一个，客户端 version.dll 为双开版）。", 14, 151, 940, 18, _cGray).Font = _logFont;

            // 账号列表
            _lvAccounts = new ListView();
            _lvAccounts.Location = new Point(14, 172); _lvAccounts.Size = new Size(944, 90);
            _lvAccounts.View = View.Details;
            _lvAccounts.FullRowSelect = true; _lvAccounts.MultiSelect = false;
            _lvAccounts.HideSelection = false;
            _lvAccounts.BorderStyle = BorderStyle.None;
            _lvAccounts.BackColor = Lz.Hex(0x0A1322);
            _lvAccounts.ForeColor = Lz.Hex(0xD3DFF1);
            _lvAccounts.Font = new Font("Microsoft YaHei UI", 8.5F);
            _lvAccounts.OwnerDraw = true;
            _lvAccounts.Columns.Add("账号", 170);
            _lvAccounts.Columns.Add("角色数", 80);
            _lvAccounts.Columns.Add("点券", 120);
            _lvAccounts.Columns.Add("GM", 70);
            _lvAccounts.Columns.Add("创建时间", 250);
            _lvAccounts.Columns.Add("最近登录", 254);
            _lvAccounts.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                using (SolidBrush b = new SolidBrush(Lz.Hex(0x142440))) e.Graphics.FillRectangle(b, e.Bounds);
                using (Pen p = new Pen(Lz.Hex(0x3A5680))) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                using (Font f = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold))
                    TextRenderer.DrawText(e.Graphics, e.Header.Text, f, new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height), Lz.Hex(0xA9C1E4), TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            };
            _lvAccounts.DrawItem += delegate(object s, DrawListViewItemEventArgs e) { e.DrawDefault = false; };
            _lvAccounts.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
            {
                Color bg = e.Item.Selected ? Lz.Hex(0x22406B) : Lz.Hex(0x0A1322);
                using (SolidBrush b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
                using (Pen p = new Pen(Lz.Hex(0x18273E))) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                Color fg = e.Item.Selected ? Color.White : Lz.Hex(0xD3DFF1);
                using (Font f = new Font("Microsoft YaHei UI", 8.5F))
                    TextRenderer.DrawText(e.Graphics, e.SubItem.Text, f, new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height), fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            };
            _lvAccounts.DoubleClick += delegate
            {
                if (_lvAccounts.SelectedItems.Count > 0)
                {
                    string name = _lvAccounts.SelectedItems[0].Text;
                    if (_cbMain.SelectedItem == null || _cbMain.Text.Trim().Length == 0) _cbMain.Text = name;
                    else _cbSecond.Text = name;
                    Log("已从列表填入账号：" + name);
                }
            };
            g2.Controls.Add(_lvAccounts);
            DarkScroll(_lvAccounts);

            // —— 管家功能（点击新开独立弹窗） ——
            LzCard g4 = AddCard(tp, "管家功能 · 点击新开弹窗", 0, 442, 972, 112);
            AddBtn(g4, "连发设置", 14, 44, 150, 36, LzBtn.BtnKind.Normal, delegate { OpenTurboForm(); });
            AddBtn(g4, "时装分解", 174, 44, 150, 36, LzBtn.BtnKind.Normal, delegate { OpenAvatarForm(); });
            AddBtn(g4, "宠物分解", 334, 44, 150, 36, LzBtn.BtnKind.Normal, delegate { OpenPetForm(); });
            AddBtn(g4, "FPS计数板", 494, 44, 150, 36, LzBtn.BtnKind.Normal, delegate { OpenFpsBoard(); });
            AddBtn(g4, "图鉴词典", 654, 44, 150, 36, LzBtn.BtnKind.Normal, delegate { OpenCatalogForm(); });
            Label hint4 = AddLabel(g4, "独立弹窗：连发写入 qol.ini；时装分解 / 宠物分解走服务端 27002（需角色在线并二次确认）；图鉴词典读取客户端 qol_db.txt 离线浏览装备/卡片/宠物；FPS计数板顶置显示实时帧率", 14, 84, 944, 18, _cGray);
            hint4.Font = _logFont;

            // —— 运行日志 ——
            LzCard g3 = AddCard(tp, "运行日志", 0, 562, 972, 130);
            _tbLog = new TextBox();
            _tbLog.Location = new Point(14, 42); _tbLog.Size = new Size(944, 78);
            _tbLog.Multiline = true; _tbLog.ReadOnly = true; _tbLog.ScrollBars = ScrollBars.Vertical;
            _tbLog.BorderStyle = BorderStyle.None;
            _tbLog.BackColor = Lz.Hex(0x060D19);
            _tbLog.ForeColor = Lz.Hex(0x9FC0E8);
            _tbLog.Font = _logFont;
            g3.Controls.Add(_tbLog);
            DarkScroll(_tbLog);
        }

        void BuildTabSettings(Panel tp)
        {
            LzCard card = AddCard(tp, "路径与端口", 0, 0, 948, 592);

            AddLabel(card, "服务端 EXE（60ACT8.Server.exe）", 14, 48, 200, 26, _cText);
            _tbServerExe = AddTb(card, 220, 48, 560, 26);
            LzBtn b1 = AddBtn(card, "浏览…", 790, 46, 74, 30, LzBtn.BtnKind.Normal, delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "60ACT8.Server.exe|60ACT8.Server.exe|EXE|*.exe";
                if (File.Exists(_tbServerExe.Text)) d.InitialDirectory = Path.GetDirectoryName(_tbServerExe.Text);
                if (d.ShowDialog(this) == DialogResult.OK) _tbServerExe.Text = d.FileName;
            });

            AddLabel(card, "数据目录（runtime）", 14, 88, 200, 26, _cText);
            _tbDataDir = AddTb(card, 220, 88, 560, 26);
            LzBtn b2 = AddBtn(card, "浏览…", 790, 86, 74, 30, LzBtn.BtnKind.Normal, delegate { BrowseFolder(_tbDataDir); });

            AddLabel(card, "网页 GM 目录（webroot）", 14, 128, 200, 26, _cText);
            _tbWebRoot = AddTb(card, 220, 128, 560, 26);
            LzBtn b3 = AddBtn(card, "浏览…", 790, 126, 74, 30, LzBtn.BtnKind.Normal, delegate { BrowseFolder(_tbWebRoot); });

            AddLabel(card, "客户端目录", 14, 168, 200, 26, _cText);
            _tbClientDir = AddTb(card, 220, 168, 560, 26);
            LzBtn b4 = AddBtn(card, "浏览…", 790, 166, 74, 30, LzBtn.BtnKind.Normal, delegate { BrowseFolder(_tbClientDir); });

            AddLabel(card, "客户端 EXE 文件名", 14, 208, 120, 26, _cText);
            _tbClientExe = AddTb(card, 220, 208, 130, 26);
            AddLabel(card, "游戏端口", 384, 208, 70, 26, _cText);
            _tbGamePort = AddTb(card, 456, 208, 70, 26);
            AddLabel(card, "网页GM端口", 556, 208, 90, 26, _cText);
            _tbGmPort = AddTb(card, 652, 208, 70, 26);

            _btnSaveCfg = AddBtn(card, "保存设置", 220, 250, 120, 34, LzBtn.BtnKind.Primary, delegate { SaveCfgFromUi(); });
            AddLabel(card, "配置文件：" + _cfgPath, 352, 254, 600, 26, _cGray).Font = _logFont;

            string info =
                "说明：\r\n" +
                "· 一键开服：启动 60ACT8.Server.exe --serve --data-dir <数据目录>（工作目录=数据目录，启动前自动清理 stop.request），等待 7001 端口就绪。\r\n" +
                "· 停止服务端：写入 <数据目录>\\stop.request，服务端 200ms 内轮询退出；15 秒未退则按命令行 --serve 精确结束进程。\r\n" +
                "· 一键打开GM：6061 未监听时以 --webgm --no-browser 启动网页GM，就绪后用系统浏览器打开 http://127.0.0.1:6061/ 。\r\n" +
                "· 注册账号：直接写入 <数据目录>\\dnf_60act8.sqlite（PBKDF2-SHA256 60 万轮，与 AccountPassword.cs 同格式），初始点券 1,000,000。\r\n" +
                "· 启动游戏：以自动登录参数 99?127.0.0.1?7001?账号?密码?0?... 启动 <客户端目录>\\<客户端EXE>（需先开服）。\r\n" +
                "· 一键双开：先启动主账号并等待其窗口出现，间隔 3 秒再启动副账号（依赖客户端目录里的双开版 version.dll）。\r\n" +
                "· 端口修改后需与服务端 server.ini [network] port / 网页GM --port 保持一致，改完点【保存设置】。";
            Label lblInfo = AddLabel(card, info, 14, 300, 920, 260, Color.FromArgb(147, 167, 196));
            lblInfo.Font = _logFont;
            lblInfo.TextAlign = ContentAlignment.TopLeft;

            // —— 云服务器（Windows Server）全自动部署 + 远程管理（2026-12-28 6号DBDS1227） ——
            LzCard c2 = AddCard(tp, "云服务器（Windows Server）· 全自动部署 + 远程管理", 0, 600, 948, 345);
            _chkCloud = new LzCheck();
            _chkCloud.Text = "启用云服务器模式（一键开服 = 登录云服务器上传并自动开服；IP 填 127.0.0.1 = 本机演练）";
            _chkCloud.Location = new Point(14, 42); _chkCloud.Size = new Size(820, 22);
            _chkCloud.BackColor = c2.BackColor;
            c2.Controls.Add(_chkCloud);

            AddLabel(c2, "云服务器公网 IP", 14, 76, 108, 26, _cText);
            _tbCloudHost = AddTb(c2, 124, 76, 150, 26);
            AddLabel(c2, "远程账号", 290, 76, 62, 26, _cText);
            _tbCloudUser = AddTb(c2, 354, 76, 116, 26);
            AddLabel(c2, "远程密码", 486, 76, 62, 26, _cText);
            _tbCloudPwd = AddTb(c2, 550, 76, 116, 26); _tbCloudPwd.PasswordChar = '*';
            AddLabel(c2, "远程目录", 682, 76, 62, 26, _cText);
            _tbCloudDir = AddTb(c2, 746, 76, 190, 26);

            AddLabel(c2, "注册端口", 14, 112, 62, 26, _cText);
            _tbRegPort = AddTb(c2, 84, 112, 70, 26);
            AddLabel(c2, "网页GM访问口令", 176, 112, 114, 26, _cText);
            _tbToken = AddTb(c2, 294, 112, 186, 26);
            _btnGenToken = AddBtn(c2, "随机生成", 488, 110, 78, 30, LzBtn.BtnKind.Normal, delegate { _tbToken.Text = CloudDeploy.NewToken(); });
            AddBtn(c2, "保存设置", 574, 110, 96, 30, LzBtn.BtnKind.Primary, delegate { SaveCfgFromUi(); });
            AddLabel(c2, "游戏端口 / 网页GM端口见上方卡片，改完点保存", 680, 112, 258, 26, _cGray).Font = _logFont;

            string cinfo =
                "说明（改完点上方【保存设置】后生效）：\r\n" +
                "· 云服务器要求：Windows Server + 管理员账号（默认 Administrator）。先在云厂商控制台放行：部署用 TCP 445（传文件）、135（WMI 远程启动，部署完成后可关闭）；对外长期放行 TCP 7001（游戏）、7003（玩家注册）、6061（网页GM，带访问口令）。\r\n" +
                "· 【一键开服】自动流程：SMB 上传 60ACT8.Server.exe + runtime + GM\\webroot 到远程目录 → 写 server.ini（listen_ip=0.0.0.0 / client_ip=云IP / port / register_port）→ WMI 执行 bootstrap.bat（放行云端防火墙 7001/7003/6061、注册开机任务 ACT8_Server / ACT8_WebGM 并启动）→ 自检三个端口。\r\n" +
                "· 远程网页GM：【一键打开GM】自动打开 http://云IP:6061/?token=口令（口令保护，无口令只能看到输入口令页）；【注册账号】走云端 /api/register（可带 GM 权限 + 初始点券 100 万）；账号列表自动从云端读取。\r\n" +
                "· 玩家：玩家登录器填 服务器地址=云IP、游戏端口=7001、注册端口=7003，自己注册账号即可进游戏；云服务器重启后自动开服（开机任务）。\r\n" +
                "· 远程目录建议纯英文路径（默认 C:\\ACT8Server）；远程密码明文存在本机 launcher-config.json。IP 填 127.0.0.1 = 本机演练（复制到远程目录按云端配置启动，不碰 V 目录）。";
            Label lblCloudInfo = AddLabel(c2, cinfo, 14, 150, 920, 188, Color.FromArgb(147, 167, 196));
            lblCloudInfo.Font = _logFont;
            lblCloudInfo.TextAlign = ContentAlignment.TopLeft;
        }

        void BrowseFolder(TextBox target)
        {
            FolderBrowserDialog d = new FolderBrowserDialog();
            if (Directory.Exists(target.Text)) d.SelectedPath = target.Text;
            else if (target.Text.Length > 0 && Directory.Exists(Path.GetDirectoryName(target.Text))) d.SelectedPath = Path.GetDirectoryName(target.Text);
            if (d.ShowDialog(this) == DialogResult.OK) target.Text = d.SelectedPath;
        }
        // ---------- 配置 <-> UI ----------
        void LoadCfgToUi()
        {
            _tbServerExe.Text = _cfg.ServerExe;
            _tbDataDir.Text = _cfg.DataDir;
            _tbWebRoot.Text = _cfg.WebRoot;
            _tbClientDir.Text = _cfg.ClientDir;
            _tbClientExe.Text = _cfg.ClientExe;
            _tbGamePort.Text = _cfg.GamePort.ToString();
            _tbGmPort.Text = _cfg.GmPort.ToString();
            _chkAutoGm.Checked = _cfg.StartGmWithServer;
            _cbMain.Text = _cfg.MainAccount;
            _tbMainPwd.Text = _cfg.MainPassword;
            _cbSecond.Text = _cfg.SecondAccount;
            _tbSecondPwd.Text = _cfg.SecondPassword;
            _cbThird.Text = _cfg.ThirdAccount;
            _tbThirdPwd.Text = _cfg.ThirdPassword;
            _cbFourth.Text = _cfg.FourthAccount;
            _tbFourthPwd.Text = _cfg.FourthPassword;
            _chkCloud.Checked = Engine.IsCloud(_cfg);
            _tbCloudHost.Text = _cfg.CloudHost ?? "";
            _tbCloudUser.Text = string.IsNullOrEmpty(_cfg.CloudUser) ? "Administrator" : _cfg.CloudUser;
            _tbCloudPwd.Text = _cfg.CloudPassword ?? "";
            _tbCloudDir.Text = string.IsNullOrEmpty(_cfg.CloudRemoteDir) ? @"C:\ACT8Server" : _cfg.CloudRemoteDir;
            _tbRegPort.Text = (_cfg.RegisterPort <= 0 ? 7003 : _cfg.RegisterPort).ToString();
            _tbToken.Text = _cfg.WebGmToken ?? "";
            _lblDb.Text = DbSummaryText();
            ApplyModeHint();
        }

        string DbSummaryText()
        {
            if (Engine.IsCloud(_cfg))
                return "云服务器：" + _cfg.CloudHost + " → " + _cfg.CloudRemoteDir + "    远程网页GM：http://" + _cfg.CloudHost + ":" + _cfg.GmPort + "/（口令保护）";
            return "数据目录：" + _cfg.DataDir + "    数据库：" + Engine.DbPath(_cfg);
        }

        void ApplyModeHint()
        {
            if (_lblHint1 == null) return;
            if (Engine.IsCloud(_cfg))
                _lblHint1.Text = "云模式：一键开服 = 部署/启动云服务器 " + _cfg.CloudHost + "（上传 + 写配置 + 开机任务 + 自检）；网页GM = http://" + _cfg.CloudHost + ":" + _cfg.GmPort + "/?token=…（口令保护）";
            else
                _lblHint1.Text = "开服 = 60ACT8.Server.exe --serve；网页GM = --webgm + 浏览器打开 http://127.0.0.1:" + _cfg.GmPort + "/";
        }

        void SaveCfgFromUi()
        {
            LauncherConfig n = new LauncherConfig();
            n.ServerExe = _tbServerExe.Text.Trim();
            n.DataDir = _tbDataDir.Text.Trim();
            n.WebRoot = _tbWebRoot.Text.Trim();
            n.ClientDir = _tbClientDir.Text.Trim();
            n.ClientExe = _tbClientExe.Text.Trim();
            int gp, mp;
            n.GamePort = int.TryParse(_tbGamePort.Text.Trim(), out gp) && gp > 0 && gp < 65536 ? gp : _cfg.GamePort;
            n.GmPort = int.TryParse(_tbGmPort.Text.Trim(), out mp) && mp > 0 && mp < 65536 ? mp : _cfg.GmPort;
            n.ControlPort = _cfg.ControlPort;
            n.MainAccount = _cfg.MainAccount;
            n.MainPassword = _cfg.MainPassword;
            n.SecondAccount = _cfg.SecondAccount;
            n.SecondPassword = _cfg.SecondPassword;
            n.ThirdAccount = _cfg.ThirdAccount;
            n.ThirdPassword = _cfg.ThirdPassword;
            n.FourthAccount = _cfg.FourthAccount;
            n.FourthPassword = _cfg.FourthPassword;
            n.StartGmWithServer = _chkAutoGm.Checked;
            // 云服务器模式字段（2026-12-28）
            n.ServerMode = _chkCloud.Checked ? "cloud" : "local";
            n.CloudHost = _tbCloudHost.Text.Trim();
            n.CloudUser = _tbCloudUser.Text.Trim();
            if (n.CloudUser.Length == 0) n.CloudUser = "Administrator";
            n.CloudPassword = _tbCloudPwd.Text;
            n.CloudRemoteDir = _tbCloudDir.Text.Trim();
            if (n.CloudRemoteDir.Length == 0) n.CloudRemoteDir = @"C:\ACT8Server";
            int rp;
            n.RegisterPort = int.TryParse(_tbRegPort.Text.Trim(), out rp) && rp > 0 && rp < 65536 ? rp : 7003;
            n.WebGmToken = _tbToken.Text.Trim();
            if (n.ServerMode == "cloud" && n.WebGmToken.Length == 0)
            {
                n.WebGmToken = CloudDeploy.NewToken();
                _tbToken.Text = n.WebGmToken;
            }
            _cfg = n;
            ConfigStore.Save(_cfgPath, _cfg);
            _lblDb.Text = DbSummaryText();
            ApplyModeHint();
            RefreshStatus();
            Log("设置已保存：" + _cfgPath);
        }

        void CaptureCfgFromUi()
        {
            _cfg.MainAccount = _cbMain.Text.Trim();
            _cfg.MainPassword = _tbMainPwd.Text;
            _cfg.SecondAccount = _cbSecond.Text.Trim();
            _cfg.SecondPassword = _tbSecondPwd.Text;
            _cfg.ThirdAccount = _cbThird.Text.Trim();
            _cfg.ThirdPassword = _tbThirdPwd.Text;
            _cfg.FourthAccount = _cbFourth.Text.Trim();
            _cfg.FourthPassword = _tbFourthPwd.Text;
            _cfg.StartGmWithServer = _chkAutoGm.Checked;
            _cfg.ServerMode = _chkCloud.Checked ? "cloud" : "local";
            _cfg.CloudHost = _tbCloudHost.Text.Trim();
            _cfg.CloudUser = _tbCloudUser.Text.Trim();
            if (_cfg.CloudUser.Length == 0) _cfg.CloudUser = "Administrator";
            _cfg.CloudPassword = _tbCloudPwd.Text;
            _cfg.CloudRemoteDir = _tbCloudDir.Text.Trim();
            if (_cfg.CloudRemoteDir.Length == 0) _cfg.CloudRemoteDir = @"C:\ACT8Server";
            int rp;
            if (int.TryParse(_tbRegPort.Text.Trim(), out rp) && rp > 0 && rp < 65536) _cfg.RegisterPort = rp;
            _cfg.WebGmToken = _tbToken.Text.Trim();
        }

        // ---------- 基础 UI 辅助 ----------
        void UiInvoke(Action a)
        {
            try
            {
                if (IsDisposed || Disposing) return;
                if (InvokeRequired) BeginInvoke(a);
                else a();
            }
            catch { }
        }

        public void Log(string msg)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg;
            try { File.AppendAllText(_logPath, line + "\r\n", new UTF8Encoding(false)); } catch { }
            UiInvoke(delegate
            {
                if (_tbLog.TextLength > 60000) _tbLog.Clear();
                _tbLog.AppendText(line + "\r\n");
            });
        }

        void SetBusy(bool busy, string hint)
        {
            _busy = busy;
            foreach (LzBtn b in _actionButtons) { if (b != _btnSaveCfg) b.Enabled = !busy; }
            _btnSaveCfg.Enabled = !busy;
            if (busy && hint != null)
            {
                _lblDb.ForeColor = Color.FromArgb(255, 191, 90);
                _lblDb.Text = "⏳ " + hint;
            }
            else
            {
                _lblDb.ForeColor = _cGray;
                _lblDb.Text = DbSummaryText();
            }
            Cursor = busy ? Cursors.AppStarting : Cursors.Default;
        }

        void RefreshStatus()
        {
            if (_busy) return;
            if (Engine.IsCloud(_cfg) && !string.IsNullOrEmpty(_cfg.CloudHost))
            {
                if (_refreshing) return;
                _refreshing = true;
                LauncherConfig c = _cfg;
                string host = c.CloudHost.Trim();
                Task.Run(delegate
                {
                    try
                    {
                        bool srv = Engine.PortOpenHost(host, c.GamePort, 800);
                        bool gm = Engine.PortOpenHost(host, c.GmPort, 800);
                        bool reg = Engine.PortOpenHost(host, c.RegisterPort, 800);
                        UiInvoke(delegate { ApplyCloudStatus(host, srv, gm, reg); _refreshing = false; });
                    }
                    catch { UiInvoke(delegate { _refreshing = false; }); }
                });
                return;
            }
            bool srvL = Engine.PortOpen(_cfg.GamePort, 120);
            bool gmL = Engine.PortOpen(_cfg.GmPort, 120);
            bool ctrl = Engine.PortOpen(_cfg.ControlPort, 120);
            _lblSrv.Text = (srvL ? "● " : "○ ") + "服务端 " + _cfg.GamePort + "：" + (srvL ? "运行中" : "未运行");
            _lblSrv.ForeColor = srvL ? _cGreen : _cGray;
            _lblGm.Text = (gmL ? "● " : "○ ") + "网页GM " + _cfg.GmPort + "：" + (gmL ? "运行中" : "未运行");
            _lblGm.ForeColor = gmL ? _cGreen : _cGray;
            _lblCtrl.Text = (ctrl ? "● " : "○ ") + "控制口 " + _cfg.ControlPort + "：" + (ctrl ? "监听中" : "未监听");
            _lblCtrl.ForeColor = ctrl ? _cGreen : _cGray;
        }

        void ApplyCloudStatus(string host, bool srv, bool gm, bool reg)
        {
            if (!Engine.IsCloud(_cfg)) return;
            _lblSrv.Text = (srv ? "● " : "○ ") + "云服务端 " + host + ":" + _cfg.GamePort + "：" + (srv ? "运行中" : "未通");
            _lblSrv.ForeColor = srv ? _cGreen : _cGray;
            _lblGm.Text = (gm ? "● " : "○ ") + "云网页GM " + host + ":" + _cfg.GmPort + "：" + (gm ? "运行中" : "未通");
            _lblGm.ForeColor = gm ? _cGreen : _cGray;
            _lblCtrl.Text = (reg ? "● " : "○ ") + "注册口 " + host + ":" + _cfg.RegisterPort + "：" + (reg ? "运行中" : "未通");
            _lblCtrl.ForeColor = reg ? _cGreen : _cGray;
        }

        void RefreshAccounts()
        {
            if (Engine.IsCloud(_cfg))
            {
                LauncherConfig c = _cfg;
                Task.Run(delegate
                {
                    string err;
                    List<AccountRow> rows = CloudDeploy.FetchAccounts(c, out err);
                    UiInvoke(delegate
                    {
                        if (rows == null) { Log("读取云端账号列表失败：" + err); return; }
                        ApplyAccounts(rows);
                    });
                });
                return;
            }
            string keepMain = _cbMain.Text;
            string keepSecond = _cbSecond.Text;
            string keepThird = _cbThird.Text;
            string keepFourth = _cbFourth.Text;
            try
            {
                List<AccountRow> rows = AccountDb.ListAccounts(Engine.DbPath(_cfg));
                _lvAccounts.BeginUpdate();
                _lvAccounts.Items.Clear();
                _cbMain.Items.Clear();
                _cbSecond.Items.Clear();
                _cbThird.Items.Clear();
                _cbFourth.Items.Clear();
                foreach (AccountRow r in rows)
                {
                    ListViewItem it = new ListViewItem(r.Name);
                    it.SubItems.Add(r.CharCount.ToString());
                    it.SubItems.Add(r.Cera.ToString("N0"));
                    it.SubItems.Add(r.Gm == 1 ? "是" : "否");
                    it.SubItems.Add(r.CreatedAt);
                    it.SubItems.Add(r.LastLogin);
                    _lvAccounts.Items.Add(it);
                    _cbMain.Items.Add(r.Name);
                    _cbSecond.Items.Add(r.Name);
                    _cbThird.Items.Add(r.Name);
                    _cbFourth.Items.Add(r.Name);
                }
                _lvAccounts.EndUpdate();
                _cbMain.Text = keepMain;
                _cbSecond.Text = keepSecond;
                _cbThird.Text = keepThird;
                _cbFourth.Text = keepFourth;
            }
            catch (Exception ex)
            {
                Log("读取账号列表失败：" + ex.Message);
            }
        }

        // 云端账号列表（/api/accounts）填充到列表与四个账号下拉框（UI 线程调用）
        void ApplyAccounts(List<AccountRow> rows)
        {
            string keepMain = _cbMain.Text;
            string keepSecond = _cbSecond.Text;
            string keepThird = _cbThird.Text;
            string keepFourth = _cbFourth.Text;
            try
            {
                _lvAccounts.BeginUpdate();
                _lvAccounts.Items.Clear();
                _cbMain.Items.Clear();
                _cbSecond.Items.Clear();
                _cbThird.Items.Clear();
                _cbFourth.Items.Clear();
                foreach (AccountRow r in rows)
                {
                    ListViewItem it = new ListViewItem(r.Name);
                    it.SubItems.Add(r.CharCount.ToString());
                    it.SubItems.Add(r.Cera.ToString("N0"));
                    it.SubItems.Add(r.Gm == 1 ? "是" : "否");
                    it.SubItems.Add(r.CreatedAt ?? "");
                    it.SubItems.Add(r.LastLogin ?? "");
                    _lvAccounts.Items.Add(it);
                    _cbMain.Items.Add(r.Name);
                    _cbSecond.Items.Add(r.Name);
                    _cbThird.Items.Add(r.Name);
                    _cbFourth.Items.Add(r.Name);
                }
                _lvAccounts.EndUpdate();
                _cbMain.Text = keepMain;
                _cbSecond.Text = keepSecond;
                _cbThird.Text = keepThird;
                _cbFourth.Text = keepFourth;
            }
            catch (Exception ex) { Log("填充账号列表失败：" + ex.Message); }
        }

        // ---------- 按钮逻辑 ----------
        void StartServerAsync()
        {
            if (_busy) return;
            CaptureCfgFromUi();
            if (Engine.IsCloud(_cfg))
            {
                ConfigStore.Save(_cfgPath, _cfg);
                StartCloudDeploy();
                return;
            }
            if (Engine.PortOpen(_cfg.GamePort, 150)) { Log("服务端已在运行（端口 " + _cfg.GamePort + " 已监听）"); return; }
            if (!File.Exists(_cfg.ServerExe)) { Log("找不到服务端 EXE：" + _cfg.ServerExe); MessageBox.Show(this, "找不到服务端 EXE：\r\n" + _cfg.ServerExe, "一键开服", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (!File.Exists(Path.Combine(_cfg.DataDir, "server.ini"))) { Log("数据目录缺少 server.ini：" + _cfg.DataDir); MessageBox.Show(this, "数据目录缺少 server.ini：\r\n" + _cfg.DataDir, "一键开服", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            CaptureCfgFromUi();
            ConfigStore.Save(_cfgPath, _cfg);
            SetBusy(true, "正在启动服务端…");
            Log("启动服务端：" + _cfg.ServerExe + " --serve --data-dir \"" + _cfg.DataDir + "\"");
            Task.Run(delegate
            {
                try
                {
                    Process p = Engine.StartServer(_cfg);
                    Log("服务端进程已拉起 PID " + p.Id + "，等待端口 " + _cfg.GamePort + " 就绪…");
                    bool ok = false;
                    int waited = 0;
                    while (waited < 20000)
                    {
                        if (p.HasExited) { Log("服务端进程提前退出，退出码 " + p.ExitCode); break; }
                        if (Engine.PortOpen(_cfg.GamePort, 120)) { ok = true; break; }
                        Thread.Sleep(250); waited += 250;
                    }
                    if (ok) Log("服务端已就绪（PID " + p.Id + "，端口 " + _cfg.GamePort + " 监听中）");
                    else Log("等待服务端端口超时，请查看 " + Path.Combine(_cfg.DataDir, "server_log.txt"));
                }
                catch (Exception ex) { Log("启动服务端失败：" + ex.Message); }
                finally { UiInvoke(delegate { SetBusy(false, null); }); }
                if (_cfg.StartGmWithServer) OpenGmCore(false);
            });
        }

        void StartCloudDeploy()
        {
            string host = (_cfg.CloudHost ?? "").Trim();
            if (host.Length == 0)
            {
                Log("云服务器公网 IP 未填写：请到【设置】页云服务器卡片填写并保存");
                MessageBox.Show(this, "请先在【设置】页填写云服务器公网 IP 和远程账号密码并保存。", "一键开服（云服务器）", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!Engine.IsLoopbackHost(host) && (((_cfg.CloudUser ?? "").Trim().Length == 0) || string.IsNullOrEmpty(_cfg.CloudPassword)))
            {
                Log("远程账号或密码未填写（设置 → 云服务器）");
                MessageBox.Show(this, "请先在【设置】页填写云服务器远程管理员账号和密码并保存。", "一键开服（云服务器）", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (string.IsNullOrEmpty(_cfg.WebGmToken))
            {
                _cfg.WebGmToken = CloudDeploy.NewToken();
                _tbToken.Text = _cfg.WebGmToken;
                ConfigStore.Save(_cfgPath, _cfg);
            }
            SetBusy(true, "正在部署到云服务器 " + host + " …");
            Log("【一键开服 · 云服务器模式】目标 " + host + "（远程目录 " + _cfg.CloudRemoteDir + "，游戏端口 " + _cfg.GamePort + "，注册端口 " + _cfg.RegisterPort + "，网页GM端口 " + _cfg.GmPort + "）");
            LauncherConfig c = _cfg;
            Task.Run(delegate
            {
                try
                {
                    bool ok = CloudDeploy.Deploy(c, Log);
                    if (!ok) Log("云服务器部署未全部成功，请按上方日志处理。");
                }
                catch (Exception ex) { Log("云服务器部署异常：" + ex.Message); }
                finally { UiInvoke(delegate { SetBusy(false, null); RefreshStatus(); RefreshAccounts(); }); }
            });
        }

        void StopServerAsync()
        {
            if (_busy) return;
            CaptureCfgFromUi();
            if (Engine.IsCloud(_cfg))
            {
                string host = Engine.ActiveHost(_cfg);
                if (!Engine.PortOpenHost(host, _cfg.GamePort, 600)) { Log("服务端当前未运行（" + host + ":" + _cfg.GamePort + " 未监听）"); return; }
                SetBusy(true, "正在停止云服务器服务端…");
                Log("请求停止云服务器服务端（" + host + "）…");
                LauncherConfig c = _cfg;
                Task.Run(delegate
                {
                    try { CloudDeploy.StopServer(c, Log); }
                    catch (Exception ex) { Log("停止云服务器服务端失败：" + ex.Message); }
                    finally { UiInvoke(delegate { SetBusy(false, null); RefreshStatus(); }); }
                });
                return;
            }
            if (!Engine.PortOpen(_cfg.GamePort, 150)) { Log("服务端当前未运行"); return; }
            SetBusy(true, "正在停止服务端…");
            Log("请求停止服务端（写 stop.request）…");
            Task.Run(delegate
            {
                try { Engine.StopServer(_cfg, Log); }
                catch (Exception ex) { Log("停止服务端失败：" + ex.Message); }
                finally { UiInvoke(delegate { SetBusy(false, null); RefreshStatus(); }); }
            });
        }

        void OpenGmAsync()
        {
            if (_busy) return;
            CaptureCfgFromUi();
            if (Engine.IsCloud(_cfg))
            {
                string host = Engine.ActiveHost(_cfg);
                if (!Engine.PortOpenHost(host, _cfg.GmPort, 800))
                {
                    Log("云服务器网页GM 未运行（" + host + ":" + _cfg.GmPort + " 不通），请先点【一键开服】部署/启动");
                    MessageBox.Show(this, "云服务器网页GM 未运行，请先点【一键开服】。", "一键打开GM", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string url = Engine.GmUrl(_cfg);
                Log("打开远程网页GM（带访问口令）：" + url);
                OpenBrowser(url);
                return;
            }
            if (Engine.PortOpen(_cfg.GmPort, 150))
            {
                Log("网页GM 已在运行，直接打开 " + Engine.GmUrl(_cfg));
                OpenBrowser(Engine.GmUrl(_cfg));
                return;
            }
            if (!File.Exists(_cfg.ServerExe)) { Log("找不到服务端 EXE：" + _cfg.ServerExe); return; }
            if (!File.Exists(Path.Combine(_cfg.WebRoot, "index.html"))) { Log("网页GM 目录缺少 index.html：" + _cfg.WebRoot); MessageBox.Show(this, "网页GM 目录缺少 index.html：\r\n" + _cfg.WebRoot, "一键打开GM", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            SetBusy(true, "正在启动网页GM…");
            Task.Run(delegate { OpenGmCore(true); });
        }

        void OpenGmCore(bool updateUi)
        {
            try
            {
                if (Engine.PortOpen(_cfg.GmPort, 150)) { Log("网页GM 已就绪：" + Engine.GmUrl(_cfg)); OpenBrowser(Engine.GmUrl(_cfg)); return; }
                Log("启动网页GM：--webgm --no-browser --data-dir \"" + _cfg.DataDir + "\" --port " + _cfg.GmPort + " --web-root \"" + _cfg.WebRoot + "\"");
                Process p = Engine.StartGm(_cfg);
                bool ok = Engine.WaitPort(_cfg.GmPort, true, 15000);
                if (ok) { Log("网页GM已启动（PID " + p.Id + "）：" + Engine.GmUrl(_cfg)); OpenBrowser(Engine.GmUrl(_cfg)); }
                else Log("网页GM 启动超时：端口 " + _cfg.GmPort + " 未监听");
            }
            catch (Exception ex) { Log("启动网页GM失败：" + ex.Message); }
            finally { if (updateUi) UiInvoke(delegate { SetBusy(false, null); RefreshStatus(); }); }
        }

        void StopGmAsync()
        {
            if (_busy) return;
            CaptureCfgFromUi();
            if (Engine.IsCloud(_cfg))
            {
                string host = Engine.ActiveHost(_cfg);
                if (!Engine.PortOpenHost(host, _cfg.GmPort, 600)) { Log("网页GM 当前未运行"); return; }
                SetBusy(true, "正在停止云服务器网页GM…");
                LauncherConfig c = _cfg;
                Task.Run(delegate
                {
                    try { CloudDeploy.StopGm(c, Log); }
                    catch (Exception ex) { Log("停止云服务器网页GM 失败：" + ex.Message); }
                    finally { UiInvoke(delegate { SetBusy(false, null); RefreshStatus(); }); }
                });
                return;
            }
            if (!Engine.PortOpen(_cfg.GmPort, 150)) { Log("网页GM 当前未运行"); return; }
            SetBusy(true, "正在停止网页GM…");
            Task.Run(delegate
            {
                try { Engine.StopGm(_cfg, Log); }
                catch (Exception ex) { Log("停止网页GM 失败：" + ex.Message); }
                finally { UiInvoke(delegate { SetBusy(false, null); RefreshStatus(); }); }
            });
        }

        void OpenBrowser(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log("打开浏览器失败：" + ex.Message + "，请手动访问 " + url); }
        }

        void RegisterAsync()
        {
            if (_busy) return;
            CaptureCfgFromUi();
            string name = _tbRegUser.Text.Trim();
            string pwd = _tbRegPwd.Text;
            bool gm = _chkRegGm.Checked;
            if (!Regex.IsMatch(name, "^[A-Za-z0-9_]{2,20}$"))
            {
                _lblRegHint.ForeColor = _cRed;
                _lblRegHint.Text = "账号需为 2~20 位字母/数字/下划线";
                return;
            }
            if (pwd.Length < 1 || pwd.Length > 32) { _lblRegHint.ForeColor = _cRed; _lblRegHint.Text = "密码长度需为 1~32 位"; return; }
            if (pwd.IndexOf('?') >= 0) { _lblRegHint.ForeColor = _cRed; _lblRegHint.Text = "密码不能包含 ? 字符（自动登录参数分隔符）"; return; }
            if (Engine.IsCloud(_cfg))
            {
                SetBusy(true, "正在注册账号（云端 /api/register）…");
                _lblRegHint.ForeColor = _cGray; _lblRegHint.Text = "正在提交到云服务器…";
                LauncherConfig c = _cfg;
                Task.Run(delegate
                {
                    string msg; bool ok;
                    try { ok = CloudDeploy.RegisterAccount(c, name, pwd, gm, out msg); }
                    catch (Exception ex) { ok = false; msg = "注册异常：" + ex.Message; }
                    Log(msg);
                    UiInvoke(delegate
                    {
                        _lblRegHint.ForeColor = ok ? _cGreen : _cRed;
                        _lblRegHint.Text = msg;
                        if (ok)
                        {
                            _tbRegUser.Text = ""; _tbRegPwd.Text = ""; _chkRegGm.Checked = false;
                            if (_cbMain.Text.Trim().Length == 0) _cbMain.Text = name;
                            RefreshAccounts();
                        }
                        SetBusy(false, null);
                    });
                });
                return;
            }
            if (!File.Exists(Engine.DbPath(_cfg))) { _lblRegHint.ForeColor = _cRed; _lblRegHint.Text = "找不到数据库：" + Engine.DbPath(_cfg); return; }
            SetBusy(true, "正在注册账号（PBKDF2-SHA256 60 万轮）…");
            _lblRegHint.ForeColor = _cGray; _lblRegHint.Text = "正在计算口令哈希…";
            Task.Run(delegate
            {
                string msg; bool ok;
                try { ok = AccountDb.Register(Engine.DbPath(_cfg), name, pwd, gm, out msg); }
                catch (Exception ex) { ok = false; msg = "注册异常：" + ex.Message; }
                Log(msg);
                UiInvoke(delegate
                {
                    _lblRegHint.ForeColor = ok ? _cGreen : _cRed;
                    _lblRegHint.Text = msg;
                    if (ok)
                    {
                        _tbRegUser.Text = ""; _tbRegPwd.Text = ""; _chkRegGm.Checked = false;
                        if (_cbMain.Text.Trim().Length == 0) _cbMain.Text = name;
                        RefreshAccounts();
                    }
                    SetBusy(false, null);
                });
            });
        }

        void PlayAsync(int count)
        {
            if (_busy) return;
            if (count != 2 && count != 4) count = 1;
            CaptureCfgFromUi();
            string title = count == 4 ? "一键4开" : (count == 2 ? "一键双开" : "启动游戏");
            string exeName = string.IsNullOrEmpty(_cfg.ClientExe) ? "DNF.exe" : _cfg.ClientExe;
            string exe = Path.Combine(_cfg.ClientDir, exeName);
            if (!File.Exists(exe)) { Log("找不到客户端 EXE：" + exe); MessageBox.Show(this, "找不到客户端 EXE：\r\n" + exe + "\r\n请到【设置】页确认客户端目录。", title, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            string playHost = Engine.ActiveHost(_cfg);
            if (!Engine.PortOpenHost(playHost, _cfg.GamePort, 600)) { Log("服务端未运行（" + playHost + ":" + _cfg.GamePort + " 未监听），请先点【一键开服】"); MessageBox.Show(this, "服务端未运行（" + playHost + ":" + _cfg.GamePort + "），请先点【一键开服】。", title, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }

            string[] accs = new string[] { _cfg.MainAccount, _cfg.SecondAccount, _cfg.ThirdAccount, _cfg.FourthAccount };
            string[] pwds = new string[] { _cfg.MainPassword, _cfg.SecondPassword, _cfg.ThirdPassword, _cfg.FourthPassword };
            string[] labels = new string[] { "主账号", "副账号", "三号", "四号" };
            for (int i = 0; i < count; i++)
            {
                string a = accs[i] ?? "", pw = pwds[i] ?? "";
                if (!Regex.IsMatch(a, "^[A-Za-z0-9_]{2,20}$") || string.IsNullOrEmpty(pw) || pw.IndexOf('?') >= 0 || pw.IndexOf(' ') >= 0)
                {
                    Log(labels[i] + "或密码无效（账号 2~20 位字母/数字/下划线，密码不能含 ? 或空格）—— " + title + " 需要 " + count + " 个有效账号");
                    MessageBox.Show(this, labels[i] + "或密码无效。", title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            // 同一账号不能占两格：服务端 s230 起同账号在线互斥（后登会顶掉先登），4 个窗口必须 4 个不同账号
            for (int i = 0; i < count; i++)
                for (int j = i + 1; j < count; j++)
                    if (string.Equals(accs[i], accs[j], StringComparison.OrdinalIgnoreCase))
                    {
                        Log(title + "：账号重复（" + labels[i] + " 与 " + labels[j] + " 都是 " + accs[i] + "），同一账号在线互斥会顶号，请换成不同账号");
                        MessageBox.Show(this, "账号重复：" + labels[i] + " 与 " + labels[j] + " 都是 " + accs[i] + "。\r\n同一账号在线互斥会顶号，请换成不同账号。", title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

            ConfigStore.Save(_cfgPath, _cfg);
            SetBusy(true, count == 4 ? "正在一键4开…" : (count == 2 ? "正在一键双开…" : "正在启动游戏…"));
            List<string> parts = new List<string>();
            for (int i = 0; i < count; i++) parts.Add(labels[i] + " " + accs[i]);
            Log(title + "：" + string.Join(" / ", parts.ToArray()) + " → " + exe);
            Task.Run(delegate
            {
                List<Process> started = new List<Process>();
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        Process p = Engine.LaunchGame(_cfg, accs[i], pwds[i]);
                        started.Add(p);
                        Log("已启动第 " + (i + 1) + " 个游戏进程 PID " + p.Id + "（" + labels[i] + " " + accs[i] + "）");
                        bool win = Engine.WaitMainWindow(p, 25000);
                        Log(win ? labels[i] + "窗口已出现（PID " + p.Id + "）" : labels[i] + "窗口 25 秒内未出现（进程" + (p.HasExited ? "已退出" : "仍存活") + "）");
                        if (count > 1 && i < count - 1)
                        {
                            Log("等待 3 秒后启动下一个…");
                            Thread.Sleep(3000);
                        }
                    }
                    int alive = 0;
                    List<string> states = new List<string>();
                    List<string> pids = new List<string>();
                    for (int i = 0; i < started.Count; i++)
                    {
                        if (!started[i].HasExited) alive++;
                        states.Add(labels[i] + "=" + (started[i].HasExited ? "已退出" : "存活"));
                        pids.Add(started[i].Id.ToString());
                    }
                    string pidText = string.Join(" / ", pids.ToArray());
                    if (alive == count) Log("【" + title + "成功】" + count + " 个游戏实例均在运行：PID " + pidText);
                    else Log("【" + title + "失败】存活 " + alive + "/" + count + "：" + string.Join(" ", states.ToArray()) + "（PID " + pidText + "）");
                    // s327：自动过选频道/选角色屏（T8 兜底）——每个存活窗口一个后台线程，不阻塞 UI
                    if (alive > 0)
                    {
                        Log("自动进入频道：后台等待过「选择频道 / 选择角色」屏（最长 120 秒）…");
                        for (int i = 0; i < started.Count; i++)
                        {
                            if (started[i].HasExited) continue;
                            Process qp = started[i];
                            Thread th = new Thread(delegate()
                            {
                                try { AutoPilot.Run(qp, Log, 120); }
                                catch (Exception ex) { Log("自动过屏异常（PID " + qp.Id + "）：" + ex.Message); }
                            });
                            th.IsBackground = true; th.Start();
                        }
                    }
                }
                catch (Exception ex) { Log(title + "失败：" + ex.Message); }
                finally { UiInvoke(delegate { SetBusy(false, null); }); }
            });
        }


        void OpenTurboForm()
        {
            CaptureCfgFromUi();
            TurboForm f = new TurboForm(_cfg, Log);
            try { f.Icon = this.Icon; } catch { }
            f.Show(this);
        }

        void OpenAvatarForm()
        {
            CaptureCfgFromUi();
            AvatarDisjointForm f = new AvatarDisjointForm(_cfg, Log);
            try { f.Icon = this.Icon; } catch { }
            f.Show(this);
        }

        void OpenPetForm()
        {
            CaptureCfgFromUi();
            PetConvertForm f = new PetConvertForm(_cfg, Log);
            try { f.Icon = this.Icon; } catch { }
            f.Show(this);
        }

        void OpenFpsBoard()
        {
            CaptureCfgFromUi();
            if (_fpsBoard != null && !_fpsBoard.IsDisposed)
            {
                _fpsBoard.BringToFront();
                _fpsBoard.Activate();
                return;
            }
            _fpsBoard = new FpsBoardForm(_cfg, Log);
            try { _fpsBoard.Icon = this.Icon; } catch { }
            // 不能带 owner：否则主窗口最小化时置顶计数板也会被一起隐藏
            _fpsBoard.Show();
            Log("FPS 计数板已打开（顶置悬浮，读取游戏内辅实时帧率）");
        }

        void OpenCatalogForm()
        {
            CaptureCfgFromUi();
            if (_catalog != null && !_catalog.IsDisposed)
            {
                _catalog.BringToFront();
                _catalog.Activate();
                return;
            }
            _catalog = new CatalogForm(_cfg, Log);
            try { _catalog.Icon = this.Icon; } catch { }
            _catalog.Show(this);
            Log("图鉴词典已打开（读取客户端目录 qol_db.txt）");
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            try { if (_fpsBoard != null && !_fpsBoard.IsDisposed) _fpsBoard.Close(); } catch { }
            try { if (_catalog != null && !_catalog.IsDisposed) _catalog.Close(); } catch { }
            CaptureCfgFromUi();
            ConfigStore.Save(_cfgPath, _cfg);
            base.OnFormClosing(e);
        }
    }

    // ============================ 入口 ============================
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string cfgPath = Path.Combine(appDir, "launcher-config.json");
            LauncherConfig cfg = ConfigStore.Load(cfgPath, appDir);
            if (args != null && args.Length > 0 && args[0] == "--cli")
                return Cli.Run(args, cfg, cfgPath, appDir);

            if (!File.Exists(cfgPath)) ConfigStore.Save(cfgPath, cfg);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(cfg, cfgPath, appDir));
            return 0;
        }
    }
}
