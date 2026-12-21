using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GmTool.Core.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    public class ConfigService
    {
        private readonly object _sync = new object();

        public string BaseRoot { get; private set; }
        public string ConfigDir { get; private set; }
        public string ConfigFilePath { get; private set; }
        public string PvfCacheDir { get; private set; }
        public string TinyCachePath { get; private set; }
        public string IconCacheDir { get; private set; }
        public string LogDir { get; private set; }
        public string SqlBakDir { get; private set; }
        public string SqlBak3Dir { get; private set; }
        public string CharBakDir { get; private set; }
        public string DefaultLoginConfigDir { get; private set; }

        public JObject RawConfig { get; private set; }
        public Dictionary<int, Dictionary<int, string>> JobDict { get; private set; }
        public List<long> ExpTable { get; private set; }
        public List<string> AvatarHiddenUpper { get; private set; }
        public List<Dictionary<string, object>> LocalEvents { get; private set; }
        public Dictionary<string, List<string>> Backup3TablePlan { get; private set; }

        public ConfigService(string baseRoot = null)
        {
            BaseRoot = ResolveWorkspaceRoot(baseRoot);
            ConfigDir = Path.Combine(BaseRoot, "config");
            ConfigFilePath = Path.Combine(ConfigDir, "config.json");
            PvfCacheDir = Path.Combine(ConfigDir, "pvfCache");
            TinyCachePath = Path.Combine(ConfigDir, "pvf.tinycache");
            IconCacheDir = Path.Combine(ConfigDir, "iconCache");
            LogDir = Path.Combine(BaseRoot, "log");
            SqlBakDir = Path.Combine(BaseRoot, "sql_bak");
            SqlBak3Dir = Path.Combine(BaseRoot, "sql_bak3");
            CharBakDir = Path.Combine(BaseRoot, "角色备份");
            DefaultLoginConfigDir = Path.Combine(BaseRoot, "登录器配置");

            Directory.CreateDirectory(ConfigDir);
            Directory.CreateDirectory(PvfCacheDir);
            Directory.CreateDirectory(IconCacheDir);
            Directory.CreateDirectory(LogDir);

            JobDict = new Dictionary<int, Dictionary<int, string>>();
            ExpTable = new List<long>();
            AvatarHiddenUpper = new List<string>();
            LocalEvents = new List<Dictionary<string, object>>();
            Backup3TablePlan = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            LoadAll();
        }

        private static string ResolveWorkspaceRoot(string explicitRoot)
        {
            if (!StringHelper.IsNullOrWhiteSpace(explicitRoot) && Directory.Exists(explicitRoot))
            {
                return Path.GetFullPath(explicitRoot);
            }

            string current = AppDomain.CurrentDomain.BaseDirectory;
            if (Directory.Exists(Path.Combine(current, "config")) &&
                (File.Exists(StringHelper.CombinePath(current, "config", "jobDict.json")) ||
                 File.Exists(StringHelper.CombinePath(current, "config", "config.json"))))
            {
                return current;
            }

            DirectoryInfo dir = new DirectoryInfo(current);
            for (int i = 0; i < 6 && dir != null; i++)
            {
                if (File.Exists(StringHelper.CombinePath(dir.FullName, "config", "jobDict.json")) ||
                    File.Exists(StringHelper.CombinePath(dir.FullName, "config", "config.json")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return current;
        }

        public void LoadAll()
        {
            lock (_sync)
            {
                LoadMainConfig();
                LoadJobDict();
                LoadExpTable();
                LoadAvatarHidden();
                LoadLocalEvents();
                LoadBackup3Tables();
            }
        }

        private void LoadMainConfig()
        {
            if (File.Exists(ConfigFilePath))
            {
                try
                {
                    string json = File.ReadAllText(ConfigFilePath, Encoding.UTF8);
                    RawConfig = JObject.Parse(json);
                }
                catch
                {
                    RawConfig = CreateDefaultConfig();
                }
            }
            else
            {
                RawConfig = CreateDefaultConfig();
                SaveConfigInternal();
            }
            EnsureConfigDefaults();
        }

        private void EnsureConfigDefaults()
        {
            SetDefaultIfMissing("DB_IP", "192.168.200.131");
            SetDefaultIfMissing("DB_PORT", 3306);
            SetDefaultIfMissing("DB_USER", "game");
            SetDefaultIfMissing("DB_PWD", "123456");
            SetDefaultIfMissing("DB_AUTO_LOGIN", false);
            if (RawConfig["DB_CONNECTIONS"] == null)
            {
                var initial = new JArray();
                string initHost = (RawConfig["DB_IP"] != null ? RawConfig["DB_IP"].ToString() : "").Trim();
                if (!string.IsNullOrEmpty(initHost))
                {
                    initial.Add(new JObject
                    {
                        { "id", Guid.NewGuid().ToString("N") },
                        { "name", initHost },
                        { "host", initHost },
                        { "port", RawConfig["DB_PORT"] != null ? StringHelper.AsInt(RawConfig["DB_PORT"].ToString(), 3306) : 3306 },
                        { "user", RawConfig["DB_USER"] != null ? RawConfig["DB_USER"].ToString() : "game" },
                        { "password", RawConfig["DB_PWD"] != null ? RawConfig["DB_PWD"].ToString() : "" },
                        { "note", "" },
                        { "last_used", "" }
                    });
                }
                RawConfig["DB_CONNECTIONS"] = initial;
            }
            SetDefaultIfMissing("DB_BACKUP_INCLUDE", new JArray());
            SetDefaultIfMissing("DB_BACKUP_EXCLUDE", new JArray("mysql", "information_schema", "performance_schema", "sys", "taiwan_cain_log", "taiwan_cain_web"));
            SetDefaultIfMissing("SERVER_IP", "192.168.200.131");
            SetDefaultIfMissing("SERVER_PORT", 22);
            SetDefaultIfMissing("SERVER_USER", "root");
            SetDefaultIfMissing("SERVER_PWD", "123456");
            SetDefaultIfMissing("SERVER_KEY_PATH", "");
            SetDefaultIfMissing("SERVER_START_CMD", "sh /root/run");
            SetDefaultIfMissing("SERVER_STOP_CMD", "sh /root/stop");
            SetDefaultIfMissing("SERVER_CONFIGS", new JObject());
            SetDefaultIfMissing("PVF_PATH", "");
            SetDefaultIfMissing("PVF_LOAD_DETAIL", true);
            SetDefaultIfMissing("IMAGEPACKS2_PATH", "");
            SetDefaultIfMissing("SENDERS", new JArray("测试发件人"));
            SetDefaultIfMissing("MESSAGES", new JArray("测试邮件"));
            SetDefaultIfMissing("VERSION", "20260914");
        }

        private void SetDefaultIfMissing(string key, JToken defaultValue)
        {
            if (RawConfig[key] == null) RawConfig[key] = defaultValue;
        }

        private static JObject CreateDefaultConfig()
        {
            return new JObject();
        }

        public void SaveConfig()
        {
            lock (_sync)
            {
                SaveConfigInternal();
            }
        }

        private void SaveConfigInternal()
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(ConfigFilePath, RawConfig.ToString(Formatting.Indented), Encoding.UTF8);
        }

        public string GetString(string key, string fallback = "")
        {
            lock (_sync)
            {
                JToken tok = RawConfig[key];
                return tok != null && tok.Type != JTokenType.Null ? tok.ToString() : fallback;
            }
        }

        public int GetInt(string key, int fallback = 0)
        {
            lock (_sync)
            {
                JToken tok = RawConfig[key];
                if (tok == null || tok.Type == JTokenType.Null) return fallback;
                return StringHelper.AsInt(tok.ToString(), fallback);
            }
        }

        public bool GetBool(string key, bool fallback = false)
        {
            lock (_sync)
            {
                JToken tok = RawConfig[key];
                if (tok == null || tok.Type == JTokenType.Null) return fallback;
                return StringHelper.AsBool(tok.ToString());
            }
        }

        public void SetValue(string key, object value)
        {
            lock (_sync)
            {
                RawConfig[key] = value != null ? JToken.FromObject(value) : JValue.CreateNull();
            }
        }

        public void RecordMailPreset(string sender, string message)
        {
            lock (_sync)
            {
                AddUniqueToArray("SENDERS", sender);
                AddUniqueToArray("MESSAGES", message);
                SaveConfigInternal();
            }
        }

        private void AddUniqueToArray(string key, string value)
        {
            if (StringHelper.IsNullOrWhiteSpace(value)) return;
            var arr = RawConfig[key] as JArray;
            if (arr == null)
            {
                arr = new JArray();
                RawConfig[key] = arr;
            }
            foreach (var tok in arr)
            {
                if (tok.ToString() == value) return;
            }
            arr.Add(value);
        }

        public List<Dictionary<string, object>> GetDbConnections()
        {
            lock (_sync)
            {
                var result = new List<Dictionary<string, object>>();
                var arr = RawConfig["DB_CONNECTIONS"] as JArray;
                if (arr == null) return result;
                foreach (var tok in arr)
                {
                    var obj = tok as JObject;
                    if (obj == null) continue;
                    result.Add(ToDbConnectionDto(obj));
                }
                return result;
            }
        }

        public Dictionary<string, object> SaveDbConnection(string id, string name, string host, int port, string user, string password, string note)
        {
            lock (_sync)
            {
                string cleanHost = (host ?? string.Empty).Trim();
                if (cleanHost.Length == 0) throw new InvalidOperationException("请填写数据库 IP");
                int cleanPort = (port >= 1 && port <= 65535) ? port : 3306;
                string cleanUser = (user ?? string.Empty).Trim();
                string cleanName = (name ?? string.Empty).Trim();
                if (cleanName.Length == 0) cleanName = cleanHost;
                string cleanPwd = password ?? string.Empty;
                string cleanNote = (note ?? string.Empty).Trim();
                string cleanId = (id ?? string.Empty).Trim();

                var arr = EnsureDbConnectionsArray();
                JObject target = null;
                if (cleanId.Length > 0)
                {
                    foreach (var tok in arr)
                    {
                        var obj = tok as JObject;
                        if (obj != null && string.Equals(TokenStr(obj, "id"), cleanId, StringComparison.OrdinalIgnoreCase))
                        {
                            target = obj;
                            break;
                        }
                    }
                }

                if (target == null)
                {
                    target = new JObject
                    {
                        { "id", cleanId.Length > 0 ? cleanId : Guid.NewGuid().ToString("N") },
                        { "last_used", "" }
                    };
                    arr.Insert(0, target);
                }

                target["name"] = cleanName;
                target["host"] = cleanHost;
                target["port"] = cleanPort;
                target["user"] = cleanUser;
                target["password"] = cleanPwd;
                target["note"] = cleanNote;
                SaveConfigInternal();
                return ToDbConnectionDto(target);
            }
        }

        public void RecordDbConnection(string host, int port, string user, string password, bool savePassword)
        {
            lock (_sync)
            {
                string cleanHost = (host ?? string.Empty).Trim();
                if (cleanHost.Length == 0) return;
                int cleanPort = (port >= 1 && port <= 65535) ? port : 3306;
                string cleanUser = (user ?? string.Empty).Trim();
                string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                var arr = EnsureDbConnectionsArray();
                JObject existing = null;
                foreach (var tok in arr)
                {
                    var obj = tok as JObject;
                    if (obj == null) continue;
                    if (string.Equals(TokenStr(obj, "host").Trim(), cleanHost, StringComparison.OrdinalIgnoreCase) &&
                        TokenInt(obj, "port", 3306) == cleanPort &&
                        string.Equals(TokenStr(obj, "user").Trim(), cleanUser, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = obj;
                        break;
                    }
                }

                if (existing != null)
                {
                    existing["last_used"] = nowStr;
                    if (savePassword) existing["password"] = password ?? string.Empty;
                    if (string.IsNullOrEmpty(TokenStr(existing, "id")))
                        existing["id"] = Guid.NewGuid().ToString("N");
                    if (string.IsNullOrEmpty(TokenStr(existing, "name")))
                        existing["name"] = cleanHost;
                }
                else
                {
                    arr.Insert(0, new JObject
                    {
                        { "id", Guid.NewGuid().ToString("N") },
                        { "name", cleanHost },
                        { "host", cleanHost },
                        { "port", cleanPort },
                        { "user", cleanUser },
                        { "password", savePassword ? (password ?? string.Empty) : string.Empty },
                        { "note", "" },
                        { "last_used", nowStr }
                    });
                }
                SaveConfigInternal();
            }
        }

        public bool DeleteDbConnection(string id)
        {
            lock (_sync)
            {
                string cleanId = (id ?? string.Empty).Trim();
                if (cleanId.Length == 0) return false;
                var arr = EnsureDbConnectionsArray();
                for (int i = 0; i < arr.Count; i++)
                {
                    var obj = arr[i] as JObject;
                    if (obj != null && string.Equals(TokenStr(obj, "id"), cleanId, StringComparison.OrdinalIgnoreCase))
                    {
                        arr.RemoveAt(i);
                        SaveConfigInternal();
                        return true;
                    }
                }
                return false;
            }
        }

        private JArray EnsureDbConnectionsArray()
        {
            var arr = RawConfig["DB_CONNECTIONS"] as JArray;
            if (arr == null)
            {
                arr = new JArray();
                RawConfig["DB_CONNECTIONS"] = arr;
            }
            return arr;
        }

        private static string TokenStr(JObject obj, string key)
        {
            JToken tok = obj[key];
            return (tok != null && tok.Type != JTokenType.Null) ? tok.ToString() : string.Empty;
        }

        private static int TokenInt(JObject obj, string key, int fallback)
        {
            JToken tok = obj[key];
            return (tok != null && tok.Type != JTokenType.Null) ? StringHelper.AsInt(tok.ToString(), fallback) : fallback;
        }

        private static Dictionary<string, object> ToDbConnectionDto(JObject obj)
        {
            string host = TokenStr(obj, "host").Trim();
            string name = TokenStr(obj, "name").Trim();
            if (name.Length == 0) name = host;
            return new Dictionary<string, object>
            {
                { "id", TokenStr(obj, "id") },
                { "name", name },
                { "host", host },
                { "port", TokenInt(obj, "port", 3306) },
                { "user", TokenStr(obj, "user") },
                { "password", TokenStr(obj, "password") },
                { "note", TokenStr(obj, "note") },
                { "last_used", TokenStr(obj, "last_used") }
            };
        }

        public string GetJobDisplayName(int job, int growType)
        {
            int sub = growType % 16;
            Dictionary<int, string> growMap;
            if (JobDict.TryGetValue(job, out growMap))
            {
                string name;
                if (growMap.TryGetValue(sub, out name) && !StringHelper.IsNullOrWhiteSpace(name))
                {
                    return StringHelper.ToSimplifiedChinese(name.Trim());
                }
                if (growMap.TryGetValue(0, out name) && !StringHelper.IsNullOrWhiteSpace(name))
                {
                    return StringHelper.ToSimplifiedChinese(name.Trim());
                }
            }
            return string.Format("职业{0}-{1}", job, sub);
        }

        private void LoadJobDict()
        {
            JobDict.Clear();
            string path = Path.Combine(ConfigDir, "jobDict.json");
            if (!File.Exists(path)) return;
            try
            {
                var root = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
                foreach (var prop in root.Properties())
                {
                    int jobId;
                    if (!int.TryParse(prop.Name, out jobId)) continue;
                    var subObj = prop.Value as JObject;
                    if (subObj == null) continue;
                    var inner = new Dictionary<int, string>();
                    foreach (var subProp in subObj.Properties())
                    {
                        int growId;
                        if (int.TryParse(subProp.Name, out growId))
                        {
                            inner[growId] = subProp.Value.ToString().Trim();
                        }
                    }
                    JobDict[jobId] = inner;
                }
            }
            catch { }
        }

        private void LoadExpTable()
        {
            ExpTable.Clear();
            string path = Path.Combine(ConfigDir, "expTable.json");
            if (!File.Exists(path)) return;
            try
            {
                var arr = JArray.Parse(File.ReadAllText(path, Encoding.UTF8));
                foreach (var tok in arr)
                {
                    long val;
                    if (long.TryParse(tok.ToString(), out val)) ExpTable.Add(val);
                }
            }
            catch { }
        }

        private void LoadAvatarHidden()
        {
            AvatarHiddenUpper.Clear();
            string path = Path.Combine(ConfigDir, "avatarHidden.json");
            if (!File.Exists(path)) return;
            try
            {
                var arr = JArray.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (arr.Count > 0 && arr[0] is JArray)
                {
                    foreach (var item in (JArray)arr[0]) AvatarHiddenUpper.Add(item.ToString());
                }
            }
            catch { }
        }

        private void LoadLocalEvents()
        {
            LocalEvents.Clear();
            string path = Path.Combine(ConfigDir, "eventList.json");
            if (!File.Exists(path)) return;
            try
            {
                var arr = JArray.Parse(File.ReadAllText(path, Encoding.UTF8));
                foreach (var item in arr)
                {
                    var tuple = item as JArray;
                    if (tuple == null || tuple.Count < 3) continue;
                    LocalEvents.Add(new Dictionary<string, object>
                    {
                        { "event_id", StringHelper.AsInt(tuple[0].ToString()) },
                        { "name", tuple[1].ToString() },
                        { "explain", tuple[2].ToString() }
                    });
                }
            }
            catch { }
        }

        private void LoadBackup3Tables()
        {
            Backup3TablePlan.Clear();
            string path = Path.Combine(ConfigDir, "backup3_tables.json");
            if (!File.Exists(path)) return;
            try
            {
                var root = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
                var dbs = root["databases"] as JObject;
                if (dbs == null) return;
                foreach (var prop in dbs.Properties())
                {
                    var tables = new List<string>();
                    var arr = prop.Value as JArray;
                    if (arr != null)
                    {
                        foreach (var t in arr) tables.Add(t.ToString());
                    }
                    Backup3TablePlan[prop.Name] = tables;
                }
            }
            catch { }
        }
    }
}
