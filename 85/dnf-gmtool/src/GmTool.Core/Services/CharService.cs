using System;
using System.Collections.Generic;
using GmTool.Core.Models;
using GmTool.Core.Utils;

namespace GmTool.Core.Services
{
    public sealed class CharService
    {
        private readonly ConfigService _config;
        private readonly DbService _db;
        private readonly PvfService _pvf;
        private readonly object _currentLock = new object();
        private readonly CurrentTarget _current = new CurrentTarget();

        public CharService(ConfigService config, DbService db, PvfService pvf)
        {
            _config = config;
            _db = db;
            _pvf = pvf;
        }

        public CurrentTarget GetCurrent()
        {
            lock (_currentLock) return _current.Clone();
        }

        public Dictionary<string, object> GetCurrentDto()
        {
            var cur = GetCurrent();
            return new Dictionary<string, object>
            {
                { "uid", cur.Uid },
                { "cno", cur.Cno },
                { "name", cur.Name },
                { "account", cur.Account },
            };
        }

        public Dictionary<string, object> SelectCharacter(int cno, int? uid = null, string name = "", string account = "")
        {
            if (cno <= 0)
            {
                lock (_currentLock)
                {
                    _current.Cno = 0;
                    _current.Name = "";
                    if (uid.HasValue) _current.Uid = uid.Value;
                    if (!string.IsNullOrEmpty(account)) _current.Account = account;
                }
                return GetCurrentDto();
            }

            int resolvedUid = uid ?? 0;
            string resolvedName = name ?? "";
            string resolvedAccount = account ?? "";

            if (_db.IsConnected && (resolvedUid <= 0 || string.IsNullOrEmpty(resolvedName)))
            {
                var rows = _db.Query(
                    "taiwan_cain",
                    "SELECT m_id, charac_name FROM charac_info WHERE charac_no=@cno LIMIT 1",
                    DbService.Param("cno", cno));
                if (rows.Count > 0)
                {
                    if (resolvedUid <= 0) resolvedUid = StringHelper.AsInt(rows[0]["m_id"]);
                    if (string.IsNullOrEmpty(resolvedName)) resolvedName = _db.DecodeDbText(rows[0]["charac_name"]);
                }
            }

            if (_db.IsConnected && resolvedUid > 0 && string.IsNullOrEmpty(resolvedAccount))
            {
                resolvedAccount = LookupAccountName(resolvedUid);
            }

            lock (_currentLock)
            {
                _current.Cno = cno;
                _current.Uid = resolvedUid;
                _current.Name = resolvedName;
                _current.Account = resolvedAccount;
            }
            return GetCurrentDto();
        }

        public Dictionary<string, object> SelectAccount(int uid, string account = "")
        {
            string resolvedAccount = account ?? "";
            if (_db.IsConnected && uid > 0 && string.IsNullOrEmpty(resolvedAccount))
                resolvedAccount = LookupAccountName(uid);

            lock (_currentLock)
            {
                _current.Uid = uid;
                _current.Account = resolvedAccount;
                _current.Cno = 0;
                _current.Name = "";
            }
            return GetCurrentDto();
        }

        public int RequireCurrentCno()
        {
            int cno = GetCurrent().Cno;
            if (cno <= 0) throw new InvalidOperationException("请先在「账号管理」选择一个角色");
            return cno;
        }

        public int RequireCurrentUid()
        {
            int uid = GetCurrent().Uid;
            if (uid <= 0) throw new InvalidOperationException("请先选择一个账号或角色");
            return uid;
        }

        public Dictionary<string, object> SearchCharacters(
            string keyword = "", string searchType = "all", int limit = 100, int offset = 0, string target = "both")
        {
            _db.NeedDb();
            if (limit <= 0) limit = 100;
            if (limit > 500) limit = 500;
            if (offset < 0) offset = 0;
            string kw = (keyword ?? "").Trim();
            string st = (searchType ?? "all").Trim();
            string tgt = (target ?? "both").Trim().ToLowerInvariant();

            var charRows = new List<Dictionary<string, object>>();
            var acctRows = new List<Dictionary<string, object>>();
            bool hasMoreAccounts = false;
            bool hasMoreChars = false;

            if (string.IsNullOrEmpty(kw))
            {
                if (tgt != "characters")
                {
                    acctRows = _db.Query("d_taiwan",
                        string.Format("SELECT UID, accountname FROM accounts ORDER BY UID ASC LIMIT {0} OFFSET {1}", limit + 1, offset));
                    if (acctRows.Count > limit)
                    {
                        hasMoreAccounts = true;
                        acctRows.RemoveAt(acctRows.Count - 1);
                    }
                }
                if (tgt != "accounts")
                {
                    charRows = _db.Query("taiwan_cain",
                        string.Format("SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info ORDER BY charac_no ASC LIMIT {0} OFFSET {1}", limit + 1, offset));
                    if (charRows.Count > limit)
                    {
                        hasMoreChars = true;
                        charRows.RemoveAt(charRows.Count - 1);
                    }
                }
            }
            else if (st == "all")
            {
                var seenUids = new HashSet<int>();
                var seenCnos = new HashSet<int>();

                int num = StringHelper.AsInt(kw, -1);
                if (num > 0)
                {
                    foreach (var r in _db.Query("d_taiwan",
                        "SELECT UID, accountname FROM accounts WHERE UID=@uid LIMIT 1",
                        DbService.Param("uid", num)))
                    {
                        int uid = StringHelper.AsInt(r["UID"]);
                        if (seenUids.Add(uid)) acctRows.Add(r);
                    }
                    foreach (var r in _db.Query("taiwan_cain",
                        "SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info WHERE charac_no=@num OR m_id=@num ORDER BY charac_no ASC",
                        DbService.Param("num", num)))
                    {
                        int cno = StringHelper.AsInt(r["charac_no"]);
                        if (seenCnos.Add(cno)) charRows.Add(r);
                    }
                }

                string like = "%" + kw + "%";
                var matchedAccts = _db.Query("d_taiwan",
                    string.Format("SELECT UID, accountname FROM accounts WHERE accountname LIKE @kw ORDER BY UID ASC LIMIT {0}", limit),
                    DbService.Param("kw", like));
                var acctUids = new List<int>();
                foreach (var r in matchedAccts)
                {
                    int uid = StringHelper.AsInt(r["UID"]);
                    if (seenUids.Add(uid)) acctRows.Add(r);
                    acctUids.Add(uid);
                }
                if (acctUids.Count > 0)
                {
                    foreach (var r in QueryCharsByUids(acctUids))
                    {
                        if (charRows.Count >= limit) break;
                        int cno = StringHelper.AsInt(r["charac_no"]);
                        if (seenCnos.Add(cno)) charRows.Add(r);
                    }
                }

                var variants = DnfEncoding.BuildSearchVariants(kw);
                foreach (string v in variants)
                {
                    if (charRows.Count >= limit) break;
                    var batch = _db.Query("taiwan_cain",
                        string.Format("SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info WHERE charac_name LIKE @kw LIMIT {0}", limit),
                        DbService.Param("kw", "%" + v + "%"));
                    foreach (var r in batch)
                    {
                        if (charRows.Count >= limit) break;
                        int cno = StringHelper.AsInt(r["charac_no"]);
                        if (seenCnos.Add(cno)) charRows.Add(r);
                    }
                }
            }
            else if (st == "cNo" || st == "cid")
            {
                int cno = StringHelper.AsInt(kw, -1);
                if (cno > 0)
                {
                    charRows = _db.Query("taiwan_cain",
                        "SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info WHERE charac_no=@cno LIMIT 1",
                        DbService.Param("cno", cno));
                }
            }
            else if (st == "uId" || st == "uid")
            {
                int uid = StringHelper.AsInt(kw, -1);
                if (uid > 0)
                {
                    acctRows = _db.Query("d_taiwan",
                        "SELECT UID, accountname FROM accounts WHERE UID=@uid LIMIT 1",
                        DbService.Param("uid", uid));
                    charRows = _db.Query("taiwan_cain",
                        "SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info WHERE m_id=@uid ORDER BY charac_no ASC",
                        DbService.Param("uid", uid));
                }
            }
            else if (st == "uName" || st == "account")
            {
                string like = "%" + kw + "%";
                acctRows = _db.Query("d_taiwan",
                    string.Format("SELECT UID, accountname FROM accounts WHERE accountname LIKE @kw ORDER BY UID ASC LIMIT {0}", limit),
                    DbService.Param("kw", like));
                if (acctRows.Count > 0)
                {
                    var uids = new List<int>();
                    foreach (var r in acctRows) uids.Add(StringHelper.AsInt(r["UID"]));
                    charRows = QueryCharsByUids(uids);
                }
            }
            else if (st == "lev")
            {
                int lev = StringHelper.AsInt(kw, 0);
                charRows = _db.Query("taiwan_cain",
                    string.Format("SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info WHERE lev>=@lev ORDER BY lev DESC LIMIT {0}", limit),
                    DbService.Param("lev", lev));
            }
            else
            {
                var variants = DnfEncoding.BuildSearchVariants(kw);
                var seenCnos = new HashSet<int>();
                foreach (string v in variants)
                {
                    if (charRows.Count >= limit) break;
                    var batch = _db.Query("taiwan_cain",
                        string.Format("SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info WHERE charac_name LIKE @kw LIMIT {0}", limit),
                        DbService.Param("kw", "%" + v + "%"));
                    foreach (var r in batch)
                    {
                        int cno = StringHelper.AsInt(r["charac_no"]);
                        if (seenCnos.Add(cno)) charRows.Add(r);
                    }
                }
            }

            // 在线状态只查结果里出现的账号（login_account_3 按主键查）；以前每次都全表扫 login_status 两遍，约 40ms
            var candUids = new List<int>();
            foreach (var r in acctRows) candUids.Add(StringHelper.AsInt(r["UID"]));
            foreach (var r in charRows) candUids.Add(StringHelper.AsInt(r["m_id"]));
            var onlineUids = LoadOnlineUids(candUids);
            var onlineCnos = LoadOnlineCnoSet(onlineUids);

            var uidSet = new HashSet<int>();
            var accounts = new List<Dictionary<string, object>>();
            foreach (var r in acctRows)
            {
                int uid = StringHelper.AsInt(r["UID"]);
                if (!uidSet.Add(uid)) continue;
                accounts.Add(new Dictionary<string, object>
                {
                    { "uid", uid },
                    { "name", _db.DecodeDbText(r["accountname"]) },
                    { "online", onlineUids.Contains(uid) },
                });
            }

            var acctNameByUid = new Dictionary<int, string>();
            foreach (var a in accounts)
                acctNameByUid[StringHelper.AsInt(a["uid"])] = StringHelper.AsText(a["name"]);

            var missingUids = new List<int>();
            foreach (var r in charRows)
            {
                int uid = StringHelper.AsInt(r["m_id"]);
                if (uid > 0 && !acctNameByUid.ContainsKey(uid) && !missingUids.Contains(uid))
                    missingUids.Add(uid);
            }
            if (missingUids.Count > 0)
            {
                bool appendToAccounts = !string.IsNullOrEmpty(kw);
                foreach (var r in QueryAccountsByUids(missingUids))
                {
                    int uid = StringHelper.AsInt(r["UID"]);
                    string accName = _db.DecodeDbText(r["accountname"]);
                    acctNameByUid[uid] = accName;
                    if (appendToAccounts && uidSet.Add(uid))
                    {
                        accounts.Add(new Dictionary<string, object>
                        {
                            { "uid", uid },
                            { "name", accName },
                            { "online", onlineUids.Contains(uid) },
                        });
                    }
                }
            }

            var characters = MapCharacters(charRows, acctNameByUid, onlineUids, onlineCnos);
            return new Dictionary<string, object>
            {
                { "accounts", accounts },
                { "characters", characters },
                { "has_more_accounts", hasMoreAccounts },
                { "has_more_chars", hasMoreChars },
                { "offset", offset },
                { "limit", limit },
            };
        }

        /// <summary>
        /// 点账号时要查的 5 条一次发给服务器（1 次网络往返，以前 3～5 次）：
        /// [0] 在不在线 [1] 在线时的当前角色记录 [2] 没记录时取最近玩的角色 [3] 角色列表 [4] 账号名。
        /// 含义和下面逐条查询（LoadOnlineUids / LoadOnlineCnoSet / LookupAccountName）一致，改一边要同步改另一边。
        /// </summary>
        private static readonly string[] AccountCharsBatchSql =
        {
            "SELECT m_id FROM taiwan_login.login_account_3 WHERE m_id=@uid AND login_status=1",
            "SELECT m_id, charac_no FROM taiwan_game_event.event_1306_account_reward WHERE charac_no > 0 AND m_id=@uid",
            "SELECT charac_no FROM taiwan_cain.charac_info WHERE m_id=@uid AND delete_flag=0 ORDER BY last_play_time DESC LIMIT 1",
            "SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM taiwan_cain.charac_info WHERE m_id=@uid ORDER BY charac_no ASC",
            "SELECT accountname FROM d_taiwan.accounts WHERE UID=@uid LIMIT 1",
        };

        public Dictionary<string, object> ListAccountCharacters(int uid)
        {
            _db.NeedDb();
            var pre = uid > 0 ? _db.TryQueryBatch("账号角色", "taiwan_cain", AccountCharsBatchSql, DbService.Param("uid", uid)) : null;
            if (pre != null)
            {
                var onUids = new HashSet<int>();
                foreach (var r in pre[0])
                {
                    int u = StringHelper.AsInt(r["m_id"]);
                    if (u > 0) onUids.Add(u);
                }
                var onCnos = new HashSet<int>();
                if (onUids.Count > 0)
                {
                    foreach (var r in pre[1])
                    {
                        int c = StringHelper.AsInt(r["charac_no"]);
                        if (c > 0) onCnos.Add(c);
                    }
                    // event_1306 没有这个账号的记录：取最近玩的未删除角色（同 LoadOnlineCnoSet）
                    if (pre[1].Count == 0)
                        foreach (var r in pre[2]) onCnos.Add(StringHelper.AsInt(r["charac_no"]));
                }
                string name = pre[4].Count > 0 ? _db.DecodeDbText(pre[4][0]["accountname"]) : "";
                return new Dictionary<string, object>
                {
                    { "uid", uid },
                    { "characters", MapCharacters(pre[3], new Dictionary<int, string> { { uid, name } }, onUids, onCnos) },
                };
            }

            var onlineUids = LoadOnlineUids(new[] { uid });
            var onlineCnos = LoadOnlineCnoSet(onlineUids);
            var charRows = _db.Query("taiwan_cain",
                "SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info WHERE m_id=@uid ORDER BY charac_no ASC",
                DbService.Param("uid", uid));
            string acc = LookupAccountName(uid);
            var map = new Dictionary<int, string> { { uid, acc } };
            return new Dictionary<string, object>
            {
                { "uid", uid },
                { "characters", MapCharacters(charRows, map, onlineUids, onlineCnos) },
            };
        }

        public Dictionary<string, object> ListOnlineAccounts()
        {
            _db.NeedDb();
            var onlineUids = LoadOnlineUidSet();
            var uids = new List<int>(onlineUids);
            var accounts = new List<Dictionary<string, object>>();
            if (uids.Count > 0)
            {
                foreach (var r in QueryAccountsByUids(uids))
                {
                    int uid = StringHelper.AsInt(r["UID"]);
                    accounts.Add(new Dictionary<string, object>
                    {
                        { "uid", uid },
                        { "name", _db.DecodeDbText(r["accountname"]) },
                        { "online", true },
                    });
                }
            }
            return new Dictionary<string, object>
            {
                { "accounts", accounts },
                { "characters", new List<Dictionary<string, object>>() },
            };
        }

        public Dictionary<string, object> ListOnlineCharacters()
        {
            _db.NeedDb();
            var onlineRows = _db.Query("taiwan_login",
                "SELECT m_id, m_channel_no, login_ip FROM login_account_3 WHERE login_status=1");
            var onlineUids = new HashSet<int>();
            foreach (var r in onlineRows) onlineUids.Add(StringHelper.AsInt(r["m_id"]));
            var onlineCnos = LoadOnlineCnoSet(onlineUids);

            var characters = new List<Dictionary<string, object>>();
            var accounts = new List<Dictionary<string, object>>();

            if (onlineCnos.Count > 0)
            {
                var charRows = QueryCharsByCnos(onlineCnos);
                var acctRows = QueryAccountsByUids(onlineUids);
                var map = new Dictionary<int, string>();
                foreach (var r in acctRows)
                {
                    int u = StringHelper.AsInt(r["UID"]);
                    string name = _db.DecodeDbText(r["accountname"]);
                    map[u] = name;
                    accounts.Add(new Dictionary<string, object>
                    {
                        { "uid", u },
                        { "name", name },
                        { "online", true },
                    });
                }
                characters = MapCharacters(charRows, map, onlineUids, onlineCnos);
            }
            else if (onlineUids.Count > 0)
            {
                var charRows = QueryCharsByUids(onlineUids);
                var acctRows = QueryAccountsByUids(onlineUids);
                var map = new Dictionary<int, string>();
                foreach (var r in acctRows)
                {
                    int u = StringHelper.AsInt(r["UID"]);
                    string name = _db.DecodeDbText(r["accountname"]);
                    map[u] = name;
                    accounts.Add(new Dictionary<string, object>
                    {
                        { "uid", u },
                        { "name", name },
                        { "online", true },
                    });
                }
                characters = MapCharacters(charRows, map, onlineUids, onlineCnos);
            }

            return new Dictionary<string, object>
            {
                { "accounts", accounts },
                { "characters", characters },
            };
        }

        public Dictionary<string, object> JobCatalog()
        {
            var jobs = new List<Dictionary<string, object>>();
            var dict = _config.JobDict;
            if (dict != null)
            {
                var jobKeys = new List<int>(dict.Keys);
                jobKeys.Sort();

                foreach (int jId in jobKeys)
                {
                    var growMap = dict[jId];
                    if (growMap == null) continue;
                    string baseName;
                    if (!growMap.TryGetValue(0, out baseName) || string.IsNullOrEmpty(baseName))
                        baseName = "职业" + jId;

                    var grows = new List<Dictionary<string, object>>();
                    var gIds = new List<int>(growMap.Keys);
                    gIds.Sort();
                    foreach (int gid in gIds)
                    {
                        grows.Add(new Dictionary<string, object>
                        {
                            { "id", gid },
                            { "name", StringHelper.ToSimplifiedChinese(growMap[gid] ?? ("转职" + gid)) },
                        });
                    }
                    jobs.Add(new Dictionary<string, object>
                    {
                        { "id", jId },
                        { "name", StringHelper.ToSimplifiedChinese(baseName) },
                        { "grows", grows },
                    });
                }
            }
            return new Dictionary<string, object> { { "jobs", jobs } };
        }

        public Dictionary<string, object> TransferJob(int cno, int job, int growType)
        {
            _db.NeedDb();
            _db.Execute("taiwan_cain",
                "UPDATE charac_info SET job=@job, grow_type=@grow WHERE charac_no=@cno",
                DbService.Param("job", job),
                DbService.Param("grow", growType),
                DbService.Param("cno", cno));
            string jobName = _config.GetJobDisplayName(job, growType);
            LogService.Append(string.Format("角色 {0} 已转职为 {1}", cno, jobName), "info", "char");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "cno", cno },
                { "job", job },
                { "grow_type", growType },
                { "job_name", jobName },
                { "message", "已转职为 " + jobName },
            };
        }

        public Dictionary<string, object> SearchItemHolder(int itemId)
        {
            _db.NeedDb();
            if (itemId <= 0) throw new ArgumentException("请输入有效的物品 ID");

            var holders = new List<Dictionary<string, object>>();
            var cnoCounts = new Dictionary<int, Dictionary<string, int>>();

            Action<int, string, int> addHit = delegate(int cno, string loc, int count)
            {
                Dictionary<string, int> locs;
                if (!cnoCounts.TryGetValue(cno, out locs))
                {
                    locs = new Dictionary<string, int>();
                    cnoCounts[cno] = locs;
                }
                int cur;
                locs.TryGetValue(loc, out cur);
                locs[loc] = cur + Math.Max(1, count);
            };

            var invRows = _db.Query("taiwan_cain_2nd",
                "SELECT charac_no, inventory, equipslot, creature FROM inventory");
            foreach (var r in invRows)
            {
                int cno = StringHelper.AsInt(r["charac_no"]);
                ScanBlobForItem(cno, "背包", r["inventory"] as byte[], itemId, addHit);
                ScanBlobForItem(cno, "穿戴栏", r["equipslot"] as byte[], itemId, addHit);
                ScanBlobForItem(cno, "宠物栏", r["creature"] as byte[], itemId, addHit);
            }

            var cargoRows = _db.Query("taiwan_cain_2nd",
                "SELECT charac_no, cargo FROM charac_inven_expand");
            foreach (var r in cargoRows)
            {
                int cno = StringHelper.AsInt(r["charac_no"]);
                ScanBlobForItem(cno, "仓库", r["cargo"] as byte[], itemId, addHit);
            }

            var acctCargoHitUids = new Dictionary<int, int>();
            try
            {
                var acctCargoRows = _db.Query("taiwan_cain", "SELECT m_id, cargo FROM account_cargo");
                foreach (var r in acctCargoRows)
                {
                    int u = StringHelper.AsInt(r["m_id"]);
                    byte[] blob = r["cargo"] as byte[];
                    if (blob == null || blob.Length < 4) continue;
                    foreach (var kv in DnfItemSlot.UnpackBlob(blob))
                    {
                        if ((int)kv.Value.Id == itemId)
                        {
                            int cur;
                            acctCargoHitUids.TryGetValue(u, out cur);
                            acctCargoHitUids[u] = cur + (int)kv.Value.Quantity;
                        }
                    }
                }
            }
            catch { }

            var postalRows = _db.Query("taiwan_cain_2nd",
                "SELECT receive_charac_no, add_info FROM postal WHERE item_id=@id AND delete_flag=0",
                DbService.Param("id", itemId));
            foreach (var r in postalRows)
            {
                int cno = StringHelper.AsInt(r["receive_charac_no"]);
                addHit(cno, "邮件", Math.Max(1, StringHelper.AsInt(r["add_info"], 1)));
            }

            var avatarRows = _db.Query("taiwan_cain_2nd",
                "SELECT charac_no FROM user_items WHERE it_id=@id",
                DbService.Param("id", itemId));
            foreach (var r in avatarRows)
                addHit(StringHelper.AsInt(r["charac_no"]), "时装栏", 1);

            var petRows = _db.Query("taiwan_cain_2nd",
                "SELECT charac_no FROM creature_items WHERE it_id=@id",
                DbService.Param("id", itemId));
            foreach (var r in petRows)
                addHit(StringHelper.AsInt(r["charac_no"]), "宠物实体", 1);

            if (cnoCounts.Count > 0)
            {
                var charInfos = QueryCharsByCnos(cnoCounts.Keys);
                var byCno = new Dictionary<int, Dictionary<string, object>>();
                var uids = new List<int>();
                foreach (var c in charInfos)
                {
                    int cno = StringHelper.AsInt(c["charac_no"]);
                    int uid = StringHelper.AsInt(c["m_id"]);
                    byCno[cno] = c;
                    if (!uids.Contains(uid)) uids.Add(uid);
                }
                var acctMap = new Dictionary<int, string>();
                foreach (var a in QueryAccountsByUids(uids))
                    acctMap[StringHelper.AsInt(a["UID"])] = _db.DecodeDbText(a["accountname"]);

                foreach (var kv in cnoCounts)
                {
                    Dictionary<string, object> info;
                    byCno.TryGetValue(kv.Key, out info);
                    int uid = info != null ? StringHelper.AsInt(info["m_id"]) : 0;
                    string charName = info != null ? _db.DecodeDbText(info["charac_name"]) : ("#" + kv.Key);
                    string accName = "";
                    acctMap.TryGetValue(uid, out accName);

                    foreach (var lk in kv.Value)
                    {
                        holders.Add(new Dictionary<string, object>
                        {
                            { "uid", uid },
                            { "cno", kv.Key },
                            { "name", charName },
                            { "account", accName ?? "" },
                            { "location", lk.Key },
                            { "count", lk.Value },
                        });
                    }
                }
            }

            if (acctCargoHitUids.Count > 0)
            {
                var acctMap2 = new Dictionary<int, string>();
                foreach (var a in QueryAccountsByUids(acctCargoHitUids.Keys))
                    acctMap2[StringHelper.AsInt(a["UID"])] = _db.DecodeDbText(a["accountname"]);
                foreach (var akv in acctCargoHitUids)
                {
                    string accName2;
                    acctMap2.TryGetValue(akv.Key, out accName2);
                    holders.Add(new Dictionary<string, object>
                    {
                        { "uid", akv.Key },
                        { "cno", 0 },
                        { "name", "(账号仓库)" },
                        { "account", accName2 ?? "" },
                        { "location", "账号金库" },
                        { "count", akv.Value },
                    });
                }
            }

            return new Dictionary<string, object>
            {
                { "item_id", itemId },
                { "item_name", _pvf.GetItemName(itemId) },
                { "holders", holders },
            };
        }

        private static void ScanBlobForItem(int cno, string loc, byte[] blob, int targetId, Action<int, string, int> hit)
        {
            if (blob == null || blob.Length < 4) return;
            try
            {
                foreach (var kv in DnfItemSlot.UnpackBlob(blob))
                {
                    if ((int)kv.Value.Id == targetId)
                        hit(cno, loc, (int)kv.Value.Quantity);
                }
            }
            catch { }
        }

        public List<Dictionary<string, object>> QueryCharsByCnos(IEnumerable<int> cnos)
        {
            var result = new List<Dictionary<string, object>>();
            var list = new List<int>(cnos);
            if (list.Count == 0) return result;
            for (int i = 0; i < list.Count; i += 200)
            {
                int take = Math.Min(200, list.Count - i);
                var ids = list.GetRange(i, take);
                string inClause = string.Join(",", Array.ConvertAll(ids.ToArray(), x => x.ToString()));
                var rows = _db.Query("taiwan_cain",
                    "SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info WHERE charac_no IN (" + inClause + ")");
                result.AddRange(rows);
            }
            return result;
        }

        public List<Dictionary<string, object>> QueryAccountsByUids(IEnumerable<int> uids)
        {
            var result = new List<Dictionary<string, object>>();
            var list = new List<int>(uids);
            if (list.Count == 0) return result;
            for (int i = 0; i < list.Count; i += 200)
            {
                int take = Math.Min(200, list.Count - i);
                var ids = list.GetRange(i, take);
                string inClause = string.Join(",", Array.ConvertAll(ids.ToArray(), x => x.ToString()));
                var rows = _db.Query("d_taiwan",
                    "SELECT UID, accountname FROM accounts WHERE UID IN (" + inClause + ")");
                result.AddRange(rows);
            }
            return result;
        }

        private List<Dictionary<string, object>> QueryCharsByUids(IEnumerable<int> uids)
        {
            var result = new List<Dictionary<string, object>>();
            var list = new List<int>(uids);
            if (list.Count == 0) return result;
            for (int i = 0; i < list.Count; i += 200)
            {
                int take = Math.Min(200, list.Count - i);
                var ids = list.GetRange(i, take);
                string inClause = string.Join(",", Array.ConvertAll(ids.ToArray(), x => x.ToString()));
                var rows = _db.Query("taiwan_cain",
                    "SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info WHERE m_id IN (" + inClause + ") ORDER BY charac_no ASC");
                result.AddRange(rows);
            }
            return result;
        }

        private string LookupAccountName(int uid)
        {
            try
            {
                var rows = _db.Query("d_taiwan",
                    "SELECT accountname FROM accounts WHERE UID=@uid LIMIT 1",
                    DbService.Param("uid", uid));
                if (rows.Count > 0) return _db.DecodeDbText(rows[0]["accountname"]);
            }
            catch { }
            return "";
        }

        // 服务端源码：登录 set login_status=1；下线 UpdateLogout set login_status=0（m_channel_no 保留不清）。
        // 所以在线只能看 login_status，m_channel_no>0 对所有登录过的账号都成立。
        public HashSet<int> LoadOnlineUidSet()
        {
            var set = new HashSet<int>();
            try
            {
                var rows = _db.Query("taiwan_login",
                    "SELECT m_id FROM login_account_3 WHERE login_status=1");
                foreach (var r in rows)
                {
                    int u = StringHelper.AsInt(r["m_id"]);
                    if (u > 0) set.Add(u);
                }
            }
            catch { }
            return set;
        }

        /// <summary>
        /// 只查给定账号里哪些在线（login_account_3 按主键 m_id 查）。
        /// login_status 没有索引，全表扫一次约 20ms；列表 / 搜索只关心结果里那几十个账号，用这个。
        /// </summary>
        public HashSet<int> LoadOnlineUids(IEnumerable<int> uids)
        {
            var set = new HashSet<int>();
            var list = DistinctPositive(uids);
            try
            {
                foreach (string inList in InLists(list))
                {
                    foreach (var r in _db.Query("taiwan_login",
                        "SELECT m_id FROM login_account_3 WHERE m_id IN (" + inList + ") AND login_status=1"))
                    {
                        int u = StringHelper.AsInt(r["m_id"]);
                        if (u > 0) set.Add(u);
                    }
                }
            }
            catch { }
            return set;
        }

        // 在线角色：在线账号的当前角色。event_1306_account_reward 是「账号最后游玩角色」记录（每账号一行，
        // 不会在下线时清除），只对在线账号取用；没有记录的在线账号取 last_play_time 最新的角色。
        public HashSet<int> LoadOnlineCnoSet()
        {
            return LoadOnlineCnoSet(LoadOnlineUidSet());
        }

        /// <summary>同上，在线账号已经查好了就直接传进来，别再扫一遍 login_account_3。</summary>
        public HashSet<int> LoadOnlineCnoSet(HashSet<int> onlineUids)
        {
            var set = new HashSet<int>();
            var uids = DistinctPositive(onlineUids ?? new HashSet<int>());
            if (uids.Count == 0) return set;
            var covered = new HashSet<int>();
            try
            {
                foreach (string inList in InLists(uids))
                {
                    var rows = _db.Query("taiwan_game_event",
                        "SELECT m_id, charac_no FROM event_1306_account_reward WHERE charac_no > 0 AND m_id IN (" + inList + ")");
                    foreach (var r in rows)
                    {
                        int c = StringHelper.AsInt(r["charac_no"]);
                        if (c <= 0) continue;
                        set.Add(c);
                        covered.Add(StringHelper.AsInt(r["m_id"]));
                    }
                }
            }
            catch { }
            var rest = uids.FindAll(u => !covered.Contains(u));
            if (rest.Count == 0) return set;
            // 没有记录的在线账号：一次查出这些账号的未删除角色，按 last_play_time 取最新（以前是每个账号一条查询）
            // 排序交给 MySQL（不在 C# 里读 last_play_time：0000-00-00 这种零日期读出来会抛异常）
            try
            {
                var picked = new HashSet<int>();
                foreach (string inList in InLists(rest))
                {
                    var rows = _db.Query("taiwan_cain",
                        "SELECT m_id, charac_no FROM charac_info WHERE m_id IN (" + inList + ") AND delete_flag=0 ORDER BY m_id, last_play_time DESC");
                    foreach (var r in rows)
                    {
                        if (picked.Add(StringHelper.AsInt(r["m_id"]))) set.Add(StringHelper.AsInt(r["charac_no"]));
                    }
                }
            }
            catch { }
            return set;
        }

        private static List<int> DistinctPositive(IEnumerable<int> ids)
        {
            var list = new List<int>();
            var seen = new HashSet<int>();
            foreach (int id in ids)
                if (id > 0 && seen.Add(id)) list.Add(id);
            return list;
        }

        /// <summary>把整数 id 切成每段最多 500 个的 "1,2,3" 字符串，拼 IN (...) 用（都是 int，没有注入风险）。</summary>
        private static IEnumerable<string> InLists(List<int> ids)
        {
            for (int i = 0; i < ids.Count; i += 500)
            {
                var part = ids.GetRange(i, Math.Min(500, ids.Count - i));
                yield return string.Join(",", part.ConvertAll(x => x.ToString()).ToArray());
            }
        }

        private List<Dictionary<string, object>> MapCharacters(
            List<Dictionary<string, object>> rows,
            Dictionary<int, string> acctByUid,
            HashSet<int> onlineUids,
            HashSet<int> onlineCnos)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var r in rows)
            {
                int uid = StringHelper.AsInt(r["m_id"]);
                int cno = StringHelper.AsInt(r["charac_no"]);
                int lev = StringHelper.AsInt(r["lev"]);
                int job = StringHelper.AsInt(r["job"]);
                int grow = StringHelper.AsInt(r["grow_type"]);
                int delFlag = StringHelper.AsInt(r["delete_flag"]);
                string acc;
                acctByUid.TryGetValue(uid, out acc);
                bool online = onlineUids.Contains(uid) && onlineCnos.Contains(cno);
                list.Add(new Dictionary<string, object>
                {
                    { "uid", uid },
                    { "cno", cno },
                    { "name", _db.DecodeDbText(r["charac_name"]) },
                    { "lev", lev },
                    { "job", job },
                    { "grow_type", grow },
                    { "job_name", _config.GetJobDisplayName(job, grow) },
                    { "account", acc ?? "" },
                    { "online", online },
                    { "deleted", delFlag == 1 },
                });
            }
            return list;
        }
    }
}
