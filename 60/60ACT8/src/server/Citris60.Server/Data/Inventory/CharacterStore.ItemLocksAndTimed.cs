using System.Text;
using SQLitePCL;

namespace Citris60.Server;

public sealed partial class CharacterStore
{
    // ---------------- data/item_lock_store.cpp ----------------

    /// <summary>
    /// 变更装备锁状态：0 加锁、1 申请 72 小时解锁、2 取消解锁恢复永久锁定（对应 item_lock_store.cpp ChangeItemLock）。
    /// </summary>
    public byte ChangeItemLock(long character, CharacterItem expected, byte action, out uint remaining)
    {
        remaining = 0;

        lock (_mutex)
        {
            if (_db is null || expected is null || character <= 0 || action > 2 || expected.ItemKey == 0)
                return 19;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 19;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            using (var item = Prepare(
                "SELECT 1 FROM character_items WHERE character_id=?1 AND item_space=?2 AND slot_index=?3 " +
                "AND item_key=?4 AND item_count=?5 AND (expires_at=0 OR expires_at>?6);"))
            {
                if (!item.IsValid)
                    return 19;

                item.BindInt64(1, character);
                item.BindInt(2, expected.Space);
                item.BindInt64(3, expected.SlotIndex);
                item.BindInt64(4, expected.ItemKey);
                item.BindInt64(5, expected.ItemCount);
                item.BindInt64(6, now);

                if (!item.StepRow())
                    return 21;
            }

            long until;
            bool locked;
            using (var read = Prepare(
                "SELECT unlock_at FROM character_item_locks WHERE character_id=?1 AND item_space=?2 AND slot_index=?3;"))
            {
                if (!read.IsValid)
                    return 19;

                read.BindInt64(1, character);
                read.BindInt(2, expected.Space);
                read.BindInt64(3, expected.SlotIndex);

                int status = read.Step();
                if (status != raw.SQLITE_ROW && status != raw.SQLITE_DONE)
                    return 19;

                until = status == raw.SQLITE_ROW ? read.ColInt64(0) : -1L;
                locked = status == raw.SQLITE_ROW && (until == 0 || until > now);
            }

            if ((action == 0 && locked) ||
                (action == 1 && (!locked || until != 0)) ||
                (action == 2 && (!locked || until == 0)))
            {
                return 19;
            }

            using (var write = Prepare(
                "INSERT INTO character_item_locks(character_id,item_space,slot_index,unlock_at) VALUES(?1,?2,?3,?4) " +
                "ON CONFLICT(character_id,item_space,slot_index) DO UPDATE SET unlock_at=excluded.unlock_at;"))
            {
                if (!write.IsValid)
                    return 19;

                write.BindInt64(1, character);
                write.BindInt(2, expected.Space);
                write.BindInt64(3, expected.SlotIndex);
                write.BindInt64(4, action == 1 ? now + 259_200L : 0L);

                if (!write.StepDone())
                    return 19;
            }

            if (!tx.Commit())
                return 19;

            remaining = action == 1 ? 259_200u : 0u;
            return 0;
        }
    }

    /// <summary>
    /// 读取角色装备锁列表并清理已结束解锁倒计时的锁定记录（对应 item_lock_store.cpp ListItemLocks）。
    /// </summary>
    public bool ListItemLocks(long character, List<ItemLockState> result)
    {
        ArgumentNullException.ThrowIfNull(result);

        lock (_mutex)
        {
            result.Clear();
            if (_db is null || character <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            using (var read = Prepare(
                "SELECT item_space,slot_index,unlock_at FROM character_item_locks WHERE character_id=?1 AND item_space>=0 ORDER BY item_space,slot_index;"))
            {
                if (!read.IsValid)
                    return false;
                read.BindInt64(1, character);

                int status;
                while ((status = read.Step()) == raw.SQLITE_ROW)
                {
                    long until = read.ColInt64(2);
                    byte state = until == 0 ? (byte)1 : until > now ? (byte)2 : (byte)0;
                    result.Add(new ItemLockState
                    {
                        Space = read.ColByte(0),
                        Slot = read.ColUShort(1),
                        State = state,
                        Remaining = state == 2 ? (uint)(until - now) : 0u,
                    });
                }

                if (status != raw.SQLITE_DONE)
                {
                    result.Clear();
                    return false;
                }
            }

            using (var expire = Prepare(
                "DELETE FROM character_item_locks WHERE character_id=?1 AND unlock_at>0 AND unlock_at<=?2;"))
            {
                if (!expire.IsValid)
                {
                    result.Clear();
                    return false;
                }
                expire.BindInt64(1, character);
                expire.BindInt64(2, now);
                if (!expire.StepDone())
                {
                    result.Clear();
                    return false;
                }
            }

            if (!tx.Commit())
            {
                result.Clear();
                return false;
            }

            return true;
        }
    }

    // ---------------- data/timed_item_store.cpp ----------------

    /// <summary>
    /// 消耗带持久冷却/增益状态的消耗品并写入到期时间表（对应 timed_item_store.cpp ConsumeTimedItem）。
    /// </summary>
    public bool ConsumeTimedItem(
        long characterId,
        ushort slot,
        uint item,
        uint expectedCount,
        ConsumableRule rule,
        long now)
    {
        lock (_mutex)
        {
            if (_db is null ||
                rule is null ||
                characterId <= 0 ||
                item == 0 ||
                expectedCount == 0 ||
                !rule.Valid ||
                now < 0 ||
                !(slot is (>= 3 and <= 8) or (>= 41 and <= 72)))
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long group = rule.HasCoolGroup ? (1L << 32) | rule.CoolGroup : item;

            using (var cooling = Prepare(
                "SELECT 1 FROM character_timed_items WHERE character_id=?1 AND kind=0 AND group_id=?2 AND expires_at>?3 LIMIT 1;"))
            {
                if (!cooling.IsValid)
                    return false;
                cooling.BindInt64(1, characterId);
                cooling.BindInt64(2, group);
                cooling.BindInt64(3, now);
                if (cooling.Step() != raw.SQLITE_DONE)
                    return false;
            }

            if (!ConsumeStackLocked(characterId, slot, item, expectedCount))
                return false;

            for (byte kind = 0; kind < 2; kind++)
            {
                uint duration = kind != 0 ? rule.EffectDuration : rule.CoolTime;
                bool persistent = kind != 0
                    ? (rule.EffectMaintenance.Length > 2 && rule.EffectMaintenance[2] != 0)
                    : (rule.CoolMaintenance.Length > 2 && rule.CoolMaintenance[2] != 0);

                if (!persistent || duration == 0)
                    continue;

                using var save = Prepare(
                    "INSERT INTO character_timed_items(character_id,item_id,kind,group_id,expires_at) VALUES(?1,?2,?3,?4,?5) " +
                    "ON CONFLICT(character_id,item_id,kind) DO UPDATE SET group_id=excluded.group_id,expires_at=MAX(expires_at,excluded.expires_at);");
                if (!save.IsValid)
                    return false;

                save.BindInt64(1, characterId);
                save.BindInt64(2, item);
                save.BindInt(3, kind);
                save.BindInt64(4, group);
                save.BindInt64(5, now + (long)(((ulong)duration + 999UL) / 1000UL));

                if (!save.StepDone())
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 读取角色当前未过期的消耗品冷却（kind=0）或持久药剂增益（kind=1）剩余秒数列表（对应 timed_item_store.cpp LoadTimedItems）。
    /// </summary>
    public bool LoadTimedItems(
        long characterId,
        byte kind,
        long now,
        List<(uint ItemId, uint Remaining)> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || kind > 1 || now < 0)
                return false;

            using var rows = Prepare(
                "SELECT item_id,expires_at FROM character_timed_items WHERE character_id=?1 AND kind=?2 AND expires_at>?3 ORDER BY expires_at,item_id;");
            if (!rows.IsValid)
                return false;

            rows.BindInt64(1, characterId);
            rows.BindInt(2, kind);
            rows.BindInt64(3, now);

            var result = new List<(uint ItemId, uint Remaining)>();
            int status;
            while ((status = rows.Step()) == raw.SQLITE_ROW)
            {
                long item = rows.ColInt64(0);
                long remaining = rows.ColInt64(1) - now;
                if (item <= 0 || item > uint.MaxValue || remaining <= 0 || remaining > int.MaxValue / 1000 || result.Count >= byte.MaxValue)
                    return false;
                result.Add(((uint)item, (uint)remaining));
            }

            if (status != raw.SQLITE_DONE)
                return false;

            items.Clear();
            items.AddRange(result);
            return true;
        }
    }

    // ---------------- data/character_progression.cpp: ConsumePermanentItem ----------------

    /// <summary>
    /// 使用永久属性增长药剂、SP 书、经验书或复活币补充包（对应 character_progression.cpp ConsumePermanentItem，无经验输出重载）。
    /// </summary>
    public bool ConsumePermanentItem(
        long accountId,
        long characterId,
        ushort slot,
        uint item,
        uint expectedCount,
        PermanentItemRule rule,
        IReadOnlyList<uint>? thresholds = null)
        => ConsumePermanentItem(accountId, characterId, slot, item, expectedCount, rule, thresholds, out _);

    /// <summary>
    /// 使用永久属性增长药剂、SP 书、经验书或复活币补充包，输出经验书实际增加经验值（对应 character_progression.cpp ConsumePermanentItem）。
    /// </summary>
    public bool ConsumePermanentItem(
        long accountId,
        long characterId,
        ushort slot,
        uint item,
        uint expectedCount,
        PermanentItemRule rule,
        IReadOnlyList<uint>? thresholds,
        out uint experienceAwarded)
    {
        experienceAwarded = 0;

        lock (_mutex)
        {
            if (_db is null ||
                rule is null ||
                accountId <= 0 ||
                characterId <= 0 ||
                item == 0 ||
                expectedCount == 0 ||
                rule.Amount == 0 ||
                (rule.Effect == 1 ? rule.Amount > int.MaxValue : rule.Amount > ushort.MaxValue) ||
                !(slot is (>= 3 and <= 8) or (>= 41 and <= 72)))
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            if (rule.Effect == 1)
            {
                uint previousExp;
                using (var owner = Prepare(
                    "SELECT level,exp FROM characters WHERE character_id=?1 AND account_id=?2 AND level>=?3;"))
                {
                    if (!owner.IsValid)
                        return false;
                    owner.BindInt64(1, characterId);
                    owner.BindInt64(2, accountId);
                    owner.BindInt64(3, rule.MinimumLevel);
                    if (!owner.StepRow())
                        return false;
                    previousExp = owner.ColUInt(1);
                }

                List<uint> expThresholds = thresholds as List<uint> ?? (thresholds is null ? [] : [.. thresholds]);
                if (!ConsumeStackLocked(characterId, slot, item, expectedCount) ||
                    !AddExperienceLocked(characterId, rule.Amount, out uint total, expThresholds, out _) ||
                    !tx.Commit())
                {
                    return false;
                }

                experienceAwarded = total - previousExp;
                return true;
            }

            ReadOnlySpan<string> singleColumns =
            [
                string.Empty,
                string.Empty,
                "max_hp",
                "max_mp",
                "strength",
                "vitality",
                "intelligence",
                "spirit",
                "move_speed",
                string.Empty,
            ];

            string[] affected;
            ulong maximum = (ulong)short.MaxValue;
            if (rule.Effect == 0)
            {
                affected = ["skill_points", "skill_points2"];
                maximum = ushort.MaxValue;
            }
            else if (rule.IsRevivalCoin())
            {
                affected = ["revival_coins"];
                maximum = int.MaxValue;
            }
            else if (rule.Effect == 9)
            {
                affected = ["fire_resistance", "water_resistance", "dark_resistance", "light_resistance"];
            }
            else if (rule.Effect is >= 2 and <= 8)
            {
                affected = [singleColumns[rule.Effect]];
                if (rule.Effect <= 3)
                    maximum = uint.MaxValue;
                else if (rule.Effect == 8)
                    maximum = ushort.MaxValue;
            }
            else
            {
                return false;
            }

            var sql = new StringBuilder("UPDATE characters SET ");
            var bounds = new StringBuilder();
            for (int i = 0; i < affected.Length; i++)
            {
                if (i > 0)
                    sql.Append(',');
                string column = affected[i];
                sql.Append(column).Append('=').Append(column).Append("+?3");
                bounds.Append(" AND typeof(").Append(column).Append(")='integer' AND ")
                      .Append(column).Append("+?3<=").Append(maximum);
            }
            sql.Append(" WHERE character_id=?1 AND account_id=?2 AND level>=?4").Append(bounds).Append(';');

            using (var award = Prepare(sql.ToString()))
            using (var ledger = Prepare(
                "INSERT INTO character_permanent_items(character_id,item_id,effect,amount,used_count) " +
                "VALUES(?1,?2,?3,?4,1) ON CONFLICT(character_id,item_id) DO UPDATE SET used_count=used_count+1 " +
                "WHERE effect=excluded.effect AND amount=excluded.amount AND used_count<2147483647;"))
            {
                if (!award.IsValid || !ledger.IsValid)
                    return false;

                award.BindInt64(1, characterId);
                award.BindInt64(2, accountId);
                award.BindInt64(3, rule.Amount);
                award.BindInt64(4, rule.MinimumLevel);

                if (!award.StepDone() || Changes() != 1 ||
                    !ConsumeStackLocked(characterId, slot, item, expectedCount))
                {
                    return false;
                }

                if (!rule.IsRevivalCoin())
                {
                    ledger.BindInt64(1, characterId);
                    ledger.BindInt64(2, item);
                    ledger.BindInt(3, rule.Effect);
                    ledger.BindInt64(4, rule.Amount);
                    if (!ledger.StepDone() || Changes() != 1)
                        return false;
                }
            }

            return tx.Commit();
        }
    }
}
