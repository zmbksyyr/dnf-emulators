using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using GmTool.Core.Models;
using GmTool.Core.Utils;
using Newtonsoft.Json;

namespace GmTool.Core.Services
{
    public sealed class IndexedItemOccurrence
    {
        public int Uid;
        public int Cno;
        public int ItemId;
        public int Qty;
        public string Loc; // inventory | equipslot | creature | cargo | account_cargo | mail
        public int Slot;
        public string Part;
    }

    public sealed class IndexedCharMeta
    {
        public int Cno;
        public int Uid;
        public string Name;
        public string Account;
    }

    public sealed class IndexService
    {
        private readonly ConfigService _config;
        private readonly DbService _db;
        private readonly object _lock = new object();
        private readonly BackgroundJob _job = new BackgroundJob();

        // Memory index: item_id -> occurrences
        private Dictionary<int, List<IndexedItemOccurrence>> _byItem =
            new Dictionary<int, List<IndexedItemOccurrence>>();
        private Dictionary<int, IndexedCharMeta> _charsByCno = new Dictionary<int, IndexedCharMeta>();
        private Dictionary<int, string> _accountsByUid = new Dictionary<int, string>();
        // Incremental MD5 cache: "cno:blobKey" -> MD5 hex, and cached unpacked entries
        private Dictionary<string, string> _blobMd5s = new Dictionary<string, string>();
        private Dictionary<string, List<IndexedItemOccurrence>> _cachedBlobItems =
            new Dictionary<string, List<IndexedItemOccurrence>>();

        private string _dbSignature = "";
        private string _createdAt = "";
        private string _scannedAt = "";
        private int _charCount;
        private int _rowCount;
        private bool _exists;
        private long _indexVersion;

        public IndexService(ConfigService config, DbService db)
        {
            _config = config;
            _db = db;
            LoadIndexFromDisk();
        }

        private string IndexDataPath { get { return Path.Combine(_config.LogDir, "server_item_index.dat"); } }
        private string IndexMetaPath { get { return Path.Combine(_config.LogDir, "server_item_meta.json"); } }

        private string CurrentDbSignature()
        {
            var f = _db.GetForm();
            return string.Format("{0}:{1}:{2}", f["host"], f["port"], f["user"]);
        }

        public Dictionary<string, object> GetStatus()
        {
            lock (_lock)
            {
                string curSig = CurrentDbSignature();
                bool stale = _exists && _db.IsConnected && !string.IsNullOrEmpty(_dbSignature) &&
                             !string.Equals(_dbSignature, curSig, StringComparison.OrdinalIgnoreCase);
                return new Dictionary<string, object>
                {
                    { "exists", _exists },
                    { "ready", _exists && !stale && !_job.IsRunning },
                    { "stale", stale },
                    { "scanning", _job.IsRunning },
                    { "created_at", _createdAt ?? "" },
                    { "scanned_at", _scannedAt ?? "" },
                    { "char_count", _charCount },
                    { "row_count", _rowCount },
                    { "message", _job.Snapshot()["message"] },
                };
            }
        }

        public Dictionary<string, object> PollJob()
        {
            return _job.Snapshot();
        }

        public Dictionary<string, object> Cancel()
        {
            _job.RequestCancel();
            return _job.Snapshot();
        }

        public Dictionary<string, object> StartScan()
        {
            _db.NeedDb();
            _job.EnsureIdle();
            _job.Reset("scan");
            _job.Update(true, "copying", "正在从数据库读取角色与背包数据...", 0, 100);

            var t = new Thread(RunBuildWorker) { IsBackground = true, Name = "index-builder" };
            t.Start();
            return _job.Snapshot();
        }

        public List<IndexedItemOccurrence> GetItemsSnapshot(
            int itemId,
            out long version,
            out Dictionary<int, IndexedCharMeta> charsByCno,
            out Dictionary<int, string> accountsByUid)
        {
            lock (_lock)
            {
                version = _indexVersion;
                charsByCno = _charsByCno;
                accountsByUid = _accountsByUid;
                if (itemId > 0)
                {
                    List<IndexedItemOccurrence> list;
                    return _byItem.TryGetValue(itemId, out list)
                        ? new List<IndexedItemOccurrence>(list)
                        : new List<IndexedItemOccurrence>();
                }
                var all = new List<IndexedItemOccurrence>(_rowCount > 0 ? _rowCount : 1024);
                foreach (var kv in _byItem)
                {
                    if (kv.Value != null) all.AddRange(kv.Value);
                }
                return all;
            }
        }

        public void SetTestData(
            IEnumerable<IndexedCharMeta> chars,
            IEnumerable<IndexedItemOccurrence> items)
        {
            var newChars = new Dictionary<int, IndexedCharMeta>();
            var newAccts = new Dictionary<int, string>();
            if (chars != null)
            {
                foreach (var c in chars)
                {
                    if (c == null) continue;
                    newChars[c.Cno] = c;
                    if (c.Uid > 0 && !string.IsNullOrEmpty(c.Account))
                        newAccts[c.Uid] = c.Account;
                }
            }
            var newByItem = new Dictionary<int, List<IndexedItemOccurrence>>();
            int total = 0;
            if (items != null)
            {
                foreach (var o in items)
                {
                    if (o == null) continue;
                    List<IndexedItemOccurrence> list;
                    if (!newByItem.TryGetValue(o.ItemId, out list))
                    {
                        list = new List<IndexedItemOccurrence>();
                        newByItem[o.ItemId] = list;
                    }
                    list.Add(o);
                    total++;
                }
            }
            lock (_lock)
            {
                _charsByCno = newChars;
                _accountsByUid = newAccts;
                _byItem = newByItem;
                _charCount = newChars.Count;
                _rowCount = total;
                _exists = true;
                _indexVersion++;
            }
        }

        private void RunBuildWorker()
        {
            try
            {
                BuildIndexCore(
                    delegate(int cur, int tot, string msg)
                    {
                        _job.Update(true, "unpack", msg, cur, tot);
                    },
                    delegate { return _job.IsCancelled; });

                if (_job.IsCancelled)
                {
                    _job.Update(false, "cancelled", "已取消建立索引", 0, 0, "cancelled");
                }
                else
                {
                    int rows;
                    int chars;
                    lock (_lock) { rows = _rowCount; chars = _charCount; }
                    _job.Update(false, "done", string.Format("索引完成：{0} 角色，{1} 条物品记录", chars, rows), chars, chars, "done");
                }
            }
            catch (Exception ex)
            {
                _job.Update(false, "error", ex.Message, 0, 0, "error", ex.Message);
            }
        }

        private sealed class RawBlobTask
        {
            public int Uid;
            public int Cno;
            public string BlobKey;
            public string Md5;
            public byte[] Bytes;
            public List<IndexedItemOccurrence> Parsed;
        }

        private void BuildIndexCore(Action<int, int, string> progress, Func<bool> isCancelled)
        {
            var acctMap = new Dictionary<int, string>();
            var charMap = new Dictionary<int, IndexedCharMeta>();
            var blobTasks = new List<RawBlobTask>();
            var mailRows = new List<IndexedItemOccurrence>();

            Dictionary<string, string> prevMd5s;
            Dictionary<string, List<IndexedItemOccurrence>> prevCached;
            lock (_lock)
            {
                prevMd5s = new Dictionary<string, string>(_blobMd5s);
                prevCached = new Dictionary<string, List<IndexedItemOccurrence>>(_cachedBlobItems);
            }

            if (progress != null) progress(5, 100, "正在拉取账号与角色表...");

            // Use a dedicated MySQL connection so we don't block interactive UI queries
            using (var conn = _db.OpenDedicatedConnection("d_taiwan"))
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT SQL_NO_CACHE UID, accountname FROM d_taiwan.accounts";
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            int uid = Convert.ToInt32(r["UID"]);
                            acctMap[uid] = _db.DecodeDbText(r["accountname"]);
                        }
                    }
                }
                if (isCancelled != null && isCancelled()) return;

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT SQL_NO_CACHE m_id, charac_no, charac_name FROM taiwan_cain.charac_info WHERE delete_flag=0";
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            int uid = Convert.ToInt32(r["m_id"]);
                            int cno = Convert.ToInt32(r["charac_no"]);
                            string acc;
                            acctMap.TryGetValue(uid, out acc);
                            charMap[cno] = new IndexedCharMeta
                            {
                                Cno = cno,
                                Uid = uid,
                                Name = _db.DecodeDbText(r["charac_name"]),
                                Account = acc ?? "",
                            };
                        }
                    }
                }
                if (isCancelled != null && isCancelled()) return;

                if (progress != null) progress(20, 100, "正在拷贝背包、仓库、账号金库和邮件...");

                // inventory table
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT SQL_NO_CACHE charac_no, inventory, equipslot, creature FROM taiwan_cain_2nd.inventory";
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            int cno = Convert.ToInt32(r["charac_no"]);
                            IndexedCharMeta cm;
                            int uid = charMap.TryGetValue(cno, out cm) ? cm.Uid : 0;
                            QueueBlobTask(blobTasks, uid, cno, "inventory", r["inventory"] as byte[]);
                            QueueBlobTask(blobTasks, uid, cno, "equipslot", r["equipslot"] as byte[]);
                            QueueBlobTask(blobTasks, uid, cno, "creature", r["creature"] as byte[]);
                        }
                    }
                }
                if (isCancelled != null && isCancelled()) return;

                // cargo table
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT SQL_NO_CACHE charac_no, cargo FROM taiwan_cain_2nd.charac_inven_expand";
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            int cno = Convert.ToInt32(r["charac_no"]);
                            IndexedCharMeta cm;
                            int uid = charMap.TryGetValue(cno, out cm) ? cm.Uid : 0;
                            QueueBlobTask(blobTasks, uid, cno, "cargo", r["cargo"] as byte[]);
                        }
                    }
                }
                if (isCancelled != null && isCancelled()) return;

                // account_cargo table
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT SQL_NO_CACHE m_id, cargo FROM taiwan_cain.account_cargo";
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            int uid = Convert.ToInt32(r["m_id"]);
                            QueueBlobTask(blobTasks, uid, 0, "account_cargo", r["cargo"] as byte[]);
                        }
                    }
                }
                if (isCancelled != null && isCancelled()) return;

                // postal (unread)
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT SQL_NO_CACHE receive_charac_no, item_id, add_info, postal_id FROM taiwan_cain_2nd.postal WHERE delete_flag=0 AND item_id>0";
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            int cno = Convert.ToInt32(r["receive_charac_no"]);
                            IndexedCharMeta cm;
                            int uid = charMap.TryGetValue(cno, out cm) ? cm.Uid : 0;
                            int itemId = Convert.ToInt32(r["item_id"]);
                            int qty = Math.Max(1, StringHelper.AsInt(r["add_info"], 1));
                            int pid = Convert.ToInt32(r["postal_id"]);
                            mailRows.Add(new IndexedItemOccurrence
                            {
                                Uid = uid,
                                Cno = cno,
                                ItemId = itemId,
                                Qty = qty,
                                Loc = "mail",
                                Slot = pid,
                                Part = "邮件",
                            });
                        }
                    }
                }
            } // MySQL connection closed before parallel unpacking!

            if (isCancelled != null && isCancelled()) return;
            if (progress != null) progress(45, 100, string.Format("正在本地并行拆包 ({0} 个存储区)...", blobTasks.Count));

            int changedBlobs = 0;
            int total = blobTasks.Count;
            int nextIndex = -1;
            int doneCount = 0;
            int workers = Math.Min(Math.Max(2, Environment.ProcessorCount), 8);
            var workerDone = new ManualResetEvent[workers];

            for (int w = 0; w < workers; w++)
            {
                int slotIdx = w;
                workerDone[slotIdx] = new ManualResetEvent(false);
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        while (true)
                        {
                            if (isCancelled != null && isCancelled()) break;
                            int idx = Interlocked.Increment(ref nextIndex);
                            if (idx >= total) break;

                            var task = blobTasks[idx];
                            string cacheKey = task.Cno + ":" + task.Uid + ":" + task.BlobKey;
                            string oldMd5;
                            List<IndexedItemOccurrence> cachedList;
                            if (prevMd5s.TryGetValue(cacheKey, out oldMd5) &&
                                string.Equals(oldMd5, task.Md5, StringComparison.Ordinal) &&
                                prevCached.TryGetValue(cacheKey, out cachedList))
                            {
                                task.Parsed = cachedList;
                            }
                            else
                            {
                                Interlocked.Increment(ref changedBlobs);
                                task.Parsed = UnpackBlobToOccurrences(task);
                            }

                            int d = Interlocked.Increment(ref doneCount);
                            if (d % 250 == 0 && progress != null && total > 0)
                            {
                                int pct = 45 + (int)((d * 45.0) / total);
                                progress(pct, 100, string.Format("本地拆包中 {0}/{1}...", d, total));
                            }
                        }
                    }
                    finally
                    {
                        workerDone[slotIdx].Set();
                    }
                });
            }
            for (int w = 0; w < workers; w++) workerDone[w].WaitOne();
            for (int w = 0; w < workers; w++) workerDone[w].Close();

            if (isCancelled != null && isCancelled()) return;

            if (progress != null) progress(92, 100, "正在汇总内存索引并落盘...");

            var newByItem = new Dictionary<int, List<IndexedItemOccurrence>>();
            var newMd5s = new Dictionary<string, string>(blobTasks.Count);
            var newCached = new Dictionary<string, List<IndexedItemOccurrence>>(blobTasks.Count);
            int totalOcc = 0;

            Action<IndexedItemOccurrence> addOcc = delegate(IndexedItemOccurrence occ)
            {
                List<IndexedItemOccurrence> list;
                if (!newByItem.TryGetValue(occ.ItemId, out list))
                {
                    list = new List<IndexedItemOccurrence>();
                    newByItem[occ.ItemId] = list;
                }
                list.Add(occ);
                totalOcc++;
            };

            foreach (var task in blobTasks)
            {
                string cacheKey = task.Cno + ":" + task.Uid + ":" + task.BlobKey;
                newMd5s[cacheKey] = task.Md5;
                var list = task.Parsed ?? new List<IndexedItemOccurrence>();
                newCached[cacheKey] = list;
                foreach (var occ in list) addOcc(occ);
            }
            foreach (var m in mailRows) addOcc(m);

            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            string sig = CurrentDbSignature();

            lock (_lock)
            {
                _byItem = newByItem;
                _charsByCno = charMap;
                _accountsByUid = acctMap;
                _blobMd5s = newMd5s;
                _cachedBlobItems = newCached;
                _dbSignature = sig;
                if (string.IsNullOrEmpty(_createdAt)) _createdAt = now;
                _scannedAt = now;
                _charCount = charMap.Count;
                _rowCount = totalOcc;
                _exists = true;
                _indexVersion++;
            }

            SaveIndexToDisk();
            LogService.Append(
                string.Format("全服物品索引完成: 角色 {0}, 物品记录 {1}, 变更区 {2}", charMap.Count, totalOcc, changedBlobs),
                "info", "index");
        }

        private static void QueueBlobTask(List<RawBlobTask> tasks, int uid, int cno, string key, byte[] raw)
        {
            if (raw == null || raw.Length < 4) return;
            string md5;
            using (var m = MD5.Create())
            {
                byte[] h = m.ComputeHash(raw);
                md5 = BitConverter.ToString(h).Replace("-", "");
            }
            tasks.Add(new RawBlobTask
            {
                Uid = uid,
                Cno = cno,
                BlobKey = key,
                Md5 = md5,
                Bytes = raw,
            });
        }

        private static List<IndexedItemOccurrence> UnpackBlobToOccurrences(RawBlobTask t)
        {
            var res = new List<IndexedItemOccurrence>();
            string partName = BlobKeyToPart(t.BlobKey);
            try
            {
                var slots = DnfItemSlot.UnpackBlob(t.Bytes);
                foreach (var kv in slots)
                {
                    if (kv.Value.Id <= 0) continue;
                    res.Add(new IndexedItemOccurrence
                    {
                        Uid = t.Uid,
                        Cno = t.Cno,
                        ItemId = (int)kv.Value.Id,
                        Qty = (int)kv.Value.Quantity,
                        Loc = t.BlobKey,
                        Slot = kv.Key,
                        Part = partName,
                    });
                }
            }
            catch { }
            return res;
        }

        private static string BlobKeyToPart(string key)
        {
            switch (key)
            {
                case "inventory": return "背包";
                case "equipslot": return "穿戴栏";
                case "creature": return "宠物栏";
                case "cargo": return "仓库";
                case "account_cargo": return "账号金库";
                case "mail": return "邮件";
                default: return key;
            }
        }

        private void SaveIndexToDisk()
        {
            try
            {
                Directory.CreateDirectory(_config.LogDir);
                lock (_lock)
                {
                    using (var fs = new FileStream(IndexDataPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var bw = new BinaryWriter(fs, Encoding.UTF8))
                    {
                        bw.Write("GMIDX1");
                        bw.Write(_accountsByUid.Count);
                        foreach (var kv in _accountsByUid)
                        {
                            bw.Write(kv.Key);
                            bw.Write(kv.Value ?? "");
                        }
                        bw.Write(_charsByCno.Count);
                        foreach (var kv in _charsByCno)
                        {
                            bw.Write(kv.Value.Cno);
                            bw.Write(kv.Value.Uid);
                            bw.Write(kv.Value.Name ?? "");
                            bw.Write(kv.Value.Account ?? "");
                        }
                        bw.Write(_cachedBlobItems.Count);
                        foreach (var kv in _cachedBlobItems)
                        {
                            bw.Write(kv.Key);
                            string md5;
                            _blobMd5s.TryGetValue(kv.Key, out md5);
                            bw.Write(md5 ?? "");
                            bw.Write(kv.Value.Count);
                            foreach (var o in kv.Value)
                            {
                                bw.Write(o.Uid);
                                bw.Write(o.Cno);
                                bw.Write(o.ItemId);
                                bw.Write(o.Qty);
                                bw.Write(o.Loc ?? "");
                                bw.Write(o.Slot);
                                bw.Write(o.Part ?? "");
                            }
                        }
                        // Also store non-blob (mail) entries
                        var mailOnly = new List<IndexedItemOccurrence>();
                        foreach (var list in _byItem.Values)
                            foreach (var o in list)
                                if (o.Loc == "mail") mailOnly.Add(o);
                        bw.Write(mailOnly.Count);
                        foreach (var o in mailOnly)
                        {
                            bw.Write(o.Uid);
                            bw.Write(o.Cno);
                            bw.Write(o.ItemId);
                            bw.Write(o.Qty);
                            bw.Write(o.Slot);
                        }
                    }

                    var meta = new Dictionary<string, object>
                    {
                        { "db_signature", _dbSignature },
                        { "created_at", _createdAt },
                        { "scanned_at", _scannedAt },
                        { "char_count", _charCount },
                        { "row_count", _rowCount },
                    };
                    File.WriteAllText(IndexMetaPath, JsonConvert.SerializeObject(meta, Formatting.Indented), new UTF8Encoding(false));
                }
            }
            catch { }
        }

        private void LoadIndexFromDisk()
        {
            if (!File.Exists(IndexDataPath) || !File.Exists(IndexMetaPath)) return;
            try
            {
                var meta = JsonConvert.DeserializeObject<Dictionary<string, object>>(File.ReadAllText(IndexMetaPath, Encoding.UTF8));
                if (meta == null) return;

                var accts = new Dictionary<int, string>();
                var chars = new Dictionary<int, IndexedCharMeta>();
                var md5s = new Dictionary<string, string>();
                var cached = new Dictionary<string, List<IndexedItemOccurrence>>();
                var byItem = new Dictionary<int, List<IndexedItemOccurrence>>();

                Action<IndexedItemOccurrence> addOcc = delegate(IndexedItemOccurrence occ)
                {
                    List<IndexedItemOccurrence> list;
                    if (!byItem.TryGetValue(occ.ItemId, out list))
                    {
                        list = new List<IndexedItemOccurrence>();
                        byItem[occ.ItemId] = list;
                    }
                    list.Add(occ);
                };

                using (var fs = new FileStream(IndexDataPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var br = new BinaryReader(fs, Encoding.UTF8))
                {
                    if (br.ReadString() != "GMIDX1") return;
                    int ac = br.ReadInt32();
                    for (int i = 0; i < ac; i++) accts[br.ReadInt32()] = br.ReadString();

                    int cc = br.ReadInt32();
                    for (int i = 0; i < cc; i++)
                    {
                        var m = new IndexedCharMeta
                        {
                            Cno = br.ReadInt32(),
                            Uid = br.ReadInt32(),
                            Name = br.ReadString(),
                            Account = br.ReadString(),
                        };
                        chars[m.Cno] = m;
                    }

                    int bc = br.ReadInt32();
                    for (int i = 0; i < bc; i++)
                    {
                        string key = br.ReadString();
                        string md5 = br.ReadString();
                        int ic = br.ReadInt32();
                        var list = new List<IndexedItemOccurrence>(ic);
                        for (int j = 0; j < ic; j++)
                        {
                            var o = new IndexedItemOccurrence
                            {
                                Uid = br.ReadInt32(),
                                Cno = br.ReadInt32(),
                                ItemId = br.ReadInt32(),
                                Qty = br.ReadInt32(),
                                Loc = br.ReadString(),
                                Slot = br.ReadInt32(),
                                Part = br.ReadString(),
                            };
                            list.Add(o);
                            addOcc(o);
                        }
                        md5s[key] = md5;
                        cached[key] = list;
                    }

                    int mc = br.ReadInt32();
                    for (int i = 0; i < mc; i++)
                    {
                        var o = new IndexedItemOccurrence
                        {
                            Uid = br.ReadInt32(),
                            Cno = br.ReadInt32(),
                            ItemId = br.ReadInt32(),
                            Qty = br.ReadInt32(),
                            Loc = "mail",
                            Slot = br.ReadInt32(),
                            Part = "邮件",
                        };
                        addOcc(o);
                    }
                }

                lock (_lock)
                {
                    _accountsByUid = accts;
                    _charsByCno = chars;
                    _blobMd5s = md5s;
                    _cachedBlobItems = cached;
                    _byItem = byItem;
                    _dbSignature = StringHelper.AsText(meta.ContainsKey("db_signature") ? meta["db_signature"] : "");
                    _createdAt = StringHelper.AsText(meta.ContainsKey("created_at") ? meta["created_at"] : "");
                    _scannedAt = StringHelper.AsText(meta.ContainsKey("scanned_at") ? meta["scanned_at"] : "");
                    _charCount = StringHelper.AsInt(meta.ContainsKey("char_count") ? meta["char_count"] : 0);
                    _rowCount = StringHelper.AsInt(meta.ContainsKey("row_count") ? meta["row_count"] : 0);
                    _exists = true;
                    _indexVersion++;
                }
            }
            catch { }
        }
    }
}
