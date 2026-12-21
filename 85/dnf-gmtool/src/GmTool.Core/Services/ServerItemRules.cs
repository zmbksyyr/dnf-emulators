using System;
using System.Collections.Generic;
using GmTool.Core.Models;
using GmTool.Core.Utils;

namespace GmTool.Core.Services
{
    /// <summary>
    /// 一个角色登录时服务端会读取的全部背包类 BLOB（与 DB_LoadInventory 同口径）。
    /// </summary>
    public sealed class CharBlobSet
    {
        public bool HasInventoryRow;
        public byte[] Inventory;
        public byte[] Equipslot;
        public byte[] Creature;
        public int InventoryCapacity;

        public bool HasExpandRow;
        public byte[] Cargo;
        public byte[] Jewel;
        public byte[] ExpandEquip;
    }

    /// <summary>一条校验结果。Level：crash = 服务端会拒绝加载/踢线；warn = 不踢线但数据异常。</summary>
    public sealed class RuleIssue
    {
        public string BlobKey;
        public string Tab;
        public int Slot = -1;          // -1 = 整栏（容器级）问题
        public int ItemId;
        public string ItemName;
        public int Code;               // 服务端错误码（_verifyItem 0x15xx / DB_LoadInventory 行号），0 = 工具自检
        public string Level;           // crash / warn
        public string Reason;
        public string Action;          // 修复动作（CrashService.ApplyActionsToBlob 认识的动作）
        public string ActionZh;
        public int FixParam;

        public Dictionary<string, object> ToFinding(int uid, int cno, string charName)
        {
            return new Dictionary<string, object>
            {
                { "uid", uid },
                { "cno", cno },
                { "name", charName ?? "" },
                { "blob_key", BlobKey },
                { "tab", Tab },
                { "slot", Slot },
                { "item_id", ItemId },
                { "item_name", ItemName ?? (ItemId > 0 ? ItemId.ToString() : "") },
                { "jewel_id", 0 },
                { "code", Code },
                { "code_hex", Code > 0 ? "0x" + Code.ToString("x") : "" },
                { "severity", Level },
                { "severity_zh", Level == "crash" ? "会炸登录" : "异常" },
                { "action", Action ?? "" },
                { "action_zh", ActionZh ?? "" },
                { "reason", Reason ?? "" },
                { "fix_param", FixParam },
            };
        }
    }

    /// <summary>
    /// 服务端背包加载/校验规则 —— 逐条移植自台服源码：
    ///   DB_LoadInventory::GetUserInven / _getCharacInvenExpand（压缩上限、解压落点、61 字节对齐）
    ///   uncompress_zip（以 BLOB 头 4 字节 &amp; 0x3fffffff 作为解压容量）
    ///   Inter_LoadInven::dispatch_sig → _verifyInventory → _verifyItem（失败 DisConnSig 0x24 断线）
    ///   CSlotBoundChecker::init（背包分区与 inventory_capacity）
    /// 不再按经验猜测：只有服务端真会拒绝的才标 crash。
    /// </summary>
    public static class ServerItemRules
    {
        public const int Slot = DnfItemSlot.SlotByteLength; // 0x3d

        // INVENTORY_TYPE
        public const int InvEquip = 0;     // 穿戴 / 扩展穿戴
        public const int InvInven = 1;     // 物品栏（含 jewel 覆盖区）
        public const int InvCargo = 2;     // 仓库
        public const int InvCreature = 3;  // 宠物栏

        public const int CodeEmptyDirty = 0x1562;
        public const int CodeUnknownItem = 0x1576;
        public const int CodeIndexMismatch = 0x157a;
        public const int CodeEquipSealed = 0x157d;
        public const int CodeEquipStackable = 0x1582;
        public const int CodeStackTypeByte = 0x158f;
        public const int CodeStackCount = 0x159e;
        public const int CodeCreatureEquipPlace = 0x15b0;
        public const int CodeAvatarPlace = 0x15b4;
        public const int CodeEquipTypeByte = 0x15b7;
        public const int CodeLowRarityReseal = 0x15c2;
        public const int CodeAttachReseal = 0x15d9;
        public const int CodeAttachSeal = 0x15e1;
        public const int CodeSlotType = 0x15f8;

        /// <summary>CStackableItem 未写 [stack limit] 时的默认值（STStackableScript +0x364）。</summary>
        public const int DefaultStackLimit = 9999999;

        public sealed class Region
        {
            public string Key;
            public string Tab;
            public int DbCap;          // get_binary 缓冲上限（压缩后含 4 字节头）
            public int Prefix;         // 解压数据前置字节（expand_equipslot 为 4 字节 charac_no）
            public int TargetSlots;    // SIG 中该区可容纳的格数，超出即覆盖后续字段
            public int VerifySlots;    // _verifyInventory 实际校验的格数
            public int InvType;
            public bool B1;            // 封装标记即失败
            public bool B2;            // 可堆叠即失败
            public int SigBase;        // 在 SIG 数组中的起始下标（用于 TYPE_1 槽位类型）
            public bool OverflowCrash;
            public string OverflowWhat;
        }

        public static readonly Region Inventory = new Region
        {
            Key = "inventory", Tab = "物品栏", DbCap = 0x473e, TargetSlots = 0x138, VerifySlots = 0x138,
            InvType = InvInven, SigBase = 0, OverflowCrash = true, OverflowWhat = "穿戴栏",
        };
        public static readonly Region Equipslot = new Region
        {
            Key = "equipslot", Tab = "穿戴栏", DbCap = 0x37a, TargetSlots = 12, VerifySlots = 12,
            InvType = InvEquip, B1 = true, B2 = true, SigBase = 10, OverflowCrash = false, OverflowWhat = "仓库（随后被仓库数据覆盖）",
        };
        public static readonly Region Creature = new Region
        {
            Key = "creature", Tab = "宠物栏", DbCap = 0x1d36, TargetSlots = 0xf2 - 0x8c, VerifySlots = 0xf2 - 0x8c,
            InvType = InvCreature, SigBase = 0x8c, OverflowCrash = true, OverflowWhat = "宠物数量与宠物实体数据",
        };
        public static readonly Region Cargo = new Region
        {
            Key = "cargo", Tab = "仓库", DbCap = 0x2b82, TargetSlots = 0x98, VerifySlots = 0x98,
            InvType = InvCargo, SigBase = 0, OverflowCrash = true, OverflowWhat = "时装数据",
        };
        public static readonly Region Jewel = new Region
        {
            Key = "jewel", Tab = "徽章栏(jewel)", DbCap = 0x120f, TargetSlots = 0x138 - 249, VerifySlots = 0x138 - 249,
            InvType = InvInven, SigBase = 249, OverflowCrash = true, OverflowWhat = "穿戴栏",
        };
        public static readonly Region ExpandEquip = new Region
        {
            Key = "expand_equipslot", Tab = "扩展穿戴", DbCap = 0xa5c, Prefix = 4, TargetSlots = 0x24, VerifySlots = 12,
            InvType = InvEquip, B1 = true, B2 = true, SigBase = 0, OverflowCrash = true, OverflowWhat = "inventory_capacity",
        };
        public static readonly Region AccountCargo = new Region
        {
            Key = "account_cargo", Tab = "账号金库", DbCap = 0, TargetSlots = 0, VerifySlots = int.MaxValue,
            InvType = InvCargo, SigBase = 0, OverflowCrash = false,
        };

        public static Region GetRegion(string key)
        {
            switch (key)
            {
                case "inventory": return Inventory;
                case "equipslot": return Equipslot;
                case "creature": return Creature;
                case "cargo": return Cargo;
                case "jewel": return Jewel;
                case "expand_equipslot": return ExpandEquip;
                case "account_cargo": return AccountCargo;
            }
            return null;
        }

        public static bool IsValidCapacity(int capacity)
        {
            return capacity == 0 || capacity == 8 || capacity == 16;
        }

        /// <summary>CSlotBoundChecker::get_item_type：返回物品栏格子要求的 ITEM_TYPE，0 = 不限，11 = 无效格。</summary>
        public static int GetSlotItemType(int slot, int capacity)
        {
            if (!IsValidCapacity(capacity)) return 11;
            int d = capacity - 0x10; // a=true 时上界 = 原上界 - 0x10 + capacity
            if (slot >= 3 && slot <= 8) return 0;
            if (slot >= 9 && slot <= 0x38 + d) return 1;
            if (slot >= 0x39 && slot <= 0x68 + d) return 2;
            if (slot >= 0x69 && slot <= 0x98 + d) return 3;
            if (slot >= 0x99 && slot <= 0xc8 + d) return 4;
            if (slot >= 0xc9 && slot <= 0xf8 + d) return 10;
            if (slot >= 0xf9 && slot <= 0x137) return 9;
            return 11;
        }

        public static bool IsStackable(PvfItemEntry meta)
        {
            return meta != null && string.Equals(meta.Category, "stackable", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>CItem::GetAttachType：装备/道具脚本 [attach type] → 枚举。未写或无法识别 = 0（[free]）。</summary>
        public static int AttachTypeEnum(PvfItemEntry meta)
        {
            string s = (meta != null ? meta.AttachType : "") ?? "";
            s = s.Trim().ToLowerInvariant();
            bool stk = IsStackable(meta);
            if (s == "[free]") return 0;
            if (s == "[trade]") return 1;
            if (s == "[trade delete]") return 2;
            if (s == "[sealing]") return 3;
            if (s == "[sealing trade]") return stk ? 0 : 4;   // 道具解析表无此项
            if (s == "[account]") return 5;
            if (s == "[trade limit]") return stk ? 7 : 0;     // 装备解析表无此项
            return 0;
        }

        /// <summary>
        /// 旧版缓存把未写 [stack limit] 的道具记成 1000（服务端实际是 9999999），
        /// 无法区分时按服务端默认放宽，避免误报；重新导入 PVF 后为精确值。
        /// </summary>
        public static volatile bool LegacyStackLimits;

        public static int StackLimitOf(PvfItemEntry meta)
        {
            if (meta == null) return DefaultStackLimit;
            if (LegacyStackLimits && meta.StackLimit == 1000) return DefaultStackLimit;
            return meta.StackLimit;
        }

        public static bool IsEmptySlotDirty(byte[] b, int off)
        {
            if (b[off] != 0 || b[off + 1] != 0) return true;
            for (int i = 6; i <= 20; i++)
                if (b[off + i] != 0) return true;
            return false;
        }

        /// <summary>
        /// _verifyItem 逐分支移植。b 为 61 字节槽位数据（off 起），sigSlot 为 SIG 数组中的下标。
        /// 返回 0 表示通过。
        /// </summary>
        public static int VerifyItem(byte[] b, int off, int sigSlot, int invType, bool b1, bool b2,
            int capacity, Func<int, PvfItemEntry> lookup, out PvfItemEntry meta)
        {
            meta = null;
            uint id = BitConverter.ToUInt32(b, off + 2);
            if (id == 0)
                return IsEmptySlotDirty(b, off) ? CodeEmptyDirty : 0;

            meta = lookup((int)id);
            if (meta == null) return CodeUnknownItem;
            if ((int)id != meta.Id) return CodeIndexMismatch;
            byte seal = b[off];
            if (seal != 0 && b1) return CodeEquipSealed;

            int t = b[off + 1];
            if (IsStackable(meta))
            {
                if (b2) return CodeEquipStackable;
                if (t > 0xa || ((1 << t) & 0x69c) == 0) return CodeStackTypeByte;
                int qty = BitConverter.ToInt32(b, off + 7);
                if (qty > StackLimitOf(meta) || qty < 0) return CodeStackCount;
            }
            else
            {
                switch (t)
                {
                    case 1: break;
                    case 5:
                    case 6:
                        if (invType != InvEquip && invType != InvCreature) return CodeCreatureEquipPlace;
                        break;
                    case 8:
                        if (invType != InvEquip) return CodeAvatarPlace;
                        break;
                    default:
                        return CodeEquipTypeByte;
                }
            }

            int reseal = b[off + 6] >> 5;
            if (meta.Rarity <= 1 && reseal != 0) return CodeLowRarityReseal;

            int at = AttachTypeEnum(meta);
            if (at <= 5 && ((0x27 >> at) & 1) != 0)
            {
                if (reseal != 0) return CodeAttachReseal;
                if (seal != 0) return CodeAttachSeal;
            }

            if (invType != InvInven) return 0;
            int slotType = GetSlotItemType(sigSlot, capacity);
            if (slotType != 0 && t != slotType) return CodeSlotType;
            return 0;
        }

        public static string DescribeCode(int code)
        {
            switch (code)
            {
                case CodeEmptyDirty: return "空格子残留非零字节";
                case CodeUnknownItem: return "物品代码在 PVF 中不存在";
                case CodeIndexMismatch: return "物品索引与 PVF 记录不一致";
                case CodeEquipSealed: return "穿戴位物品带封装标记";
                case CodeEquipStackable: return "穿戴位出现可堆叠道具";
                case CodeStackTypeByte: return "道具类型字节非法（可堆叠只允许 2/3/4/7/9/10）";
                case CodeStackCount: return "数量超过堆叠上限或为负数";
                case CodeCreatureEquipPlace: return "宠物装备/神器只能放在穿戴位或宠物栏";
                case CodeAvatarPlace: return "时装只能放在穿戴位";
                case CodeEquipTypeByte: return "装备类型字节非法（只允许 1/5/6/8）";
                case CodeLowRarityReseal: return "普通/高级物品（稀有度≤1）带再封装次数";
                case CodeAttachReseal: return "该绑定类型不允许再封装次数";
                case CodeAttachSeal: return "该绑定类型不允许封装标记";
                case CodeSlotType: return "背包格子分区与物品类型不符";
            }
            return "未知错误";
        }

        public static string TypeName(int t)
        {
            switch (t)
            {
                case 0: return "快捷栏";
                case 1: return "装备";
                case 2: return "消耗品";
                case 3: return "材料";
                case 4: return "任务材料";
                case 5: return "宠物装备";
                case 6: return "神器";
                case 7: return "宠物消耗品";
                case 8: return "时装";
                case 9: return "徽章";
                case 10: return "副职业";
                case 11: return "无效格";
            }
            return "类型" + t;
        }

        // ================================================================== 整角色检查

        /// <summary>按服务端登录流程检查一个角色的全部背包 BLOB。pvf 为 null 时只做容器级检查。</summary>
        public static List<RuleIssue> InspectCharacter(CharBlobSet set, PvfService pvf)
        {
            var issues = new List<RuleIssue>();
            if (set == null) return issues;
            Func<int, PvfItemEntry> lookup = MakeLookup(pvf);

            int capacity = set.InventoryCapacity;
            bool capOk = !set.HasInventoryRow || IsValidCapacity(capacity);
            if (!capOk)
            {
                int fixTo = capacity > 16 ? 16 : (capacity > 8 ? 8 : 0);
                issues.Add(new RuleIssue
                {
                    BlobKey = "inventory", Tab = "物品栏", Slot = -1, Code = 0, Level = "crash",
                    ItemName = "(inventory_capacity)",
                    Reason = string.Format("inventory_capacity={0} 不是 0/8/16，服务端按格子分区校验时所有物品栏物品都会判 0x15f8 断线", capacity),
                    Action = "fix_capacity", ActionZh = "改为 " + fixTo, FixParam = fixTo,
                });
            }

            byte[] jewelRaw = DecodeRegion(issues, Jewel, set.Jewel, lookup);
            int jewelSlots = jewelRaw != null ? jewelRaw.Length / Slot : 0;

            CheckRegion(issues, Inventory, set.Inventory, capacity, capOk, lookup, jewelSlots);
            CheckRegion(issues, Equipslot, set.Equipslot, capacity, capOk, lookup, 0);
            CheckRegion(issues, Creature, set.Creature, capacity, capOk, lookup, 0);
            if (set.HasExpandRow)
            {
                CheckRegion(issues, Cargo, set.Cargo, capacity, capOk, lookup, 0);
                CheckSlots(issues, Jewel, jewelRaw, capacity, capOk, lookup, 0);
                CheckRegion(issues, ExpandEquip, set.ExpandEquip, capacity, capOk, lookup, 0);
            }
            return issues;
        }

        /// <summary>creature_items 表中一只宠物（DB_LoadInventory::GetUserCreature 读取的列）。</summary>
        public sealed class CreatureRow
        {
            public int UiId;
            public int Slot;
            public int ItemId;
            public int Endurance;
        }

        /// <summary>
        /// 宠物表：GetUserCreature 读 stat=0 且未过期的行，slot≤0x8c（0xee 视作 0x8c）的填进 m_invenType3[slot]
        /// （类型字节 5、addInfo=it_id、addInfo2=ui_id），随后 _verifyInventory 按 INVENTORY_TYPE_3 逐格 _verifyItem。
        /// 行数 ≥0x8e 时 GetUserCreature 直接失败，角色加载不了。
        /// </summary>
        public static List<RuleIssue> InspectCreatureRows(List<CreatureRow> rows, PvfService pvf)
        {
            var issues = new List<RuleIssue>();
            if (rows == null || rows.Count == 0) return issues;
            if (rows.Count >= 0x8e)
            {
                issues.Add(new RuleIssue
                {
                    BlobKey = "creature_items", Tab = "宠物表", Slot = -1, Code = 0, Level = "crash",
                    ItemName = "(creature_items)",
                    Reason = string.Format("有效宠物 {0} 只，达到服务端上限 {1}（GetUserCreature 失败，角色无法加载）", rows.Count, 0x8e),
                    Action = "", ActionZh = "",
                });
            }
            var lookup = MakeLookup(pvf);
            if (lookup == null) return issues;
            var buf = new byte[Slot];
            foreach (var r in rows)
            {
                int checkSlot = r.Slot == 0xee ? 0x8c : r.Slot;
                if (checkSlot > 0x8c || checkSlot < 0) continue; // 服务端只记日志跳过，不进校验
                Array.Clear(buf, 0, buf.Length);
                buf[1] = 5;
                BitConverter.GetBytes(r.ItemId).CopyTo(buf, 2);
                BitConverter.GetBytes(r.UiId).CopyTo(buf, 7);
                BitConverter.GetBytes((ushort)r.Endurance).CopyTo(buf, 11);
                PvfItemEntry meta;
                int code = VerifyItem(buf, 0, r.Slot, InvCreature, false, false, 0, lookup, out meta);
                if (code == 0) continue;
                issues.Add(new RuleIssue
                {
                    BlobKey = "creature_items", Tab = "宠物表", Slot = r.Slot, ItemId = r.ItemId,
                    ItemName = meta != null ? meta.Name : r.ItemId.ToString(),
                    Code = code, Level = "crash",
                    Reason = DescribeCode(code) + string.Format("（creature_items ui_id={0}，登录时 _verifyItem 0x{1:x} 断线）", r.UiId, code),
                    Action = "delete_creature_row", ActionZh = "删除此宠物", FixParam = r.UiId,
                });
            }
            return issues;
        }

        /// <summary>postal 表一封邮件（DB_MailBox_Req_List 读取的列）。</summary>
        public sealed class MailRow
        {
            public int PostalId;
            public int ItemId;
            public int AddInfo;      // 道具 = 数量；时装/宠物 = ui_id
            public bool Sealed;
            public bool Avatar;
            public bool Creature;
        }

        /// <summary>
        /// 邮件附件：选角时 Inter_LoadCharac 就会 ReqDBLoadMail，SetMailBoxInfo 对附件 find_item，
        /// 找不到则附件被清空；领取走 insertItemIntoInventory，不做 _verifyItem，原样写进背包，
        /// 下次登录 _verifyInventory 不通过就断线。这里按「领取后放进物品栏」的口径检查。
        /// </summary>
        public static List<RuleIssue> InspectMailRows(List<MailRow> rows, PvfService pvf)
        {
            var issues = new List<RuleIssue>();
            var lookup = MakeLookup(pvf);
            if (rows == null || lookup == null) return issues;
            foreach (var m in rows)
            {
                uint id = (uint)m.ItemId;
                if (id <= 1) continue;                                // 无附件 / 金币
                if (id > 0x28d287u && id < 0x28d29au) continue;        // DoGetGoldItem 金币包
                PvfItemEntry meta = lookup(m.ItemId);
                if (meta == null)
                {
                    issues.Add(MailIssue(m, null, CodeUnknownItem,
                        "邮件附件代码在 PVF 中不存在（服务端加载邮件时附件被清空，邮件数据异常）",
                        "delete_mail", "删除邮件", 0));
                    continue;
                }
                if (m.Avatar || m.Creature) continue;                 // 时装/宠物另有表，不按道具数量算
                if (IsStackable(meta))
                {
                    int limit = StackLimitOf(meta);
                    if (m.AddInfo > limit || m.AddInfo < 0)
                    {
                        issues.Add(MailIssue(m, meta, CodeStackCount, string.Format(
                            "附件数量 {0} 超过堆叠上限 {1}，领取后原样进背包，下次登录 0x159e 断线", m.AddInfo, limit),
                            "fix_mail_qty", "数量改为 " + limit, limit));
                        continue;
                    }
                }
                if (m.Sealed)
                {
                    int at = AttachTypeEnum(meta);
                    if (at <= 5 && ((0x27 >> at) & 1) != 0)
                    {
                        issues.Add(MailIssue(m, meta, CodeAttachSeal,
                            "附件带封装标记但该绑定类型不允许封装，领取后下次登录 0x15e1 断线",
                            "delete_mail", "删除邮件", 0));
                    }
                }
            }
            return issues;
        }

        private static RuleIssue MailIssue(MailRow m, PvfItemEntry meta, int code, string reason, string action, string actionZh, int fixParam)
        {
            return new RuleIssue
            {
                BlobKey = "postal", Tab = "邮件", Slot = m.PostalId, ItemId = m.ItemId,
                ItemName = meta != null ? meta.Name : m.ItemId.ToString(),
                Code = code, Level = "crash",
                Reason = reason + string.Format("（postal_id={0}）", m.PostalId),
                Action = action, ActionZh = actionZh, FixParam = fixParam,
            };
        }

        /// <summary>账号金库：不在登录 _verifyInventory 内，按仓库口径检查，结果只作提示（warn）。</summary>
        public static List<RuleIssue> InspectAccountCargo(byte[] blob, PvfService pvf)
        {
            var issues = new List<RuleIssue>();
            var lookup = MakeLookup(pvf);
            byte[] raw = DecodeRegion(issues, AccountCargo, blob, lookup);
            if (raw != null) CheckSlots(issues, AccountCargo, raw, 0, true, lookup, 0);
            foreach (var i in issues)
            {
                if (i.Level == "crash")
                {
                    i.Level = "warn";
                    i.Reason += "（账号金库不在登录校验内，打开金库/存取时才会出问题）";
                }
            }
            return issues;
        }

        private static Func<int, PvfItemEntry> MakeLookup(PvfService pvf)
        {
            if (pvf == null || !pvf.IsLoaded) return null;
            return delegate(int id)
            {
                PvfItemEntry e;
                return pvf.TryGetItem(id, out e) ? e : null;
            };
        }

        private static void CheckRegion(List<RuleIssue> issues, Region r, byte[] blob, int capacity, bool capOk,
            Func<int, PvfItemEntry> lookup, int jewelSlots)
        {
            byte[] raw = DecodeRegion(issues, r, blob, lookup);
            if (raw != null) CheckSlots(issues, r, raw, capacity, capOk, lookup, jewelSlots);
        }

        /// <summary>
        /// 容器级：压缩上限 → zlib/头 → 对齐 → 溢出。返回去掉前缀后的原始槽位数据；
        /// 服务端会因此整体加载失败的返回 null（不再逐格检查）。
        /// </summary>
        private static byte[] DecodeRegion(List<RuleIssue> issues, Region r, byte[] blob, Func<int, PvfItemEntry> lookup)
        {
            if (blob == null || blob.Length == 0) return null;

            if (r.DbCap > 0 && blob.Length > r.DbCap)
            {
                issues.Add(Container(r, 0, "crash", string.Format(
                    "压缩后 {0} 字节超过服务端读取缓冲 {1} 字节（DB_LoadInventory 抛错，角色无法加载）",
                    blob.Length, r.DbCap), "repack_blob", "重新压缩"));
                return null;
            }

            string err;
            byte[] full = DnfItemSlot.TryDecompressBlobRaw(blob, out err);
            if (full == null || blob.Length <= 4)
            {
                issues.Add(Container(r, 0, "crash", (blob.Length <= 4
                    ? string.Format("BLOB 只有 {0} 字节没有压缩数据，服务端 uncompress 失败", blob.Length)
                    : err + "，服务端 uncompress 失败") + "（角色无法加载）", "reset_blob", "清空此栏"));
                return null;
            }

            uint header = BitConverter.ToUInt32(blob, 0) & 0x3fffffffu;
            if (header < (uint)full.Length)
            {
                issues.Add(Container(r, 0, "crash", string.Format(
                    "BLOB 头记录长度 {0} 小于实际解压长度 {1}，服务端按头长度解压会失败（角色无法加载）",
                    header, full.Length), "repack_blob", "重写头"));
                return null;
            }

            int body = full.Length - r.Prefix;
            if (r.Prefix > 0)
            {
                if (full.Length != 0 && (full.Length < r.Prefix || (body % Slot) != 0))
                {
                    issues.Add(Container(r, 0, "crash", string.Format(
                        "解压后 {0} 字节，(长度-{1}) 不是 61 的整数倍（服务端 _getCharacInvenExpand 校验失败）",
                        full.Length, r.Prefix), "trim_blob", "修整对齐"));
                    return null;
                }
            }
            else if ((full.Length % Slot) != 0)
            {
                issues.Add(Container(r, 0, "crash", string.Format(
                    "解压后 {0} 字节不是 61 的整数倍（服务端 incorrect inventory size，角色无法加载）",
                    full.Length), "trim_blob", "修整对齐"));
                return null;
            }

            byte[] raw = new byte[Math.Max(0, body)];
            if (raw.Length > 0) Buffer.BlockCopy(full, r.Prefix, raw, 0, raw.Length);

            int slots = raw.Length / Slot;
            if (r.TargetSlots > 0 && slots > r.TargetSlots)
            {
                int lost = 0;
                for (int s = r.TargetSlots; s < slots; s++)
                    if (BitConverter.ToUInt32(raw, s * Slot + 2) != 0) lost++;
                issues.Add(Container(r, 0, r.OverflowCrash ? "crash" : "warn", string.Format(
                    "共 {0} 格，超过服务端该区 {1} 格，多出部分会写进{2}{3}",
                    slots, r.TargetSlots, r.OverflowWhat,
                    lost > 0 ? string.Format("（超出部分有 {0} 件物品，修整会丢弃）", lost) : ""),
                    "trim_blob", "截到 " + r.TargetSlots + " 格", r.TargetSlots));
            }
            return raw;
        }

        private static void CheckSlots(List<RuleIssue> issues, Region r, byte[] raw, int capacity, bool capOk,
            Func<int, PvfItemEntry> lookup, int jewelSlots)
        {
            if (raw == null) return;
            int slots = raw.Length / Slot;
            int limit = Math.Min(slots, r.TargetSlots > 0 ? r.TargetSlots : slots);

            // 物品栏里供「移正槽」使用的占用表
            bool[] occupied = null;
            if (r.InvType == InvInven && r == Inventory)
            {
                occupied = new bool[Math.Max(slots, 0x138)];
                for (int s = 0; s < slots; s++)
                    occupied[s] = BitConverter.ToUInt32(raw, s * Slot + 2) != 0 || IsEmptySlotDirty(raw, s * Slot);
            }

            for (int k = 0; k < slots; k++)
            {
                int off = k * Slot;
                uint id = BitConverter.ToUInt32(raw, off + 2);
                bool empty = id == 0;
                PvfItemEntry meta = null;
                if (!empty && lookup != null) meta = lookup((int)id);
                string itemName = empty ? "" : (meta != null ? meta.Name : id.ToString());

                if (k >= limit)
                    continue; // 溢出部分已在容器级报告

                if (r == Inventory && k >= 249 && (k - 249) < jewelSlots)
                {
                    if (!empty)
                        issues.Add(Item(r, k, (int)id, itemName, 0, "warn",
                            "此格被 jewel(徽章栏) 数据覆盖，游戏内看不到，服务端也不读取", "", ""));
                    continue;
                }
                if (r == Creature && r.SigBase + k == 0xee)
                {
                    if (!empty)
                        issues.Add(Item(r, k, (int)id, itemName, 0, "warn",
                            "服务端加载时会清空这一格（m_invenType3[0xee]），物品会消失", "delete", "删除"));
                    continue;
                }
                if (k >= r.VerifySlots)
                    continue;

                if (lookup == null)
                {
                    if (empty && IsEmptySlotDirty(raw, off))
                        issues.Add(Item(r, k, 0, "(脏空槽)", CodeEmptyDirty, "crash",
                            DescribeCode(CodeEmptyDirty) + "（服务端 0x1562 断线）", "clear_empty", "清脏空槽"));
                    continue;
                }

                PvfItemEntry m2;
                int code = VerifyItem(raw, off, r.SigBase + k, r.InvType, r.B1, r.B2, capacity, lookup, out m2);
                if (code == 0) continue;
                if (code == CodeSlotType && !capOk) continue; // 已在容器级报告 inventory_capacity

                var issue = Item(r, k, (int)id, empty ? "(脏空槽)" : itemName, code, "crash",
                    BuildReason(code, raw, off, r, capacity, m2), null, null);
                SuggestFix(issue, code, raw, off, r, capacity, lookup, m2, occupied);
                issues.Add(issue);
            }
        }

        private static string BuildReason(int code, byte[] raw, int off, Region r, int capacity, PvfItemEntry meta)
        {
            string head = DescribeCode(code);
            string detail = "";
            int t = raw[off + 1];
            switch (code)
            {
                case CodeStackCount:
                    detail = string.Format("数量 {0}，上限 {1}", BitConverter.ToInt32(raw, off + 7), StackLimitOf(meta));
                    break;
                case CodeStackTypeByte:
                case CodeEquipTypeByte:
                    detail = string.Format("类型字节 {0}", t);
                    break;
                case CodeSlotType:
                    detail = string.Format("第 {0} 格属于「{1}」区，物品类型字节是 {2}({3})",
                        r.SigBase + (off / Slot), TypeName(GetSlotItemType(r.SigBase + off / Slot, capacity)), t, TypeName(t));
                    break;
                case CodeAttachSeal:
                case CodeAttachReseal:
                    detail = "绑定类型 " + (meta != null && !string.IsNullOrEmpty(meta.AttachType) ? meta.AttachType : "[free]");
                    break;
            }
            return string.Format("{0}{1}（服务端 _verifyItem 0x{2:x}，登录断线）",
                head, detail.Length > 0 ? "：" + detail : "", code);
        }

        private static void SuggestFix(RuleIssue issue, int code, byte[] raw, int off, Region r, int capacity,
            Func<int, PvfItemEntry> lookup, PvfItemEntry meta, bool[] occupied)
        {
            switch (code)
            {
                case CodeEmptyDirty:
                    Set(issue, "clear_empty", "清脏空槽", 0); return;
                case CodeUnknownItem:
                case CodeIndexMismatch:
                case CodeEquipStackable:
                case CodeAvatarPlace:
                    Set(issue, "delete", "删除", 0); return;
                case CodeEquipSealed:
                case CodeLowRarityReseal:
                case CodeAttachReseal:
                case CodeAttachSeal:
                    Set(issue, "unseal", "清封装", 0); return;
                case CodeStackCount:
                    {
                        int qty = BitConverter.ToInt32(raw, off + 7);
                        int lim = StackLimitOf(meta);
                        int to = qty < 0 ? 1 : Math.Max(1, lim);
                        Set(issue, "cap_qty", "数量改为 " + to, to);
                        return;
                    }
                case CodeStackTypeByte:
                case CodeEquipTypeByte:
                case CodeCreatureEquipPlace:
                    {
                        int want = meta != null ? meta.ItemType : 0;
                        if (want > 0 && want != raw[off + 1] && PassesWithType(raw, off, r, capacity, lookup, want))
                        {
                            int sigSlot = r.SigBase + off / Slot;
                            int need = r == Inventory ? GetSlotItemType(sigSlot, capacity) : 0;
                            if (need != 0 && need != want && occupied != null)
                            {
                                // 改完类型还会落在错误分区：直接移到对应分区（移动时按 PVF 类型重写类型字节）
                                int dest = FindFreeInventorySlot(want, capacity, occupied);
                                if (dest >= 0)
                                {
                                    occupied[dest] = true;
                                    Set(issue, "move_slot", "改类型并移到第 " + dest + " 格", dest);
                                }
                                else Set(issue, "delete", "删除（目标分区已满）", 0);
                            }
                            else Set(issue, "fix_type", "类型改为 " + want, want);
                        }
                        else
                            Set(issue, "delete", "删除", 0);
                        return;
                    }
                case CodeSlotType:
                    {
                        int want = meta != null && meta.ItemType > 0 ? meta.ItemType : raw[off + 1];
                        int dest = occupied != null ? FindFreeInventorySlot(want, capacity, occupied) : -1;
                        if (dest >= 0)
                        {
                            occupied[dest] = true;
                            Set(issue, "move_slot", "移到第 " + dest + " 格", dest);
                        }
                        else
                        {
                            Set(issue, "delete", "删除（目标分区已满）", 0);
                        }
                        return;
                    }
            }
            Set(issue, "delete", "删除", 0);
        }

        private static bool PassesWithType(byte[] raw, int off, Region r, int capacity, Func<int, PvfItemEntry> lookup, int type)
        {
            byte[] copy = new byte[Slot];
            Buffer.BlockCopy(raw, off, copy, 0, Slot);
            copy[1] = (byte)type;
            PvfItemEntry m;
            // 槽位分区问题交给移正槽，这里只看类型字节本身是否合法
            int code = VerifyItem(copy, 0, 3, r.InvType, r.B1, r.B2, capacity, lookup, out m);
            return code == 0 || code == CodeSlotType;
        }

        public static int FindFreeInventorySlot(int itemType, int capacity, bool[] occupied)
        {
            for (int s = 9; s < 0x138 && s < occupied.Length; s++)
            {
                if (occupied[s]) continue;
                if (GetSlotItemType(s, capacity) == itemType) return s;
            }
            return -1;
        }

        private static void Set(RuleIssue i, string action, string zh, int param)
        {
            i.Action = action;
            i.ActionZh = zh;
            i.FixParam = param;
        }

        private static RuleIssue Container(Region r, int code, string level, string reason, string action, string zh, int param = 0)
        {
            return new RuleIssue
            {
                BlobKey = r.Key, Tab = r.Tab, Slot = -1, ItemId = 0, ItemName = "(整栏)",
                Code = code, Level = level, Reason = r.Tab + " " + reason, Action = action, ActionZh = zh, FixParam = param,
            };
        }

        private static RuleIssue Item(Region r, int slot, int id, string name, int code, string level, string reason, string action, string zh)
        {
            return new RuleIssue
            {
                BlobKey = r.Key, Tab = r.Tab, Slot = slot, ItemId = id, ItemName = name,
                Code = code, Level = level, Reason = reason, Action = action, ActionZh = zh,
            };
        }
    }
}
