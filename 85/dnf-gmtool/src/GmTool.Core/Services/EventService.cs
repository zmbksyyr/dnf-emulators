using System;
using System.Collections.Generic;
using GmTool.Core.Utils;

namespace GmTool.Core.Services
{
    public sealed class EventService
    {
        private readonly ConfigService _config;
        private readonly DbService _db;

        public EventService(ConfigService config, DbService db)
        {
            _config = config;
            _db = db;
        }

        public Dictionary<string, object> ListAvailable()
        {
            var events = new List<Dictionary<string, object>>();
            if (_config.LocalEvents != null)
            {
                foreach (var ev in _config.LocalEvents)
                    events.Add(new Dictionary<string, object>(ev));
                events.Sort((a, b) => Convert.ToInt32(a["event_id"]).CompareTo(Convert.ToInt32(b["event_id"])));
            }
            return new Dictionary<string, object> { { "events", events } };
        }

        public Dictionary<string, object> ListRunning()
        {
            _db.NeedDb();
            var rows = _db.Query("d_taiwan",
                "SELECT log_id, event_type, parameter1, parameter2 FROM dnf_event_log ORDER BY log_id DESC");

            var explainMap = new Dictionary<int, string>();
            var avail = ListAvailable()["events"] as List<Dictionary<string, object>>;
            if (avail != null)
            {
                foreach (var e in avail)
                    explainMap[Convert.ToInt32(e["event_id"])] = StringHelper.AsText(e["explain"], "");
            }

            var running = new List<Dictionary<string, object>>();
            foreach (var r in rows)
            {
                int eid = StringHelper.AsInt(r["event_type"]);
                string explain;
                explainMap.TryGetValue(eid, out explain);
                running.Add(new Dictionary<string, object>
                {
                    { "log_id", StringHelper.AsInt(r["log_id"]) },
                    { "event_id", eid },
                    { "explain", explain ?? ("活动 #" + eid) },
                    { "para1", StringHelper.AsInt(r["parameter1"]) },
                    { "para2", StringHelper.AsInt(r["parameter2"]) },
                });
            }
            return new Dictionary<string, object> { { "running", running } };
        }

        public Dictionary<string, object> AddEvent(int eventId, int para1 = 0, int para2 = 0)
        {
            _db.NeedDb();
            if (eventId <= 0) throw new ArgumentException("请选择活动");

            _db.Execute("d_taiwan",
                "INSERT INTO dnf_event_log (occ_time, event_type, parameter1, parameter2, server_id, event_flag, start_time, end_time) VALUES (0, @eid, @p1, @p2, 0, 0, 0, 0)",
                DbService.Param("eid", eventId),
                DbService.Param("p1", para1),
                DbService.Param("p2", para2));
            LogService.Append(string.Format("添加活动 event_id={0} ({1}, {2})", eventId, para1, para2), "info", "event");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "已添加活动，重启游戏服务后生效" },
            };
        }

        public Dictionary<string, object> DeleteEvent(int logId)
        {
            _db.NeedDb();
            _db.Execute("d_taiwan", "DELETE FROM dnf_event_log WHERE log_id=@id", DbService.Param("id", logId));
            LogService.Append(string.Format("删除活动 log_id={0}", logId), "info", "event");
            return new Dictionary<string, object> { { "ok", true } };
        }
    }
}
