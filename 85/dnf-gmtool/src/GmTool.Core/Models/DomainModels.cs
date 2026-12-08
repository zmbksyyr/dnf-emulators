using System;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json;

namespace GmTool.Core.Models
{
    public class ApiResponse
    {
        public bool ok { get; set; }
        public object data { get; set; }
        public string error { get; set; }

        public static ApiResponse Success(object data)
        {
            return new ApiResponse { ok = true, data = data };
        }

        public static ApiResponse Fail(string error)
        {
            return new ApiResponse { ok = false, error = error };
        }
    }

    public class CurrentTarget
    {
        public int? uid { get; set; }
        public int? cno { get; set; }
        public string name { get; set; }
        public string account { get; set; }

        [JsonIgnore] public int Uid { get { return uid ?? 0; } set { uid = value; } }
        [JsonIgnore] public int Cno { get { return cno ?? 0; } set { cno = value; } }
        [JsonIgnore] public string Name { get { return name ?? string.Empty; } set { name = value; } }
        [JsonIgnore] public string Account { get { return account ?? string.Empty; } set { account = value; } }

        public static CurrentTarget Empty()
        {
            return new CurrentTarget { uid = null, cno = null, name = string.Empty, account = string.Empty };
        }

        public CurrentTarget Clone()
        {
            return new CurrentTarget { uid = uid, cno = cno, name = name ?? string.Empty, account = account ?? string.Empty };
        }
    }

    public class PvfItemEntry
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Category { get; set; } // "equipment" or "stackable"
        public string TypeTag { get; set; } // raw PVF tag, e.g. "[weapon]", "[waste]", "[booster]"
        public int SubType { get; set; }
        public int MinLevel { get; set; }
        public string UsableJobs { get; set; } // comma-joined PVF [usable job] tokens
        public int StackLimit { get; set; }
        public int Rarity { get; set; }
        public string AttachType { get; set; }
        public string IconPath { get; set; }
        public int IconFrame { get; set; }
        public int AvatarSlot { get; set; } // [avatar] index or -1
        public bool HasOutputIndex { get; set; } // [output index] for creature
        public int ItemType { get; set; }
        public string ItemTypeZh { get; set; }
        public bool IsAvatar { get; set; }
    }

    public class PvfCacheMeta
    {
        public string md5 { get; set; }
        public string name { get; set; }
        public string pvf_path { get; set; }
        public string encode { get; set; }
        public int equ_num { get; set; }
        public int stk_num { get; set; }
        public string file_name { get; set; }
        public long file_size { get; set; }
        public long cache_size { get; set; }
        public long imported_at { get; set; }
        public string imported_text { get; set; }
        public bool exists { get; set; }
        public bool loaded { get; set; }
        /// <summary>解析规则版本：2 起 [stack limit] 按服务端默认 9999999 解析。</summary>
        public int rules_ver { get; set; }
        [JsonIgnore] public int RulesVer { get { return rules_ver; } set { rules_ver = value; } }

        [JsonIgnore] public string Md5 { get { return md5; } set { md5 = value; } }
        [JsonIgnore] public string Name { get { return name; } set { name = value; } }
        [JsonIgnore] public string PvfPath { get { return pvf_path; } set { pvf_path = value; } }
        [JsonIgnore] public string Encode { get { return encode; } set { encode = value; } }
        [JsonIgnore] public int EquCount { get { return equ_num; } set { equ_num = value; } }
        [JsonIgnore] public int StkCount { get { return stk_num; } set { stk_num = value; } }
        [JsonIgnore] public string CacheFile { get { return file_name; } set { file_name = value; } }
        [JsonIgnore] public long CacheSize { get { return cache_size; } set { cache_size = value; } }
        [JsonIgnore] public string CreatedAt { get { return imported_text; } set { imported_text = value; } }
    }

    /// <summary>
    /// Reusable background job state machine matching common.BackgroundJob in grok制作.
    /// </summary>
    public class BackgroundJob
    {
        private readonly object _lock = new object();
        private string _kind = "";
        private string _state = "idle";
        private string _phase = "";
        private int _current;
        private int _total;
        private int _percent;
        private double _speed;
        private int _eta;
        private string _message = "";
        private string _error = "";
        private bool _cancel;
        private object _result;
        private string _scope = "";
        private int _found;
        private int _changed;
        private int _skipped;
        private int _deleted;
        private int _failed;
        private int _backed;
        private Stopwatch _sw;
        private readonly List<Dictionary<string, object>> _items = new List<Dictionary<string, object>>();

        public bool IsRunning
        {
            get { lock (_lock) return _state == "running"; }
        }

        public bool IsCancelled
        {
            get { lock (_lock) return _cancel; }
        }

        public void EnsureIdle(string error = "已有任务在进行，请等待完成或先取消")
        {
            lock (_lock)
            {
                if (_state == "running") throw new InvalidOperationException(error);
            }
        }

        public void Reset(string kind = "", string scope = "", int total = 0, string message = "准备中…")
        {
            lock (_lock)
            {
                _kind = kind ?? "";
                _scope = scope ?? "";
                _state = "running";
                _phase = "prepare";
                _current = 0;
                _total = total;
                _percent = 0;
                _speed = 0;
                _eta = 0;
                _message = message ?? "准备中…";
                _error = "";
                _cancel = false;
                _result = null;
                _found = 0;
                _changed = 0;
                _skipped = 0;
                _deleted = 0;
                _failed = 0;
                _backed = 0;
                _items.Clear();
                _sw = Stopwatch.StartNew();
            }
        }

        public bool Update(
            string state = null,
            string phase = null,
            int? current = null,
            int? total = null,
            int? percent = null,
            string message = null,
            string error = null,
            object result = null,
            int? found = null,
            int? changed = null,
            int? skipped = null,
            int? deleted = null,
            int? failed = null,
            int? backed = null,
            IEnumerable<Dictionary<string, object>> itemsAdd = null)
        {
            lock (_lock)
            {
                if (state != null) _state = state;
                if (phase != null) _phase = phase;
                if (current.HasValue) _current = current.Value;
                if (total.HasValue) _total = total.Value;
                if (message != null) _message = message;
                if (error != null) _error = error;
                if (result != null) _result = result;
                if (changed.HasValue) _changed = changed.Value;
                if (skipped.HasValue) _skipped = skipped.Value;
                if (deleted.HasValue) _deleted = deleted.Value;
                if (failed.HasValue) _failed = failed.Value;
                if (backed.HasValue) _backed = backed.Value;

                if (itemsAdd != null)
                {
                    foreach (var item in itemsAdd) _items.Add(item);
                    _found = _items.Count;
                }
                if (found.HasValue) _found = found.Value;

                if (_total > 0)
                {
                    _percent = Math.Max(0, Math.Min(100, (int)(_current * 100L / _total)));
                }
                if (percent.HasValue) _percent = percent.Value;

                double elapsed = _sw != null ? _sw.Elapsed.TotalSeconds : 0;
                if (_current > 0 && elapsed > 0)
                {
                    _speed = Math.Round(_current / elapsed, 1);
                    int remain = _total - _current;
                    _eta = (_speed > 0 && remain > 0) ? (int)(remain / _speed) : 0;
                }
                if (_state == "done" || _state == "error") _eta = 0;
                return _cancel;
            }
        }

        public bool Update(
            bool running,
            string phase,
            string message,
            int current,
            int total,
            string state = null,
            string error = null)
        {
            string nextState = state ?? (running ? "running" : "done");
            return Update(state: nextState, phase: phase, current: current, total: total, message: message, error: error);
        }

        public void AddItem(Dictionary<string, object> item)
        {
            if (item == null) return;
            lock (_lock)
            {
                _items.Add(item);
                _found = _items.Count;
            }
        }

        public void SetMetrics(int deleted, int failed)
        {
            lock (_lock)
            {
                _deleted = deleted;
                _failed = failed;
            }
        }

        public Dictionary<string, object> Snapshot(int itemSince)
        {
            return SliceItems(itemSince);
        }

        public Dictionary<string, object> RequestCancel(string message = "正在取消…")
        {
            lock (_lock)
            {
                if (_state == "running")
                {
                    _cancel = true;
                    _message = message;
                }
                return SnapshotUnlocked();
            }
        }

        public Dictionary<string, object> Snapshot()
        {
            lock (_lock) return SnapshotUnlocked();
        }

        public Dictionary<string, object> SliceItems(int since)
        {
            if (since < 0) since = 0;
            lock (_lock)
            {
                var snap = SnapshotUnlocked();
                var sliced = new List<Dictionary<string, object>>();
                for (int i = since; i < _items.Count; i++)
                {
                    sliced.Add(_items[i]);
                }
                snap["items"] = sliced;
                snap["item_next"] = _items.Count;
                return snap;
            }
        }

        private Dictionary<string, object> SnapshotUnlocked()
        {
            return new Dictionary<string, object>
            {
                { "kind", _kind },
                { "scope", _scope },
                { "state", _state },
                { "running", _state == "running" },
                { "phase", _phase },
                { "current", _current },
                { "total", _total },
                { "percent", _percent },
                { "speed", _speed },
                { "eta", _eta },
                { "message", _message },
                { "error", _error },
                { "found", _found },
                { "changed", _changed },
                { "skipped", _skipped },
                { "deleted", _deleted },
                { "failed", _failed },
                { "backed", _backed },
                { "item_count", _items.Count },
                { "result", _result }
            };
        }
    }
}
