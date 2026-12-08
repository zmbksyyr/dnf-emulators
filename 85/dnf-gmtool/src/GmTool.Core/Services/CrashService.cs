using System;
using System.Collections.Generic;
using System.Threading;
using GmTool.Core.Models;
using GmTool.Core.Utils;
using MySql.Data.MySqlClient;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    /// <summary>
    /// 炸角色扫描与修复。判定规则全部来自 <see cref="ServerItemRules"/>（台服源码
    /// DB_LoadInventory / _verifyInventory / _verifyItem 的逐条移植），本类只负责
    /// 读库、组织角色数据、执行修复。
    /// </summary>
    public sealed class CrashService
    {
        private readonly ConfigService _config;
        private readonly DbService _db;
        private readonly PvfService _pvf;
        private readonly CharService _chars;
        private readonly CharBackupService _charBackup;
        private readonly BackgroundJob _job = new BackgroundJob();

        public CrashService(
            ConfigService config,
            DbService db,
            PvfService pvf,
            CharService chars,
            CharBackupService charBackup)
        {
            _config = config;
            _db = db;
            _pvf = pvf;
            _chars = chars;
            _charBackup = charBackup;
        }

        public Dictionary<string, object> PollJob(int itemSince = 0)
        {
            return _job.Snapshot(itemSince);
        }

        public Dictionary<string, object> CancelJob()
        {
            _job.RequestCancel();
            return _job.Snapshot();
        }

        public Dictionary<string, object> StartScan(string scope = "char", int uid = 0, int cno = 0)
        {
            _db.NeedDb();
            if (!_pvf.IsLoaded) throw new InvalidOperationException("请先加载 PVF 缓存再扫描");
            _job.EnsureIdle();
            _job.Reset("scan");
            _job.Update(true, "loading", "准备扫描...", 0, 100);

            var t = new Thread((ThreadStart)delegate
            {
                try
                {
                    var items = RunScanInternal(
                        scope, uid, cno,
                        delegate(int cur, int tot, string msg) { _job.Update(true, "scan", msg, cur, tot); },
                        delegate { return _job.IsCancelled; });

                    if (_job.IsCancelled)
                    {
                        _job.Update(false, "cancelled", "已取消扫描", 0, 0, "cancelled");
                    }
                    else
                    {
                        foreach (var item in items) _job.AddItem(item);
                        int crash = 0;
                        foreach (var item in items) if (StringHelper.AsText(item["severity"]) == "crash") crash++;
                        _job.Update(false, "done", string.Format("扫描完成：会炸登录 {0} 条，其它异常 {1} 条", crash, items.Count - crash), 100, 100, "done");
                    }
                }
                catch (Exception ex)
                {
                    _job.Update(false, "error", ex.Message, 0, 0, "error", ex.Message);
                }
            })
            { IsBackground = true, Name = "crash-scan" };
            t.Start();
            return _job.Snapshot();
        }

        public Dictionary<string, object> StartApply(JArray items, bool doBackup = true)
        {
            _db.NeedDb();
            if (items == null || items.Count == 0) throw new ArgumentException("没有需要修复的记录");
            _job.EnsureIdle();
            _job.Reset("apply");
            _job.Update(true, "apply", "正在准备修复...", 0, items.Count);

            var t = new Thread((ThreadStart)delegate
            {
                try
                {
                    var summary = RunApplyInternal(
                        items, doBackup,
                        delegate(int cur, int tot, string msg) { _job.Update(true, "apply", msg, cur, tot); },
                        delegate { return _job.IsCancelled; });

                    _job.SetMetrics(StringHelper.AsInt(summary["deleted"]), StringHelper.AsInt(summary["failed"]));
                    _job.Update(false, "done", StringHelper.AsText(summary["message"]), items.Count, items.Count,
                        _job.IsCancelled ? "cancelled" : "done");
                }
                catch (Exception ex)
                {
                    _job.Update(false, "error", ex.Message, 0, 0, "error", ex.Message);
                }
            })
            { IsBackground = true, Name = "crash-apply" };
            t.Start();
            return _job.Snapshot();
        }

        public Dictionary<string, object> RewindLogin(string before)
        {
            _db.NeedDb();
            DateTime dt;
            if (!DateTime.TryParse((before ?? "").Trim(), out dt))
                throw new ArgumentException("时间格式无效，请输入如 2025-08-18 或 2025-08-18 12:00:00");

            string targetStr = dt.ToString("yyyy-MM-dd HH:mm:ss");
            int updated = 0;

            try
            {
                var cols = _db.Query("taiwan_login", "SHOW COLUMNS FROM login_account_3");
                foreach (var c in cols)
                {
                    string colName = StringHelper.AsText(c["Field"]);
                    if (string.Equals(colName, "last_login_date", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(colName, "m_login_time", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(colName, "login_time", StringComparison.OrdinalIgnoreCase))
                    {
                        updated += _db.Execute("taiwan_login",
                            string.Format("UPDATE login_account_3 SET {0}=@t WHERE {0} > @t", colName),
                            DbService.Param("t", targetStr));
                    }
                }
            }
            catch { }

            try
            {
                var cols2 = _db.Query("d_taiwan", "SHOW COLUMNS FROM member_info");
                foreach (var c in cols2)
                {
                    if (string.Equals(StringHelper.AsText(c["Field"]), "mod_date", StringComparison.OrdinalIgnoreCase))
                    {
                        updated += _db.Execute("d_taiwan",
                            "UPDATE member_info SET mod_date=@t WHERE mod_date > @t",
                            DbService.Param("t", targetStr));
                    }
                }
            }
            catch { }

            LogService.Append(string.Format("已回拨晚于 {0} 的登录时间 (影响 {1} 条)", targetStr, updated), "info", "crash");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "updated", updated },
                { "message", string.Format("已回拨晚于 {0} 的登录记录 ({1} 条)", targetStr, updated) },
            };
        }

        // ================================================================== 扫描

        private List<Dictionary<string, object>> RunScanInternal(
            string scope, int uid, int cno, Action<int, int, string> progress, Func<bool> cancelled)
        {
            string s = (scope ?? "char").Trim().ToLowerInvariant();
            var findings = new List<Dictionary<string, object>>();
            var targetChars = new Dictionary<int, KeyValuePair<int, string>>(); // cno -> (uid, name)
            var uidFilter = new HashSet<int>();

            using (var conn = _db.OpenDedicatedConnection("taiwan_cain"))
            {
                string charSql;
                if (s == "all")
                    charSql = "SELECT SQL_NO_CACHE m_id, charac_no, charac_name FROM taiwan_cain.charac_info WHERE delete_flag=0";
                else if (s == "account")
                    charSql = "SELECT SQL_NO_CACHE m_id, charac_no, charac_name FROM taiwan_cain.charac_info WHERE m_id=" + uid + " AND delete_flag=0";
                else
                    charSql = "SELECT SQL_NO_CACHE m_id, charac_no, charac_name FROM taiwan_cain.charac_info WHERE charac_no=" + cno;

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = charSql;
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            int cid = Convert.ToInt32(r["charac_no"]);
                            int mid = Convert.ToInt32(r["m_id"]);
                            targetChars[cid] = new KeyValuePair<int, string>(mid, _db.DecodeDbText(r["charac_name"]));
                            uidFilter.Add(mid);
                        }
                    }
                }
                if (targetChars.Count == 0) return findings;
                if (progress != null) progress(10, 100, string.Format("正在读取 {0} 个角色的背包数据...", targetChars.Count));

                // 两张表分别流式读入，按 charac_no 组装成 CharBlobSet
                var sets = new Dictionary<int, CharBlobSet>();
                string where = s == "all" ? "" : BuildIdWhere("charac_no", targetChars.Keys);

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT SQL_NO_CACHE charac_no, inventory, equipslot, creature, inventory_capacity FROM taiwan_cain_2nd.inventory" + where;
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            if (cancelled != null && cancelled()) return findings;
                            int cid = Convert.ToInt32(r["charac_no"]);
                            if (!targetChars.ContainsKey(cid)) continue;
                            var set = GetSet(sets, cid);
                            set.HasInventoryRow = true;
                            set.Inventory = r["inventory"] as byte[];
                            set.Equipslot = r["equipslot"] as byte[];
                            set.Creature = r["creature"] as byte[];
                            set.InventoryCapacity = r["inventory_capacity"] is DBNull ? 0 : Convert.ToInt32(r["inventory_capacity"]);
                        }
                    }
                }
                if (progress != null) progress(35, 100, "正在读取仓库 / 徽章栏 / 扩展穿戴...");

                try
                {
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT SQL_NO_CACHE charac_no, cargo, jewel, expand_equipslot FROM taiwan_cain_2nd.charac_inven_expand" + where;
                        using (var r = cmd.ExecuteReader())
                        {
                            while (r.Read())
                            {
                                if (cancelled != null && cancelled()) return findings;
                                int cid = Convert.ToInt32(r["charac_no"]);
                                if (!targetChars.ContainsKey(cid)) continue;
                                var set = GetSet(sets, cid);
                                set.HasExpandRow = true;
                                set.Cargo = r["cargo"] as byte[];
                                set.Jewel = r["jewel"] as byte[];
                                set.ExpandEquip = r["expand_equipslot"] as byte[];
                            }
                        }
                    }
                }
                catch (MySqlException)
                {
                    // 老库没有 jewel / expand_equipslot 列时只读 cargo
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT SQL_NO_CACHE charac_no, cargo FROM taiwan_cain_2nd.charac_inven_expand" + where;
                        using (var r = cmd.ExecuteReader())
                        {
                            while (r.Read())
                            {
                                int cid = Convert.ToInt32(r["charac_no"]);
                                if (!targetChars.ContainsKey(cid)) continue;
                                var set = GetSet(sets, cid);
                                set.HasExpandRow = true;
                                set.Cargo = r["cargo"] as byte[];
                            }
                        }
                    }
                }

                int done = 0;
                foreach (var kv in sets)
                {
                    if (cancelled != null && cancelled()) return findings;
                    KeyValuePair<int, string> cm = targetChars[kv.Key];
                    foreach (var issue in ServerItemRules.InspectCharacter(kv.Value, _pvf))
                        findings.Add(issue.ToFinding(cm.Key, kv.Key, cm.Value));
                    done++;
                    if (progress != null && done % 200 == 0)
                        progress(40 + (done * 45) / Math.Max(1, sets.Count), 100, string.Format("正在按服务端规则校验 {0}/{1}...", done, sets.Count));
                }

                if (progress != null) progress(86, 100, "正在检查宠物表...");
                var creatures = new Dictionary<int, List<ServerItemRules.CreatureRow>>();
                using (var cmd = conn.CreateCommand())
                {
                    // 与 GetUserCreature 同条件：stat=0 且未过期
                    cmd.CommandText = "SELECT SQL_NO_CACHE charac_no, ui_id, slot, it_id, endurance FROM taiwan_cain_2nd.creature_items" +
                        (s == "all" ? " WHERE" : where + " AND") + " stat=0 AND expire_date>now()";
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            if (cancelled != null && cancelled()) return findings;
                            int cid = Convert.ToInt32(r["charac_no"]);
                            if (!targetChars.ContainsKey(cid)) continue;
                            List<ServerItemRules.CreatureRow> list;
                            if (!creatures.TryGetValue(cid, out list)) creatures[cid] = list = new List<ServerItemRules.CreatureRow>();
                            list.Add(new ServerItemRules.CreatureRow
                            {
                                UiId = Convert.ToInt32(r["ui_id"]),
                                Slot = Convert.ToInt32(r["slot"]),
                                ItemId = (int)Convert.ToUInt32(r["it_id"]),
                                Endurance = r["endurance"] is DBNull ? 0 : Convert.ToInt32(r["endurance"]),
                            });
                        }
                    }
                }
                foreach (var kv in creatures)
                {
                    KeyValuePair<int, string> cm = targetChars[kv.Key];
                    foreach (var issue in ServerItemRules.InspectCreatureRows(kv.Value, _pvf))
                        findings.Add(issue.ToFinding(cm.Key, kv.Key, cm.Value));
                }

                if (progress != null) progress(86, 100, "正在检查角色属性...");
                using (var cmd = conn.CreateCommand())
                {
                    // DB_LoadCharac::_getCharacStat 读不到行 → 加载失败；Inter_LoadCharac 对 village==0 返回 0x140b
                    string cw = s == "all" ? " WHERE i.delete_flag=0" : BuildIdWhere("i.charac_no", targetChars.Keys);
                    cmd.CommandText = "SELECT SQL_NO_CACHE i.charac_no, s.charac_no AS sc, s.village FROM taiwan_cain.charac_info i " +
                        "LEFT JOIN taiwan_cain.charac_stat s ON s.charac_no=i.charac_no" + cw;
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            int cid = Convert.ToInt32(r["charac_no"]);
                            if (!targetChars.ContainsKey(cid)) continue;
                            string reason = null;
                            if (r["sc"] is DBNull) reason = "charac_stat 没有这个角色的行，DB_LoadCharac 读取失败，角色无法加载";
                            else if (!(r["village"] is DBNull) && Convert.ToInt32(r["village"]) == 0) reason = "charac_stat.village=0，Inter_LoadCharac 拒绝加载（0x140b）";
                            if (reason == null) continue;
                            KeyValuePair<int, string> cm = targetChars[cid];
                            findings.Add(new RuleIssue
                            {
                                BlobKey = "charac", Tab = "角色", Slot = -1, ItemName = "(角色属性)",
                                Code = 0, Level = "crash", Reason = reason, Action = "", ActionZh = "",
                            }.ToFinding(cm.Key, cid, cm.Value));
                        }
                    }
                }

                if (progress != null) progress(87, 100, "正在检查邮件...");
                var mails = new Dictionary<int, List<ServerItemRules.MailRow>>();
                using (var cmd = conn.CreateCommand())
                {
                    // 与 DB_MailBox_Req_List 同条件：未删除，且永久或 15 天内
                    string mw = s == "all" ? " WHERE" : BuildIdWhere("receive_charac_no", targetChars.Keys) + " AND";
                    cmd.CommandText = "SELECT SQL_NO_CACHE postal_id, receive_charac_no, item_id, add_info, seal_flag, avata_flag, creature_flag FROM taiwan_cain_2nd.postal" +
                        mw + " delete_flag=0 AND (unlimit_flag=1 OR occ_time>subdate(now(),interval 15 day))";
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            if (cancelled != null && cancelled()) return findings;
                            int cid = Convert.ToInt32(r["receive_charac_no"]);
                            if (!targetChars.ContainsKey(cid)) continue;
                            List<ServerItemRules.MailRow> list;
                            if (!mails.TryGetValue(cid, out list)) mails[cid] = list = new List<ServerItemRules.MailRow>();
                            list.Add(new ServerItemRules.MailRow
                            {
                                PostalId = Convert.ToInt32(r["postal_id"]),
                                ItemId = (int)Convert.ToUInt32(r["item_id"]),
                                AddInfo = Convert.ToInt32(r["add_info"]),
                                Sealed = Convert.ToInt32(r["seal_flag"]) == 1,
                                Avatar = Convert.ToInt32(r["avata_flag"]) == 1,
                                Creature = Convert.ToInt32(r["creature_flag"]) == 1,
                            });
                        }
                    }
                }
                foreach (var kv in mails)
                {
                    KeyValuePair<int, string> cm = targetChars[kv.Key];
                    foreach (var issue in ServerItemRules.InspectMailRows(kv.Value, _pvf))
                        findings.Add(issue.ToFinding(cm.Key, kv.Key, cm.Value));
                }

                if (progress != null) progress(88, 100, "正在检查账号金库...");
                string acWhere = s == "all" ? "" : BuildIdWhere("m_id", uidFilter);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT SQL_NO_CACHE m_id, cargo FROM taiwan_cain.account_cargo" + acWhere;
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            if (cancelled != null && cancelled()) return findings;
                            int mid = Convert.ToInt32(r["m_id"]);
                            foreach (var issue in ServerItemRules.InspectAccountCargo(r["cargo"] as byte[], _pvf))
                                findings.Add(issue.ToFinding(mid, 0, "账号#" + mid));
                        }
                    }
                }
            }

            findings.Sort((a, b) =>
            {
                int sa = StringHelper.AsText(a["severity"]) == "crash" ? 0 : 1;
                int sb = StringHelper.AsText(b["severity"]) == "crash" ? 0 : 1;
                int cmp = sa.CompareTo(sb);
                if (cmp != 0) return cmp;
                cmp = StringHelper.AsInt(a["cno"]).CompareTo(StringHelper.AsInt(b["cno"]));
                if (cmp != 0) return cmp;
                return StringHelper.AsInt(a["slot"]).CompareTo(StringHelper.AsInt(b["slot"]));
            });
            return findings;
        }

        private static CharBlobSet GetSet(Dictionary<int, CharBlobSet> sets, int cno)
        {
            CharBlobSet set;
            if (!sets.TryGetValue(cno, out set))
            {
                set = new CharBlobSet();
                sets[cno] = set;
            }
            return set;
        }

        private static string BuildIdWhere(string col, IEnumerable<int> ids)
        {
            var list = new List<int>(ids);
            if (list.Count == 0) return " WHERE 1=0";
            return " WHERE " + col + " IN (" + string.Join(",", Array.ConvertAll(list.ToArray(), x => x.ToString())) + ")";
        }

        /// <summary>单栏检查（测试与外部调用用）。inventory 区按 capacity=0 校验。</summary>
        public List<Dictionary<string, object>> InspectBlob(
            int uid, int cno, string name, string blobKey, string tabName, byte[] blob, int capacity = 0)
        {
            var set = new CharBlobSet { HasInventoryRow = true, HasExpandRow = true, InventoryCapacity = capacity };
            List<RuleIssue> issues;
            switch (blobKey)
            {
                case "inventory": set.Inventory = blob; issues = ServerItemRules.InspectCharacter(set, _pvf); break;
                case "equipslot": set.Equipslot = blob; issues = ServerItemRules.InspectCharacter(set, _pvf); break;
                case "creature": set.Creature = blob; issues = ServerItemRules.InspectCharacter(set, _pvf); break;
                case "cargo": set.Cargo = blob; issues = ServerItemRules.InspectCharacter(set, _pvf); break;
                case "jewel": set.Jewel = blob; issues = ServerItemRules.InspectCharacter(set, _pvf); break;
                case "expand_equipslot": set.ExpandEquip = blob; issues = ServerItemRules.InspectCharacter(set, _pvf); break;
                case "account_cargo": issues = ServerItemRules.InspectAccountCargo(blob, _pvf); break;
                default: issues = new List<RuleIssue>(); break;
            }
            var list = new List<Dictionary<string, object>>();
            foreach (var i in issues) list.Add(i.ToFinding(uid, cno, name));
            return list;
        }

        // ================================================================== 修复

        private Dictionary<string, object> RunApplyInternal(
            JArray items, bool doBackup, Action<int, int, string> progress, Func<bool> cancelled)
        {
            var onlineUids = _chars.LoadOnlineUidSet();
            var byTarget = new Dictionary<string, List<JObject>>();

            foreach (var tok in items)
            {
                var obj = tok as JObject;
                if (obj == null) continue;
                string gKey = StringHelper.AsInt(obj["uid"]) + ":" + StringHelper.AsInt(obj["cno"]) + ":" +
                              StringHelper.AsText(obj["blob_key"], "inventory");
                List<JObject> list;
                if (!byTarget.TryGetValue(gKey, out list))
                {
                    list = new List<JObject>();
                    byTarget[gKey] = list;
                }
                list.Add(obj);
            }

            int fixedCount = 0, skippedOnline = 0, failedCount = 0;
            var errors = new List<string>();
            var backedUpCnos = new HashSet<int>();
            int idx = 0;
            int total = byTarget.Count;

            foreach (var kv in byTarget)
            {
                if (cancelled != null && cancelled()) break;
                idx++;
                var sample = kv.Value[0];
                int cno = StringHelper.AsInt(sample["cno"]);
                int uid = StringHelper.AsInt(sample["uid"]);
                string blobKey = StringHelper.AsText(sample["blob_key"], "inventory");

                if (progress != null)
                    progress(idx, total, string.Format("正在修复 CNo:{0} {1} ({2}/{3})...", cno, blobKey, idx, total));

                if (uid > 0 && onlineUids.Contains(uid))
                {
                    skippedOnline += kv.Value.Count;
                    continue;
                }

                if (doBackup && cno > 0 && backedUpCnos.Add(cno))
                {
                    try { _charBackup.BackupNow(cno, "crash_safety_"); } catch { }
                }

                try
                {
                    // inventory_capacity 不是 BLOB，单独处理
                    var blobActions = new List<JObject>();
                    foreach (var row in kv.Value)
                    {
                        if (StringHelper.AsText(row["action"]) == "fix_capacity")
                        {
                            _db.Execute("taiwan_cain_2nd", "UPDATE inventory SET inventory_capacity=@v WHERE charac_no=@id",
                                DbService.Param("v", StringHelper.AsInt(row["fix_param"])), DbService.Param("id", cno));
                            fixedCount++;
                        }
                        else if (StringHelper.AsText(row["action"]) == "delete_creature_row")
                        {
                            // 宠物表行：按 ui_id + charac_no 删除（修复前已整角色备份，含 creature_items）
                            _db.Execute("taiwan_cain_2nd", "DELETE FROM creature_items WHERE ui_id=@u AND charac_no=@id",
                                DbService.Param("u", StringHelper.AsInt(row["fix_param"])), DbService.Param("id", cno));
                            fixedCount++;
                        }
                        else if (StringHelper.AsText(row["action"]) == "delete_mail")
                        {
                            // 软删除：delete_flag=1，需要时改回 0 即可恢复
                            _db.Execute("taiwan_cain_2nd", "UPDATE postal SET delete_flag=1 WHERE postal_id=@p AND receive_charac_no=@id",
                                DbService.Param("p", StringHelper.AsInt(row["slot"])), DbService.Param("id", cno));
                            LogService.Append(string.Format("炸角色：软删除邮件 postal_id={0}（CNo:{1}）", StringHelper.AsInt(row["slot"]), cno), "info", "crash");
                            fixedCount++;
                        }
                        else if (StringHelper.AsText(row["action"]) == "fix_mail_qty")
                        {
                            int pid = StringHelper.AsInt(row["slot"]);
                            var old = _db.Query("taiwan_cain_2nd", "SELECT add_info FROM postal WHERE postal_id=@p AND receive_charac_no=@id",
                                DbService.Param("p", pid), DbService.Param("id", cno));
                            _db.Execute("taiwan_cain_2nd", "UPDATE postal SET add_info=@v WHERE postal_id=@p AND receive_charac_no=@id",
                                DbService.Param("v", StringHelper.AsInt(row["fix_param"])), DbService.Param("p", pid), DbService.Param("id", cno));
                            LogService.Append(string.Format("炸角色：邮件 postal_id={0} 附件数量 {1} → {2}（CNo:{3}）",
                                pid, old.Count > 0 ? StringHelper.AsText(old[0]["add_info"]) : "?", StringHelper.AsInt(row["fix_param"]), cno), "info", "crash");
                            fixedCount++;
                        }
                        else if (blobKey == "creature_items" || blobKey == "postal")
                        {
                            // 宠物表没有 BLOB 可改，其它动作忽略
                        }
                        else blobActions.Add(row);
                    }
                    if (blobActions.Count == 0) continue;

                    byte[] origin = ReadBlob(cno, uid, blobKey);
                    int applied;
                    byte[] rebuilt = ApplyActionsToBlob(origin, blobActions, out applied, blobKey);
                    if (rebuilt != null && applied > 0)
                    {
                        WriteBlob(cno, uid, blobKey, rebuilt);
                        fixedCount += applied;
                    }
                }
                catch (Exception ex)
                {
                    failedCount += kv.Value.Count;
                    if (errors.Count < 5) errors.Add(string.Format("CNo:{0} {1}: {2}", cno, blobKey, ex.Message));
                }
            }

            string msg = string.Format("修复完成：成功处理 {0} 条，在线跳过 {1} 条，失败 {2} 条",
                fixedCount, skippedOnline, failedCount);
            if (errors.Count > 0) msg += "；" + string.Join("；", errors.ToArray());
            LogService.Append(msg, failedCount > 0 ? "warn" : "info", "crash");

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "deleted", fixedCount },
                { "skipped", skippedOnline },
                { "failed", failedCount },
                { "message", msg },
            };
        }

        /// <summary>
        /// 在一栏 BLOB 上执行修复动作。expand_equipslot 的 4 字节前缀会原样保留。
        /// 重建后 BLOB 头写入实际解压长度（服务端以头长度作为解压容量）。
        /// </summary>
        public byte[] ApplyActionsToBlob(byte[] origin, IEnumerable<JObject> actions, out int appliedCount, string blobKey = null)
        {
            appliedCount = 0;
            if (actions == null) return null;
            var actionList = new List<JObject>(actions);
            if (actionList.Count == 0) return null;
            if (blobKey == null) blobKey = StringHelper.AsText(actionList[0]["blob_key"], "inventory");
            var region = ServerItemRules.GetRegion(blobKey);
            int prefix = region != null ? region.Prefix : 0;
            const int L = DnfItemSlot.SlotByteLength;

            foreach (var row in actionList)
            {
                if (StringHelper.AsText(row["action"]) == "reset_blob")
                {
                    appliedCount = actionList.Count;
                    return new byte[0];
                }
            }
            if (origin == null || origin.Length < 4) return null;

            string err;
            byte[] full = DnfItemSlot.TryDecompressBlobRaw(origin, out err);
            if (full == null) return null;

            byte[] pre = new byte[prefix];
            if (prefix > 0 && full.Length >= prefix) Buffer.BlockCopy(full, 0, pre, 0, prefix);
            int bodyLen = Math.Max(0, full.Length - prefix);
            byte[] body = new byte[bodyLen];
            if (bodyLen > 0) Buffer.BlockCopy(full, full.Length - bodyLen, body, 0, bodyLen);

            bool changed = false;

            // 1) 整栏动作：对齐 / 截断 / 重新压缩
            int trimTo = -1;
            foreach (var row in actionList)
            {
                string a = StringHelper.AsText(row["action"]);
                if (a == "trim_blob")
                {
                    int n = StringHelper.AsInt(row["fix_param"], 0);
                    int aligned = bodyLen / L;
                    int target = n > 0 ? Math.Min(n, aligned) : aligned;
                    trimTo = trimTo < 0 ? target : Math.Min(trimTo, target);
                    appliedCount++;
                }
                else if (a == "repack_blob")
                {
                    changed = true;
                    appliedCount++;
                }
            }
            if (trimTo >= 0)
            {
                byte[] trimmed = new byte[trimTo * L];
                Buffer.BlockCopy(body, 0, trimmed, 0, trimmed.Length);
                body = trimmed;
                changed = true;
            }
            else if ((body.Length % L) != 0)
            {
                byte[] trimmed = new byte[(body.Length / L) * L];
                Buffer.BlockCopy(body, 0, trimmed, 0, trimmed.Length);
                body = trimmed;
            }

            // 2) 逐格动作
            int slots = body.Length / L;
            var touchedDest = new HashSet<int>();
            foreach (var row in actionList)
            {
                string action = StringHelper.AsText(row["action"], "delete");
                if (action == "trim_blob" || action == "repack_blob" || action == "fix_capacity" || action == "reset_blob") continue;
                int slot = StringHelper.AsInt(row["slot"], -1);
                int fixParam = StringHelper.AsInt(row["fix_param"], 0);
                if (slot < 0 || slot >= slots) continue;
                int off = slot * L;

                if (action == "clear_jewel")
                {
                    for (int i = 25; i <= 28; i++) body[off + i] = 0;
                }
                else if (action == "fix_type" && fixParam > 0)
                {
                    body[off + 1] = (byte)fixParam;
                }
                else if (action == "cap_qty" && fixParam > 0)
                {
                    WriteInt(body, off + 7, fixParam);
                }
                else if (action == "unseal")
                {
                    body[off] = 0;
                    body[off + 6] = (byte)(body[off + 6] & 0x1F);
                }
                else if (action == "move_slot")
                {
                    if (fixParam < 0 || fixParam >= slots || touchedDest.Contains(fixParam)) continue;
                    if (BitConverter.ToUInt32(body, fixParam * L + 2) != 0) continue;
                    Buffer.BlockCopy(body, off, body, fixParam * L, L);
                    PvfItemEntry meta;
                    uint id = BitConverter.ToUInt32(body, off + 2);
                    if (_pvf != null && _pvf.TryGetItem((int)id, out meta) && meta.ItemType > 0)
                        body[fixParam * L + 1] = (byte)meta.ItemType;
                    Array.Clear(body, off, L);
                    touchedDest.Add(fixParam);
                }
                else
                {
                    // delete / clear_empty：整格清零
                    Array.Clear(body, off, L);
                }
                changed = true;
                appliedCount++;
            }

            if (!changed) return null;

            byte[] packed = PackWithPrefix(pre, body);
            if (region != null && region.DbCap > 0 && packed.Length > region.DbCap)
            {
                // 压缩后仍超过服务端缓冲：去掉末尾全零格（服务端只要求 61 对齐，不要求满格）再压
                int keep = body.Length / L;
                while (keep > 0 && IsZeroSlot(body, (keep - 1) * L)) keep--;
                if (keep * L < body.Length)
                {
                    byte[] cut = new byte[keep * L];
                    Buffer.BlockCopy(body, 0, cut, 0, cut.Length);
                    packed = PackWithPrefix(pre, cut);
                }
                if (packed.Length > region.DbCap)
                    throw new InvalidOperationException(string.Format(
                        "{0} 重新压缩后仍有 {1} 字节，超过服务端上限 {2}，需要删掉部分物品", region.Tab, packed.Length, region.DbCap));
            }
            return packed;
        }

        private static byte[] PackWithPrefix(byte[] pre, byte[] body)
        {
            byte[] raw = new byte[pre.Length + body.Length];
            if (pre.Length > 0) Buffer.BlockCopy(pre, 0, raw, 0, pre.Length);
            Buffer.BlockCopy(body, 0, raw, pre.Length, body.Length);
            return PackBlob(raw);
        }

        /// <summary>DNF BLOB = 4 字节解压长度 + zlib。</summary>
        public static byte[] PackBlob(byte[] raw)
        {
            byte[] comp = ZlibHelper.Compress(raw ?? new byte[0]);
            byte[] output = new byte[4 + comp.Length];
            WriteInt(output, 0, raw != null ? raw.Length : 0);
            Buffer.BlockCopy(comp, 0, output, 4, comp.Length);
            return output;
        }

        private static bool IsZeroSlot(byte[] b, int off)
        {
            for (int i = 0; i < DnfItemSlot.SlotByteLength; i++)
                if (b[off + i] != 0) return false;
            return true;
        }

        private static void WriteInt(byte[] buf, int off, int v)
        {
            buf[off] = (byte)v;
            buf[off + 1] = (byte)(v >> 8);
            buf[off + 2] = (byte)(v >> 16);
            buf[off + 3] = (byte)(v >> 24);
        }

        private byte[] ReadBlob(int cno, int uid, string blobKey)
        {
            switch (blobKey)
            {
                case "inventory":
                case "equipslot":
                case "creature":
                    return ReadCol("taiwan_cain_2nd", "SELECT " + blobKey + " FROM inventory WHERE charac_no=@id LIMIT 1", blobKey, cno);
                case "cargo":
                case "jewel":
                case "expand_equipslot":
                    return ReadCol("taiwan_cain_2nd", "SELECT " + blobKey + " FROM charac_inven_expand WHERE charac_no=@id LIMIT 1", blobKey, cno);
                case "account_cargo":
                    return ReadCol("taiwan_cain", "SELECT cargo FROM account_cargo WHERE m_id=@id LIMIT 1", "cargo", uid);
            }
            return null;
        }

        private void WriteBlob(int cno, int uid, string blobKey, byte[] blob)
        {
            switch (blobKey)
            {
                case "inventory":
                case "equipslot":
                case "creature":
                    _db.Execute("taiwan_cain_2nd", "UPDATE inventory SET " + blobKey + "=@b WHERE charac_no=@id",
                        DbService.Param("b", blob), DbService.Param("id", cno));
                    break;
                case "cargo":
                case "jewel":
                case "expand_equipslot":
                    _db.Execute("taiwan_cain_2nd", "UPDATE charac_inven_expand SET " + blobKey + "=@b WHERE charac_no=@id",
                        DbService.Param("b", blob), DbService.Param("id", cno));
                    break;
                case "account_cargo":
                    _db.Execute("taiwan_cain", "UPDATE account_cargo SET cargo=@b WHERE m_id=@id",
                        DbService.Param("b", blob), DbService.Param("id", uid));
                    break;
            }
        }

        private byte[] ReadCol(string db, string sql, string col, int id)
        {
            var rows = _db.Query(db, sql, DbService.Param("id", id));
            return rows.Count > 0 ? rows[0][col] as byte[] : null;
        }
    }
}
