using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using GmTool.Core.Utils;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    public sealed class LauncherService
    {
        private readonly ConfigService _config;
        private readonly DbService _db;
        private readonly AccountService _accounts;

        private const long DefaultInitCera = 1000000L;
        private const long DefaultInitCeraPoint = 1000000L;

        public LauncherService(ConfigService config, DbService db, AccountService accounts)
        {
            _config = config;
            _db = db;
            _accounts = accounts;
        }

        public Dictionary<string, object> GetSettings()
        {
            var raw = _config.RawConfig["launcher"] as JObject ?? new JObject();
            string pubKey = StringHelper.AsText(raw["public_key"], "");
            if (string.IsNullOrEmpty(pubKey))
            {
                string candidate = Path.Combine(_config.DefaultLoginConfigDir, "publickey.pem");
                if (File.Exists(candidate)) pubKey = File.ReadAllText(candidate, Encoding.UTF8);
            }
            string privKey = StringHelper.AsText(raw["private_key"], "");
            if (string.IsNullOrEmpty(privKey))
            {
                string candidate = Path.Combine(_config.DefaultLoginConfigDir, "privatekey.pem");
                if (File.Exists(candidate)) privKey = File.ReadAllText(candidate, Encoding.UTF8);
            }

            string serverAddr = StringHelper.AsText(raw["server_address"], "");
            if (string.IsNullOrEmpty(serverAddr))
            {
                serverAddr = _config.GetString("DB_IP", "");
            }

            string clientDir = StringHelper.AsText(raw["client_dir"], "").Trim();
            string clientPathRaw = StringHelper.AsText(raw["client_path"], "").Trim();
            if (string.IsNullOrEmpty(clientDir) && !string.IsNullOrEmpty(clientPathRaw))
            {
                try { clientDir = File.Exists(clientPathRaw) ? (Path.GetDirectoryName(clientPathRaw) ?? "") : clientPathRaw; } catch { }
            }

            return new Dictionary<string, object>
            {
                { "server_address", serverAddr },
                { "client_dir", clientDir },
                { "client_path", clientPathRaw },
                { "pvf_source_path", StringHelper.AsText(raw["pvf_source_path"], "") },
                { "pvf_dir", PvfDirOf(raw) },
                { "pvf_history", PvfHistory(raw) },
                { "pvf_dir_history", PvfDirHistory(raw) },
                { "account", StringHelper.AsText(raw["account"], "") },
                { "password", StringHelper.AsBool(raw["remember_password"]) ? StringHelper.AsText(raw["password"], "") : "" },
                { "uid", StringHelper.AsText(raw["uid"], "") },
                { "remember_password", raw["remember_password"] == null || StringHelper.AsBool(raw["remember_password"]) },
                { "kill_dnf", StringHelper.AsBool(raw["kill_dnf"]) },
                { "copy_pvf", StringHelper.AsBool(raw["copy_pvf"]) },
                { "fixed_token", StringHelper.AsText(raw["fixed_token"], "") },
                { "token_mode", StringHelper.AsText(raw["token_mode"], "public") },
                { "public_key", pubKey },
                { "private_key", privKey },
                { "config_dir", StringHelper.AsText(raw["config_dir"], _config.DefaultLoginConfigDir) },
                { "give_cera", StringHelper.AsBool(raw["give_cera"]) },
                { "give_cera_point", StringHelper.AsBool(raw["give_cera_point"]) },
                { "give_avatar_coin", StringHelper.AsBool(raw["give_avatar_coin"]) },
            };
        }

        public Dictionary<string, object> SaveSettings(JObject payload)
        {
            if (payload == null) payload = new JObject();
            var cfg = _config.RawConfig["launcher"] as JObject ?? new JObject();

            bool rememberPwd = payload["remember_password"] == null || StringHelper.AsBool(payload["remember_password"]);
            string[] copyKeys =
            {
                "server_address", "client_path", "pvf_source_path", "pvf_dir", "account", "uid", "fixed_token",
                "token_mode", "public_key", "private_key", "config_dir"
            };
            string oldPvf = StringHelper.AsText(cfg["pvf_source_path"], "");
            string oldDir = StringHelper.AsText(cfg["pvf_dir"], "");
            foreach (string k in copyKeys)
            {
                if (payload[k] != null) cfg[k] = StringHelper.AsText(payload[k], "");
            }
            string newPvf = StringHelper.AsText(cfg["pvf_source_path"], "").Trim();
            if (newPvf != "" && !string.Equals(newPvf, oldPvf, StringComparison.OrdinalIgnoreCase))
                PushPvfHistory(cfg, newPvf);
            string newDir = StringHelper.AsText(cfg["pvf_dir"], "").Trim();
            if (newDir != "" && !string.Equals(newDir, oldDir, StringComparison.OrdinalIgnoreCase))
                PushPathList(cfg, "pvf_dir_history", newDir);
            if (payload["client_dir"] != null)
            {
                string dir = StringHelper.AsText(payload["client_dir"], "").Trim().Trim('"');
                if (File.Exists(dir)) dir = Path.GetDirectoryName(dir) ?? dir;
                cfg["client_dir"] = dir;
                string exe = ResolveClientExe(dir);
                if (!string.IsNullOrEmpty(exe)) cfg["client_path"] = exe;
            }
            cfg["remember_password"] = rememberPwd;
            cfg["password"] = rememberPwd ? StringHelper.AsText(payload["password"], "") : "";
            cfg["kill_dnf"] = StringHelper.AsBool(payload["kill_dnf"]);
            cfg["copy_pvf"] = StringHelper.AsBool(payload["copy_pvf"]);
            cfg["give_cera"] = StringHelper.AsBool(payload["give_cera"]);
            cfg["give_cera_point"] = StringHelper.AsBool(payload["give_cera_point"]);
            cfg["give_avatar_coin"] = StringHelper.AsBool(payload["give_avatar_coin"]);

            _config.RawConfig["launcher"] = cfg;
            _config.SaveConfig();
            return GetSettings();
        }

        /// <summary>主工具左栏选中账号时同步登录器账号（只改 account/uid，其它设置不动）。返回是否有变化。</summary>
        public bool SetAccount(string account, string uid)
        {
            var cfg = _config.RawConfig["launcher"] as JObject ?? new JObject();
            account = account ?? "";
            uid = uid ?? "";
            if (StringHelper.AsText(cfg["account"], "") == account && StringHelper.AsText(cfg["uid"], "") == uid) return false;
            cfg["account"] = account;
            cfg["uid"] = uid;
            _config.RawConfig["launcher"] = cfg;
            _config.SaveConfig();
            return true;
        }

        public Dictionary<string, object> ImportConfigDir(string configDir)
        {
            if (string.IsNullOrEmpty(configDir) || !Directory.Exists(configDir))
                throw new DirectoryNotFoundException("配置目录不存在");

            var cfg = _config.RawConfig["launcher"] as JObject ?? new JObject();
            cfg["config_dir"] = configDir;

            string pubFile = Path.Combine(configDir, "publickey.pem");
            if (File.Exists(pubFile))
                cfg["public_key"] = File.ReadAllText(pubFile, Encoding.UTF8);

            string privFile = Path.Combine(configDir, "privatekey.pem");
            if (File.Exists(privFile))
                cfg["private_key"] = File.ReadAllText(privFile, Encoding.UTF8);

            string customPrivTxt = Path.Combine(configDir, "自定义私钥.txt");
            if (File.Exists(customPrivTxt))
            {
                try
                {
                    string content = File.ReadAllText(customPrivTxt, Encoding.UTF8);
                    string extractedPub = ExtractPemBlock(content, "-----BEGIN PUBLIC KEY-----", "-----END PUBLIC KEY-----");
                    string extractedPriv = ExtractPemBlock(content, "-----BEGIN RSA PRIVATE KEY-----", "-----END RSA PRIVATE KEY-----");
                    if (!string.IsNullOrEmpty(extractedPub)) cfg["public_key"] = extractedPub;
                    if (!string.IsNullOrEmpty(extractedPriv))
                    {
                        cfg["private_key"] = extractedPriv;
                        cfg["token_mode"] = "private";
                    }
                }
                catch { }
            }

            foreach (string bat in Directory.GetFiles(configDir, "*.bat"))
            {
                try
                {
                    string batText = File.ReadAllText(bat, DnfEncoding.GetEncodingByName("gbk"));
                    foreach (string rawLine in batText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string line = rawLine.Trim();
                        var tokenMatch = Regex.Match(line, @"^\s*start(?:\s+""""|\s+)?\s*dnf\.exe\s+(.+?)\s*$", RegexOptions.IgnoreCase);
                        if (tokenMatch.Success)
                        {
                            cfg["fixed_token"] = tokenMatch.Groups[1].Value.Trim();
                        }
                        var copyMatch = Regex.Match(line, @"^\s*copy\s+""?([^""\r\n]+?\.pvf)""?\s+", RegexOptions.IgnoreCase);
                        if (copyMatch.Success)
                        {
                            string pvfCandidate = copyMatch.Groups[1].Value.Trim();
                            if (!Path.IsPathRooted(pvfCandidate))
                                pvfCandidate = Path.GetFullPath(Path.Combine(configDir, pvfCandidate));
                            if (File.Exists(pvfCandidate))
                            {
                                cfg["pvf_source_path"] = pvfCandidate;
                                cfg["pvf_dir"] = Path.GetDirectoryName(pvfCandidate) ?? "";
                                PushPvfHistory(cfg, pvfCandidate);
                                cfg["copy_pvf"] = true;
                            }
                        }
                    }
                    string lower = batText.ToLowerInvariant();
                    if (lower.Contains("taskkill") && lower.Contains("dnf.exe"))
                        cfg["kill_dnf"] = true;
                    break;
                }
                catch { }
            }

            foreach (string ini in Directory.GetFiles(configDir, "*.ini"))
            {
                try
                {
                    foreach (string rawLine in File.ReadAllLines(ini, Encoding.UTF8))
                    {
                        string line = rawLine.Trim();
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                        string val = line.Substring(eq + 1).Trim().Trim('"');
                        if (key.Contains("client") && File.Exists(val))
                            cfg["client_path"] = val;
                        else if (key.Contains("pvf") && File.Exists(val))
                        {
                            cfg["pvf_source_path"] = val;
                            cfg["pvf_dir"] = Path.GetDirectoryName(val) ?? "";
                            PushPvfHistory(cfg, val);
                        }
                    }
                }
                catch { }
            }

            _config.RawConfig["launcher"] = cfg;
            _config.SaveConfig();
            return GetSettings();
        }

        private static string ExtractPemBlock(string text, string beginMarker, string endMarker)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int start = text.IndexOf(beginMarker, StringComparison.Ordinal);
            if (start < 0) return "";
            int end = text.IndexOf(endMarker, start, StringComparison.Ordinal);
            if (end < 0) return "";
            return text.Substring(start, (end + endMarker.Length) - start).Trim();
        }

        /// <summary>客户端目录 → DNF.exe（也接受直接给 exe 路径）。</summary>
        public static string ResolveClientExe(string dirOrExe)
        {
            if (StringHelper.IsNullOrWhiteSpace(dirOrExe)) return "";
            string p = dirOrExe.Trim().Trim('"');
            try
            {
                if (File.Exists(p)) return p;
                if (!Directory.Exists(p)) return "";
                foreach (string name in new[] { "DNF.exe", "dnf.exe", "DNFClient.exe" })
                {
                    string c = Path.Combine(p, name);
                    if (File.Exists(c)) return c;
                }
            }
            catch { }
            return "";
        }

        private string EffectiveClientExe(JObject payload)
        {
            var settings = GetSettings();
            string dir = payload != null && payload["client_dir"] != null ? payload["client_dir"].ToString() : StringHelper.AsText(settings["client_dir"], "");
            string exe = ResolveClientExe(dir);
            if (string.IsNullOrEmpty(exe)) exe = ResolveClientExe(StringHelper.AsText(settings["client_path"], ""));
            if (string.IsNullOrEmpty(exe))
                throw new FileNotFoundException("客户端目录里没有 DNF.exe");
            return exe;
        }

        /// <summary>
        /// 复制用的源 PVF：登录器里选中的文件（文件名随意，复制过去一律叫 Script.pvf）
        /// → 选的目录里的 Script.pvf → 老配置兼容：工具当前加载的 PVF。
        /// </summary>
        private string EffectivePvfSource()
        {
            var raw = _config.RawConfig["launcher"] as JObject ?? new JObject();
            string p = StringHelper.AsText(raw["pvf_source_path"], "").Trim();
            if (p != "")
            {
                if (File.Exists(p)) return p;
                throw new FileNotFoundException("选中的 PVF 不存在了：" + p + "，请在登录器里重新选择");
            }
            string dir = PvfDirOf(raw);
            if (dir != "")
            {
                string def = FindScriptPvf(dir);
                if (def != "") return def;
                throw new FileNotFoundException("PVF 目录里还没选要复制的 PVF：" + dir);
            }
            string loaded = _config.GetString("PVF_PATH", "").Trim();
            if (loaded != "" && File.Exists(loaded)) return loaded;
            throw new FileNotFoundException("还没选要复制的 PVF：在登录器「PVF 目录」里选一个");
        }

        /// <summary>PVF 目录：设置过就用设置的，否则用选中文件所在目录。</summary>
        private static string PvfDirOf(JObject raw)
        {
            if (raw == null) return "";
            string d = StringHelper.AsText(raw["pvf_dir"], "").Trim().Trim('"');
            if (d != "") return d;
            string p = StringHelper.AsText(raw["pvf_source_path"], "").Trim();
            if (p == "") return "";
            try { return Path.GetDirectoryName(p) ?? ""; } catch { return ""; }
        }

        private static string FindScriptPvf(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return "";
                foreach (string f in Directory.GetFiles(dir, "*.pvf"))
                    if (string.Equals(Path.GetFileName(f), "Script.pvf", StringComparison.OrdinalIgnoreCase)) return f;
            }
            catch { }
            return "";
        }

        private const int PvfHistoryMax = 10;

        /// <summary>历史选择（最近在前，已不存在的文件不返回）。</summary>
        private static List<string> PvfHistory(JObject raw)
        {
            var list = new List<string>();
            var arr = raw != null ? raw["pvf_history"] as JArray : null;
            if (arr == null) return list;
            foreach (JToken t in arr)
            {
                string p = StringHelper.AsText(t, "").Trim();
                if (p != "" && File.Exists(p) && !list.Exists(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) list.Add(p);
            }
            return list;
        }

        /// <summary>最近用过的 PVF 目录（最近在前；没单独记过时从历史文件推出来；已不存在的不返回）。</summary>
        private static List<string> PvfDirHistory(JObject raw)
        {
            var list = new List<string>();
            var src = new List<string> { PvfDirOf(raw) }; // 当前目录也算一个
            var arr = raw != null ? raw["pvf_dir_history"] as JArray : null;
            if (arr != null) foreach (JToken t in arr) src.Add(StringHelper.AsText(t, ""));
            foreach (string f in PvfHistory(raw)) { try { src.Add(Path.GetDirectoryName(f) ?? ""); } catch { } }
            foreach (string raw0 in src)
            {
                string d = (raw0 ?? "").Trim();
                if (d == "" || list.Count >= PvfHistoryMax) continue;
                if (list.Exists(x => string.Equals(x, d, StringComparison.OrdinalIgnoreCase))) continue;
                try { if (!Directory.Exists(d)) continue; } catch { continue; }
                list.Add(d);
            }
            return list;
        }

        private static void PushPvfHistory(JObject cfg, string path)
        {
            PushPathList(cfg, "pvf_history", path);
            try { PushPathList(cfg, "pvf_dir_history", Path.GetDirectoryName(path) ?? ""); } catch { }
        }

        private static void PushPathList(JObject cfg, string key, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var old = cfg[key] as JArray ?? new JArray();
            var arr = new JArray(path);
            foreach (JToken t in old)
            {
                string p = StringHelper.AsText(t, "");
                if (p == "" || string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) continue;
                if (arr.Count >= PvfHistoryMax) break;
                arr.Add(p);
            }
            cfg[key] = arr;
        }

        /// <summary>
        /// 列出目录里的 .pvf 给用户选。selected：当前选中的（在这个目录里）→ Script.pvf → 最新修改的。
        /// </summary>
        public Dictionary<string, object> ListPvf(string dir)
        {
            var raw = _config.RawConfig["launcher"] as JObject ?? new JObject();
            string d = (dir ?? "").Trim().Trim('"');
            if (d == "") d = PvfDirOf(raw);
            var files = new List<Dictionary<string, object>>();
            string selected = "";
            string err = "";
            if (d != "")
            {
                try
                {
                    if (!Directory.Exists(d)) err = "目录不存在";
                    else
                    {
                        var infos = new List<FileInfo>();
                        foreach (string f in Directory.GetFiles(d, "*.pvf")) infos.Add(new FileInfo(f));
                        infos.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                        string cur = StringHelper.AsText(raw["pvf_source_path"], "").Trim();
                        DateTime newest = DateTime.MinValue;
                        string newestPath = "";
                        foreach (var fi in infos)
                        {
                            files.Add(new Dictionary<string, object>
                            {
                                { "name", fi.Name },
                                { "path", fi.FullName },
                                { "size", fi.Length },
                                { "mtime", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm") },
                            });
                            if (string.Equals(fi.FullName, cur, StringComparison.OrdinalIgnoreCase)) selected = fi.FullName;
                            if (fi.LastWriteTimeUtc > newest) { newest = fi.LastWriteTimeUtc; newestPath = fi.FullName; }
                        }
                        if (selected == "") selected = FindScriptPvf(d);
                        if (selected == "") selected = newestPath;
                        if (infos.Count == 0) err = "目录里没有 .pvf 文件";
                    }
                }
                catch (Exception ex) { err = ex.Message; }
            }
            return new Dictionary<string, object>
            {
                { "dir", d },
                { "files", files },
                { "selected", selected },
                { "history", PvfHistory(raw) },
                { "dir_history", PvfDirHistory(raw) },
                { "error", err },
            };
        }

        public Dictionary<string, object> CopyPvfToClient(JObject payload = null)
        {
            string clientExe = EffectiveClientExe(payload);
            string pvfSrc = EffectivePvfSource();
            bool copied;
            string msg = CopyPvfSmart(pvfSrc, clientExe, out string dstPvf, out copied);
            LogService.Append(msg, "info", "launcher");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "copied", copied },
                { "source", pvfSrc },
                { "target", dstPvf },
                { "message", msg },
            };
        }

        private static readonly Dictionary<string, string> Md5Cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static string FileMd5(string path)
        {
            var fi = new FileInfo(path);
            string key = fi.FullName + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            lock (Md5Cache)
            {
                string hit;
                if (Md5Cache.TryGetValue(key, out hit)) return hit;
            }
            string hex;
            using (var md5 = System.Security.Cryptography.MD5.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
            {
                hex = BitConverter.ToString(md5.ComputeHash(fs)).Replace("-", "");
            }
            lock (Md5Cache) Md5Cache[key] = hex;
            return hex;
        }

        private static void KillClient()
        {
            foreach (var name in new[] { "DNF", "DNFClient" })
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { p.Kill(); p.WaitForExit(3000); } catch { }
                }
            }
        }

        /// <summary>
        /// 源 PVF 不管叫什么，都以 Script.pvf 放到客户端目录。
        /// 增量：大小 + 修改时间都一样直接跳过（File.Copy 会保留修改时间，复制过一次之后就对得上）；
        /// 只有大小相同、时间不同才算 MD5 比较。
        /// 复制先写到同目录的临时文件，写完再一次性替换（参考 pvf-studio 出包），
        /// 游戏在跑也不会读到复制一半的文件；只有替换那一下被占用才结束游戏进程。
        /// </summary>
        private static string CopyPvfSmart(string pvfSrc, string clientExe, out string dstPvf, out bool copied)
        {
            copied = false;
            string clientDir = Path.GetDirectoryName(clientExe) ?? "";
            dstPvf = Path.Combine(clientDir, "Script.pvf");
            if (string.Equals(Path.GetFullPath(pvfSrc), Path.GetFullPath(dstPvf), StringComparison.OrdinalIgnoreCase))
                return "PVF 就是客户端里的 Script.pvf";

            if (File.Exists(dstPvf))
            {
                var a = new FileInfo(pvfSrc);
                var b = new FileInfo(dstPvf);
                if (a.Length == b.Length && a.LastWriteTimeUtc == b.LastWriteTimeUtc)
                    return "PVF 没有变化，跳过复制";
                if (a.Length == b.Length && string.Equals(FileMd5(pvfSrc), FileMd5(dstPvf), StringComparison.OrdinalIgnoreCase))
                {
                    try { File.SetLastWriteTimeUtc(dstPvf, a.LastWriteTimeUtc); } catch { }
                    return "PVF 内容相同，跳过复制";
                }
            }

            string tmp = dstPvf + ".gmtmp";
            try
            {
                if (File.Exists(tmp)) File.Delete(tmp);
                File.Copy(pvfSrc, tmp, true);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw new IOException("复制 PVF 失败：" + ex.Message, ex);
            }

            Exception last = null;
            for (int i = 0; i < 6; i++)
            {
                try
                {
                    if (File.Exists(dstPvf))
                    {
                        File.SetAttributes(dstPvf, FileAttributes.Normal);
                        File.Delete(dstPvf);
                    }
                    File.Move(tmp, dstPvf);
                    last = null;
                    break;
                }
                catch (IOException ex) { last = ex; }
                catch (UnauthorizedAccessException ex) { last = ex; }
                // 被游戏占用：结束进程后重试
                if (i == 0) KillClient();
                System.Threading.Thread.Sleep(400);
            }
            if (last != null)
                throw new IOException("替换 Script.pvf 失败：" + last.Message + "。新文件已完整写到 " + tmp + "，关掉占用的程序后把它改名为 Script.pvf 即可", last);
            copied = true;
            return "已复制 PVF → " + dstPvf;
        }

        /// <summary>
        /// 工具默认加载的 PVF（跟随登录器）：
        /// 登录器勾了「复制 PVF」→ 用要复制过去的源文件（它最新）；否则用客户端目录里的 Script.pvf（游戏实际读的）。
        /// 都没有返回空串。
        /// </summary>
        public string ResolveFollowPvf(out string reason)
        {
            reason = "";
            var s = GetSettings();
            if (StringHelper.AsBool(s["copy_pvf"]))
            {
                try
                {
                    string src = EffectivePvfSource();
                    reason = "登录器复制源";
                    return src;
                }
                catch { }
            }
            string dir = StringHelper.AsText(s["client_dir"], "").Trim();
            if (!string.IsNullOrEmpty(dir))
            {
                string p = Path.Combine(dir, "Script.pvf");
                if (File.Exists(p))
                {
                    reason = "客户端 Script.pvf";
                    return p;
                }
            }
            return "";
        }

        public Dictionary<string, object> Launch(JObject payload)
        {
            if (payload != null) SaveSettings(payload);
            var settings = GetSettings();

            string clientPath = EffectiveClientExe(payload);
            bool killDnf = payload != null && payload["kill_dnf"] != null ? StringHelper.AsBool(payload["kill_dnf"]) : StringHelper.AsBool(settings["kill_dnf"]);
            bool copyPvf = payload != null && payload["copy_pvf"] != null ? StringHelper.AsBool(payload["copy_pvf"]) : StringHelper.AsBool(settings["copy_pvf"]);

            string fixedToken = StringHelper.AsText(payload != null && payload["fixed_token"] != null ? (object)payload["fixed_token"].ToString() : settings["fixed_token"]).Trim();
            string tokenMode = StringHelper.AsText(payload != null && payload["token_mode"] != null ? (object)payload["token_mode"].ToString() : settings["token_mode"], "public");
            string pubPem = StringHelper.AsText(payload != null && payload["public_key"] != null ? (object)payload["public_key"].ToString() : settings["public_key"]);
            string privPem = StringHelper.AsText(payload != null && payload["private_key"] != null ? (object)payload["private_key"].ToString() : settings["private_key"]);

            bool byAccount = payload != null && StringHelper.AsText(payload["login_by"], "") == "account";
            int uid = byAccount ? 0 : StringHelper.AsInt(payload != null ? payload["uid"] : null, StringHelper.AsInt(settings["uid"], 0));
            string account = StringHelper.AsText(payload != null && payload["account"] != null ? (object)payload["account"].ToString() : settings["account"]).Trim();
            string password = StringHelper.AsText(payload != null && payload["password"] != null ? (object)payload["password"].ToString() : settings["password"]);
            bool forceFixed = payload != null && (StringHelper.AsBool(payload["use_fixed_token"]) || StringHelper.AsText(payload["mode"], "") == "fixed");

            string token;
            if (!string.IsNullOrEmpty(fixedToken) && (forceFixed || (payload == null) || (!byAccount && payload["uid"] == null)))
            {
                token = fixedToken;
            }
            else
            {
                if (uid <= 0 && !string.IsNullOrEmpty(account))
                {
                    if (!_db.IsConnected)
                        throw new InvalidOperationException("请先连接数据库或直接填写 UID");
                    var rows = _db.Query("d_taiwan",
                        "SELECT UID, password FROM accounts WHERE accountname=@acc LIMIT 1",
                        DbService.Param("acc", account));
                    if (rows.Count == 0)
                        throw new InvalidOperationException("账号不存在: " + account);
                    uid = StringHelper.AsInt(rows[0]["UID"]);
                    string dbPwd = StringHelper.AsText(rows[0]["password"], "");
                    if (!string.IsNullOrEmpty(password))
                    {
                        string inputMd5 = AccountService.ComputeMd5(password);
                        if (!string.Equals(dbPwd, inputMd5, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(dbPwd, password, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException("账号密码校验失败");
                        }
                    }
                }
                if (uid <= 0 && !string.IsNullOrEmpty(fixedToken))
                {
                    token = fixedToken;
                }
                else
                {
                    if (uid <= 0) throw new ArgumentException("请先填写 UID 或登录账号");
                    if (tokenMode == "private")
                    {
                        if (string.IsNullOrEmpty(privPem)) throw new InvalidOperationException("私钥内容为空");
                        token = RsaHelper.EncryptTokenWithPrivateKey(uid, privPem);
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(pubPem)) throw new InvalidOperationException("公钥内容为空");
                        token = RsaHelper.EncryptTokenWithPublicKey(uid, pubPem);
                    }
                }
            }

            if (killDnf) KillClient();

            string copyMsg = "";
            if (copyPvf)
            {
                bool copied;
                copyMsg = CopyPvfSmart(EffectivePvfSource(), clientPath, out _, out copied);
                LogService.Append(copyMsg, "info", "launcher");
            }

            var psi = new ProcessStartInfo
            {
                FileName = clientPath,
                Arguments = token,
                WorkingDirectory = Path.GetDirectoryName(clientPath) ?? "",
                UseShellExecute = true,
            };
            Process.Start(psi);

            LogService.Append(string.Format("已启动客户端: {0} (UID={1})", Path.GetFileName(clientPath), uid), "info", "launcher");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "uid", uid },
                { "token", token },
                { "message", (string.IsNullOrEmpty(copyMsg) ? "" : copyMsg + "，") + (uid > 0 ? string.Format("正在启动游戏 (UID:{0})", uid) : "正在使用固定 Token 启动游戏") },
            };
        }

        public Dictionary<string, object> Register(
            string account, string password, string confirm, string qq = "",
            bool giveCera = false, bool giveCeraPoint = false, bool giveAvatarCoin = false)
        {
            _db.NeedDb();
            string acc = (account ?? "").Trim();
            string pwd = password ?? "";
            if (!Regex.IsMatch(acc, "^[A-Za-z0-9_]{4,16}$"))
                throw new ArgumentException("账号必须为 4-16 位英文字母、数字或下划线");
            if (pwd.Length < 6 || pwd.Length > 16)
                throw new ArgumentException("密码长度必须在 6-16 位之间");
            if (pwd != (confirm ?? ""))
                throw new ArgumentException("两次输入的密码不一致");

            var exists = _db.Query("d_taiwan", "SELECT UID FROM accounts WHERE accountname=@acc LIMIT 1", DbService.Param("acc", acc));
            if (exists.Count > 0)
                throw new InvalidOperationException("该账号已存在: " + acc);

            string md5 = AccountService.ComputeMd5(pwd);
            long newUid = _db.ExecuteInsert("d_taiwan",
                "INSERT INTO accounts (accountname, password, qq) VALUES (@acc, @pwd, @qq)",
                DbService.Param("acc", acc),
                DbService.Param("pwd", md5),
                DbService.Param("qq", (qq ?? "").Trim()));

            if (newUid <= 0)
            {
                var q = _db.Query("d_taiwan", "SELECT UID FROM accounts WHERE accountname=@acc LIMIT 1", DbService.Param("acc", acc));
                if (q.Count == 0) throw new InvalidOperationException("注册后未能查询到 UID");
                newUid = StringHelper.AsLong(q[0]["UID"]);
            }

            int uid = (int)newUid;
            string[] initSqls =
            {
                "INSERT IGNORE INTO limit_create_character (m_id) VALUES (@uid)",
                "INSERT IGNORE INTO member_info (m_id, user_id) VALUES (@uid, @uid)",
                "INSERT IGNORE INTO member_join_info (m_id) VALUES (@uid)",
                "INSERT IGNORE INTO member_miles (m_id) VALUES (@uid)",
                "INSERT IGNORE INTO member_white_account (m_id) VALUES (@uid)",
            };
            foreach (string s in initSqls)
            {
                try { _db.Execute("d_taiwan", s, DbService.Param("uid", uid)); } catch { }
            }
            try { _db.Execute("taiwan_login", "INSERT IGNORE INTO member_login (m_id) VALUES (@uid)", DbService.Param("uid", uid)); } catch { }

            if (giveCera)
            {
                try
                {
                    _db.Execute("taiwan_billing",
                        "INSERT IGNORE INTO cash_cera (account, cera, mod_date, reg_date) VALUES (@uid, @amt, NOW(), NOW())",
                        DbService.Param("uid", uid), DbService.Param("amt", DefaultInitCera));
                }
                catch { }
            }
            if (giveCeraPoint)
            {
                try
                {
                    _db.Execute("taiwan_billing",
                        "INSERT IGNORE INTO cash_cera_point (account, cera_point, mod_date, reg_date) VALUES (@uid, @amt, NOW(), NOW())",
                        DbService.Param("uid", uid), DbService.Param("amt", DefaultInitCeraPoint));
                }
                catch { }
            }
            if (giveAvatarCoin)
            {
                try { _db.Execute("taiwan_cain_2nd", "INSERT IGNORE INTO member_avatar_coin (m_id) VALUES (@uid)", DbService.Param("uid", uid)); } catch { }
            }

            var cfg = _config.RawConfig["launcher"] as JObject ?? new JObject();
            cfg["account"] = acc;
            cfg["uid"] = uid.ToString();
            if (cfg["remember_password"] == null || StringHelper.AsBool(cfg["remember_password"]))
                cfg["password"] = pwd;
            _config.RawConfig["launcher"] = cfg;
            _config.SaveConfig();

            LogService.Append(string.Format("注册新账号成功: {0} (UID:{1})", acc, uid), "info", "launcher");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "uid", uid },
                { "account", acc },
                { "message", string.Format("注册成功：{0} (UID:{1})", acc, uid) },
            };
        }
    }
}
