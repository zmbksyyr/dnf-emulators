using System;
using System.Collections.Generic;
using GmTool.Core.Models;
using GmTool.Core.Utils;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    public sealed class InventoryService
    {
        private readonly DbService _db;
        private readonly PvfService _pvf;

        private static readonly string[] InvTabNames = { "物品栏", "穿戴栏", "宠物栏", "仓库", "账号金库" };

        private static readonly List<Dictionary<string, object>> SlotTypes = new List<Dictionary<string, object>>
        {
            new Dictionary<string, object> { { "id", 1 }, { "name", "0x01-装备" } },
            new Dictionary<string, object> { { "id", 2 }, { "name", "0x02-消耗品" } },
            new Dictionary<string, object> { { "id", 3 }, { "name", "0x03-材料" } },
            new Dictionary<string, object> { { "id", 4 }, { "name", "0x04-任务" } },
            new Dictionary<string, object> { { "id", 5 }, { "name", "0x05-宠物" } },
            new Dictionary<string, object> { { "id", 6 }, { "name", "0x06-宠物装备" } },
            new Dictionary<string, object> { { "id", 7 }, { "name", "0x07-宠物消耗" } },
            new Dictionary<string, object> { { "id", 8 }, { "name", "0x08-时装" } },
            new Dictionary<string, object> { { "id", 9 }, { "name", "0x09-徽章" } },
            new Dictionary<string, object> { { "id", 10 }, { "name", "0x0a-副职业" } },
        };

        public InventoryService(DbService db, PvfService pvf)
        {
            _db = db;
            _pvf = pvf;
        }

        /// <summary>
        /// 打开背包要查的 8 条，一次发给服务器（<see cref="DbService.TryQueryBatch"/>）。
        /// 顺序和 UnpackInventory / AnnotateServerRules 里的逐条查询一一对应（pre[0]…pre[7]），改一边要同步改另一边。
        /// </summary>
        private static readonly string[] BagBatchSql =
        {
            "SELECT m_id, charac_name FROM taiwan_cain.charac_info WHERE charac_no=@cno LIMIT 1",
            "SELECT inventory, equipslot, creature, money FROM taiwan_cain_2nd.inventory WHERE charac_no=@cno LIMIT 1",
            "SELECT cargo FROM taiwan_cain_2nd.charac_inven_expand WHERE charac_no=@cno LIMIT 1",
            "SELECT cargo FROM taiwan_cain.account_cargo WHERE m_id=(SELECT m_id FROM taiwan_cain.charac_info WHERE charac_no=@cno LIMIT 1) LIMIT 1",
            "SELECT ui_id, slot, it_id, emblem_endurance FROM taiwan_cain_2nd.user_items WHERE charac_no=@cno ORDER BY slot ASC",
            "SELECT ui_id, slot, it_id, endurance FROM taiwan_cain_2nd.creature_items WHERE charac_no=@cno ORDER BY slot ASC",
            "SELECT inventory_capacity FROM taiwan_cain_2nd.inventory WHERE charac_no=@cno LIMIT 1",
            "SELECT jewel, expand_equipslot FROM taiwan_cain_2nd.charac_inven_expand WHERE charac_no=@cno LIMIT 1",
        };

        public Dictionary<string, object> UnpackInventory(int cno, bool includeEmpty = false)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            long pt = PerfTrace.Start();

            // 下面 8 条查询先合成一次发给服务器（1 次网络往返，以前 8 次）；pre 为 null 时照原来逐条查
            var pre = _db.TryQueryBatch("背包", "taiwan_cain_2nd", BagBatchSql, DbService.Param("cno", cno));

            var charRows = pre != null ? pre[0] : _db.Query("taiwan_cain",
                "SELECT m_id, charac_name FROM charac_info WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", cno));
            if (charRows.Count == 0)
                throw new InvalidOperationException("未找到角色 " + cno);
            int uid = StringHelper.AsInt(charRows[0]["m_id"]);

            long money = 0;
            byte[] invBlob = null, equipBlob = null, creatureBlob = null, cargoBlob = null, acctCargoBlob = null;

            var invRows = pre != null ? pre[1] : _db.Query("taiwan_cain_2nd",
                "SELECT inventory, equipslot, creature, money FROM inventory WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", cno));
            if (invRows.Count > 0)
            {
                invBlob = invRows[0]["inventory"] as byte[];
                equipBlob = invRows[0]["equipslot"] as byte[];
                creatureBlob = invRows[0]["creature"] as byte[];
                money = StringHelper.AsLong(invRows[0]["money"]);
            }

            var cargoRows = pre != null ? pre[2] : _db.Query("taiwan_cain_2nd",
                "SELECT cargo FROM charac_inven_expand WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", cno));
            if (cargoRows.Count > 0)
                cargoBlob = cargoRows[0]["cargo"] as byte[];

            if (uid > 0)
            {
                var acctRows = pre != null ? pre[3] : _db.Query("taiwan_cain",
                    "SELECT cargo FROM account_cargo WHERE m_id=@uid LIMIT 1",
                    DbService.Param("uid", uid));
                if (acctRows.Count > 0)
                    acctCargoBlob = acctRows[0]["cargo"] as byte[];
            }

            PerfTrace.Lap(ref pt, "背包", "读 5 个 blob");
            var magicDict = _pvf.GetMagicSealSnapshot();
            PerfTrace.Lap(ref pt, "背包", "魔法封印表快照 " + magicDict.Count);
            var items = new List<Dictionary<string, object>>();

            AppendBlobItems(items, "inventory", "物品栏", invBlob, includeEmpty, magicDict);
            AppendBlobItems(items, "equipslot", "穿戴栏", equipBlob, includeEmpty, magicDict);
            AppendBlobItems(items, "creature", "宠物栏", creatureBlob, includeEmpty, magicDict);
            AppendBlobItems(items, "cargo", "仓库", cargoBlob, includeEmpty, magicDict);
            AppendBlobItems(items, "account_cargo", "账号金库", acctCargoBlob, includeEmpty, magicDict);
            PerfTrace.Lap(ref pt, "背包", "解包 5 个 blob → " + items.Count + " 行");

            // Avatar (user_items) - readonly display + delete support
            try
            {
                // 不再多取没用到的 hidden_option / reg_date：reg_date 遇到零日期（0000-00-00）读不出来，整栏时装就没了
                var avatarRows = pre != null ? pre[4] : _db.Query("taiwan_cain_2nd",
                    "SELECT ui_id, slot, it_id, emblem_endurance FROM user_items WHERE charac_no=@cno ORDER BY slot ASC",
                    DbService.Param("cno", cno));
                foreach (var r in avatarRows)
                {
                    int uiId = StringHelper.AsInt(r["ui_id"]);
                    int slot = StringHelper.AsInt(r["slot"]);
                    int itId = StringHelper.AsInt(r["it_id"]);
                    PvfItemEntry meta;
                    _pvf.TryGetItem(itId, out meta);
                    items.Add(new Dictionary<string, object>
                    {
                        { "key", "avatar:" + uiId },
                        { "kind", "avatar" },
                        { "blob_key", "avatar" },
                        { "tab", "时装栏" },
                        { "slot", slot },
                        { "ui_id", uiId },
                        { "empty", itId <= 0 },
                        { "readonly", true },
                        { "item_id", itId },
                        { "item_name", meta != null ? meta.Name : itId.ToString() },
                        { "rarity", meta != null ? meta.Rarity : 0 },
                        { "type", 10 },
                        { "type_zh", "时装" },
                        { "num", 1 },
                        { "num_grade", 1 },
                        { "enhance", 0 },
                        { "forge", 0 },
                        { "seal", false },
                        { "durability", StringHelper.AsInt(r["emblem_endurance"]) },
                        { "increase_type", 0 },
                        { "increase_type_zh", "" },
                        { "increase_value", 0 },
                        { "orb", 0 },
                        { "orb_name", "" },
                        { "otherworld", "0000" },
                        { "cover_magic", 0 },
                        { "forth", false },
                        { "seals", EmptySeals() },
                        { "bytes_hex", "" },
                        { "groups", itId > 0 ? new[] { "all", "avatar" } : new[] { "avatar" } },
                    });
                }
            }
            catch { }

            // Creature entities (creature_items)
            try
            {
                var petRows = pre != null ? pre[5] : _db.Query("taiwan_cain_2nd",
                    // 只取用到的列：以前多选了 st_exp（这个版本的库里叫 exp，没有 st_exp），每次都报错，
                    // 报错又让连接被丢掉重连（MySql.Data 重连一次约 0.2 秒），背包每次打开白等约 0.4 秒，宠物实体也从没显示出来
                    "SELECT ui_id, slot, it_id, endurance FROM creature_items WHERE charac_no=@cno ORDER BY slot ASC",
                    DbService.Param("cno", cno));
                foreach (var r in petRows)
                {
                    int uiId = StringHelper.AsInt(r["ui_id"]);
                    int slot = StringHelper.AsInt(r["slot"]);
                    int itId = StringHelper.AsInt(r["it_id"]);
                    PvfItemEntry meta;
                    _pvf.TryGetItem(itId, out meta);
                    items.Add(new Dictionary<string, object>
                    {
                        { "key", "creature_entity:" + uiId },
                        { "kind", "creature" },
                        { "blob_key", "creature_entity" },
                        { "tab", "宠物实体" },
                        { "slot", slot },
                        { "ui_id", uiId },
                        { "empty", itId <= 0 },
                        { "readonly", true },
                        { "item_id", itId },
                        { "item_name", meta != null ? meta.Name : itId.ToString() },
                        { "rarity", meta != null ? meta.Rarity : 0 },
                        { "type", 7 },
                        { "type_zh", "宠物" },
                        { "num", 1 },
                        { "num_grade", 1 },
                        { "enhance", 0 },
                        { "forge", 0 },
                        { "seal", false },
                        { "durability", StringHelper.AsInt(r["endurance"]) },
                        { "increase_type", 0 },
                        { "increase_type_zh", "" },
                        { "increase_value", 0 },
                        { "orb", 0 },
                        { "orb_name", "" },
                        { "otherworld", "0000" },
                        { "cover_magic", 0 },
                        { "forth", false },
                        { "seals", EmptySeals() },
                        { "bytes_hex", "" },
                        { "groups", itId > 0 ? new[] { "all", "pet" } : new[] { "pet" } },
                    });
                }
            }
            catch { }

            PerfTrace.Lap(ref pt, "背包", "时装 + 宠物实体");
            var extraIssues = AnnotateServerRules(cno, items, invBlob, equipBlob, creatureBlob, cargoBlob, acctCargoBlob, pre);
            PerfTrace.Lap(ref pt, "背包", "服务端规则校验");

            return new Dictionary<string, object>
            {
                { "cno", cno },
                { "uid", uid },
                { "money", money },
                { "items", items },
                { "issues", extraIssues },
                { "rules_ready", _pvf.IsLoaded },
                { "types", SlotTypes },
                { "tabs", InvTabNames },
            };
        }

        public Dictionary<string, object> CommitItems(int cno, JArray edits)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            if (edits == null || edits.Count == 0)
                return new Dictionary<string, object> { { "ok", true }, { "changed", 0 } };

            var charRows = _db.Query("taiwan_cain",
                "SELECT m_id FROM charac_info WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", cno));
            if (charRows.Count == 0) throw new InvalidOperationException("角色不存在");
            int uid = StringHelper.AsInt(charRows[0]["m_id"]);

            var blobGroups = new Dictionary<string, Dictionary<int, DnfItemSlot>>();
            var originBlobs = new Dictionary<string, byte[]>();
            int changed = 0;

            foreach (JToken tok in edits)
            {
                var e = tok as JObject;
                if (e == null) continue;
                string kind = StringHelper.AsText(e["kind"], "blob");
                string blobKey = StringHelper.AsText(e["blob_key"], "inventory");
                bool isDel = StringHelper.AsBool(e["delete"]);
                int uiId = StringHelper.AsInt(e["ui_id"]);

                if (kind == "avatar" && uiId > 0)
                {
                    if (isDel)
                    {
                        _db.Execute("taiwan_cain_2nd", "DELETE FROM user_items WHERE ui_id=@id AND charac_no=@cno",
                            DbService.Param("id", uiId), DbService.Param("cno", cno));
                        changed++;
                    }
                    continue;
                }
                if (kind == "creature" && uiId > 0)
                {
                    if (isDel)
                    {
                        _db.Execute("taiwan_cain_2nd", "DELETE FROM creature_items WHERE ui_id=@id AND charac_no=@cno",
                            DbService.Param("id", uiId), DbService.Param("cno", cno));
                        changed++;
                    }
                    continue;
                }

                int slot = StringHelper.AsInt(e["slot"], -1);
                if (slot < 0) continue;

                byte[] origin;
                if (!originBlobs.TryGetValue(blobKey, out origin))
                {
                    origin = ReadBlobByKey(cno, uid, blobKey);
                    originBlobs[blobKey] = origin;
                }
                var parsed = origin != null ? DnfItemSlot.UnpackBlobMap(origin) : new Dictionary<int, DnfItemSlot>();

                Dictionary<int, DnfItemSlot> pending;
                if (!blobGroups.TryGetValue(blobKey, out pending))
                {
                    pending = new Dictionary<int, DnfItemSlot>();
                    blobGroups[blobKey] = pending;
                }

                int itemId = isDel ? 0 : StringHelper.AsInt(e["item_id"], 0);
                if (isDel || itemId <= 0)
                {
                    pending[slot] = new DnfItemSlot(new byte[DnfItemSlot.SlotByteLength]);
                    changed++;
                    continue;
                }

                string rawHex = StringHelper.AsText(e["bytes_hex"], "");
                if (!string.IsNullOrEmpty(rawHex) && rawHex.Replace(" ", "").Length == DnfItemSlot.SlotByteLength * 2)
                {
                    byte[] rawSlotBytes = StringHelper.FromHex(rawHex);
                    pending[slot] = new DnfItemSlot(rawSlotBytes);
                    changed++;
                    continue;
                }

                DnfItemSlot s;
                if (!parsed.TryGetValue(slot, out s))
                    s = new DnfItemSlot(new byte[DnfItemSlot.SlotByteLength]);

                s.Id = (uint)Math.Max(0, itemId);
                int explicitType = StringHelper.AsInt(e["type"], 0);
                if (explicitType > 0)
                {
                    s.Type = (byte)explicitType;
                }
                else if (s.Type <= 0)
                {
                    PvfItemEntry meta;
                    if (_pvf.TryGetItem(itemId, out meta) && meta.ItemType > 0)
                        s.Type = (byte)meta.ItemType;
                    else
                        s.Type = 1;
                }

                int qty = Math.Max(0, StringHelper.AsInt(e["num_grade"], StringHelper.AsInt(e["num"], 1)));
                s.NumGrade = (uint)qty;
                s.EnhancementLevel = (byte)Math.Max(0, StringHelper.AsInt(e["enhance"], 0));
                s.ForgeLevel = (byte)Math.Max(0, StringHelper.AsInt(e["forge"], 0));
                s.IsSeal = StringHelper.AsBool(e["seal"]) ? (byte)1 : (byte)0;
                s.Durability = (ushort)Math.Max(0, StringHelper.AsInt(e["durability"], s.Type == 1 ? 30 : 0));
                s.IncreaseType = (byte)Math.Max(0, StringHelper.AsInt(e["increase_type"], 0));
                s.IncreaseValue = (ushort)Math.Max(0, StringHelper.AsInt(e["increase_value"], 0));

                if (e["orb"] != null) s.Orb = (uint)Math.Max(0, StringHelper.AsLong(e["orb"], 0));
                if (e["otherworld"] != null)
                {
                    string owHex = StringHelper.AsText(e["otherworld"], "").Trim();
                    if (owHex.Length == 4) s.Otherworld = StringHelper.FromHex(owHex);
                }

                if (e["seals"] is JArray sealsArr)
                {
                    var sealEntries = new List<MagicSealEntry>(4);
                    foreach (var stTok in sealsArr)
                    {
                        var st = stTok as JObject;
                        if (st == null) continue;
                        sealEntries.Add(new MagicSealEntry
                        {
                            SealId = (byte)Math.Max(0, Math.Min(255, StringHelper.AsInt(st["id"], 0))),
                            SealLevel = (ushort)Math.Max(0, StringHelper.AsInt(st["value"], 0)),
                        });
                    }
                    int coverMagic = StringHelper.AsInt(e["cover_magic"], s.CoverMagic);
                    if (e["forth_seal"] != null)
                    {
                        bool forth = StringHelper.AsBool(e["forth_seal"]);
                        if (forth && (coverMagic % 4 != 3)) coverMagic = 3;
                        else if (!forth && (coverMagic % 4 == 3)) coverMagic = 0;
                    }
                    s.WriteMagicSeals((byte)Math.Max(0, coverMagic), sealEntries.ToArray());
                }

                pending[slot] = s;
                changed++;
            }

            foreach (var kv in blobGroups)
            {
                byte[] origin = originBlobs[kv.Key];
                if (origin == null || origin.Length < 4)
                    throw new InvalidOperationException("目标存储区块为空，无法写入: " + kv.Key);
                byte[] updated = DnfItemSlot.BuildBlob(origin, kv.Value);
                WriteBlobByKey(cno, uid, kv.Key, updated);
            }

            LogService.Append(string.Format("角色 {0} 已保存 {1} 处背包修改", cno, changed), "info", "inventory");
            return new Dictionary<string, object> { { "ok", true }, { "changed", changed } };
        }

        public Dictionary<string, object> AddInventoryItem(int cno, JObject payload)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            if (payload == null) throw new ArgumentException("参数不能为空");

            string tab = StringHelper.AsText(payload["tab"], "consume").ToLowerInvariant();
            string blobKey = ResolveTabToBlobKey(tab);
            int itemId = StringHelper.AsInt(payload["item_id"], 0);
            if (itemId <= 0) throw new ArgumentException("物品代码必须大于 0");

            var charRows = _db.Query("taiwan_cain", "SELECT m_id FROM charac_info WHERE charac_no=@cno LIMIT 1", DbService.Param("cno", cno));
            if (charRows.Count == 0) throw new InvalidOperationException("角色不存在");
            int uid = StringHelper.AsInt(charRows[0]["m_id"]);

            byte[] origin = ReadBlobByKey(cno, uid, blobKey);
            if (origin == null || origin.Length < 4)
                throw new InvalidOperationException("角色尚未初始化区块: " + blobKey);

            var unpacked = DnfItemSlot.UnpackBlob(origin);
            int targetSlot = -1;
            foreach (var kv in unpacked)
            {
                if (kv.Value.Id == 0)
                {
                    targetSlot = kv.Key;
                    break;
                }
            }
            if (targetSlot < 0)
                throw new InvalidOperationException("当前栏位没有空槽，请先清理一格或改用邮寄");

            int explicitType = StringHelper.AsInt(payload["type"], 0);
            int type = explicitType > 0 ? explicitType : 1;
            if (explicitType <= 0)
            {
                PvfItemEntry meta;
                if (_pvf.TryGetItem(itemId, out meta) && meta.ItemType > 0)
                    type = meta.ItemType;
            }

            var slot = new DnfItemSlot(new byte[DnfItemSlot.SlotByteLength])
            {
                Id = (uint)Math.Max(0, itemId),
                Type = (byte)type,
                NumGrade = (uint)Math.Max(1, StringHelper.AsInt(payload["num"], 1)),
                EnhancementLevel = (byte)Math.Max(0, StringHelper.AsInt(payload["enhance"], 0)),
                ForgeLevel = (byte)Math.Max(0, StringHelper.AsInt(payload["forge"], 0)),
                IsSeal = StringHelper.AsBool(payload["seal"]) ? (byte)1 : (byte)0,
                Durability = (ushort)Math.Max(0, StringHelper.AsInt(payload["durability"], type == 1 ? 30 : 0)),
                IncreaseType = (byte)Math.Max(0, StringHelper.AsInt(payload["increase_type"], 0)),
                IncreaseValue = (ushort)Math.Max(0, StringHelper.AsInt(payload["increase_value"], 0)),
            };

            byte[] updated = DnfItemSlot.BuildBlob(origin, new Dictionary<int, DnfItemSlot> { { targetSlot, slot } });
            WriteBlobByKey(cno, uid, blobKey, updated);

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "blob_key", blobKey },
                { "slot", targetSlot },
            };
        }

        public Dictionary<string, object> SetInventoryMoney(int cno, long money)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            _db.Execute("taiwan_cain_2nd",
                "UPDATE inventory SET money=@m WHERE charac_no=@cno",
                DbService.Param("m", Math.Max(0, money)),
                DbService.Param("cno", cno));
            return new Dictionary<string, object> { { "ok", true }, { "money", Math.Max(0, money) } };
        }

        public Dictionary<string, object> ClearInventoryTab(int cno, string tab)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");

            string t = (tab ?? "").Trim().ToLowerInvariant();
            if (t == "avatar" || t == "时装栏")
            {
                _db.Execute("taiwan_cain_2nd", "DELETE FROM user_items WHERE charac_no=@cno", DbService.Param("cno", cno));
                return new Dictionary<string, object> { { "ok", true }, { "message", "已清空时装栏" } };
            }
            if (t == "creature_entity" || t == "宠物实体")
            {
                _db.Execute("taiwan_cain_2nd", "DELETE FROM creature_items WHERE charac_no=@cno", DbService.Param("cno", cno));
                return new Dictionary<string, object> { { "ok", true }, { "message", "已清空宠物实体" } };
            }

            string blobKey = ResolveTabToBlobKey(t);
            var charRows = _db.Query("taiwan_cain", "SELECT m_id FROM charac_info WHERE charac_no=@cno LIMIT 1", DbService.Param("cno", cno));
            int uid = charRows.Count > 0 ? StringHelper.AsInt(charRows[0]["m_id"]) : 0;

            byte[] origin = ReadBlobByKey(cno, uid, blobKey);
            if (origin == null || origin.Length < 4)
                return new Dictionary<string, object> { { "ok", true }, { "message", "栏位本为空" } };

            var unpacked = DnfItemSlot.UnpackBlob(origin);
            var cleared = new Dictionary<int, DnfItemSlot>();
            foreach (var kv in unpacked)
                cleared[kv.Key] = new DnfItemSlot(new byte[DnfItemSlot.SlotByteLength]);
            byte[] updated = DnfItemSlot.BuildBlob(origin, cleared);
            WriteBlobByKey(cno, uid, blobKey, updated);

            LogService.Append(string.Format("角色 {0} 已清空 {1}", cno, blobKey), "info", "inventory");
            return new Dictionary<string, object> { { "ok", true }, { "message", "已清空 " + blobKey } };
        }

        /// <summary>
        /// 用服务端登录校验规则（<see cref="ServerItemRules"/>）给背包行打标：
        /// err_level = error（服务端会断线/拒绝加载，行显示红色）/ warn（异常但不踢，黄色）。
        /// 没有对应行的问题（整栏问题、jewel/扩展穿戴、空格残留）放进返回列表，界面顶部提示。
        /// </summary>
        private List<Dictionary<string, object>> AnnotateServerRules(
            int cno, List<Dictionary<string, object>> items,
            byte[] invBlob, byte[] equipBlob, byte[] creatureBlob, byte[] cargoBlob, byte[] acctCargoBlob,
            List<List<Dictionary<string, object>>> pre = null)
        {
            var extra = new List<Dictionary<string, object>>();
            var set = new CharBlobSet
            {
                Inventory = invBlob,
                Equipslot = equipBlob,
                Creature = creatureBlob,
                Cargo = cargoBlob,
            };
            try
            {
                var rows = pre != null ? pre[6] : _db.Query("taiwan_cain_2nd",
                    "SELECT inventory_capacity FROM inventory WHERE charac_no=@cno LIMIT 1", DbService.Param("cno", cno));
                if (rows.Count > 0)
                {
                    set.HasInventoryRow = true;
                    set.InventoryCapacity = StringHelper.AsInt(rows[0]["inventory_capacity"]);
                }
            }
            catch { set.HasInventoryRow = invBlob != null; }
            try
            {
                var rows = pre != null ? pre[7] : _db.Query("taiwan_cain_2nd",
                    "SELECT jewel, expand_equipslot FROM charac_inven_expand WHERE charac_no=@cno LIMIT 1", DbService.Param("cno", cno));
                if (rows.Count > 0)
                {
                    set.HasExpandRow = true;
                    set.Jewel = rows[0]["jewel"] as byte[];
                    set.ExpandEquip = rows[0]["expand_equipslot"] as byte[];
                }
            }
            catch { set.HasExpandRow = cargoBlob != null; }

            var issues = ServerItemRules.InspectCharacter(set, _pvf);
            issues.AddRange(ServerItemRules.InspectAccountCargo(acctCargoBlob, _pvf));

            var byKey = new Dictionary<string, Dictionary<string, object>>();
            foreach (var row in items)
            {
                object k;
                if (row.TryGetValue("key", out k) && k != null) byKey[k.ToString()] = row;
            }

            foreach (var issue in issues)
            {
                Dictionary<string, object> row;
                if (issue.Slot >= 0 && byKey.TryGetValue(issue.BlobKey + ":" + issue.Slot, out row))
                {
                    bool isCrash = issue.Level == "crash";
                    object cur;
                    bool already = row.TryGetValue("err_level", out cur) && (cur as string) == "error";
                    if (!already) row["err_level"] = isCrash ? "error" : "warn";
                    string text = issue.Reason;
                    if (!string.IsNullOrEmpty(issue.ActionZh)) text += "；建议：" + issue.ActionZh;
                    row["err_text"] = row.ContainsKey("err_text") ? row["err_text"] + "\n" + text : text;
                    if (issue.Code > 0 && !row.ContainsKey("err_code")) row["err_code"] = "0x" + issue.Code.ToString("x");
                    continue;
                }
                var d = issue.ToFinding(0, cno, "");
                d["err_level"] = issue.Level == "crash" ? "error" : "warn";
                extra.Add(d);
            }
            return extra;
        }

        private void AppendBlobItems(
            List<Dictionary<string, object>> output,
            string blobKey,
            string tabName,
            byte[] blob,
            bool includeEmpty,
            Dictionary<int, string> magicDict)
        {
            if (blob == null || blob.Length < 4) return;
            Dictionary<int, DnfItemSlot> parsed;
            try { parsed = DnfItemSlot.UnpackBlobMap(blob); }
            catch { return; }

            var keys = new List<int>(parsed.Keys);
            keys.Sort();
            foreach (int slot in keys)
            {
                DnfItemSlot item = parsed[slot];
                bool isEmpty = item.Id <= 0;
                if (isEmpty && !includeEmpty) continue;

                PvfItemEntry meta = null;
                if (!isEmpty) _pvf.TryGetItem((int)item.Id, out meta);

                var sealsRaw = item.ReadMagicSeals(magicDict);
                var seals = new List<Dictionary<string, object>>(4);
                foreach (var sr in sealsRaw)
                {
                    seals.Add(new Dictionary<string, object>
                    {
                        { "id", sr != null ? (int)sr.SealId : 0 },
                        { "name", sr != null ? (sr.SealName ?? "") : "" },
                        { "value", sr != null ? (int)sr.SealLevel : 0 },
                    });
                }

                string orbName = "";
                if (item.Orb > 0) orbName = _pvf.GetItemName((int)item.Orb);

                output.Add(new Dictionary<string, object>
                {
                    { "key", blobKey + ":" + slot },
                    { "kind", "blob" },
                    { "blob_key", blobKey },
                    { "tab", tabName },
                    { "slot", slot },
                    { "ui_id", 0 },
                    { "empty", isEmpty },
                    { "readonly", false },
                    { "item_id", item.Id },
                    { "item_name", isEmpty ? "" : (meta != null ? meta.Name : item.Id.ToString()) },
                    { "rarity", meta != null ? meta.Rarity : 0 },
                    { "type", item.Type },
                    { "type_zh", item.TypeZh },
                    { "num", item.Quantity },
                    { "num_grade", item.NumGrade },
                    { "enhance", item.EnhancementLevel },
                    { "forge", item.ForgeLevel },
                    { "seal", item.IsSeal != 0 },
                    { "durability", item.Durability },
                    { "increase_type", item.IncreaseType },
                    { "increase_type_zh", item.IncreaseTypeZh },
                    { "increase_value", item.IncreaseValue },
                    { "orb", item.Orb },
                    { "orb_name", orbName },
                    { "otherworld", StringHelper.ToHex(item.Otherworld) },
                    { "cover_magic", item.CoverMagic },
                    { "forth", (item.CoverMagic % 4) == 3 },
                    { "seals", seals },
                    { "bytes_hex", StringHelper.ToHex(item.BuildBytes()) },
                    { "groups", BuildSlotGroups(blobKey, slot, isEmpty) },
                });
            }
        }

        private static List<string> BuildSlotGroups(string blobKey, int slot, bool isEmpty)
        {
            var groups = new List<string>(2);
            if (!isEmpty) groups.Add("all");
            switch (blobKey)
            {
                case "inventory":
                    if (slot >= 0 && slot <= 8) groups.Add("quick");
                    else if (slot >= 9 && slot <= 56) groups.Add("equip");
                    else if (slot >= 57 && slot <= 104) groups.Add("consume");
                    else if (slot >= 105 && slot <= 152) groups.Add("material");
                    // 与服务端 CSlotBoundChecker::get_item_type（ServerItemRules.GetSlotItemType）一致：
                    // 153~200 = 任务材料(4)，201~248 = 副职业(10)；前端 gmItem.slotRanges 也是这份
                    else if (slot >= 153 && slot <= 200) groups.Add("quest");
                    else if (slot >= 201 && slot <= 248) groups.Add("expert");
                    break;
                case "equipslot":
                    groups.Add("wear");
                    break;
                case "creature":
                    groups.Add("pet-eq");
                    break;
                case "cargo":
                    groups.Add("cargo");
                    break;
                case "account_cargo":
                    groups.Add("safe");
                    break;
            }
            return groups;
        }

        private byte[] ReadBlobByKey(int cno, int uid, string key)
        {
            switch (key)
            {
                case "inventory":
                    return ReadBlobColumn("taiwan_cain_2nd", "SELECT inventory FROM inventory WHERE charac_no=@id LIMIT 1", "inventory", cno);
                case "equipslot":
                    return ReadBlobColumn("taiwan_cain_2nd", "SELECT equipslot FROM inventory WHERE charac_no=@id LIMIT 1", "equipslot", cno);
                case "creature":
                    return ReadBlobColumn("taiwan_cain_2nd", "SELECT creature FROM inventory WHERE charac_no=@id LIMIT 1", "creature", cno);
                case "cargo":
                    return ReadBlobColumn("taiwan_cain_2nd", "SELECT cargo FROM charac_inven_expand WHERE charac_no=@id LIMIT 1", "cargo", cno);
                case "account_cargo":
                    return uid > 0 ? ReadBlobColumn("taiwan_cain", "SELECT cargo FROM account_cargo WHERE m_id=@id LIMIT 1", "cargo", uid) : null;
                default:
                    throw new ArgumentException("未知存储区块: " + key);
            }
        }

        private void WriteBlobByKey(int cno, int uid, string key, byte[] blob)
        {
            switch (key)
            {
                case "inventory":
                    _db.Execute("taiwan_cain_2nd", "UPDATE inventory SET inventory=@b WHERE charac_no=@id", DbService.Param("b", blob), DbService.Param("id", cno));
                    break;
                case "equipslot":
                    _db.Execute("taiwan_cain_2nd", "UPDATE inventory SET equipslot=@b WHERE charac_no=@id", DbService.Param("b", blob), DbService.Param("id", cno));
                    break;
                case "creature":
                    _db.Execute("taiwan_cain_2nd", "UPDATE inventory SET creature=@b WHERE charac_no=@id", DbService.Param("b", blob), DbService.Param("id", cno));
                    break;
                case "cargo":
                    _db.Execute("taiwan_cain_2nd", "UPDATE charac_inven_expand SET cargo=@b WHERE charac_no=@id", DbService.Param("b", blob), DbService.Param("id", cno));
                    break;
                case "account_cargo":
                    if (uid <= 0) throw new InvalidOperationException("UID 无效");
                    _db.Execute("taiwan_cain", "UPDATE account_cargo SET cargo=@b WHERE m_id=@id", DbService.Param("b", blob), DbService.Param("id", uid));
                    break;
                default:
                    throw new ArgumentException("未知存储区块: " + key);
            }
        }

        private byte[] ReadBlobColumn(string db, string sql, string col, int id)
        {
            var rows = _db.Query(db, sql, DbService.Param("id", id));
            if (rows.Count == 0) return null;
            return rows[0][col] as byte[];
        }

        private static string ResolveTabToBlobKey(string tab)
        {
            switch ((tab ?? "").Trim().ToLowerInvariant())
            {
                case "equip":
                case "equipslot":
                case "穿戴栏":
                    return "equipslot";
                case "creature":
                case "pet":
                case "宠物栏":
                    return "creature";
                case "cargo":
                case "仓库":
                    return "cargo";
                case "account_cargo":
                case "账号金库":
                    return "account_cargo";
                default:
                    return "inventory";
            }
        }

        private static List<Dictionary<string, object>> EmptySeals()
        {
            var list = new List<Dictionary<string, object>>(4);
            for (int i = 0; i < 4; i++)
                list.Add(new Dictionary<string, object> { { "id", 0 }, { "name", "" }, { "value", 0 } });
            return list;
        }
    }
}
