using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GmTool.Core.Models;
using GmTool.Core.Utils;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    public sealed class MailService
    {
        private readonly ConfigService _config;
        private readonly DbService _db;
        private readonly PvfService _pvf;
        private readonly CharService _chars;

        public MailService(ConfigService config, DbService db, PvfService pvf, CharService chars)
        {
            _config = config;
            _db = db;
            _pvf = pvf;
            _chars = chars;
        }

        public Dictionary<string, object> SendMail(int cno, JObject payload)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            if (payload == null) throw new ArgumentException("邮件参数不能为空");

            var norm = NormalizeItemPayload(payload);
            string sender = StringHelper.AsText(payload["sender"], "测试发件人").Trim();
            if (string.IsNullOrEmpty(sender)) sender = "测试发件人";
            string message = StringHelper.AsText(payload["message"], "");

            _config.RecordMailPreset(sender, message);
            _config.SaveConfig();

            int mails = DeliverMailItems(cno, new[] { norm }, sender, message);
            LogService.Append(
                string.Format("已向角色 {0} 发送邮件 ({1} 封): {2} x{3}",
                    cno, mails, norm["item_name"], norm["num"]),
                "info", "mail");

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "cno", cno },
                { "mails", mails },
                { "message", string.Format("发送成功 ({0} 封)", mails) },
            };
        }

        public Dictionary<string, object> SendMailOnline(JObject payload)
        {
            _db.NeedDb();
            if (payload == null) throw new ArgumentException("邮件参数不能为空");

            var onlineCnos = new List<int>();
            var onlineSet = _chars.LoadOnlineCnoSet();
            if (onlineSet.Count > 0)
            {
                onlineCnos.AddRange(onlineSet);
            }
            else
            {
                var uids = new List<int>(_chars.LoadOnlineUidSet());
                if (uids.Count > 0)
                {
                    foreach (var uid in uids)
                    {
                        var rows = _db.Query("taiwan_cain",
                            "SELECT charac_no FROM charac_info WHERE m_id=@uid AND delete_flag=0 ORDER BY last_play_time DESC LIMIT 1",
                            DbService.Param("uid", uid));
                        if (rows.Count > 0) onlineCnos.Add(StringHelper.AsInt(rows[0]["charac_no"]));
                    }
                }
            }

            if (onlineCnos.Count == 0)
                throw new InvalidOperationException("当前没有在线角色");

            var norm = NormalizeItemPayload(payload);
            string sender = StringHelper.AsText(payload["sender"], "GM福利").Trim();
            if (string.IsNullOrEmpty(sender)) sender = "GM福利";
            string message = StringHelper.AsText(payload["message"], "");

            int okCount = 0;
            int totalMails = 0;
            foreach (int cno in onlineCnos)
            {
                try
                {
                    totalMails += DeliverMailItems(cno, new[] { norm }, sender, message);
                    okCount++;
                }
                catch { }
            }

            LogService.Append(string.Format("全服在线发件完成: 成功 {0}/{1} 人，共 {2} 封", okCount, onlineCnos.Count, totalMails), "info", "mail");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "sent", okCount },
                { "sent_chars", okCount },
                { "total_mails", totalMails },
                { "message", string.Format("已向 {0} 名在线角色发放共 {1} 封邮件", okCount, totalMails) },
            };
        }

        public Dictionary<string, object> ListMails(int cno, bool includeReceived = true)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");

            string sql = includeReceived
                ? "SELECT postal_id, letter_id, IFNULL(CAST(occ_time AS CHAR), '') AS occ_time, send_charac_name, item_id, add_info, gold, avata_flag, creature_flag, IFNULL(CAST(receive_time AS CHAR), '') AS receive_time, delete_flag FROM postal WHERE receive_charac_no=@cno ORDER BY postal_id DESC LIMIT 300"
                : "SELECT postal_id, letter_id, IFNULL(CAST(occ_time AS CHAR), '') AS occ_time, send_charac_name, item_id, add_info, gold, avata_flag, creature_flag, IFNULL(CAST(receive_time AS CHAR), '') AS receive_time, delete_flag FROM postal WHERE receive_charac_no=@cno AND delete_flag=0 ORDER BY postal_id DESC LIMIT 300";

            var rows = _db.Query("taiwan_cain_2nd", sql, DbService.Param("cno", cno));
            var list = new List<Dictionary<string, object>>();

            foreach (var r in rows)
            {
                int postalId = StringHelper.AsInt(r["postal_id"]);
                int itemId = StringHelper.AsInt(r["item_id"]);
                int num = Math.Max(0, StringHelper.AsInt(r["add_info"]));
                long gold = StringHelper.AsLong(r["gold"]);
                int avatarFlag = StringHelper.AsInt(r["avata_flag"]);
                int creatureFlag = StringHelper.AsInt(r["creature_flag"]);
                int delFlag = StringHelper.AsInt(r["delete_flag"]);

                PvfItemEntry meta = null;
                if (itemId > 0) _pvf.TryGetItem(itemId, out meta);

                string kind = avatarFlag != 0 ? "时装" : (creatureFlag != 0 ? "宠物" : (itemId > 0 ? "道具" : "金币"));
                string occStr = StringHelper.AsText(r["occ_time"], "");
                if (occStr.StartsWith("0000")) occStr = "";
                string recStr = StringHelper.AsText(r["receive_time"], "");
                bool received = delFlag != 0 || (!string.IsNullOrEmpty(recStr) && !recStr.StartsWith("0000"));
                string status = delFlag != 0 ? "已删除" : (received ? "已领取" : "未领取");

                list.Add(new Dictionary<string, object>
                {
                    { "postal_id", postalId },
                    { "letter_id", StringHelper.AsInt(r["letter_id"]) },
                    { "occ_time", occStr },
                    { "sender", _db.DecodeDbText(r["send_charac_name"]) },
                    { "item_id", itemId },
                    { "item_name", itemId > 0 ? (meta != null ? meta.Name : itemId.ToString()) : (gold > 0 ? "金币" : "纯文本") },
                    { "rarity", meta != null ? meta.Rarity : 0 },
                    { "num", num },
                    { "gold", gold },
                    { "kind", kind },
                    { "status", status },
                    { "received", received },
                });
            }

            return new Dictionary<string, object>
            {
                { "items", list },
                { "cno", cno },
            };
        }

        public Dictionary<string, object> DeleteMails(int cno, JArray postalIds)
        {
            _db.NeedDb();
            if (postalIds == null || postalIds.Count == 0)
                return new Dictionary<string, object> { { "ok", true }, { "deleted", 0 } };

            var ids = new List<int>();
            foreach (var tok in postalIds)
            {
                int id = StringHelper.AsInt(tok);
                if (id > 0) ids.Add(id);
            }
            if (ids.Count == 0) return new Dictionary<string, object> { { "ok", true }, { "deleted", 0 } };

            string inClause = string.Join(",", Array.ConvertAll(ids.ToArray(), x => x.ToString()));
            int affected = _db.Execute("taiwan_cain_2nd",
                string.Format("DELETE FROM postal WHERE receive_charac_no=@cno AND postal_id IN ({0})", inClause),
                DbService.Param("cno", cno));

            return new Dictionary<string, object> { { "ok", true }, { "deleted", affected } };
        }

        public Dictionary<string, object> ClearMails(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            int affected = _db.Execute("taiwan_cain_2nd",
                "DELETE FROM postal WHERE receive_charac_no=@cno",
                DbService.Param("cno", cno));
            LogService.Append(string.Format("已清空角色 {0} 全部邮件 ({1} 条)", cno, affected), "info", "mail");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "deleted", affected },
                { "message", string.Format("已清空 {0} 条邮件", affected) },
            };
        }

        public Dictionary<string, object> SendMailBatch(JArray targets, JArray items, string sender = "", string message = "")
        {
            _db.NeedDb();
            if (targets == null || targets.Count == 0)
                throw new ArgumentException("待发送角色列表为空");

            string cleanSender = string.IsNullOrEmpty(sender) ? "测试发件人" : sender.Trim();
            string cleanMsg = message ?? "";

            var normItems = new List<Dictionary<string, object>>();
            if (items != null)
            {
                foreach (var it in items)
                {
                    if (it is JObject obj)
                        normItems.Add(NormalizeItemPayload(obj));
                }
            }
            if (normItems.Count == 0)
            {
                normItems.Add(NormalizeItemPayload(new JObject()));
            }

            int okCount = 0;
            int totalMails = 0;
            var failed = new List<Dictionary<string, object>>();

            foreach (var t in targets)
            {
                int cno = t is JObject obj ? StringHelper.AsInt(obj["cno"]) : StringHelper.AsInt(t);
                string cname = t is JObject o2 ? StringHelper.AsText(o2["name"], "") : "";
                if (cno <= 0) continue;

                try
                {
                    totalMails += DeliverMailItems(cno, normItems, cleanSender, cleanMsg);
                    okCount++;
                }
                catch (Exception ex)
                {
                    failed.Add(new Dictionary<string, object>
                    {
                        { "cno", cno },
                        { "name", cname },
                        { "error", ex.Message },
                    });
                }
            }

            string summary = string.Format("批量发件完成：成功 {0} 人，失败 {1} 人，共 {2} 封邮件", okCount, failed.Count, totalMails);
            LogService.Append(summary, failed.Count > 0 ? "warn" : "info", "mail");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "sent_chars", okCount },
                { "failed", failed },
                { "total_mails", totalMails },
                { "message", summary },
            };
        }

        public Dictionary<string, object> BatchResolveTargets(JArray cnos)
        {
            _db.NeedDb();
            var ids = new List<int>();
            if (cnos != null)
            {
                foreach (var t in cnos)
                {
                    int id = StringHelper.AsInt(t);
                    if (id > 0 && !ids.Contains(id)) ids.Add(id);
                }
            }

            var resolved = new List<Dictionary<string, object>>();
            if (ids.Count > 0)
            {
                var rows = _chars.QueryCharsByCnos(ids);
                foreach (var r in rows)
                {
                    resolved.Add(new Dictionary<string, object>
                    {
                        { "cno", StringHelper.AsInt(r["charac_no"]) },
                        { "uid", StringHelper.AsInt(r["m_id"]) },
                        { "name", _db.DecodeDbText(r["charac_name"]) },
                        { "lev", StringHelper.AsInt(r["lev"]) },
                    });
                }
            }
            return new Dictionary<string, object> { { "targets", resolved } };
        }

        public Dictionary<string, object> NormalizeItemPayload(JObject raw)
        {
            int itemId = raw != null ? StringHelper.AsInt(raw["item_id"], StringHelper.AsInt(raw["itemID"], 0)) : 0;
            int num = raw != null ? StringHelper.AsInt(raw["num"], 1) : 1;
            if (itemId > 0 && num <= 0) num = 1;
            if (itemId <= 0) num = 0;

            long gold = raw != null ? Math.Max(0, StringHelper.AsLong(raw["gold"], 0)) : 0;
            int enhance = raw != null ? StringHelper.AsInt(raw["enhance"], 0) : 0;
            int forge = raw != null ? StringHelper.AsInt(raw["forge"], 0) : 0;
            int durability = raw != null ? StringHelper.AsInt(raw["durability"], StringHelper.AsInt(raw["endurance"], 0)) : 0;
            int incType = raw != null ? StringHelper.AsInt(raw["increase_type"], 0) : 0;
            int incVal = raw != null ? StringHelper.AsInt(raw["increase_value"], 0) : 0;
            bool seal = raw != null && StringHelper.AsBool(raw["seal"]);
            string mailTypeRaw = raw != null ? StringHelper.AsText(raw["mail_type"], StringHelper.AsText(raw["mailType"], "normal")) : "normal";
            string mailType = NormalizeMailType(mailTypeRaw);

            PvfItemEntry meta = null;
            if (itemId > 0) _pvf.TryGetItem(itemId, out meta);
            if (meta != null && mailType == "normal")
            {
                if (meta.IsAvatar || meta.ItemType == 8) mailType = "avatar";
                else if (meta.ItemType == 5 || (meta.ItemType == 7 && !string.Equals(meta.Category, "stackable", StringComparison.OrdinalIgnoreCase))) mailType = "creature";
            }

            string itemName = itemId > 0
                ? (meta != null ? meta.Name : itemId.ToString())
                : (gold > 0 ? "金币" : "纯文本");

            return new Dictionary<string, object>
            {
                { "item_id", itemId },
                { "item_name", itemName },
                { "rarity", meta != null ? meta.Rarity : 0 },
                { "num", num },
                { "gold", gold },
                { "enhance", enhance },
                { "forge", forge },
                { "durability", durability },
                { "increase_type", incType },
                { "increase_value", incVal },
                { "seal", seal },
                { "mail_type", mailType },
            };
        }

        public Dictionary<string, object> BatchImportTargetsFromFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return new Dictionary<string, object> { { "cancelled", true }, { "targets", new List<object>() } };

            var cnos = new List<int>();
            foreach (string rawLine in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                string[] parts = line.Split(new[] { '\t', ',', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0)
                {
                    int cno = StringHelper.AsInt(parts[0], -1);
                    if (cno > 0) cnos.Add(cno);
                }
            }
            var arr = new JArray();
            foreach (int c in cnos) arr.Add(c);
            return BatchResolveTargets(arr);
        }

        public Dictionary<string, object> BatchImportItemsFromFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return new Dictionary<string, object> { { "cancelled", true }, { "items", new List<object>() } };

            var items = new List<Dictionary<string, object>>();
            foreach (string rawLine in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                string[] p = line.Split(new[] { '\t', ',', '|' });
                var jo = new JObject();
                jo["item_id"] = p.Length > 0 ? StringHelper.AsInt(p[0].Trim()) : 0;
                jo["num"] = p.Length > 1 ? StringHelper.AsInt(p[1].Trim(), 1) : 1;
                jo["enhance"] = p.Length > 2 ? StringHelper.AsInt(p[2].Trim()) : 0;
                jo["forge"] = p.Length > 3 ? StringHelper.AsInt(p[3].Trim()) : 0;
                jo["increase_type"] = p.Length > 4 ? StringHelper.AsInt(p[4].Trim()) : 0;
                jo["increase_value"] = p.Length > 5 ? StringHelper.AsInt(p[5].Trim()) : 0;
                jo["seal"] = p.Length > 6 && StringHelper.AsBool(p[6].Trim());
                jo["gold"] = p.Length > 7 ? StringHelper.AsLong(p[7].Trim()) : 0;
                jo["mail_type"] = p.Length > 8 ? p[8].Trim() : "normal";
                items.Add(NormalizeItemPayload(jo));
            }
            return new Dictionary<string, object> { { "cancelled", false }, { "items", items } };
        }

        public Dictionary<string, object> BatchExportTargetsToFile(string path, JArray targets)
        {
            if (string.IsNullOrEmpty(path))
                return new Dictionary<string, object> { { "cancelled", true } };

            var sb = new StringBuilder();
            if (targets != null)
            {
                foreach (var t in targets)
                {
                    if (t is JObject obj)
                    {
                        sb.AppendFormat("{0}\t{1}\n", StringHelper.AsInt(obj["cno"]), StringHelper.AsText(obj["name"]));
                    }
                }
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return new Dictionary<string, object> { { "ok", true }, { "path", path } };
        }

        public Dictionary<string, object> BatchExportItemsToFile(string path, JArray items)
        {
            if (string.IsNullOrEmpty(path))
                return new Dictionary<string, object> { { "cancelled", true } };

            var sb = new StringBuilder();
            if (items != null)
            {
                foreach (var it in items)
                {
                    if (it is JObject o)
                    {
                        sb.AppendFormat("{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}\t{8}\t{9}\n",
                            StringHelper.AsInt(o["item_id"]),
                            StringHelper.AsInt(o["num"], 1),
                            StringHelper.AsInt(o["enhance"]),
                            StringHelper.AsInt(o["forge"]),
                            StringHelper.AsInt(o["increase_type"]),
                            StringHelper.AsInt(o["increase_value"]),
                            StringHelper.AsBool(o["seal"]) ? 1 : 0,
                            StringHelper.AsLong(o["gold"]),
                            StringHelper.AsText(o["mail_type"], "normal"),
                            StringHelper.AsText(o["item_name"]));
                    }
                }
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return new Dictionary<string, object> { { "ok", true }, { "path", path } };
        }

        public int DeliverMailItems(int cno, IEnumerable<Dictionary<string, object>> items, string sender, string message)
        {
            var expanded = new List<Dictionary<string, object>>();
            foreach (var it in items)
            {
                int itemId = StringHelper.AsInt(it["item_id"]);
                int num = Math.Max(0, StringHelper.AsInt(it["num"]));
                long gold = Math.Max(0, StringHelper.AsLong(it["gold"]));
                string mailType = StringHelper.AsText(it["mail_type"], "normal");

                if (itemId <= 0 && gold <= 0)
                {
                    expanded.Add(it);
                    continue;
                }
                if (itemId <= 0)
                {
                    expanded.Add(it);
                    continue;
                }

                // Split stacks by stack_limit or equipment 1-per-slot rule
                int stackLimit = 1000;
                PvfItemEntry meta;
                if (_pvf.TryGetItem(itemId, out meta))
                {
                    stackLimit = meta.ItemType == 1 || meta.IsAvatar || meta.ItemType == 5 || meta.ItemType == 6 || meta.ItemType == 8
                        ? 1
                        : Math.Max(1, meta.StackLimit);
                }
                else if (mailType == "avatar" || mailType == "creature")
                {
                    stackLimit = 1;
                }

                int remaining = Math.Max(1, num);
                bool first = true;
                while (remaining > 0)
                {
                    int chunk = Math.Min(remaining, stackLimit);
                    var copy = new Dictionary<string, object>(it);
                    copy["num"] = chunk;
                    if (!first) copy["gold"] = 0L; // attach gold only once
                    expanded.Add(copy);
                    remaining -= chunk;
                    first = false;
                }
            }

            const int MaxPerLetter = 10;
            int sentLetters = 0;
            for (int i = 0; i < expanded.Count; i += MaxPerLetter)
            {
                int take = Math.Min(MaxPerLetter, expanded.Count - i);
                int letterId = InsertLetter(cno, sender, message);
                sentLetters++;

                for (int j = 0; j < take; j++)
                {
                    var it = expanded[i + j];
                    int itemId = StringHelper.AsInt(it["item_id"]);
                    long gold = StringHelper.AsLong(it["gold"]);
                    if (itemId <= 0 && gold <= 0 && expanded.Count == 1)
                    {
                        // Text-only letter still gets 1 postal entry with item_id=0 or letter alone? DNF reads letter + postal.
                    }
                    InsertPostal(cno, letterId, sender, it);
                }
            }
            return sentLetters;
        }

        private static string NormalizeMailType(string raw)
        {
            string s = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(s)) return "normal";
            if (s == "宠物邮件" || string.Equals(s, "creature", StringComparison.OrdinalIgnoreCase)) return "creature";
            if (s == "时装邮件" || string.Equals(s, "avatar", StringComparison.OrdinalIgnoreCase)) return "avatar";
            return "normal";
        }

        private int InsertLetter(int cno, string sender, string message)
        {
            string rawSender = DnfEncoding.ToLatin1RawString(sender ?? "", 20);
            string rawMsg = DnfEncoding.ToLatin1RawString(message ?? "", 255);
            long id = _db.ExecuteInsertLatin1(
                "taiwan_cain_2nd",
                "INSERT INTO letter (charac_no, send_charac_no, send_charac_name, letter_text, reg_date, stat) VALUES (@cno, 0, @sender, @msg, NOW(), 1)",
                DbService.Param("cno", cno),
                DbService.Param("sender", rawSender),
                DbService.Param("msg", rawMsg));
            return (int)id;
        }

        private void InsertPostal(int cno, int letterId, string sender, Dictionary<string, object> it)
        {
            string rawSender = DnfEncoding.ToLatin1RawString(sender ?? "", 20);
            int itemId = StringHelper.AsInt(it["item_id"]);
            int num = StringHelper.AsInt(it["num"], 1);
            if (itemId <= 0) num = 0;
            long gold = Math.Max(0, StringHelper.AsLong(it["gold"]));
            int enhance = StringHelper.AsInt(it["enhance"]);
            int forge = StringHelper.AsInt(it["forge"]);
            int durability = StringHelper.AsInt(it["durability"]);
            int incType = StringHelper.AsInt(it["increase_type"]);
            int incVal = StringHelper.AsInt(it["increase_value"]);
            int seal = StringHelper.AsBool(it["seal"]) ? 1 : 0;
            string mailType = StringHelper.AsText(it["mail_type"], "normal");
            int avatarFlag = mailType == "avatar" ? 1 : 0;
            int creatureFlag = mailType == "creature" ? 1 : 0;

            _db.ExecuteLatin1(
                "taiwan_cain_2nd",
                @"INSERT INTO postal
                    (occ_time, send_charac_no, send_charac_name, receive_charac_no,
                     item_id, add_info, endurance, upgrade, amplify_option, amplify_value,
                     gold, avata_flag, creature_flag, unlimit_flag, seal_flag, letter_id, seperate_upgrade)
                  VALUES
                    (NOW(), 0, @sender, @cno,
                     @itemId, @addInfo, @dur, @upg, @ampOpt, @ampVal,
                     @gold, @avata, @creature, 0, @seal, @letterId, @forge)",
                DbService.Param("sender", rawSender),
                DbService.Param("cno", cno),
                DbService.Param("itemId", itemId),
                DbService.Param("addInfo", num),
                DbService.Param("dur", durability),
                DbService.Param("upg", enhance),
                DbService.Param("ampOpt", incType),
                DbService.Param("ampVal", incVal),
                DbService.Param("gold", gold),
                DbService.Param("avata", avatarFlag),
                DbService.Param("creature", creatureFlag),
                DbService.Param("seal", seal),
                DbService.Param("letterId", letterId),
                DbService.Param("forge", forge));
        }
    }
}
