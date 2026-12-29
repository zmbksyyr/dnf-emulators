// ACT8 一键登录器 · 云服务器（Windows Server）全自动部署 + 远程管理（2026-12-28 6号DBDS1227）
// 流程：填云服务器公网 IP + 管理员账号密码 → SMB(445) 把 Server（exe+runtime）+ GM\webroot 传到 <远程目录> →
//       生成 server.ini(listen_ip=0.0.0.0 / client_ip=云IP / port / register_port) 与启动脚本 →
//       WMI(135) 远程执行 bootstrap.bat：放行防火墙 7001/7003/6061、注册开机任务 ACT8_Server/ACT8_WebGM 并立即启动 →
//       本机自检 7001/7003/6061 端口。之后【一键打开GM】打开 http://云IP:6061/?token=口令（远程网页GM 带口令保护）、
//       【注册账号】走 https 不需要，走 http /api/register（X-ACT8-Token）、账号列表读 /api/accounts。
// 另：IP 填 127.0.0.1 时为“本机演练”：把文件复制到 远程目录 并在本机按同样配置启动，便于先验证流程。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Act8Launcher
{
    public static class CloudDeploy
    {
        public static string NewToken()
        {
            byte[] b = new byte[8];
            using (RNGCryptoServiceProvider r = new RNGCryptoServiceProvider()) r.GetBytes(b);
            return "act8_" + BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
        }

        // ------------------------------------------------------------------ 部署入口
        public static bool Deploy(LauncherConfig cfg, Action<string> log)
        {
            string host = (cfg.CloudHost ?? "").Trim();
            if (host.Length == 0) { log("云服务器公网 IP 未填写，请在【设置】页填写后保存"); return false; }
            if (!Regex.IsMatch(cfg.CloudUser ?? "", "^[A-Za-z0-9_.\\-\\\\@]{1,64}$")) { log("远程账号格式不正确：" + cfg.CloudUser); return false; }
            if (string.IsNullOrEmpty(cfg.WebGmToken)) cfg.WebGmToken = NewToken();
            if (!Regex.IsMatch(cfg.WebGmToken, "^[A-Za-z0-9_\\-]{6,64}$"))
            {
                cfg.WebGmToken = NewToken();
                log("网页GM访问口令含非法字符，已自动改为：" + cfg.WebGmToken);
            }
            if (cfg.RegisterPort <= 0) cfg.RegisterPort = 7003;
            if (!File.Exists(cfg.ServerExe)) { log("找不到服务端 EXE：" + cfg.ServerExe); return false; }
            if (!Directory.Exists(cfg.DataDir) || !File.Exists(Path.Combine(cfg.DataDir, "server.ini"))) { log("数据目录缺少 server.ini：" + cfg.DataDir); return false; }
            if (!File.Exists(Path.Combine(cfg.WebRoot, "index.html"))) { log("找不到网页GM目录（缺 index.html）：" + cfg.WebRoot); return false; }
            string remoteDir = (cfg.CloudRemoteDir ?? "").Trim();
            if (remoteDir.Length == 0) remoteDir = @"C:\ACT8Server";
            remoteDir = remoteDir.TrimEnd('\\', '/');
            if (!Regex.IsMatch(remoteDir, "^[A-Za-z]:\\\\")) { log("远程目录需为盘符绝对路径（如 C:\\ACT8Server）：" + remoteDir); return false; }
            if (Engine.IsLoopbackHost(host))
                return DeployLoopback(cfg, remoteDir, log);
            return DeployRemote(cfg, host, remoteDir, log);
        }

        // ------------------------------------------------------------------ 远程部署（SMB + WMI）
        static bool DeployRemote(LauncherConfig cfg, string host, string remoteDir, Action<string> log)
        {
            log("== 开始部署到云服务器 " + host + " → 远程目录 " + remoteDir + " ==");
            bool p445 = Engine.PortOpenHost(host, 445, 1800);
            bool p135 = Engine.PortOpenHost(host, 135, 1800);
            bool p3389 = Engine.PortOpenHost(host, 3389, 1200);
            log("端口预检：445(文件共享)=" + (p445 ? "通" : "不通") + "，135(WMI 远程执行)=" + (p135 ? "通" : "不通") + "，3389(远程桌面)=" + (p3389 ? "通" : "不通"));
            if (!p445)
            {
                log("【失败】云服务器 445 端口不通：请到云厂商控制台 → 防火墙/安全组放行 TCP 445（部署传文件用），并确认云服务器 Windows 防火墙允许“文件和打印机共享”。放行后再点【一键开服】。");
                return false;
            }
            bool connected = false;
            try
            {
                string uncIpc = @"\\" + host + @"\IPC$";
                string userArg = host + "\\" + cfg.CloudUser.Trim();
                int netDeleteCode;
                RunCapture("net.exe", "use \"" + uncIpc + "\" /delete /y", 8000, out netDeleteCode);
                int netCode;
                string netOut = RunCapture("net.exe", "use \"" + uncIpc + "\" \"" + (cfg.CloudPassword ?? "") + "\" /user:\"" + userArg + "\" /persistent:no", 15000, out netCode);
                if (netCode != 0 || !Directory.Exists(@"\\" + host + @"\C$"))
                {
                    log("【失败】SMB 登录失败：net use 返回 " + netCode + "：" + FirstLines(netOut, 3));
                    log("请检查：① 账号/密码是否为云服务器管理员（默认 Administrator）；② 云服务器已放行 445；③ 若用非 Administrator 管理员账号，需在云服务器启用 LocalAccountTokenFilterPolicy 或改用 Administrator。");
                    return false;
                }
                connected = true;
                string uncRoot = UncRoot(host, remoteDir);
                try { Directory.CreateDirectory(uncRoot); }
                catch (Exception ex) { log("【失败】无法创建远程目录 " + uncRoot + "：" + ex.Message); return false; }

                int copied = 0, skipped = 0; long bytes = 0;
                Action<string, string> copy = delegate(string src, string dst)
                {
                    try
                    {
                        if (File.Exists(dst))
                        {
                            FileInfo di = new FileInfo(dst);
                            FileInfo si = new FileInfo(src);
                            if (di.Length == si.Length) { skipped++; return; }
                        }
                        File.Copy(src, dst, true);
                        copied++; bytes += new FileInfo(src).Length;
                    }
                    catch (Exception ex) { throw new Exception("复制失败 " + src + " → " + dst + "：" + ex.Message); }
                };
                log("正在上传服务端与网页GM文件（略过大小相同的未变文件）…");
                string rServer = uncRoot + "\\Server";
                string rRuntime = rServer + "\\runtime";
                string rGm = uncRoot + "\\GM\\webroot";
                Directory.CreateDirectory(rRuntime);
                Directory.CreateDirectory(rGm);
                copy(cfg.ServerExe, rServer + "\\60ACT8.Server.exe");
                log("  · 服务端 EXE 已上传（" + new FileInfo(cfg.ServerExe).Length.ToString("N0") + " B）");
                foreach (string f in Directory.GetFiles(cfg.DataDir))
                {
                    string n = Path.GetFileName(f);
                    if (IsSkipRuntimeFile(n)) continue;
                    copy(f, rRuntime + "\\" + n);
                }
                foreach (string d in Directory.GetDirectories(cfg.DataDir))
                {
                    string dn = Path.GetFileName(d);
                    if (dn.Equals("logs", StringComparison.OrdinalIgnoreCase)) continue;
                    CopyDirLocal(d, rRuntime + "\\" + dn, copy);
                }
                CopyDirLocal(cfg.WebRoot, rGm, copy);
                log("上传完成：复制 " + copied + " 个文件（" + (bytes / 1048576.0).ToString("F1") + " MB），跳过未变 " + skipped + " 个。");

                // 云端 server.ini：对外监听 + 对外 IP
                string iniText = File.ReadAllText(Path.Combine(cfg.DataDir, "server.ini"), Encoding.UTF8);
                iniText = SetIni(iniText, "network", "listen_ip", "0.0.0.0");
                iniText = SetIni(iniText, "network", "client_ip", host);
                iniText = SetIni(iniText, "network", "port", cfg.GamePort.ToString());
                iniText = SetIni(iniText, "network", "register_port", cfg.RegisterPort.ToString());
                File.WriteAllText(rRuntime + "\\server.ini", iniText, new UTF8Encoding(false));
                log("已写入云端 server.ini：listen_ip=0.0.0.0，client_ip=" + host + "，port=" + cfg.GamePort + "，register_port=" + cfg.RegisterPort);

                WriteScripts(cfg, uncRoot, remoteDir, log);
                log("已生成启动脚本：run_server.bat / run_webgm.bat / bootstrap.bat（开机任务 ACT8_Server、ACT8_WebGM）");

                if (!p135)
                {
                    log("【需手动一步】135(WMI) 不通，无法自动远程启动。请用远程桌面登录云服务器（" + host + "），以管理员身份运行：" + remoteDir + "\\bootstrap.bat");
                    log("运行完成后回到本页再点一次【一键开服】即可检测端口并进入远程管理；也可以在云厂商安全组临时放行 TCP 135 后重试自动部署。");
                    if (CheckCloudPorts(cfg, host, log)) { log("检测到云端端口已在运行。"); return true; }
                    return false;
                }

                // WMI 远程执行 bootstrap.bat（输出重定向到 bootstrap_log.txt，随后读回）
                string logFile = remoteDir + "\\bootstrap_log.txt";
                string cmdLine = (remoteDir.IndexOf(' ') >= 0)
                    ? "cmd.exe /c \"\"" + remoteDir + "\\bootstrap.bat\" > \"" + logFile + "\" 2>&1\""
                    : "cmd.exe /c " + remoteDir + "\\bootstrap.bat > " + logFile + " 2>&1";
                log("通过 WMI 远程执行 bootstrap.bat（放行防火墙 7001/7003/6061 + 注册开机任务 + 启动服务端/网页GM）…");
                string wmiMsg;
                bool wmiOk = WmiRun(host, cfg.CloudUser.Trim(), cfg.CloudPassword ?? "", cmdLine, out wmiMsg, log);
                if (!wmiOk)
                {
                    log("【WMI 远程执行失败】" + wmiMsg);
                    log("请改用远程桌面登录云服务器，以管理员身份运行 " + remoteDir + "\\bootstrap.bat；运行后回本页再点【一键开服】检测。");
                    if (CheckCloudPorts(cfg, host, log)) { log("检测到云端端口已在运行。"); return true; }
                    return false;
                }
                Thread.Sleep(2500);
                try
                {
                    string blog = Path.Combine(uncRoot, "bootstrap_log.txt");
                    if (File.Exists(blog))
                    {
                        string[] bl = File.ReadAllLines(blog, Encoding.Default);
                        foreach (string line in bl.Take(12)) if (line.Trim().Length > 0) log("  [云端] " + line.Trim());
                    }
                }
                catch { }
                log("已触发云端启动，等待端口就绪（游戏 " + cfg.GamePort + " / 注册 " + cfg.RegisterPort + " / 网页GM " + cfg.GmPort + "，最长约 40 秒）…");
                return CheckCloudPorts(cfg, host, log);
            }
            catch (Exception ex)
            {
                log("【失败】部署异常：" + ex.Message);
                return false;
            }
            finally
            {
                if (connected)
                {
                    try { int dx; RunCapture("net.exe", "use \"\\\\" + host + "\\IPC$\" /delete /y", 5000, out dx); } catch { }
                }
            }
        }

        static bool CheckCloudPorts(LauncherConfig cfg, string host, Action<string> log)
        {
            DateTime t0 = DateTime.Now;
            bool srv = false, reg = false, gm = false;
            while ((DateTime.Now - t0).TotalSeconds < 40)
            {
                if (!srv) srv = Engine.PortOpenHost(host, cfg.GamePort, 400);
                if (!reg) reg = Engine.PortOpenHost(host, cfg.RegisterPort, 400);
                if (!gm) gm = Engine.PortOpenHost(host, cfg.GmPort, 400);
                if (srv && reg && gm) break;
                Thread.Sleep(1200);
            }
            log("端口自检：服务端 " + host + ":" + cfg.GamePort + "=" + (srv ? "运行中" : "未通") +
                "，注册口 " + host + ":" + cfg.RegisterPort + "=" + (reg ? "运行中" : "未通") +
                "，网页GM " + host + ":" + cfg.GmPort + "=" + (gm ? "运行中" : "未通"));
            if (srv && reg && gm)
            {
                log("【云服务器部署成功】服务端 / 玩家注册口（7003）/ 远程网页GM 已全部在线。");
                log("玩家连接信息 → 玩家登录器：服务器地址 " + host + "，游戏端口 " + cfg.GamePort + "，注册端口 " + cfg.RegisterPort + "（玩家自己注册账号后登录）。");
                log("服主管理 → 点【一键打开GM】自动打开 http://" + host + ":" + cfg.GmPort + "/?token=" + cfg.WebGmToken + "（已带访问口令）；以后重启云服务器会自动开服（开机任务 ACT8_Server / ACT8_WebGM）。");
                return true;
            }
            log("【未全部就绪】常见原因：① 云厂商安全组未放行 TCP " + cfg.GamePort + "/" + cfg.RegisterPort + "/" + cfg.GmPort + " → 请到云厂商控制台放行；② 云端服务启动失败 → 远程桌面登录后查看 " + cfg.CloudRemoteDir + "\\Server\\runtime\\server_log.txt / webgm_log.txt / bootstrap_log.txt。");
            return false;
        }

        // ------------------------------------------------------------------ 本机演练（IP=127.0.0.1）
        static bool DeployLoopback(LauncherConfig cfg, string remoteDir, Action<string> log)
        {
            log("== 本机演练模式（IP=127.0.0.1）：复制发布文件到 " + remoteDir + " 并按云端配置启动 ==");
            try
            {
                string rServer = Path.Combine(remoteDir, "Server");
                string rRuntime = Path.Combine(rServer, "runtime");
                string rGm = Path.Combine(remoteDir, "GM", "webroot");
                Directory.CreateDirectory(rRuntime);
                Directory.CreateDirectory(rGm);
                int copied = 0, skipped = 0; long bytes = 0;
                Action<string, string> copy = delegate(string src, string dst)
                {
                    if (File.Exists(dst) && new FileInfo(dst).Length == new FileInfo(src).Length) { skipped++; return; }
                    File.Copy(src, dst, true);
                    copied++; bytes += new FileInfo(src).Length;
                };
                copy(cfg.ServerExe, Path.Combine(rServer, "60ACT8.Server.exe"));
                foreach (string f in Directory.GetFiles(cfg.DataDir))
                {
                    if (IsSkipRuntimeFile(Path.GetFileName(f))) continue;
                    copy(f, Path.Combine(rRuntime, Path.GetFileName(f)));
                }
                foreach (string d in Directory.GetDirectories(cfg.DataDir))
                {
                    string dn = Path.GetFileName(d);
                    if (dn.Equals("logs", StringComparison.OrdinalIgnoreCase)) continue;
                    CopyDirLocal(d, Path.Combine(rRuntime, dn), copy);
                }
                CopyDirLocal(cfg.WebRoot, rGm, copy);
                log("文件就绪（复制 " + copied + "，跳过 " + skipped + "，共 " + (bytes / 1048576.0).ToString("F1") + " MB）");
                string iniText = File.ReadAllText(Path.Combine(cfg.DataDir, "server.ini"), Encoding.UTF8);
                iniText = SetIni(iniText, "network", "listen_ip", "0.0.0.0");
                iniText = SetIni(iniText, "network", "client_ip", "127.0.0.1");
                iniText = SetIni(iniText, "network", "port", cfg.GamePort.ToString());
                iniText = SetIni(iniText, "network", "register_port", cfg.RegisterPort.ToString());
                File.WriteAllText(Path.Combine(rRuntime, "server.ini"), iniText, new UTF8Encoding(false));
                WriteScripts(cfg, remoteDir, remoteDir, log);
                try { string stop = Path.Combine(rRuntime, "stop.request"); if (File.Exists(stop)) File.Delete(stop); } catch { }

                if (!Engine.PortOpenHost("127.0.0.1", cfg.GamePort, 200))
                {
                    Engine.Spawn(Path.Combine(rServer, "60ACT8.Server.exe"), "--serve --data-dir \"" + rRuntime + "\"", rServer, true);
                    log("已启动演练服务端（--serve）…");
                }
                else log("端口 " + cfg.GamePort + " 已在监听，跳过重复启动服务端。");
                if (!Engine.PortOpenHost("127.0.0.1", cfg.GmPort, 200))
                {
                    string gmArgs = "--webgm --no-browser --bind 0.0.0.0 --token " + cfg.WebGmToken +
                        " --data-dir \"" + rRuntime + "\" --port " + cfg.GmPort + " --web-root \"" + Path.Combine(remoteDir, "GM", "webroot") + "\"";
                    Engine.Spawn(Path.Combine(rServer, "60ACT8.Server.exe"), gmArgs, Path.Combine(remoteDir, "GM"), true);
                    log("已启动演练网页GM（--webgm --bind 0.0.0.0 --token）…");
                }
                else log("端口 " + cfg.GmPort + " 已在监听，跳过重复启动网页GM。");
                return CheckCloudPorts(cfg, "127.0.0.1", log);
            }
            catch (Exception ex)
            {
                log("【失败】本机演练部署异常：" + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------ 停止
        public static bool StopServer(LauncherConfig cfg, Action<string> log)
        {
            string host = (cfg.CloudHost ?? "").Trim();
            if (Engine.IsLoopbackHost(host))
            {
                string rdir = (cfg.CloudRemoteDir ?? @"C:\ACT8Server").TrimEnd('\\');
                string stopFile = Path.Combine(rdir, "Server", "runtime", "stop.request");
                if (!Engine.PortOpenHost("127.0.0.1", cfg.GamePort, 200)) { log("服务端当前未运行"); return true; }
                try { File.WriteAllText(stopFile, "stop", new UTF8Encoding(false)); } catch (Exception ex) { log("写 stop.request 失败：" + ex.Message); }
                if (Engine.WaitPortHost("127.0.0.1", cfg.GamePort, false, 15000)) { log("演练服务端已停止（stop.request 生效）"); return true; }
                int n = Engine.KillByCmdline("--serve", log);
                Engine.WaitPortHost("127.0.0.1", cfg.GamePort, false, 5000);
                log("stop.request 超时，已强制结束 --serve 进程 " + n + " 个");
                return !Engine.PortOpenHost("127.0.0.1", cfg.GamePort, 200);
            }
            if (!Engine.PortOpenHost(host, cfg.GamePort, 600)) { log("云服务器服务端当前未运行（" + host + ":" + cfg.GamePort + " 未监听）"); return true; }
            string err;
            string resp = Engine.CloudApi(cfg, "POST", "/api/shutdown-request", "{}", out err);
            if (resp != null) log("已通过远程网页GM请求优雅停服：" + Short(resp));
            else
            {
                log("远程网页GM停服接口不可用（" + err + "），改用 WMI 结束云端 --serve 进程…");
                WmiKillByCmdline(host, cfg.CloudUser.Trim(), cfg.CloudPassword ?? "", "--serve", log);
            }
            if (Engine.WaitPortHost(host, cfg.GamePort, false, 15000)) { log("云服务器服务端已停止"); return true; }
            WmiKillByCmdline(host, cfg.CloudUser.Trim(), cfg.CloudPassword ?? "", "--serve", log);
            bool stopped = Engine.WaitPortHost(host, cfg.GamePort, false, 6000);
            log(stopped ? "云服务器服务端已停止（WMI 结束）" : "云服务器服务端停止失败：端口 " + cfg.GamePort + " 仍可连接");
            return stopped;
        }

        public static bool StopGm(LauncherConfig cfg, Action<string> log)
        {
            string host = (cfg.CloudHost ?? "").Trim();
            if (!Engine.PortOpenHost(host, cfg.GmPort, 600)) { log("网页GM 当前未运行"); return true; }
            if (Engine.IsLoopbackHost(host))
            {
                int n = Engine.KillByCmdline("--webgm", log);
                Engine.WaitPortHost("127.0.0.1", cfg.GmPort, false, 5000);
                log("已结束演练网页GM 进程 " + n + " 个");
                return true;
            }
            int k = WmiKillByCmdline(host, cfg.CloudUser.Trim(), cfg.CloudPassword ?? "", "--webgm", log);
            bool stopped = Engine.WaitPortHost(host, cfg.GmPort, false, 6000);
            log(stopped ? "已结束云端网页GM 进程 " + k + " 个（开机任务 ACT8_WebGM 仍在，云服务器重启后会自动再起）" : "云端网页GM 停止失败：端口 " + cfg.GmPort + " 仍可连接");
            return stopped;
        }

        // ------------------------------------------------------------------ 远程注册 / 账号列表
        public static bool RegisterAccount(LauncherConfig cfg, string account, string password, bool gm, out string message)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> req = new Dictionary<string, object>();
            req["account"] = account; req["password"] = password; req["gm"] = gm; req["cera"] = 1000000;
            string err;
            string resp = Engine.CloudApi(cfg, "POST", "/api/register", js.Serialize(req), out err);
            if (resp == null) { message = "远程注册失败：" + err; return false; }
            try
            {
                Dictionary<string, object> root = js.Deserialize<Dictionary<string, object>>(resp);
                bool ok = root.ContainsKey("ok") && root["ok"] != null && Convert.ToBoolean(root["ok"]);
                if (ok)
                {
                    message = "账号注册成功（已同步到云服务器数据库，" + (gm ? "GM 权限" : "普通玩家") + "，初始点券 1,000,000）";
                    return true;
                }
                message = "注册失败：" + (root.ContainsKey("error") && root["error"] != null ? Convert.ToString(root["error"]) : resp);
                return false;
            }
            catch (Exception ex) { message = "解析注册返回失败：" + ex.Message; return false; }
        }

        public static List<AccountRow> FetchAccounts(LauncherConfig cfg, out string error)
        {
            error = "";
            string resp = Engine.CloudApi(cfg, "GET", "/api/accounts", null, out error);
            if (resp == null) return null;
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> root = js.Deserialize<Dictionary<string, object>>(resp);
                object okv;
                if (!root.TryGetValue("ok", out okv) || okv == null || !Convert.ToBoolean(okv))
                {
                    error = root.ContainsKey("error") ? Convert.ToString(root["error"]) : resp;
                    return null;
                }
                List<AccountRow> list = new List<AccountRow>();
                object arrObj;
                System.Collections.IEnumerable arrEnum = root.TryGetValue("accounts", out arrObj) && !(arrObj is string) ? (arrObj as System.Collections.IEnumerable) : null;
                if (arrEnum != null)
                {
                    foreach (object o in arrEnum)
                    {
                        Dictionary<string, object> d = o as Dictionary<string, object>;
                        if (d == null) continue;
                        AccountRow r = new AccountRow();
                        r.Name = d.ContainsKey("account_name") && d["account_name"] != null ? Convert.ToString(d["account_name"]) : "";
                        r.CharCount = d.ContainsKey("char_count") && d["char_count"] != null ? Convert.ToInt32(d["char_count"]) : 0;
                        r.Cera = d.ContainsKey("cera") && d["cera"] != null ? Convert.ToInt64(d["cera"]) : 0;
                        r.Gm = d.ContainsKey("gm_enabled") && d["gm_enabled"] != null ? Convert.ToInt32(d["gm_enabled"]) : 0;
                        r.CreatedAt = d.ContainsKey("created_at") && d["created_at"] != null ? Convert.ToString(d["created_at"]) : "";
                        r.LastLogin = d.ContainsKey("last_login_at") && d["last_login_at"] != null ? Convert.ToString(d["last_login_at"]) : "";
                        list.Add(r);
                    }
                }
                return list;
            }
            catch (Exception ex) { error = "解析账号列表失败：" + ex.Message; return null; }
        }

        // ------------------------------------------------------------------ 脚本与 ini
        static void WriteScripts(LauncherConfig cfg, string targetRoot, string remoteDir, Action<string> log)
        {
            string token = cfg.WebGmToken;
            string runServer =
                "@echo off\r\n" +
                "cd /d \"%~dp0Server\"\r\n" +
                "\"%~dp0Server\\60ACT8.Server.exe\" --serve --data-dir \"%~dp0Server\\runtime\" >> \"%~dp0Server\\runtime\\server_log.txt\" 2>&1\r\n";
            string runGm =
                "@echo off\r\n" +
                "cd /d \"%~dp0GM\"\r\n" +
                "\"%~dp0Server\\60ACT8.Server.exe\" --webgm --no-browser --bind 0.0.0.0 --token " + token +
                " --data-dir \"%~dp0Server\\runtime\" --port " + cfg.GmPort + " --web-root \"%~dp0GM\\webroot\" >> \"%~dp0Server\\runtime\\webgm_log.txt\" 2>&1\r\n";
            string bootstrap =
                "@echo off\r\n" +
                "setlocal\r\n" +
                "cd /d \"%~dp0\"\r\n" +
                "echo [ACT8] open firewall ports " + cfg.GamePort + "/" + cfg.RegisterPort + "/" + cfg.GmPort + "\r\n" +
                "netsh advfirewall firewall delete rule name=\"ACT8-TCP-" + cfg.GamePort + "\" >nul 2>&1\r\n" +
                "netsh advfirewall firewall add rule name=\"ACT8-TCP-" + cfg.GamePort + "\" dir=in action=allow protocol=TCP localport=" + cfg.GamePort + "\r\n" +
                "netsh advfirewall firewall delete rule name=\"ACT8-TCP-" + cfg.RegisterPort + "\" >nul 2>&1\r\n" +
                "netsh advfirewall firewall add rule name=\"ACT8-TCP-" + cfg.RegisterPort + "\" dir=in action=allow protocol=TCP localport=" + cfg.RegisterPort + "\r\n" +
                "netsh advfirewall firewall delete rule name=\"ACT8-TCP-" + cfg.GmPort + "\" >nul 2>&1\r\n" +
                "netsh advfirewall firewall add rule name=\"ACT8-TCP-" + cfg.GmPort + "\" dir=in action=allow protocol=TCP localport=" + cfg.GmPort + "\r\n" +
                "echo [ACT8] register scheduled tasks (auto start on boot)\r\n" +
                "schtasks /Create /TN \"ACT8_Server\" /TR \"\\\"%~dp0run_server.bat\\\"\" /SC ONSTART /RU SYSTEM /RL HIGHEST /F\r\n" +
                "schtasks /Create /TN \"ACT8_WebGM\" /TR \"\\\"%~dp0run_webgm.bat\\\"\" /SC ONSTART /RU SYSTEM /RL HIGHEST /F\r\n" +
                "echo [ACT8] start server and webgm\r\n" +
                "schtasks /Run /TN \"ACT8_Server\"\r\n" +
                "schtasks /Run /TN \"ACT8_WebGM\"\r\n" +
                "echo [ACT8] bootstrap done.\r\n";
            File.WriteAllText(Path.Combine(targetRoot, "run_server.bat"), runServer, Encoding.ASCII);
            File.WriteAllText(Path.Combine(targetRoot, "run_webgm.bat"), runGm, Encoding.ASCII);
            File.WriteAllText(Path.Combine(targetRoot, "bootstrap.bat"), bootstrap, Encoding.ASCII);
            // 附加说明（给服主 RDP 上去时看）
            string readme =
                "60ACT8 云服务器部署（万能一键登录器自动生成）\r\n" +
                "远程目录：" + remoteDir + "\r\n" +
                "玩家连接：服务器地址 = 本机公网IP，游戏端口 = " + cfg.GamePort + "，注册端口 = " + cfg.RegisterPort + "\r\n" +
                "远程网页GM：http://<公网IP>:" + cfg.GmPort + "/?token=" + token + "\r\n" +
                "开机任务：ACT8_Server / ACT8_WebGM（RUN SYSTEM，开机自启）\r\n" +
                "手动排查：远程桌面登录后以管理员运行 bootstrap.bat；日志在 Server\\runtime\\server_log.txt、webgm_log.txt\r\n" +
                "云厂商安全组需放行：TCP " + cfg.GamePort + "（游戏）、" + cfg.RegisterPort + "（玩家注册）、" + cfg.GmPort + "（网页GM，带口令）；部署时临时放行 445、135。\r\n";
            File.WriteAllText(Path.Combine(targetRoot, "README_云服务器.txt"), readme, new UTF8Encoding(false));
        }

        static string SetIni(string text, string section, string key, string value)
        {
            string[] lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            List<string> outLines = new List<string>(lines);
            int secStart = -1, secEnd = outLines.Count;
            for (int i = 0; i < outLines.Count; i++)
            {
                string t = outLines[i].Trim();
                if (t.StartsWith("[") && t.EndsWith("]"))
                {
                    if (secStart >= 0) { secEnd = i; break; }
                    if (t.Substring(1, t.Length - 2).Trim().Equals(section, StringComparison.OrdinalIgnoreCase)) secStart = i;
                }
            }
            if (secStart < 0) { outLines.Add("[" + section + "]"); outLines.Add(key + "=" + value); return string.Join("\r\n", outLines); }
            bool replaced = false;
            for (int i = secStart + 1; i < secEnd; i++)
            {
                string t = outLines[i].Trim();
                int eq = t.IndexOf('=');
                if (eq <= 0) continue;
                if (t.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    outLines[i] = key + "=" + value;
                    replaced = true;
                    break;
                }
            }
            if (!replaced) outLines.Insert(secStart + 1, key + "=" + value);
            return string.Join("\r\n", outLines);
        }

        static bool IsSkipRuntimeFile(string name)
        {
            string n = name.ToLowerInvariant();
            if (n == "server_log.txt" || n == "webgm_log.txt" || n == "stop.request") return true;
            if (n.EndsWith(".log")) return true;
            if (n.EndsWith(".sqlite-wal") || n.EndsWith(".sqlite-shm")) return true;
            return false;
        }

        static void CopyDirLocal(string srcDir, string dstDir, Action<string, string> copy)
        {
            Directory.CreateDirectory(dstDir);
            foreach (string f in Directory.GetFiles(srcDir))
                copy(f, Path.Combine(dstDir, Path.GetFileName(f)));
            foreach (string d in Directory.GetDirectories(srcDir))
            {
                string dn = Path.GetFileName(d);
                if (dn.Equals("cache", StringComparison.OrdinalIgnoreCase) || dn.Equals("logs", StringComparison.OrdinalIgnoreCase)) continue;
                CopyDirLocal(d, Path.Combine(dstDir, dn), copy);
            }
        }

        static string UncRoot(string host, string remoteDir)
        {
            char drive = char.ToUpperInvariant(remoteDir[0]);
            string tail = remoteDir.Length > 2 ? remoteDir.Substring(2) : "";
            return @"\\" + host + @"\" + drive + "$" + tail;
        }

        static string FirstLines(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string[] arr = s.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" | ", arr.Take(n).Select(x => x.Trim()));
        }

        static string Short(string s) { s = (s ?? "").Replace("\r", " ").Replace("\n", " "); return s.Length > 160 ? s.Substring(0, 160) + "…" : s; }

        static string RunCapture(string exe, string args, int timeoutMs, out int exitCode)
        {
            exitCode = -1;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe; psi.Arguments = args;
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.Default; psi.StandardErrorEncoding = Encoding.Default;
                using (Process p = Process.Start(psi))
                {
                    string so = p.StandardOutput.ReadToEnd();
                    string se = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return so + se; }
                    exitCode = p.ExitCode;
                    return (so + " " + se).Trim();
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        // ------------------------------------------------------------------ WMI 远程执行 / 结束进程
        static ConnectionOptions WmiOptions(string user, string password)
        {
            ConnectionOptions opt = new ConnectionOptions();
            opt.Username = user;
            opt.Password = password;
            opt.Authentication = AuthenticationLevel.PacketPrivacy;
            opt.Impersonation = ImpersonationLevel.Impersonate;
            opt.EnablePrivileges = true;
            opt.Timeout = TimeSpan.FromSeconds(15);
            return opt;
        }

        static bool WmiRun(string host, string user, string password, string cmdLine, out string msg, Action<string> log)
        {
            msg = "";
            try
            {
                ManagementScope scope = new ManagementScope(@"\\" + host + @"\root\cimv2", WmiOptions(user, password));
                scope.Connect();
                using (ManagementClass cls = new ManagementClass(scope, new ManagementPath("Win32_Process"), null))
                using (ManagementBaseObject inParams = cls.GetMethodParameters("Create"))
                using (ManagementBaseObject outParams = cls.InvokeMethod("Create", inParamsWith(inParams, cmdLine), null))
                {
                    uint ret = Convert.ToUInt32(outParams["ReturnValue"]);
                    uint pid = outParams["ProcessId"] != null ? Convert.ToUInt32(outParams["ProcessId"]) : 0;
                    if (ret == 0) { msg = "Win32_Process.Create 成功 PID " + pid; return true; }
                    msg = "Win32_Process.Create 返回 " + ret + "（可能远程 WMI/DCOM 被防火墙或安全组拦截）";
                    return false;
                }
            }
            catch (Exception ex)
            {
                msg = ex.Message;
                return false;
            }
        }

        static ManagementBaseObject inParamsWith(ManagementBaseObject inParams, string cmdLine)
        {
            inParams["CommandLine"] = cmdLine;
            return inParams;
        }

        public static int WmiKillByCmdline(string host, string user, string password, string flag, Action<string> log)
        {
            int n = 0;
            try
            {
                ManagementScope scope = new ManagementScope(@"\\" + host + @"\root\cimv2", WmiOptions(user, password));
                scope.Connect();
                ObjectQuery q = new ObjectQuery("SELECT ProcessId,CommandLine FROM Win32_Process WHERE Name='60ACT8.Server.exe'");
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope, q))
                foreach (ManagementObject mo in s.Get())
                {
                    string cmd = Convert.ToString(mo["CommandLine"]) ?? "";
                    if (cmd.IndexOf(flag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try { mo.InvokeMethod("Terminate", null); n++; } catch { }
                }
            }
            catch (Exception ex) { log("WMI 结束云端进程失败：" + ex.Message); }
            return n;
        }
    }
}