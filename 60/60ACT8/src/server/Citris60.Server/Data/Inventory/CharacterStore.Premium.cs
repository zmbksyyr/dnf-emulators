using System.Globalization;
using System.Text;
using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 点券商城商品表与契约特权表 PVF 静态目录加载辅助器（对应 data/cash_shop_data.cpp，供 GameServices 调用）。
/// </summary>
public static class CashShopDataHelper
{
    public static Dictionary<ushort, PremiumDefinition> LoadPremiumDefinitions(PvfReader? pvf)
    {
        if (pvf is null)
            return [];
        return PremiumRules.ReadPremiumDefinitions(pvf.ReadText("etc/premiumlist.etc"));
    }

    public static Dictionary<uint, CashGoods> LoadCashShopGoods(PvfReader? pvf)
    {
        Dictionary<uint, CashGoods> goods = pvf is not null
            ? CashShopRules.ReadCashGoods(pvf.ReadText("etc/newcashshop.etc"))
            : [];
        DnfLog.Info("server", $"Citris cash catalog loaded goods={goods.Count}");
        return goods;
    }
}

public sealed partial class CharacterStore
{
    // ---------------- data/premium_store.cpp ----------------

    /// <summary>
    /// 读取账号全部契约与网吧特权状态（对应 premium_store.cpp LoadPremiums）。
    /// </summary>
    public bool LoadPremiums(long accountId, List<PremiumState> states)
    {
        ArgumentNullException.ThrowIfNull(states);

        lock (_mutex)
        {
            if (_db is null || accountId <= 0)
                return false;

            using var query = Prepare(
                "SELECT service_id,expires_at FROM account_premiums WHERE account_id=?1 AND service_id<>44 " +
                "UNION ALL SELECT 44,9223372036854775807 FROM accounts WHERE account_id=?1 AND qq_pc_room=1 ORDER BY 1;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, accountId);
            var result = new List<PremiumState>();
            int status;
            while ((status = query.Step()) == raw.SQLITE_ROW)
            {
                result.Add(new PremiumState(query.ColUShort(0), query.ColInt64(1)));
            }

            if (status != raw.SQLITE_DONE)
                return false;

            states.Clear();
            states.AddRange(result);
            return true;
        }
    }

    /// <summary>
    /// 已持锁状态下延长账号指定契约或黑钻有效期（对应 premium_store.cpp ExtendPremiumLocked）。
    /// </summary>
    internal bool ExtendPremiumLocked(long accountId, PremiumPurchase purchase, long now)
    {
        if (accountId <= 0 ||
            now <= 0 ||
            purchase.Seconds == 0 ||
            purchase.Seconds > int.MaxValue ||
            // 1/3 冒险家礼包、8 个人商店许可、9/10/11 旧版勇猛/守护/祝福之契约、13/14 成员店礼品、
            // 22/27 霸王/达人契约、29 拍卖行优惠券、33 遗忘之契约、256 黑钻
            (purchase.Kind != 1 && purchase.Kind != 3 &&
             purchase.Kind != 8 && purchase.Kind != 9 && purchase.Kind != 10 && purchase.Kind != 11 &&
             purchase.Kind != 13 && purchase.Kind != 14 &&
             purchase.Kind != 22 && purchase.Kind != 27 && purchase.Kind != 29 && purchase.Kind != 33 && purchase.Kind != 256))
        {
            return false;
        }

        using var update = Prepare(
            "INSERT INTO account_premiums(account_id,service_id,expires_at) SELECT ?1,?2,?3+?4 " +
            "WHERE EXISTS(SELECT 1 FROM accounts WHERE account_id=?1) " +
            "ON CONFLICT(account_id,service_id) DO UPDATE SET expires_at=MAX(expires_at,?3)+?4 " +
            "WHERE MAX(expires_at,?3)-?3<=2147483647-?4;");
        if (!update.IsValid)
            return false;

        update.BindInt64(1, accountId);
        update.BindInt(2, purchase.Kind);
        update.BindInt64(3, now);
        update.BindInt64(4, purchase.Seconds);
        return update.StepDone() && Changes() == 1;
    }

    /// <summary>
    /// 调平达人契约（service_id=27）：契约到期后自动回退超等级技能等级并返还消耗的 SP（对应 premium_store.cpp ReconcilePremiumSkills）。
    /// </summary>
    public bool ReconcilePremiumSkills(long accountId, long characterId, long now)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || now <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            int level;
            bool active;
            using (var query = Prepare(
                "SELECT c.level,COALESCE(p.expires_at,0) FROM characters c LEFT JOIN account_premiums p " +
                "ON p.account_id=c.account_id AND p.service_id=27 WHERE c.account_id=?1 AND c.character_id=?2;"))
            {
                if (!query.IsValid)
                    return false;
                query.BindInt64(1, accountId);
                query.BindInt64(2, characterId);
                if (!query.StepRow())
                    return false;
                level = query.ColInt(0);
                active = query.ColInt64(1) > now;
            }

            if (active)
                return tx.Commit();

            var refunds = new List<(int Tree, int Id, int Level, long Sp)>();
            using (var costs = Prepare(
                "SELECT l.tree_index,l.skill_id,MIN(l.skill_level)-1,SUM(l.sp_cost) " +
                "FROM character_premium_skill_costs l JOIN character_skills s ON s.character_id=l.character_id " +
                "AND s.tree_index=l.tree_index AND s.skill_id=l.skill_id AND s.skill_level>=l.skill_level " +
                "WHERE l.character_id=?1 AND l.required_level>?2 GROUP BY l.tree_index,l.skill_id;"))
            {
                if (!costs.IsValid)
                    return false;
                costs.BindInt64(1, characterId);
                costs.BindInt(2, level);

                int status;
                while ((status = costs.Step()) == raw.SQLITE_ROW)
                {
                    refunds.Add((costs.ColInt(0), costs.ColInt(1), costs.ColInt(2), costs.ColInt64(3)));
                }
                if (status != raw.SQLITE_DONE)
                    return false;
            }

            foreach (var (tree, skillId, targetLevel, sp) in refunds)
            {
                if (tree is < 0 or > 1 || sp is < 0 or > ushort.MaxValue)
                    return false;

                string column = tree == 0 ? "skill_points" : "skill_points2";
                string sql = $"UPDATE characters SET {column}={column}+?2 WHERE character_id=?1 AND {column}<=65535-?2;";

                using var credit = Prepare(sql);
                using var change = Prepare(targetLevel != 0
                    ? "UPDATE character_skills SET skill_level=?4 WHERE character_id=?1 AND tree_index=?2 AND skill_id=?3;"
                    : "DELETE FROM character_skills WHERE character_id=?1 AND tree_index=?2 AND skill_id=?3;");
                using var erase = Prepare(
                    "DELETE FROM character_premium_skill_costs WHERE character_id=?1 " +
                    "AND tree_index=?2 AND skill_id=?3 AND skill_level>?4;");

                if (!credit.IsValid || !change.IsValid || !erase.IsValid)
                    return false;

                credit.BindInt64(1, characterId);
                credit.BindInt64(2, sp);
                if (!credit.StepDone() || Changes() != 1)
                    return false;

                change.BindInt64(1, characterId);
                change.BindInt(2, tree);
                change.BindInt(3, skillId);
                if (targetLevel != 0)
                    change.BindInt(4, targetLevel);

                erase.BindInt64(1, characterId);
                erase.BindInt(2, tree);
                erase.BindInt(3, skillId);
                erase.BindInt(4, targetLevel);

                if (!change.StepDone() || Changes() != 1 || !erase.StepDone())
                    return false;
            }

            return tx.Commit();
        }
    }

    // ---------------- data/premium_equipment.cpp ----------------

    /// <summary>
    /// 清理角色所有空间中已到期的限时道具并返回删除明细（对应 premium_equipment.cpp ExpireItems）。
    /// </summary>
    public bool ExpireItems(long accountId, long characterId, List<CharacterItem> removed)
    {
        ArgumentNullException.ThrowIfNull(removed);

        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using (var owner = Prepare("SELECT 1 FROM characters WHERE character_id=?1 AND account_id=?2;"))
            {
                if (!owner.IsValid)
                    return false;
                owner.BindInt64(1, characterId);
                owner.BindInt64(2, accountId);
                if (!owner.StepRow())
                    return false;
            }

            var rows = new List<CharacterItem>();
            using (var erase = Prepare(
                "DELETE FROM character_items WHERE character_id=?1 " +
                "AND item_space IN(0,1,2,3,7) " +
                "AND expires_at>0 AND expires_at<=?2 RETURNING item_space,slot_index,item_key,creature_uid;"))
            {
                if (!erase.IsValid)
                    return false;
                erase.BindInt64(1, characterId);
                erase.BindInt64(2, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

                int status;
                while ((status = erase.Step()) == raw.SQLITE_ROW)
                {
                    rows.Add(new CharacterItem
                    {
                        Space = erase.ColByte(0),
                        SlotIndex = erase.ColUInt(1),
                        ItemKey = erase.ColUInt(2),
                        CreatureUid = erase.ColUInt(3),
                    });
                }

                if (status != raw.SQLITE_DONE)
                    return false;
            }

            foreach (CharacterItem row in rows)
            {
                if (row.Space == 3 && row.SlotIndex < 9)
                {
                    using var delLook = Prepare(
                        "DELETE FROM character_avatar_looks WHERE character_id=?1 AND slot=?2;");
                    if (!delLook.IsValid)
                        return false;
                    delLook.BindInt64(1, characterId);
                    delLook.BindInt64(2, row.SlotIndex);
                    if (!delLook.StepDone())
                        return false;
                }

                if (row.CreatureUid != 0)
                {
                    using var delCreature = Prepare(
                        "DELETE FROM character_creatures WHERE character_id=?1 AND creature_uid=?2;");
                    if (!delCreature.IsValid)
                        return false;
                    delCreature.BindInt64(1, characterId);
                    delCreature.BindInt64(2, row.CreatureUid);
                    if (!delCreature.StepDone())
                        return false;
                }
            }

            if (!tx.Commit())
                return false;

            removed.Clear();
            removed.AddRange(rows);
            return true;
        }
    }

    /// <summary>
    /// 调平霸王契约（service_id=22）：契约到期后自动卸下超等级装备暂存至待返还表，并以 space=-1 保留装备锁（对应 premium_equipment.cpp ReconcilePremiumEquipment）。
    /// </summary>
    public bool ReconcilePremiumEquipment(long accountId, long characterId, IReadOnlyList<EquipmentEligibility> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || rules.Count > 10)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            int level;
            bool active;
            using (var owner = Prepare(
                "SELECT c.level,COALESCE(p.expires_at,0) FROM characters c LEFT JOIN account_premiums p " +
                "ON p.account_id=c.account_id AND p.service_id=22 WHERE c.account_id=?1 AND c.character_id=?2;"))
            {
                if (!owner.IsValid)
                    return false;
                owner.BindInt64(1, accountId);
                owner.BindInt64(2, characterId);
                if (!owner.StepRow())
                    return false;
                level = owner.ColInt(0);
                active = owner.ColInt64(1) > now;
            }

            foreach (EquipmentEligibility rule in rules)
            {
                if (rule.ItemKey == 0 || rule.Slot is < 9 or > 18)
                    return false;
                if (level + (active ? rule.Allowance : 0) >= rule.MinimumLevel)
                    continue;

                using var save = Prepare(
                    "INSERT INTO character_pending_returns(character_id,item_key,item_count,durability," +
                    "enhance_type,enhance_value,sealed,item_attr,expires_at,enchant_card,quality_seed) SELECT character_id,item_key,item_count,durability," +
                    "enhance_type,enhance_value,sealed,item_attr,expires_at,enchant_card,quality_seed FROM character_items " +
                    "WHERE character_id=?1 AND item_space=3 AND slot_index=?2 AND item_key=?3;");
                using var remove = Prepare(
                    "DELETE FROM character_items WHERE character_id=?1 AND item_space=3 AND slot_index=?2 AND item_key=?3;");
                if (!save.IsValid || !remove.IsValid)
                    return false;

                save.BindInt64(1, characterId);
                save.BindInt(2, rule.Slot);
                save.BindInt64(3, rule.ItemKey);

                remove.BindInt64(1, characterId);
                remove.BindInt(2, rule.Slot);
                remove.BindInt64(3, rule.ItemKey);

                if (!save.StepDone() || Changes() != 1)
                    return false;

                // 以内部空间 -1 和暂存行 ID 挂起保存装备锁，防止 protect_locked_item_delete 阻断自动卸装并确保归还后锁不丢失
                long returnId = LastInsertRowId();
                using var holdLock = Prepare(
                    "UPDATE character_item_locks SET item_space=-1,slot_index=?3 " +
                    "WHERE character_id=?1 AND item_space=3 AND slot_index=?2;");
                if (!holdLock.IsValid)
                    return false;
                holdLock.BindInt64(1, characterId);
                holdLock.BindInt(2, rule.Slot);
                holdLock.BindInt64(3, returnId);

                if (!holdLock.StepDone() || !remove.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 尝试将暂存的霸王契约卸下装备发回主背包装备栏（9..40），同步恢复挂起的装备锁（对应 premium_equipment.cpp DeliverPendingReturns）。
    /// </summary>
    public bool DeliverPendingReturns(long accountId, long characterId, List<CharacterItem> delivered)
    {
        ArgumentNullException.ThrowIfNull(delivered);

        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using (var owner = Prepare("SELECT 1 FROM characters WHERE character_id=?1 AND account_id=?2;"))
            {
                if (!owner.IsValid)
                    return false;
                owner.BindInt64(1, characterId);
                owner.BindInt64(2, accountId);
                if (!owner.StepRow())
                    return false;
            }

            var rows = new List<(long ReturnId, CharacterItem Item)>();
            using (var pending = Prepare(
                "SELECT return_id,item_key,item_count,durability,enhance_type,enhance_value,sealed,item_attr,expires_at,enchant_card,quality_seed " +
                "FROM character_pending_returns WHERE character_id=?1 ORDER BY return_id LIMIT 32;"))
            {
                if (!pending.IsValid)
                    return false;
                pending.BindInt64(1, characterId);

                int status;
                while ((status = pending.Step()) == raw.SQLITE_ROW)
                {
                    var item = new CharacterItem
                    {
                        ItemKey = pending.ColUInt(1),
                        ItemCount = pending.ColUInt(2),
                        Durability = pending.ColUInt(3),
                        EnhanceType = pending.ColUInt(4),
                        EnhanceValue = pending.ColUInt(5),
                        Sealed = pending.ColInt(6) != 0,
                        ItemAttr = pending.ColByte(7),
                        ExpiresAt = pending.ColInt64(8),
                        EnchantCard = pending.ColUInt(9),
                        QualitySeed = pending.ColInt64(10),
                    };
                    rows.Add((pending.ColInt64(0), item));
                }

                if (status != raw.SQLITE_DONE)
                    return false;
            }

            var added = new List<CharacterItem>();
            foreach (var (returnId, item) in rows)
            {
                StoreItemResult result = StoreItemLocked(characterId, item, 9, 40, stackable: false, 1, out uint slotIndex);
                if (result == StoreItemResult.Full)
                    break;
                if (result != StoreItemResult.Ok)
                    return false;

                item.SlotIndex = slotIndex;

                using (var restoreLock = Prepare(
                    "UPDATE character_item_locks SET item_space=0,slot_index=?3 " +
                    "WHERE character_id=?1 AND item_space=-1 AND slot_index=?2;"))
                {
                    if (!restoreLock.IsValid)
                        return false;
                    restoreLock.BindInt64(1, characterId);
                    restoreLock.BindInt64(2, returnId);
                    restoreLock.BindInt64(3, slotIndex);
                    if (!restoreLock.StepDone())
                        return false;
                }

                using (var remove = Prepare(
                    "DELETE FROM character_pending_returns WHERE return_id=?1 AND character_id=?2;"))
                {
                    if (!remove.IsValid)
                        return false;
                    remove.BindInt64(1, returnId);
                    remove.BindInt64(2, characterId);
                    if (!remove.StepDone() || Changes() != 1)
                        return false;
                }

                added.Add(item);
            }

            if (!tx.Commit())
                return false;

            delivered.Clear();
            delivered.AddRange(added);
            return true;
        }
    }

    // ---------------- data/black_diamond.cpp ----------------

    /// <summary>
    /// 调平账号黑钻特权（service_id=256）：开通时全角色疲劳上限提升至 188 并补 20 点可用疲劳，到期后回落 156（对应 black_diamond.cpp ReconcileBlackDiamond）。
    /// </summary>
    public bool ReconcileBlackDiamond(long accountId, long now)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || now <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            bool active;
            using (var state = Prepare(
                "SELECT EXISTS(SELECT 1 FROM account_premiums p WHERE p.account_id=a.account_id " +
                "AND p.service_id=256 AND p.expires_at>?2) FROM accounts a WHERE a.account_id=?1;"))
            {
                if (!state.IsValid)
                    return false;
                state.BindInt64(1, accountId);
                state.BindInt64(2, now);
                if (!state.StepRow())
                    return false;
                active = state.ColInt(0) != 0;
            }

            ushort fatigueBonus = 0;
            {
                var runtime = new EventRuntime();
                if (LoadEventRuntimeSnapshotLocked(now, runtime))
                    fatigueBonus = runtime.Effects.MaxFatigueBonus;
            }

            using (var update = Prepare(active
                ? "UPDATE characters SET used_fatigue=MAX(0,(188+?3)-MIN(188+?3,MAX(0,max_fatigue-used_fatigue)+20)),max_fatigue=188+?3 " +
                  "WHERE account_id=?1 AND NOT EXISTS(SELECT 1 FROM character_premium_effects e " +
                  "WHERE e.character_id=characters.character_id AND e.service_id=256 AND e.active=1);"
                : "UPDATE characters SET used_fatigue=MIN(used_fatigue,156+?3),max_fatigue=156+?3 " +
                  "WHERE account_id=?1 AND (max_fatigue<>156+?3 OR used_fatigue>156+?3 OR EXISTS(SELECT 1 FROM character_premium_effects e " +
                  "WHERE e.character_id=characters.character_id AND e.service_id=256 AND e.active=1));"))
            using (var applied = Prepare(
                "INSERT INTO character_premium_effects(character_id,service_id,active) " +
                "SELECT character_id,256,?2 FROM characters WHERE account_id=?1 " +
                "ON CONFLICT(character_id,service_id) DO UPDATE SET active=excluded.active WHERE active<>excluded.active;"))
            {
                if (!update.IsValid || !applied.IsValid)
                    return false;

                update.BindInt64(1, accountId);
                update.BindInt(3, fatigueBonus);
                if (!update.StepDone())
                    return false;

                applied.BindInt64(1, accountId);
                applied.BindInt(2, active ? 1 : 0);
                if (!applied.StepDone())
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 已持锁状态下为角色保存遗忘之契约（service_id=33）生效前的技能与 SP 快照；
    /// 若该角色已存在未结算快照（如契约期内续费或重复洗点），绝不覆盖原快照。
    /// </summary>
    internal bool CaptureLetheSnapshotIfMissingLocked(long accountId, long characterId, long now, out bool created)
    {
        created = false;
        if (accountId <= 0 || characterId <= 0 || now <= 0)
            return false;

        using (var exists = Prepare("SELECT 1 FROM character_lethe_snapshots WHERE character_id=?1;"))
        {
            if (!exists.IsValid)
                return false;
            exists.BindInt64(1, characterId);
            if (exists.StepRow())
                return true;
        }

        int job;
        int growType;
        int sp;
        int sp2;
        long savedExp;
        long savedPermSp;
        using (var ch = Prepare(
            "SELECT c.job,c.grow_type,c.skill_points,c.skill_points2,c.exp," +
            "COALESCE((SELECT SUM(amount*used_count) FROM character_permanent_items " +
            "WHERE character_id=c.character_id AND effect=0),0) " +
            "FROM characters c WHERE c.character_id=?1 AND c.account_id=?2;"))
        {
            if (!ch.IsValid)
                return false;
            ch.BindInt64(1, characterId);
            ch.BindInt64(2, accountId);
            if (!ch.StepRow())
                return false;

            job = ch.ColInt(0);
            growType = ch.ColInt(1);
            sp = ch.ColInt(2);
            sp2 = ch.ColInt(3);
            savedExp = ch.ColInt64(4);
            savedPermSp = ch.ColInt64(5);
        }

        var blob = new StringBuilder();
        using (var sk = Prepare(
            "SELECT tree_index,slot_index,skill_id,skill_level FROM character_skills " +
            "WHERE character_id=?1 ORDER BY tree_index,slot_index;"))
        {
            if (!sk.IsValid)
                return false;
            sk.BindInt64(1, characterId);
            int st;
            while ((st = sk.Step()) == raw.SQLITE_ROW)
            {
                if (blob.Length > 0)
                    blob.Append(';');
                blob.Append(sk.ColInt(0).ToString(CultureInfo.InvariantCulture))
                    .Append(':')
                    .Append(sk.ColInt(1).ToString(CultureInfo.InvariantCulture))
                    .Append(':')
                    .Append(sk.ColInt(2).ToString(CultureInfo.InvariantCulture))
                    .Append(':')
                    .Append(sk.ColInt(3).ToString(CultureInfo.InvariantCulture));
            }
            if (st != raw.SQLITE_DONE)
                return false;
        }

        using var insert = Prepare(
            "INSERT INTO character_lethe_snapshots(character_id,job,grow_type,sp,sp2,saved_exp,saved_perm_sp,skills_blob,saved_at) " +
            "VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9);");
        if (!insert.IsValid)
            return false;

        insert.BindInt64(1, characterId);
        insert.BindInt(2, job);
        insert.BindInt(3, growType);
        insert.BindInt(4, Math.Max(0, sp));
        insert.BindInt(5, Math.Max(0, sp2));
        insert.BindInt64(6, Math.Max(0L, savedExp));
        insert.BindInt64(7, Math.Max(0L, savedPermSp));
        insert.BindText(8, blob.ToString());
        insert.BindInt64(9, now);
        if (!insert.StepDone() || Changes() != 1)
            return false;

        created = true;
        return true;
    }

    /// <summary>
    /// 已持锁状态下清除单个角色的遗忘之契约技能快照（供遗忘河水滴或转职洗点调用）。
    /// </summary>
    internal bool ClearLetheSnapshotLocked(long characterId)
    {
        using var del = Prepare("DELETE FROM character_lethe_snapshots WHERE character_id=?1;");
        if (!del.IsValid)
            return false;
        del.BindInt64(1, characterId);
        return del.StepDone();
    }

    /// <summary>
    /// 已持锁状态下应用技能风格固定券（item=195）：要求遗忘之契约当前有效，
    /// 保留当前加点为最终技能，清除该账号下已保存的快照并提前结束遗忘之契约。
    /// </summary>
    internal bool CommitLetheSkillDecisionLocked(long accountId, long now)
    {
        if (accountId <= 0 || now <= 0)
            return false;

        using (var end = Prepare(
            "UPDATE account_premiums SET expires_at=0 WHERE account_id=?1 AND service_id=33 AND expires_at>?2;"))
        {
            if (!end.IsValid)
                return false;
            end.BindInt64(1, accountId);
            end.BindInt64(2, now);
            if (!end.StepDone() || Changes() != 1)
                return false;
        }

        using var clear = Prepare(
            "DELETE FROM character_lethe_snapshots WHERE character_id IN " +
            "(SELECT character_id FROM characters WHERE account_id=?1);");
        if (!clear.IsValid)
            return false;
        clear.BindInt64(1, accountId);
        return clear.StepDone();
    }

    /// <summary>
    /// 遗忘之契约期间执行技能栏免费初始化（CMD 223）：
    /// errorCode: 0=成功, 1=状态/数据库失败, 3=非遗忘之契约用户。
    /// </summary>
    public bool ResetSkillsByLethe(
        long accountId,
        long characterId,
        byte expectedJob,
        byte expectedGrow,
        IReadOnlyList<CharacterSkill> initialSkills,
        IReadOnlyList<uint> thresholds,
        long now,
        out byte errorCode)
    {
        errorCode = 1;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || now <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using (var active = Prepare(
                "SELECT 1 FROM account_premiums WHERE account_id=?1 AND service_id=33 AND expires_at>?2;"))
            {
                if (!active.IsValid)
                    return false;
                active.BindInt64(1, accountId);
                active.BindInt64(2, now);
                if (!active.StepRow())
                {
                    errorCode = 3;
                    return false;
                }
            }

            // 同账号小号或通过邮件领取契约后首次洗点前自动补拍快照（已有快照绝不覆盖）
            if (!CaptureLetheSnapshotIfMissingLocked(accountId, characterId, now, out _))
                return false;

            if (!ResetCharacterSkillsLocked(
                    accountId,
                    characterId,
                    expectedJob,
                    expectedGrow,
                    initialSkills,
                    thresholds,
                    consumed: null,
                    targetGrow: byte.MaxValue))
            {
                return false;
            }

            if (!tx.Commit())
                return false;

            errorCode = 0;
            return true;
        }
    }

    /// <summary>
    /// 调平遗忘之契约（service_id=33）：契约自然到期后自动还原购买前保存的技能与 SP，
    /// 并补足契约期间升级或使用 SP 书新获得的增量 SP；若期间已转职则仅清理过时快照。
    /// </summary>
    public bool ReconcileLetheSkills(
        long accountId,
        long characterId,
        long now,
        IReadOnlyList<uint> thresholds,
        out bool restored)
    {
        restored = false;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || now <= 0 || thresholds is null)
                return false;

            using (var active = Prepare(
                "SELECT 1 FROM account_premiums WHERE account_id=?1 AND service_id=33 AND expires_at>?2;"))
            {
                if (!active.IsValid)
                    return false;
                active.BindInt64(1, accountId);
                active.BindInt64(2, now);
                if (active.StepRow())
                    return true;
            }

            using (var hasSnap = Prepare("SELECT 1 FROM character_lethe_snapshots WHERE character_id=?1;"))
            {
                if (!hasSnap.IsValid)
                    return false;
                hasSnap.BindInt64(1, characterId);
                if (!hasSnap.StepRow())
                    return true;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            // 二次确认事务内契约仍处于到期态
            using (var recheck = Prepare(
                "SELECT 1 FROM account_premiums WHERE account_id=?1 AND service_id=33 AND expires_at>?2;"))
            {
                if (!recheck.IsValid)
                    return false;
                recheck.BindInt64(1, accountId);
                recheck.BindInt64(2, now);
                if (recheck.StepRow())
                    return tx.Commit();
            }

            int snapJob, snapGrow, snapSp, snapSp2;
            uint snapExp;
            long snapPermSp;
            string blob;
            using (var readSnap = Prepare(
                "SELECT job,grow_type,sp,sp2,saved_exp,saved_perm_sp,skills_blob " +
                "FROM character_lethe_snapshots WHERE character_id=?1;"))
            {
                if (!readSnap.IsValid)
                    return false;
                readSnap.BindInt64(1, characterId);
                if (!readSnap.StepRow())
                    return tx.Commit();

                snapJob = readSnap.ColInt(0);
                snapGrow = readSnap.ColInt(1);
                snapSp = readSnap.ColInt(2);
                snapSp2 = readSnap.ColInt(3);
                snapExp = readSnap.ColUInt(4);
                snapPermSp = readSnap.ColInt64(5);
                blob = readSnap.ColText(6);
            }

            int curJob, curGrow;
            uint curExp;
            long curPermSp;
            using (var readChar = Prepare(
                "SELECT c.job,c.grow_type,c.exp," +
                "COALESCE((SELECT SUM(amount*used_count) FROM character_permanent_items " +
                "WHERE character_id=c.character_id AND effect=0),0) " +
                "FROM characters c WHERE c.character_id=?1 AND c.account_id=?2;"))
            {
                if (!readChar.IsValid)
                    return false;
                readChar.BindInt64(1, characterId);
                readChar.BindInt64(2, accountId);
                if (!readChar.StepRow())
                    return false;

                curJob = readChar.ColInt(0);
                curGrow = readChar.ColInt(1);
                curExp = readChar.ColUInt(2);
                curPermSp = readChar.ColInt64(3);
            }

            if (!ClearLetheSnapshotLocked(characterId))
                return false;

            bool didRestore = false;
            if (curJob == snapJob && curGrow == snapGrow)
            {
                long deltaSp = 0;
                if (CharacterGrowthAndSkillRules.SkillPointsAtExperience(curExp, thresholds, _skillPointTable, out uint curEarned) &&
                    CharacterGrowthAndSkillRules.SkillPointsAtExperience(snapExp, thresholds, _skillPointTable, out uint oldEarned))
                {
                    long diff = ((long)curEarned + curPermSp) - ((long)oldEarned + snapPermSp);
                    if (diff > 0)
                        deltaSp = diff;
                }

                long finalSp = Math.Min(ushort.MaxValue, Math.Max(0L, snapSp + deltaSp));
                long finalSp2 = Math.Min(ushort.MaxValue, Math.Max(0L, snapSp2 + deltaSp));

                using var updSp = Prepare("UPDATE characters SET skill_points=?2,skill_points2=?3 WHERE character_id=?1;");
                using var delSkills = Prepare("DELETE FROM character_skills WHERE character_id=?1;");
                using var delCosts = Prepare("DELETE FROM character_premium_skill_costs WHERE character_id=?1;");
                using var insSkill = Prepare(
                    "INSERT INTO character_skills(character_id,tree_index,slot_index,skill_id,skill_level) " +
                    "VALUES(?1,?2,?3,?4,?5);");
                if (!updSp.IsValid || !delSkills.IsValid || !delCosts.IsValid || !insSkill.IsValid)
                    return false;

                updSp.BindInt64(1, characterId);
                updSp.BindInt64(2, finalSp);
                updSp.BindInt64(3, finalSp2);
                delSkills.BindInt64(1, characterId);
                delCosts.BindInt64(1, characterId);
                if (!updSp.StepDone() || !delSkills.StepDone() || !delCosts.StepDone())
                    return false;

                if (!string.IsNullOrEmpty(blob))
                {
                    bool[,] seen = new bool[2, 256];
                    foreach (string entry in blob.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    {
                        string[] parts = entry.Split(':');
                        if (parts.Length != 4 ||
                            !byte.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out byte tree) ||
                            !byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out byte slot) ||
                            !byte.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out byte sid) ||
                            !byte.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out byte slv) ||
                            tree > 1 || slot >= 222 || slv == 0 || seen[tree, sid])
                        {
                            return false;
                        }

                        seen[tree, sid] = true;
                        insSkill.Reset();
                        insSkill.BindInt64(1, characterId);
                        insSkill.BindInt(2, tree);
                        insSkill.BindInt(3, slot);
                        insSkill.BindInt(4, sid);
                        insSkill.BindInt(5, slv);
                        if (!insSkill.StepDone())
                            return false;
                    }
                }

                didRestore = true;
            }

            if (!tx.Commit())
                return false;

            restored = didRestore;
            return true;
        }
    }
}
