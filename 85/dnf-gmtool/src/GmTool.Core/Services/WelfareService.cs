using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using GmTool.Core.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    public sealed class WelfareService
    {
        private readonly ConfigService _config;
        private readonly DbService _db;
        private readonly PvfService _pvf;
        private readonly CharService _chars;
        private readonly AccountService _accounts;
        private readonly MailService _mail;

        private readonly object _storeLock = new object();
        private readonly object _logLock = new object();
        private readonly Queue<DispatchTask> _queue = new Queue<DispatchTask>();
        private readonly AutoResetEvent _wakeSignal = new AutoResetEvent(false);
        private readonly Random _rng = new Random();

        private JObject _store = new JObject();
        private Thread _schedThread;
        private Thread _workerThread;
        private volatile bool _running;
        private volatile bool _busy;
        private volatile bool _abortCurrent;
        private bool _firstTick = true;
        private string _statusText = "未启动";
        private string _lastRun = "";

        private string StorePath { get { return Path.Combine(_config.ConfigDir, "onlineWelfare.json"); } }
        private string LogFilePath { get { return Path.Combine(_config.LogDir, "online_welfare.jsonl"); } }

        private sealed class DispatchTask
        {
            public string SchemeId;
            public string Slot;
            public string Source;
        }

        public WelfareService(
            ConfigService config,
            DbService db,
            PvfService pvf,
            CharService chars,
            AccountService accounts,
            MailService mail)
        {
            _config = config;
            _db = db;
            _pvf = pvf;
            _chars = chars;
            _accounts = accounts;
            _mail = mail;
            LoadStore();
        }

        public void LoadStore()
        {
            lock (_storeLock)
            {
                if (File.Exists(StorePath))
                {
                    try
                    {
                        _store = JObject.Parse(File.ReadAllText(StorePath, Encoding.UTF8));
                    }
                    catch { _store = new JObject(); }
                }
                if (_store["version"] == null) _store["version"] = 1;
                if (_store["graceSeconds"] == null) _store["graceSeconds"] = 120;
                if (_store["schemes"] == null || !(_store["schemes"] is JArray)) _store["schemes"] = new JArray();
                if (_store["templates"] == null || !(_store["templates"] is JArray)) _store["templates"] = new JArray();
            }
        }

        private void SaveStore()
        {
            lock (_storeLock)
            {
                Directory.CreateDirectory(_config.ConfigDir);
                _store["savedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                File.WriteAllText(StorePath, _store.ToString(Formatting.Indented), new UTF8Encoding(false));
            }
        }

        public Dictionary<string, object> GetStatus()
        {
            int nextSec = ComputeSecondsToNext();
            var d = new Dictionary<string, object>
            {
                { "running", _running },
                { "busy", _busy },
                { "status", _statusText },
                { "last_run", _lastRun },
                { "seconds_to_next", nextSec },
                { "hint", _running ? "福利调度运行中，按计划自动检测在线玩家并发放" : "未启动自动发放" },
            };
            return d;
        }

        public Dictionary<string, object> Start()
        {
            if (_running) return GetStatus();
            _running = true;
            _abortCurrent = false;
            _firstTick = true;
            _statusText = "运行中";

            _schedThread = new Thread(SchedulerLoop) { IsBackground = true, Name = "welfare-sched" };
            _workerThread = new Thread(WorkerLoop) { IsBackground = true, Name = "welfare-worker" };
            _schedThread.Start();
            _workerThread.Start();

            LogService.Append("在线福利调度服务已启动", "info", "welfare");
            return GetStatus();
        }

        public Dictionary<string, object> Stop()
        {
            _running = false;
            _abortCurrent = true;
            _wakeSignal.Set();
            _statusText = "已停止";
            LogService.Append("在线福利调度服务已停止", "info", "welfare");
            return GetStatus();
        }

        public Dictionary<string, object> BlankTemplate()
        {
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var tpl = new JObject
            {
                ["id"] = Guid.NewGuid().ToString("N").Substring(0, 12),
                ["name"] = "新物品组",
                ["enabled"] = true,
                ["sort"] = GetTemplates().Count,
                ["drawMode"] = "all",
                ["drawCount"] = 1,
                ["sender"] = "很大丶1184582324",
                ["message"] = "在线福利奖励",
                ["rewards"] = new JArray(),
                ["created"] = now,
                ["updated"] = now,
            };
            return new Dictionary<string, object> { { "template", EnrichTemplateDto(tpl) } };
        }

        public Dictionary<string, object> BlankReward()
        {
            return new Dictionary<string, object>
            {
                {
                    "reward",
                    new Dictionary<string, object>
                    {
                        { "id", Guid.NewGuid().ToString("N").Substring(0, 10) },
                        { "itemID", 0 },
                        { "itemName", "" },
                        { "num", 1 },
                        { "gold", 0 },
                        { "cera", 0 },
                        { "ceraPoint", 0 },
                        { "mailType", "普通邮件" },
                        { "enhanceValue", 0 },
                        { "forgeLevel", 0 },
                        { "increaseType", 0 },
                        { "increaseValue", 0 },
                        { "seal", 0 },
                        { "topGrade", 0 },
                        { "endurance", 0 },
                    }
                }
            };
        }

        public Dictionary<string, object> ListTemplates()
        {
            var list = new List<Dictionary<string, object>>();
            lock (_storeLock)
            {
                foreach (var t in GetTemplates())
                {
                    if (t is JObject obj) list.Add(EnrichTemplateDto(obj));
                }
            }
            var res = GetStatus();
            res["templates"] = list;
            return res;
        }

        public Dictionary<string, object> SaveTemplate(JObject payload)
        {
            if (payload == null) throw new ArgumentException("参数为空");
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            JObject saved;

            lock (_storeLock)
            {
                var templates = GetTemplates();
                string id = StringHelper.AsText(payload["id"], "").Trim();
                if (string.IsNullOrEmpty(id)) id = Guid.NewGuid().ToString("N").Substring(0, 12);

                int idx = -1;
                for (int i = 0; i < templates.Count; i++)
                {
                    if (StringHelper.AsText(templates[i]["id"], "") == id)
                    {
                        idx = i;
                        break;
                    }
                }

                var norm = new JObject
                {
                    ["id"] = id,
                    ["name"] = StringHelper.AsText(payload["name"], "未命名物品组").Trim(),
                    ["enabled"] = payload["enabled"] == null || StringHelper.AsBool(payload["enabled"]),
                    ["sort"] = payload["sort"] != null ? StringHelper.AsInt(payload["sort"]) : (idx >= 0 ? idx : templates.Count),
                    ["drawMode"] = StringHelper.AsText(payload["drawMode"], "all"),
                    ["drawCount"] = Math.Max(1, StringHelper.AsInt(payload["drawCount"], 1)),
                    ["sender"] = StringHelper.AsText(payload["sender"], "GM"),
                    ["message"] = StringHelper.AsText(payload["message"], ""),
                    ["rewards"] = payload["rewards"] is JArray arr ? arr : new JArray(),
                    ["created"] = idx >= 0 ? StringHelper.AsText(templates[idx]["created"], now) : now,
                    ["updated"] = now,
                };
                if (idx >= 0) templates[idx] = norm;
                else templates.Add(norm);
                saved = norm;
            }
            SaveStore();
            return new Dictionary<string, object> { { "template", EnrichTemplateDto(saved) } };
        }

        public Dictionary<string, object> DeleteTemplate(string templateId)
        {
            lock (_storeLock)
            {
                var templates = GetTemplates();
                for (int i = templates.Count - 1; i >= 0; i--)
                {
                    if (StringHelper.AsText(templates[i]["id"]) == templateId)
                        templates.RemoveAt(i);
                }
            }
            SaveStore();
            return new Dictionary<string, object> { { "ok", true } };
        }

        public Dictionary<string, object> CopyTemplate(string templateId, string name = "")
        {
            JObject copy = null;
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            lock (_storeLock)
            {
                foreach (var t in GetTemplates())
                {
                    if (t is JObject obj && StringHelper.AsText(obj["id"]) == templateId)
                    {
                        copy = (JObject)obj.DeepClone();
                        copy["id"] = Guid.NewGuid().ToString("N").Substring(0, 12);
                        copy["name"] = StringHelper.IsNullOrWhiteSpace(name) ? (StringHelper.AsText(obj["name"]) + "-副本") : name.Trim();
                        copy["created"] = now;
                        copy["updated"] = now;
                        GetTemplates().Add(copy);
                        break;
                    }
                }
            }
            if (copy == null) throw new InvalidOperationException("原物品组不存在");
            SaveStore();
            return new Dictionary<string, object> { { "template", EnrichTemplateDto(copy) } };
        }

        public Dictionary<string, object> ToggleTemplate(string templateId)
        {
            JObject target = null;
            lock (_storeLock)
            {
                foreach (var t in GetTemplates())
                {
                    if (t is JObject obj && StringHelper.AsText(obj["id"]) == templateId)
                    {
                        obj["enabled"] = !StringHelper.AsBool(obj["enabled"]);
                        obj["updated"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                        target = obj;
                        break;
                    }
                }
            }
            SaveStore();
            return new Dictionary<string, object> { { "template", target != null ? EnrichTemplateDto(target) : null } };
        }

        public Dictionary<string, object> BlankScheme()
        {
            var s = MakeDefaultScheme();
            return new Dictionary<string, object> { { "scheme", EnrichSchemeDto(s) } };
        }

        public Dictionary<string, object> ListSchemes()
        {
            var list = new List<Dictionary<string, object>>();
            lock (_storeLock)
            {
                foreach (var s in GetSchemes())
                {
                    if (s is JObject obj) list.Add(EnrichSchemeDto(obj));
                }
            }
            var res = GetStatus();
            res["schemes"] = list;
            return res;
        }

        public Dictionary<string, object> SaveScheme(JObject payload)
        {
            if (payload == null) throw new ArgumentException("参数为空");
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            JObject saved;

            lock (_storeLock)
            {
                var schemes = GetSchemes();
                string id = StringHelper.AsText(payload["id"], "").Trim();
                if (string.IsNullOrEmpty(id)) id = Guid.NewGuid().ToString("N").Substring(0, 12);

                int idx = -1;
                for (int i = 0; i < schemes.Count; i++)
                {
                    if (StringHelper.AsText(schemes[i]["id"]) == id) { idx = i; break; }
                }

                var def = MakeDefaultScheme();
                if (idx >= 0 && schemes[idx] is JObject existing)
                {
                    if (payload["fired"] == null && existing["fired"] != null) payload["fired"] = existing["fired"];
                    if (payload["chosenQueue"] == null && existing["chosenQueue"] != null) payload["chosenQueue"] = existing["chosenQueue"];
                    if (payload["chosenRecent"] == null && existing["chosenRecent"] != null) payload["chosenRecent"] = existing["chosenRecent"];
                }

                foreach (var p in payload.Properties())
                    def[p.Name] = p.Value.DeepClone();
                def["id"] = id;
                def["name"] = StringHelper.AsText(def["name"], "未命名方案").Trim();
                def["updated"] = now;
                if (StringHelper.IsNullOrWhiteSpace(StringHelper.AsText(def["created"]))) def["created"] = now;

                if (idx >= 0) schemes[idx] = def;
                else schemes.Add(def);
                saved = def;
            }
            SaveStore();
            return new Dictionary<string, object> { { "scheme", EnrichSchemeDto(saved) } };
        }

        public Dictionary<string, object> DeleteScheme(string schemeId)
        {
            lock (_storeLock)
            {
                var schemes = GetSchemes();
                for (int i = schemes.Count - 1; i >= 0; i--)
                {
                    if (StringHelper.AsText(schemes[i]["id"]) == schemeId) schemes.RemoveAt(i);
                }
            }
            SaveStore();
            return new Dictionary<string, object> { { "ok", true } };
        }

        public Dictionary<string, object> ToggleScheme(string schemeId)
        {
            JObject target = null;
            lock (_storeLock)
            {
                foreach (var s in GetSchemes())
                {
                    if (s is JObject obj && StringHelper.AsText(obj["id"]) == schemeId)
                    {
                        obj["enabled"] = !StringHelper.AsBool(obj["enabled"]);
                        obj["updated"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                        target = obj;
                        break;
                    }
                }
            }
            SaveStore();
            return new Dictionary<string, object> { { "scheme", target != null ? EnrichSchemeDto(target) : null } };
        }

        public Dictionary<string, object> ResetToday(string schemeId)
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            lock (_storeLock)
            {
                foreach (var s in GetSchemes())
                {
                    if (s is JObject obj && StringHelper.AsText(obj["id"]) == schemeId)
                    {
                        if (obj["fired"] is JObject fired) fired.Remove(today);
                        break;
                    }
                }
            }
            SaveStore();
            return new Dictionary<string, object> { { "ok", true } };
        }

        public Dictionary<string, object> PreviewTargets(string schemeId)
        {
            _db.NeedDb();
            JObject scheme = FindSchemeClone(schemeId);
            if (scheme == null) throw new InvalidOperationException("方案不存在");

            string note;
            var targets = CollectOnlineTargets(scheme, out note);
            var online = new List<Dictionary<string, object>>();
            var chosen = new List<Dictionary<string, object>>();

            if (StringHelper.AsBool(scheme["sendOnline"]))
            {
                foreach (var t in targets) online.Add(ToPreviewTarget(t));
            }
            if (StringHelper.AsBool(scheme["sendChosen"]))
            {
                foreach (var t in PickChosen(scheme, targets, false)) chosen.Add(ToPreviewTarget(t));
            }
            return new Dictionary<string, object>
            {
                { "online", online },
                { "chosen", chosen },
                { "note", note },
            };
        }

        public Dictionary<string, object> DispatchNow(string schemeId)
        {
            _db.NeedDb();
            JObject scheme = FindSchemeClone(schemeId);
            if (scheme == null) throw new InvalidOperationException("方案不存在");

            var task = new DispatchTask { SchemeId = schemeId, Slot = "手动", Source = "手动" };
            if (_running)
            {
                lock (_queue) _queue.Enqueue(task);
                _wakeSignal.Set();
                var res = GetStatus();
                res["message"] = "已加入发放队列，稍后执行";
                return res;
            }

            var t = new Thread((ThreadStart)delegate { ExecuteDispatch(task); }) { IsBackground = true, Name = "welfare-manual" };
            t.Start();
            var st = GetStatus();
            st["message"] = "已开始手动发放";
            return st;
        }

        public Dictionary<string, object> ListLogs(string day = "", string schemeName = "", string keyword = "", int limit = 2000)
        {
            var matched = ReadFilteredLogs(day, schemeName, keyword, limit);
            var schemeNames = new HashSet<string>();
            lock (_storeLock)
            {
                foreach (var s in GetSchemes())
                {
                    string n = StringHelper.AsText(s["name"]);
                    if (!string.IsNullOrEmpty(n)) schemeNames.Add(n);
                }
            }
            var snList = new List<string>(schemeNames);
            snList.Sort(StringComparer.CurrentCulture);

            var res = GetStatus();
            res["logs"] = matched;
            res["scheme_names"] = snList;
            return res;
        }

        public Dictionary<string, object> ExportLogsToCsv(string filePath, string day = "", string schemeName = "", string keyword = "")
        {
            if (string.IsNullOrEmpty(filePath))
                return new Dictionary<string, object> { { "cancelled", true } };

            var rows = ReadFilteredLogs(day, schemeName, keyword, 100000);
            var sb = new StringBuilder();
            sb.AppendLine("时间,方案,类型,角色,UID,CID,账号,等级,奖励,结果,备注");
            foreach (var r in rows)
            {
                sb.AppendLine(string.Join(",", new[]
                {
                    CsvCell(r["run_time"]),
                    CsvCell(r["scheme_name"]),
                    CsvCell(r["kind"]),
                    CsvCell(r["char_name"]),
                    CsvCell(r["uid"]),
                    CsvCell(r["c_no"]),
                    CsvCell(r["account_name"]),
                    CsvCell(r["lev"]),
                    CsvCell(r["reward"]),
                    CsvCell(r["result"]),
                    CsvCell(r["note"]),
                }));
            }
            File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "path", filePath },
                { "message", string.Format("已导出 {0} 条记录 -> {1}", rows.Count, Path.GetFileName(filePath)) },
            };
        }

        public Dictionary<string, object> ClearLogs(int keepDays = 0)
        {
            lock (_logLock)
            {
                if (!File.Exists(LogFilePath))
                    return new Dictionary<string, object> { { "ok", true }, { "removed", 0 } };

                if (keepDays <= 0)
                {
                    File.Delete(LogFilePath);
                    return new Dictionary<string, object> { { "ok", true } };
                }

                DateTime cutoff = DateTime.Now.Date.AddDays(-keepDays);
                var kept = new List<string>();
                foreach (string line in File.ReadAllLines(LogFilePath, Encoding.UTF8))
                {
                    if (string.IsNullOrEmpty(line)) continue;
                    try
                    {
                        var o = JObject.Parse(line);
                        DateTime rt;
                        if (DateTime.TryParse(StringHelper.AsText(o["run_time"]), out rt) && rt >= cutoff)
                            kept.Add(line);
                    }
                    catch { }
                }
                File.WriteAllLines(LogFilePath, kept.ToArray(), new UTF8Encoding(false));
            }
            return new Dictionary<string, object> { { "ok", true } };
        }

        // ==================== Scheduler & Worker ====================

        private void SchedulerLoop()
        {
            while (_running)
            {
                try { TickSchedules(); }
                catch { }
                _firstTick = false;
                for (int i = 0; i < 10 && _running; i++) Thread.Sleep(200);
            }
        }

        private void WorkerLoop()
        {
            while (_running)
            {
                DispatchTask task = null;
                lock (_queue)
                {
                    if (_queue.Count > 0) task = _queue.Dequeue();
                }
                if (task != null)
                {
                    try { ExecuteDispatch(task); }
                    catch (Exception ex) { LogService.Append("福利发放异常: " + ex.Message, "error", "welfare"); }
                    continue;
                }
                _wakeSignal.WaitOne(500);
            }
        }

        private void TickSchedules()
        {
            DateTime now = DateTime.Now;
            string today = now.ToString("yyyy-MM-dd");
            bool dirty = false;

            lock (_storeLock)
            {
                int grace = _firstTick ? 2 : Math.Max(10, StringHelper.AsInt(_store["graceSeconds"], 120));
                foreach (var item in GetSchemes())
                {
                    var scheme = item as JObject;
                    if (scheme == null || !StringHelper.AsBool(scheme["enabled"])) continue;
                    if (IsLoopExhausted(scheme)) continue;

                    string mode = StringHelper.AsText(scheme["scheduleMode"], "timed");
                    if (mode == "second" || mode == "minute" || mode == "hour")
                    {
                        int step = GetIntervalStepSeconds(scheme);
                        if (step <= 0) continue;
                        string lastStr = StringHelper.AsText(scheme["lastFireAt"], "");
                        DateTime last;
                        if (!DateTime.TryParse(lastStr, out last))
                        {
                            scheme["lastFireAt"] = now.ToString("yyyy-MM-dd HH:mm:ss");
                            dirty = true;
                            continue;
                        }
                        if ((now - last).TotalSeconds < step) continue;
                        scheme["lastFireAt"] = now.ToString("yyyy-MM-dd HH:mm:ss");
                        dirty = true;
                        EnqueueTask(new DispatchTask
                        {
                            SchemeId = StringHelper.AsText(scheme["id"]),
                            Slot = "间隔" + step + "秒",
                            Source = "计划",
                        });
                    }
                    else
                    {
                        var times = scheme["times"] as JArray;
                        if (times == null) continue;
                        var fired = scheme["fired"] as JObject ?? new JObject();
                        var daySlots = fired[today] as JObject ?? new JObject();
                        fired[today] = daySlots;
                        scheme["fired"] = fired;

                        foreach (var tTok in times)
                        {
                            string slot = tTok.ToString();
                            if (daySlots[slot] != null) continue;
                            TimeSpan ts;
                            if (!TimeSpan.TryParse(slot, out ts))
                            {
                                daySlots[slot] = "invalid";
                                dirty = true;
                                continue;
                            }
                            DateTime slotDt = now.Date.Add(ts);
                            double delta = (now - slotDt).TotalSeconds;
                            if (delta < 0) continue;
                            if (delta > grace)
                            {
                                daySlots[slot] = "skipped";
                                dirty = true;
                                continue;
                            }
                            daySlots[slot] = "queued";
                            dirty = true;
                            EnqueueTask(new DispatchTask
                            {
                                SchemeId = StringHelper.AsText(scheme["id"]),
                                Slot = slot,
                                Source = "计划",
                            });
                        }
                    }
                }
            }
            if (dirty) SaveStore();
        }

        private void EnqueueTask(DispatchTask task)
        {
            lock (_queue) _queue.Enqueue(task);
            _wakeSignal.Set();
        }

        private void ExecuteDispatch(DispatchTask task)
        {
            JObject scheme = FindSchemeClone(task.SchemeId);
            if (scheme == null) return;
            if (task.Source == "计划" && IsLoopExhausted(scheme)) return;

            _busy = true;
            _abortCurrent = false;
            try
            {
                if (!_db.IsConnected)
                {
                    LogService.Append("跳过福利发放：数据库未连接", "warn", "welfare");
                    return;
                }

                string note;
                var targets = CollectOnlineTargets(scheme, out note);
                if (targets.Count == 0)
                {
                    LogService.Append(string.Format("方案「{0}」无符合目标: {1}", scheme["name"], note), "info", "welfare");
                    return;
                }

                if (StringHelper.AsBool(scheme["sendOnline"]))
                {
                    RunOneKind(scheme, "在线福利", targets, scheme["online"] as JObject ?? new JObject());
                }
                if (StringHelper.AsBool(scheme["sendChosen"]) && !_abortCurrent)
                {
                    var chosen = PickChosen(scheme, targets, true);
                    PersistChosenState(scheme);
                    if (chosen.Count > 0)
                        RunOneKind(scheme, "天选之人", chosen, scheme["chosen"] as JObject ?? new JObject());
                }
            }
            finally
            {
                _busy = false;
                _lastRun = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                _statusText = _running ? "运行中" : "已停止";
                if (task.Source == "计划")
                {
                    MarkSchemeFired(task.SchemeId);
                }
            }
        }

        private void RunOneKind(JObject scheme, string kind, List<OnlineTarget> targets, JObject cfg)
        {
            string schemeName = StringHelper.AsText(scheme["name"], "未命名");
            var rewards = DrawRewards(cfg);
            if (rewards.Count == 0)
            {
                LogService.Append(string.Format("「{0}」{1}: 奖励组为空，跳过", schemeName, kind), "warn", "welfare");
                return;
            }

            string sender = StringHelper.AsText(cfg["sender"], "GM福利").Trim();
            if (string.IsNullOrEmpty(sender)) sender = "GM福利";
            string msg = StringHelper.AsText(cfg["message"], "");

            long goldEach = 0, ceraEach = 0, ceraPointEach = 0;
            var mailItems = new List<Dictionary<string, object>>();
            var summaryParts = new List<string>();

            foreach (var r in rewards)
            {
                int itemId = StringHelper.AsInt(r["itemID"]);
                int num = Math.Max(0, StringHelper.AsInt(r["num"], 1));
                long gold = Math.Max(0, StringHelper.AsLong(r["gold"]));
                long cera = Math.Max(0, StringHelper.AsLong(r["cera"]));
                long ceraP = Math.Max(0, StringHelper.AsLong(r["ceraPoint"]));
                goldEach += gold;
                ceraEach += cera;
                ceraPointEach += ceraP;

                if (itemId > 0)
                    summaryParts.Add(string.Format("{0}×{1}", _pvf.GetItemName(itemId), Math.Max(1, num)));
                else if (gold > 0)
                    summaryParts.Add("金币 " + gold);

                if (itemId > 0 || gold > 0)
                {
                    string mtRaw = StringHelper.AsText(r["mailType"], "普通邮件");
                    string mt = mtRaw == "时装邮件" ? "avatar" : (mtRaw == "宠物邮件" ? "creature" : "normal");
                    mailItems.Add(new Dictionary<string, object>
                    {
                        { "item_id", itemId },
                        { "num", Math.Max(1, num) },
                        { "gold", gold },
                        { "enhance", StringHelper.AsInt(r["enhanceValue"]) },
                        { "forge", StringHelper.AsInt(r["forgeLevel"]) },
                        { "increase_type", StringHelper.AsInt(r["increaseType"]) },
                        { "increase_value", StringHelper.AsInt(r["increaseValue"]) },
                        { "seal", StringHelper.AsInt(r["seal"]) != 0 },
                        { "durability", StringHelper.AsInt(r["endurance"]) },
                        { "mail_type", mt },
                    });
                }
            }
            if (ceraEach > 0) summaryParts.Add("点券 " + ceraEach);
            if (ceraPointEach > 0) summaryParts.Add("代币券 " + ceraPointEach);
            string rewardText = string.Join(" + ", summaryParts.ToArray());

            var ceraSeen = new HashSet<int>();
            var logRows = new List<Dictionary<string, object>>();
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            int ok = 0;

            for (int i = 0; i < targets.Count; i++)
            {
                if (_abortCurrent) break;
                var target = targets[i];
                _statusText = string.Format("{0} {1} {2}/{3}", schemeName, kind, i + 1, targets.Count);

                try
                {
                    int mails = mailItems.Count > 0 ? _mail.DeliverMailItems(target.Cno, mailItems, sender, msg) : 0;
                    if ((ceraEach > 0 || ceraPointEach > 0) && ceraSeen.Add(target.Uid))
                    {
                        if (ceraEach > 0) _accounts.AddOrInsertBilling(target.Uid, "cash_cera", "cera", ceraEach);
                        if (ceraPointEach > 0) _accounts.AddOrInsertBilling(target.Uid, "cash_cera_point", "cera_point", ceraPointEach);
                    }
                    ok++;
                    logRows.Add(new Dictionary<string, object>
                    {
                        { "run_time", now },
                        { "scheme_name", schemeName },
                        { "kind", kind },
                        { "uid", target.Uid },
                        { "c_no", target.Cno },
                        { "char_name", target.Name },
                        { "account_name", target.Account },
                        { "lev", target.Lev },
                        { "reward", rewardText },
                        { "result", "成功" },
                        { "note", mails + " 封邮件" },
                    });
                }
                catch (Exception ex)
                {
                    logRows.Add(new Dictionary<string, object>
                    {
                        { "run_time", now },
                        { "scheme_name", schemeName },
                        { "kind", kind },
                        { "uid", target.Uid },
                        { "c_no", target.Cno },
                        { "char_name", target.Name },
                        { "account_name", target.Account },
                        { "lev", target.Lev },
                        { "reward", rewardText },
                        { "result", "失败" },
                        { "note", ex.Message },
                    });
                }
            }

            AppendLogRows(logRows);
            LogService.Append(string.Format("「{0}」{1} 完成: 成功 {2}/{3}", schemeName, kind, ok, targets.Count), "info", "welfare");
        }

        private List<JObject> DrawRewards(JObject cfg)
        {
            var pool = new List<JObject>();
            var groupIds = cfg["groupIds"] as JArray;
            var templates = GetTemplates();

            if (groupIds != null && groupIds.Count > 0)
            {
                var idSet = new HashSet<string>();
                foreach (var g in groupIds) idSet.Add(g.ToString());
                lock (_storeLock)
                {
                    foreach (var t in templates)
                    {
                        var tObj = t as JObject;
                        if (tObj == null || !StringHelper.AsBool(tObj["enabled"], true)) continue;
                        if (!idSet.Contains(StringHelper.AsText(tObj["id"]))) continue;
                        if (tObj["rewards"] is JArray arr)
                        {
                            foreach (var r in arr)
                                if (r is JObject rObj) pool.Add((JObject)rObj.DeepClone());
                        }
                    }
                }
            }

            if (pool.Count == 0 && cfg["rewards"] is JArray direct)
            {
                foreach (var r in direct)
                    if (r is JObject rObj) pool.Add((JObject)rObj.DeepClone());
            }

            pool.RemoveAll(r =>
                StringHelper.AsInt(r["itemID"]) <= 0 &&
                StringHelper.AsLong(r["gold"]) <= 0 &&
                StringHelper.AsLong(r["cera"]) <= 0 &&
                StringHelper.AsLong(r["ceraPoint"]) <= 0);

            if (pool.Count == 0) return pool;
            if (StringHelper.AsText(cfg["drawMode"]) != "random") return pool;

            int count = Math.Min(pool.Count, Math.Max(1, StringHelper.AsInt(cfg["drawCount"], 1)));
            var picked = new List<JObject>(count);
            for (int i = 0; i < count; i++)
            {
                int idx = _rng.Next(pool.Count);
                picked.Add(pool[idx]);
                pool.RemoveAt(idx);
            }
            return picked;
        }

        private sealed class OnlineTarget
        {
            public int Uid;
            public int Cno;
            public string Name;
            public string Account;
            public int Lev;
        }

        private List<OnlineTarget> CollectOnlineTargets(JObject scheme, out string note)
        {
            var targets = new List<OnlineTarget>();
            var uidIp = new Dictionary<int, string>();
            var onlineRows = _db.Query("taiwan_login",
                "SELECT m_id, login_ip FROM login_account_3 WHERE login_status=1");
            foreach (var r in onlineRows)
            {
                int uid = StringHelper.AsInt(r["m_id"]);
                if (uid > 0 && !uidIp.ContainsKey(uid))
                    uidIp[uid] = StringHelper.AsText(r["login_ip"], "");
            }

            if (uidIp.Count == 0)
            {
                note = "当前没有在线玩家";
                return targets;
            }

            bool filterBot = StringHelper.AsBool(scheme["filterBot"]);
            int bots = 0;
            if (filterBot)
            {
                var kept = new Dictionary<int, string>();
                foreach (var kv in uidIp)
                {
                    if (IsBotIp(kv.Value)) bots++;
                    else kept[kv.Key] = kv.Value;
                }
                uidIp = kept;
            }

            if (uidIp.Count == 0)
            {
                note = bots > 0 ? string.Format("在线 {0} 个账号均为内网 IP（假人）已被过滤", bots) : "无符合条件玩家";
                return targets;
            }

            int minLev = Math.Max(1, StringHelper.AsInt(scheme["minLev"], 1));
            int maxLev = Math.Max(minLev, StringHelper.AsInt(scheme["maxLev"], 100));

            var onlineCnos = _chars.LoadOnlineCnoSet();
            var acctNames = new Dictionary<int, string>();
            foreach (var a in _chars.QueryAccountsByUids(uidIp.Keys))
                acctNames[StringHelper.AsInt(a["UID"])] = _db.DecodeDbText(a["accountname"]);

            int levFiltered = 0;
            foreach (int uid in uidIp.Keys)
            {
                var charRows = _db.Query("taiwan_cain",
                    "SELECT charac_no, charac_name, lev FROM charac_info WHERE m_id=@uid AND delete_flag=0 ORDER BY last_play_time DESC",
                    DbService.Param("uid", uid));
                if (charRows.Count == 0) continue;

                Dictionary<string, object> chosenRow = charRows[0];
                foreach (var cr in charRows)
                {
                    if (onlineCnos.Contains(StringHelper.AsInt(cr["charac_no"])))
                    {
                        chosenRow = cr;
                        break;
                    }
                }
                int lev = StringHelper.AsInt(chosenRow["lev"]);
                if (lev < minLev || lev > maxLev)
                {
                    levFiltered++;
                    continue;
                }
                string acc;
                acctNames.TryGetValue(uid, out acc);
                targets.Add(new OnlineTarget
                {
                    Uid = uid,
                    Cno = StringHelper.AsInt(chosenRow["charac_no"]),
                    Name = _db.DecodeDbText(chosenRow["charac_name"]),
                    Account = acc ?? "",
                    Lev = lev,
                });
            }

            note = string.Format("符合条件 {0} 人 (过滤假人 {1}, 等级不符 {2})", targets.Count, bots, levFiltered);
            return targets;
        }

        private List<OnlineTarget> PickChosen(JObject scheme, List<OnlineTarget> pool, bool remember)
        {
            int count = Math.Max(1, StringHelper.AsInt(scheme["chosenCount"], 1));
            if (pool.Count == 0) return new List<OnlineTarget>();

            var byUid = new Dictionary<string, OnlineTarget>();
            var poolUids = new List<string>();
            foreach (var t in pool)
            {
                string key = t.Uid.ToString();
                if (!byUid.ContainsKey(key))
                {
                    byUid[key] = t;
                    poolUids.Add(key);
                }
            }

            var queue = new List<string>();
            if (scheme["chosenQueue"] is JArray qArr)
                foreach (var q in qArr) if (byUid.ContainsKey(q.ToString())) queue.Add(q.ToString());

            var picked = new List<OnlineTarget>();
            var pickedUids = new HashSet<string>();
            int guard = 0;
            while (picked.Count < count && guard++ < count + poolUids.Count + 8)
            {
                if (queue.Count == 0)
                {
                    var recent = new List<string>();
                    if (scheme["chosenRecent"] is JArray rArr)
                        foreach (var r in rArr) if (byUid.ContainsKey(r.ToString())) recent.Add(r.ToString());
                    var cooldown = new HashSet<string>();
                    for (int i = Math.Max(0, recent.Count - count); i < recent.Count; i++) cooldown.Add(recent[i]);

                    var head = new List<string>();
                    var tail = new List<string>();
                    foreach (string u in poolUids)
                        if (cooldown.Contains(u)) tail.Add(u); else head.Add(u);
                    Shuffle(head);
                    Shuffle(tail);
                    queue.AddRange(head);
                    queue.AddRange(tail);
                    if (queue.Count == 0) break;
                }
                string next = queue[0];
                queue.RemoveAt(0);
                if (pickedUids.Add(next)) picked.Add(byUid[next]);
            }

            if (remember && picked.Count > 0)
            {
                scheme["chosenQueue"] = new JArray(queue.ToArray());
                var recent = new List<string>();
                if (scheme["chosenRecent"] is JArray rArr)
                    foreach (var r in rArr) recent.Add(r.ToString());
                foreach (var t in picked) recent.Add(t.Uid.ToString());
                if (recent.Count > 200) recent.RemoveRange(0, recent.Count - 200);
                scheme["chosenRecent"] = new JArray(recent.ToArray());
            }
            return picked;
        }

        private void PersistChosenState(JObject scheme)
        {
            string id = StringHelper.AsText(scheme["id"]);
            lock (_storeLock)
            {
                foreach (var s in GetSchemes())
                {
                    if (s is JObject obj && StringHelper.AsText(obj["id"]) == id)
                    {
                        obj["chosenQueue"] = scheme["chosenQueue"];
                        obj["chosenRecent"] = scheme["chosenRecent"];
                        break;
                    }
                }
            }
            SaveStore();
        }

        private void MarkSchemeFired(string schemeId)
        {
            lock (_storeLock)
            {
                foreach (var s in GetSchemes())
                {
                    if (s is JObject obj && StringHelper.AsText(obj["id"]) == schemeId)
                    {
                        int fired = StringHelper.AsInt(obj["firedCount"], 0) + 1;
                        int loop = StringHelper.AsInt(obj["loopCount"], 0);
                        obj["firedCount"] = fired;
                        obj["lastFireAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                        if (loop > 0 && fired >= loop)
                            obj["enabled"] = false;
                        else if (!StringHelper.AsBool(obj["repeatDaily"]) &&
                                 StringHelper.AsText(obj["scheduleMode"], "timed") == "timed" &&
                                 loop <= 0)
                            obj["enabled"] = false;
                        break;
                    }
                }
            }
            SaveStore();
        }

        private void Shuffle(List<string> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = _rng.Next(i + 1);
                string tmp = list[i];
                list[i] = list[j];
                list[j] = tmp;
            }
        }

        private static bool IsBotIp(string ipText)
        {
            if (string.IsNullOrEmpty(ipText)) return false;
            IPAddress ip;
            if (!IPAddress.TryParse(ipText.Trim(), out ip)) return false;
            byte[] b = ip.GetAddressBytes();
            if (b.Length != 4) return false;
            if (b[0] == 127 || b[0] == 10) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            return false;
        }

        private int ComputeSecondsToNext()
        {
            if (!_running) return -1;
            DateTime now = DateTime.Now;
            int minSec = int.MaxValue;
            lock (_storeLock)
            {
                foreach (var s in GetSchemes())
                {
                    var obj = s as JObject;
                    if (obj == null || !StringHelper.AsBool(obj["enabled"]) || IsLoopExhausted(obj)) continue;
                    string mode = StringHelper.AsText(obj["scheduleMode"], "timed");
                    if (mode == "second" || mode == "minute" || mode == "hour")
                    {
                        int step = GetIntervalStepSeconds(obj);
                        DateTime last;
                        if (DateTime.TryParse(StringHelper.AsText(obj["lastFireAt"]), out last))
                        {
                            int rem = Math.Max(0, step - (int)(now - last).TotalSeconds);
                            if (rem < minSec) minSec = rem;
                        }
                    }
                    else if (obj["times"] is JArray arr)
                    {
                        foreach (var t in arr)
                        {
                            TimeSpan ts;
                            if (!TimeSpan.TryParse(t.ToString(), out ts)) continue;
                            DateTime dt = now.Date.Add(ts);
                            if (dt < now) dt = dt.AddDays(1);
                            int diff = (int)(dt - now).TotalSeconds;
                            if (diff < minSec) minSec = diff;
                        }
                    }
                }
            }
            return minSec == int.MaxValue ? -1 : minSec;
        }

        private JArray GetTemplates() { return _store["templates"] as JArray ?? new JArray(); }
        private JArray GetSchemes() { return _store["schemes"] as JArray ?? new JArray(); }

        private JObject FindSchemeClone(string id)
        {
            lock (_storeLock)
            {
                foreach (var s in GetSchemes())
                {
                    if (s is JObject obj && StringHelper.AsText(obj["id"]) == id)
                        return (JObject)obj.DeepClone();
                }
            }
            return null;
        }

        private static bool IsLoopExhausted(JObject scheme)
        {
            int loop = StringHelper.AsInt(scheme["loopCount"], 0);
            int fired = StringHelper.AsInt(scheme["firedCount"], 0);
            return loop > 0 && fired >= loop;
        }

        private static int GetIntervalStepSeconds(JObject scheme)
        {
            string mode = StringHelper.AsText(scheme["scheduleMode"], "timed");
            if (mode == "second") return Math.Max(1, StringHelper.AsInt(scheme["intervalSeconds"], 10));
            if (mode == "minute") return Math.Max(1, StringHelper.AsInt(scheme["intervalMinutes"], 30)) * 60;
            if (mode == "hour") return Math.Max(1, StringHelper.AsInt(scheme["intervalHours"], 1)) * 3600;
            return 0;
        }

        private Dictionary<string, object> EnrichTemplateDto(JObject tpl)
        {
            string tid = StringHelper.AsText(tpl["id"]);
            long gold = 0, cera = 0, ceraP = 0;
            int itemCount = 0;
            if (tpl["rewards"] is JArray rewards)
            {
                foreach (var r in rewards)
                {
                    gold += StringHelper.AsLong(r["gold"]);
                    cera += StringHelper.AsLong(r["cera"]);
                    ceraP += StringHelper.AsLong(r["ceraPoint"]);
                    if (StringHelper.AsInt(r["itemID"]) > 0) itemCount++;
                }
            }
            var usedBy = new List<string>();
            foreach (var s in GetSchemes())
            {
                if (SchemeUsesTemplate(s as JObject, tid))
                    usedBy.Add(StringHelper.AsText(s["name"]));
            }

            var d = JsonConvert.DeserializeObject<Dictionary<string, object>>(tpl.ToString());
            d["item_count"] = itemCount;
            d["gold"] = gold;
            d["cera"] = cera;
            d["ceraPoint"] = ceraP;
            d["used_by"] = usedBy;
            return d;
        }

        private Dictionary<string, object> EnrichSchemeDto(JObject scheme)
        {
            var d = JsonConvert.DeserializeObject<Dictionary<string, object>>(scheme.ToString());
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            int todayDone = 0;
            if (scheme["fired"] is JObject fired && fired[today] is JObject dayMap)
                todayDone = dayMap.Count;
            d["today_done"] = todayDone;

            string mode = StringHelper.AsText(scheme["scheduleMode"], "timed");
            if (mode == "second") d["schedule_text"] = "每 " + StringHelper.AsInt(scheme["intervalSeconds"], 10) + " 秒";
            else if (mode == "minute") d["schedule_text"] = "每 " + StringHelper.AsInt(scheme["intervalMinutes"], 30) + " 分";
            else if (mode == "hour") d["schedule_text"] = "每 " + StringHelper.AsInt(scheme["intervalHours"], 1) + " 时";
            else
            {
                var parts = new List<string>();
                if (scheme["times"] is JArray arr)
                    foreach (var t in arr) parts.Add(t.ToString());
                d["schedule_text"] = parts.Count > 0 ? string.Join(", ", parts.ToArray()) : "未设时间";
            }
            return d;
        }

        private static bool SchemeUsesTemplate(JObject s, string tid)
        {
            if (s == null || string.IsNullOrEmpty(tid)) return false;
            foreach (string side in new[] { "online", "chosen" })
            {
                if (s[side] is JObject cfg && cfg["groupIds"] is JArray arr)
                    foreach (var g in arr) if (g.ToString() == tid) return true;
            }
            return false;
        }

        private static JObject MakeDefaultScheme()
        {
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            return new JObject
            {
                ["id"] = "",
                ["name"] = "新福利方案",
                ["enabled"] = true,
                ["repeatDaily"] = true,
                ["sendOnline"] = true,
                ["sendChosen"] = false,
                ["chosenCount"] = 1,
                ["filterBot"] = true,
                ["minLev"] = 1,
                ["maxLev"] = 100,
                ["times"] = new JArray { "20:00:00" },
                ["scheduleMode"] = "timed",
                ["intervalSeconds"] = 10,
                ["intervalMinutes"] = 30,
                ["intervalHours"] = 1,
                ["loopCount"] = 0,
                ["firedCount"] = 0,
                ["lastFireAt"] = "",
                ["online"] = new JObject
                {
                    ["drawMode"] = "all",
                    ["drawCount"] = 1,
                    ["sender"] = "很大丶1184582324",
                    ["message"] = "在线福利",
                    ["groupIds"] = new JArray(),
                    ["rewards"] = new JArray(),
                },
                ["chosen"] = new JObject
                {
                    ["drawMode"] = "random",
                    ["drawCount"] = 1,
                    ["sender"] = "很大丶1184582324",
                    ["message"] = "天选之人福利",
                    ["groupIds"] = new JArray(),
                    ["rewards"] = new JArray(),
                },
                ["created"] = now,
                ["updated"] = now,
            };
        }

        private static Dictionary<string, object> ToPreviewTarget(OnlineTarget t)
        {
            return new Dictionary<string, object>
            {
                { "uid", t.Uid },
                { "cno", t.Cno },
                { "name", t.Name },
                { "account", t.Account },
                { "lev", t.Lev },
            };
        }

        private void AppendLogRows(List<Dictionary<string, object>> rows)
        {
            if (rows == null || rows.Count == 0) return;
            lock (_logLock)
            {
                Directory.CreateDirectory(_config.LogDir);
                using (var sw = new StreamWriter(LogFilePath, true, new UTF8Encoding(false)))
                {
                    foreach (var r in rows)
                        sw.WriteLine(JsonConvert.SerializeObject(r));
                }
            }
        }

        private List<Dictionary<string, object>> ReadFilteredLogs(string day, string schemeName, string keyword, int limit)
        {
            var result = new List<Dictionary<string, object>>();
            if (limit <= 0) limit = 2000;
            lock (_logLock)
            {
                if (!File.Exists(LogFilePath)) return result;
                string[] lines = File.ReadAllLines(LogFilePath, Encoding.UTF8);
                for (int i = lines.Length - 1; i >= 0 && result.Count < limit; i--)
                {
                    string line = lines[i].Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                    try
                    {
                        var row = JsonConvert.DeserializeObject<Dictionary<string, object>>(line);
                        if (row == null) continue;
                        if (!string.IsNullOrEmpty(day) && !StringHelper.AsText(row["run_time"]).StartsWith(day)) continue;
                        if (!string.IsNullOrEmpty(schemeName) && StringHelper.AsText(row["scheme_name"]) != schemeName) continue;
                        if (!string.IsNullOrEmpty(keyword))
                        {
                            string hay = StringHelper.AsText(row["char_name"]) + "|" +
                                         StringHelper.AsText(row["account_name"]) + "|" +
                                         StringHelper.AsText(row["reward"]);
                            if (hay.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        }
                        result.Add(row);
                    }
                    catch { }
                }
            }
            return result;
        }

        private static string CsvCell(object v)
        {
            string s = StringHelper.AsText(v, "");
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
