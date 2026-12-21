using System;
using System.Collections.Generic;
using GmTool.Core.Utils;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    public sealed class QuestService
    {
        private readonly DbService _db;
        private readonly PvfService _pvf;

        public QuestService(DbService db, PvfService pvf)
        {
            _db = db;
            _pvf = pvf;
        }

        public Dictionary<string, object> GetStatus(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");

            byte[] blob = FetchClearQuestBlob(cno);
            int completed = 0;
            int size = 0;
            if (blob != null && blob.Length >= 4)
            {
                byte[] unpacked = UnpackClearQuest(blob);
                size = unpacked.Length;
                foreach (byte b in unpacked)
                    if (b != 0) completed++;
            }

            return new Dictionary<string, object>
            {
                { "cno", cno },
                { "completed", completed },
                { "size", size },
                { "pvf_loaded", _pvf.IsLoaded },
            };
        }

        public Dictionary<string, object> GetCatalog(string keyword = "", int limit = 400)
        {
            var items = _pvf.SearchQuests(keyword ?? "", limit <= 0 ? 400 : limit);
            return new Dictionary<string, object>
            {
                { "items", items },
                { "pvf_loaded", _pvf.IsLoaded },
            };
        }

        public Dictionary<string, object> CompleteIds(int cno, JArray ids, int value = 1)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            if (ids == null || ids.Count == 0)
                return new Dictionary<string, object> { { "ok", true }, { "changed", 0 } };

            var qIds = new List<int>();
            int maxId = 0;
            foreach (var tok in ids)
            {
                int qid = tok is JObject o ? StringHelper.AsInt(o["id"]) : StringHelper.AsInt(tok);
                if (qid >= 0)
                {
                    qIds.Add(qid);
                    if (qid > maxId) maxId = qid;
                }
            }
            if (qIds.Count == 0)
                return new Dictionary<string, object> { { "ok", true }, { "changed", 0 } };

            byte[] blob = FetchClearQuestBlob(cno);
            byte[] buf = UnpackClearQuest(blob);
            if (buf.Length <= maxId)
            {
                byte[] grown = new byte[Math.Max(buf.Length, maxId + 64)];
                Array.Copy(buf, grown, buf.Length);
                buf = grown;
            }

            byte targetVal = (byte)(value != 0 ? 1 : 0);
            int changed = 0;
            foreach (int qid in qIds)
            {
                if (buf[qid] != targetVal)
                {
                    buf[qid] = targetVal;
                    changed++;
                }
            }

            SaveClearQuestBlob(cno, PackClearQuest(buf));
            LogService.Append(string.Format("角色 {0} 已更新 {1} 个任务状态 (val={2})", cno, changed, targetVal), "info", "quest");
            return new Dictionary<string, object> { { "ok", true }, { "changed", changed } };
        }

        public Dictionary<string, object> CompleteFiltered(int cno, string keyword = "", object skipIdsRaw = null)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            if (!_pvf.IsLoaded) throw new InvalidOperationException("请先加载 PVF 后再一键完成任务");

            var skip = ParseSkipSet(skipIdsRaw);
            var catalog = _pvf.SearchQuests(keyword ?? "", 20000);
            var arr = new JArray();
            foreach (var q in catalog)
            {
                int id = Convert.ToInt32(q["id"]);
                if (!skip.Contains(id)) arr.Add(id);
            }
            return CompleteIds(cno, arr, 1);
        }

        public Dictionary<string, object> ResetAll(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            byte[] blob = FetchClearQuestBlob(cno);
            byte[] buf = UnpackClearQuest(blob);
            if (buf.Length == 0) buf = new byte[4096];
            Array.Clear(buf, 0, buf.Length);
            SaveClearQuestBlob(cno, PackClearQuest(buf));
            LogService.Append(string.Format("角色 {0} 已清空全部 clear_quest 标记", cno), "info", "quest");
            return new Dictionary<string, object> { { "ok", true } };
        }

        public static byte[] UnpackClearQuest(byte[] blob)
        {
            if (blob == null || blob.Length <= 4) return new byte[0];
            try
            {
                byte[] comp = new byte[blob.Length - 4];
                Array.Copy(blob, 4, comp, 0, comp.Length);
                return ZlibHelper.Decompress(comp);
            }
            catch
            {
                return new byte[0];
            }
        }

        public static byte[] PackClearQuest(byte[] values)
        {
            byte[] raw = values ?? new byte[0];
            byte[] comp = ZlibHelper.Compress(raw);
            byte[] result = new byte[4 + comp.Length];
            Buffer.BlockCopy(BitConverter.GetBytes(raw.Length), 0, result, 0, 4);
            Buffer.BlockCopy(comp, 0, result, 4, comp.Length);
            return result;
        }

        private byte[] FetchClearQuestBlob(int cno)
        {
            var rows = _db.Query("taiwan_cain",
                "SELECT clear_quest FROM new_charac_quest WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", cno));
            if (rows.Count == 0) return null;
            return rows[0]["clear_quest"] as byte[];
        }

        private void SaveClearQuestBlob(int cno, byte[] blob)
        {
            int affected = _db.Execute("taiwan_cain",
                "UPDATE new_charac_quest SET clear_quest=@b WHERE charac_no=@cno",
                DbService.Param("b", blob),
                DbService.Param("cno", cno));
            if (affected == 0)
            {
                _db.Execute("taiwan_cain",
                    "INSERT INTO new_charac_quest (charac_no, clear_quest) VALUES (@cno, @b)",
                    DbService.Param("cno", cno),
                    DbService.Param("b", blob));
            }
        }

        private static HashSet<int> ParseSkipSet(object raw)
        {
            var set = new HashSet<int>();
            if (raw == null) return set;
            if (raw is JArray arr)
            {
                foreach (var t in arr)
                {
                    int v = StringHelper.AsInt(t, -1);
                    if (v >= 0) set.Add(v);
                }
            }
            else
            {
                string s = raw.ToString();
                foreach (string part in s.Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int v = StringHelper.AsInt(part.Trim(), -1);
                    if (v >= 0) set.Add(v);
                }
            }
            return set;
        }
    }
}
