using SQLitePCL;

namespace Citris60.Server;

public sealed partial class CharacterStore
{
    // ---------------- data/creature_store.cpp ----------------

    /// <summary>
    /// 使用宠物改名卡修改当前穿戴宠物的昵称（接收客户端原始多字节编码字节串，对应 creature_store.cpp RenameCreature）。
    /// </summary>
    public bool RenameCreature(long accountId, long characterId, CharacterItem card, ReadOnlySpan<byte> name)
    {
        if (name.Length > 12 || !ClientText.DecodeClientText(name, out string utf8Name))
            return false;
        return RenameCreatureUtf8Core(accountId, characterId, card, utf8Name);
    }

    /// <summary>
    /// 使用宠物改名卡修改当前穿戴宠物的昵称（接收已解码字符串，校验客户端编码字节长度不超过 12）。
    /// </summary>
    public bool RenameCreature(long accountId, long characterId, CharacterItem card, string name)
    {
        if (name is null || !ClientText.EncodeClientText(name, 13, out byte[] encoded) || encoded.Length > 12)
            return false;
        return RenameCreatureUtf8Core(accountId, characterId, card, name);
    }

    private bool RenameCreatureUtf8Core(long accountId, long characterId, CharacterItem card, string utf8Name)
    {
        lock (_mutex)
        {
            if (_db is null || card is null || accountId <= 0 || characterId <= 0 || card.Space != 7 || card.ItemCount == 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using (var pet = Prepare(
                "UPDATE character_creatures SET name=?1 WHERE character_id=?2 AND creature_uid IN " +
                "(SELECT creature_uid FROM character_items WHERE character_id=?2 AND item_space=3 AND slot_index=19 " +
                "AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER))) AND EXISTS " +
                "(SELECT 1 FROM characters WHERE character_id=?2 AND account_id=?3);"))
            {
                if (!pet.IsValid)
                    return false;
                pet.BindText(1, utf8Name);
                pet.BindInt64(2, characterId);
                pet.BindInt64(3, accountId);
                if (!pet.StepDone() || Changes() != 1)
                    return false;
            }

            using (var consume = Prepare(card.ItemCount == 1
                ? "DELETE FROM character_items WHERE character_id=?1 AND item_space=7 AND slot_index=?2 AND item_key=?3 AND item_count=?4 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER));"
                : "UPDATE character_items SET item_count=item_count-1 WHERE character_id=?1 AND item_space=7 AND slot_index=?2 AND item_key=?3 AND item_count=?4 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER));"))
            {
                if (!consume.IsValid)
                    return false;
                consume.BindInt64(1, characterId);
                consume.BindInt64(2, card.SlotIndex);
                consume.BindInt64(3, card.ItemKey);
                consume.BindInt64(4, card.ItemCount);
                if (!consume.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 孵化宠物蛋为宠物实体并自动解封（对应 creature_store.cpp HatchCreature）。
    /// </summary>
    public bool HatchCreature(
        long accountId,
        long characterId,
        CharacterItem egg,
        uint output,
        byte level,
        uint experience,
        byte stomach,
        long expiresAt)
    {
        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (_db is null ||
                egg is null ||
                accountId <= 0 ||
                characterId <= 0 ||
                egg.Space != 7 ||
                egg.SlotIndex >= 140 ||
                egg.ItemKey == 0 ||
                output == 0 ||
                output == egg.ItemKey ||
                level == 0 ||
                stomach == 0 ||
                experience > int.MaxValue ||
                (expiresAt != 0 && expiresAt <= now))
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long uid;
            using (var current = Prepare(
                "SELECT i.creature_uid FROM character_items i JOIN characters c ON c.character_id=i.character_id " +
                "WHERE c.account_id=?1 AND i.character_id=?2 AND i.item_space=7 AND i.slot_index=?3 " +
                "AND i.item_key=?4 AND i.item_count=1 AND (i.expires_at=0 OR i.expires_at>CAST(strftime('%s','now') AS INTEGER));"))
            {
                if (!current.IsValid)
                    return false;
                current.BindInt64(1, accountId);
                current.BindInt64(2, characterId);
                current.BindInt64(3, egg.SlotIndex);
                current.BindInt64(4, egg.ItemKey);
                if (!current.StepRow())
                    return false;
                uid = current.ColInt64(0);
            }

            using (var pet = Prepare(uid != 0
                ? "UPDATE character_creatures SET item_key=?2,experience=?3,level=?4,stomach=?5 WHERE character_id=?1 AND creature_uid=?6 AND item_key=?7;"
                : "INSERT INTO character_creatures(character_id,item_key,experience,level,stomach) VALUES(?1,?2,?3,?4,?5);"))
            {
                if (!pet.IsValid)
                    return false;
                pet.BindInt64(1, characterId);
                pet.BindInt64(2, output);
                pet.BindInt64(3, experience);
                pet.BindInt(4, level);
                pet.BindInt(5, stomach);
                if (uid != 0)
                {
                    pet.BindInt64(6, uid);
                    pet.BindInt64(7, egg.ItemKey);
                }

                if (!pet.StepDone() || Changes() != 1)
                    return false;

                if (uid == 0)
                    uid = LastInsertRowId();
            }

            if (uid <= 0 || uid > int.MaxValue)
                return false;

            using (var replace = Prepare(
                "UPDATE character_items SET item_key=?1,creature_uid=?2,expires_at=?3,sealed=0 " +
                "WHERE character_id=?4 AND item_space=7 AND slot_index=?5 AND item_key=?6 AND item_count=1;"))
            {
                if (!replace.IsValid)
                    return false;
                replace.BindInt64(1, output);
                replace.BindInt64(2, uid);
                replace.BindInt64(3, expiresAt);
                replace.BindInt64(4, characterId);
                replace.BindInt64(5, egg.SlotIndex);
                replace.BindInt64(6, egg.ItemKey);
                if (!replace.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 使用宠物胶囊（equipment [creature] [sub type] 2）：把宠物栏里该槽的胶囊原地替换为随机抽中的宠物蛋。
    /// 只替换 item_key，槽位/数量不变；蛋的 creature_uid=0（未孵化）。
    /// </summary>
    public bool OpenCreatureCapsule(long accountId, long characterId, CharacterItem capsule, uint eggKey)
    {
        lock (_mutex)
        {
            if (_db is null ||
                capsule is null ||
                accountId <= 0 ||
                characterId <= 0 ||
                capsule.Space != 7 ||
                capsule.SlotIndex >= 140 ||
                capsule.ItemKey == 0 ||
                eggKey == 0 ||
                eggKey == capsule.ItemKey ||
                eggKey > int.MaxValue)
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using (var replace = Prepare(
                "UPDATE character_items SET item_key=?1, creature_uid=0, expires_at=0, sealed=0 " +
                "WHERE character_id=?2 AND item_space=7 AND slot_index=?3 AND item_key=?4 AND item_count=1 " +
                "AND creature_uid=0 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER)) " +
                "AND EXISTS (SELECT 1 FROM characters WHERE character_id=?2 AND account_id=?5);"))
            {
                if (!replace.IsValid)
                    return false;
                replace.BindInt64(1, eggKey);
                replace.BindInt64(2, characterId);
                replace.BindInt64(3, capsule.SlotIndex);
                replace.BindInt64(4, capsule.ItemKey);
                replace.BindInt64(5, accountId);
                if (!replace.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 确保宠物栏或穿戴槽中的宠物物品已绑定对应的 character_creatures 实例记录（对应 creature_store.cpp EnsureCreature）。
    /// </summary>
    public bool EnsureCreature(
        long accountId,
        long characterId,
        CharacterItem expected,
        byte initialLevel,
        uint initialExp,
        byte maximumStomach)
    {
        lock (_mutex)
        {
            if (expected is null)
                return false;

            bool validSlot = (expected.Space == 7 && expected.SlotIndex < 140) ||
                             (expected.Space == 3 && expected.SlotIndex == 19);

            if (_db is null ||
                accountId <= 0 ||
                characterId <= 0 ||
                !validSlot ||
                expected.ItemKey == 0 ||
                initialLevel == 0 ||
                initialExp > int.MaxValue ||
                maximumStomach == 0)
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long uid;
            using (var current = Prepare(
                "SELECT i.creature_uid FROM character_items i JOIN characters c ON c.character_id=i.character_id " +
                "WHERE c.account_id=?1 AND i.character_id=?2 AND i.item_space=?3 AND i.slot_index=?4 AND i.item_key=?5 " +
                "AND i.item_count=1 AND (i.expires_at=0 OR i.expires_at>CAST(strftime('%s','now') AS INTEGER));"))
            {
                if (!current.IsValid)
                    return false;
                current.BindInt64(1, accountId);
                current.BindInt64(2, characterId);
                current.BindInt(3, expected.Space);
                current.BindInt64(4, expected.SlotIndex);
                current.BindInt64(5, expected.ItemKey);
                if (!current.StepRow())
                    return false;
                uid = current.ColInt64(0);
            }

            if (uid != 0)
            {
                using (var verify = Prepare(
                    "SELECT 1 FROM character_creatures WHERE creature_uid=?1 AND character_id=?2 AND item_key=?3;"))
                {
                    if (!verify.IsValid)
                        return false;
                    verify.BindInt64(1, uid);
                    verify.BindInt64(2, characterId);
                    verify.BindInt64(3, expected.ItemKey);
                    if (!verify.StepRow())
                        return false;
                }
                return tx.Commit();
            }

            long created;
            using (var create = Prepare(
                "INSERT INTO character_creatures(character_id,item_key,experience,level,stomach) VALUES(?1,?2,?3,?4,?5);"))
            {
                if (!create.IsValid)
                    return false;
                create.BindInt64(1, characterId);
                create.BindInt64(2, expected.ItemKey);
                create.BindInt64(3, initialExp);
                create.BindInt(4, initialLevel);
                create.BindInt(5, maximumStomach);
                if (!create.StepDone())
                    return false;
                created = LastInsertRowId();
            }

            if (created <= 0 || created > int.MaxValue)
                return false;

            using (var bind = Prepare(
                "UPDATE character_items SET creature_uid=?1 WHERE character_id=?2 AND item_space=?3 AND slot_index=?4 AND item_key=?5 AND creature_uid=0;"))
            {
                if (!bind.IsValid)
                    return false;
                bind.BindInt64(1, created);
                bind.BindInt64(2, characterId);
                bind.BindInt(3, expected.Space);
                bind.BindInt64(4, expected.SlotIndex);
                bind.BindInt64(5, expected.ItemKey);
                if (!bind.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 读取角色全部未过期宠物实例记录列表（对应 creature_store.cpp ListCreatures）。
    /// </summary>
    public bool ListCreatures(long accountId, long characterId, List<CreatureRecord> result)
    {
        ArgumentNullException.ThrowIfNull(result);

        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0)
                return false;

            using var query = Prepare(
                "SELECT p.creature_uid,p.item_key,p.experience,p.level,p.stomach,p.name,p.no_charge " +
                "FROM character_creatures p JOIN characters c ON c.character_id=p.character_id " +
                "JOIN character_items i ON i.creature_uid=p.creature_uid AND i.character_id=p.character_id " +
                "WHERE c.account_id=?1 AND p.character_id=?2 AND (i.expires_at=0 OR i.expires_at>CAST(strftime('%s','now') AS INTEGER)) ORDER BY p.creature_uid;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, accountId);
            query.BindInt64(2, characterId);

            var rows = new List<CreatureRecord>();
            int status;
            while ((status = query.Step()) == raw.SQLITE_ROW)
            {
                string rawName = query.ColText(5);
                string validName = !string.IsNullOrEmpty(rawName) && ClientText.EncodeClientText(rawName, 30, out _)
                    ? rawName
                    : string.Empty;

                rows.Add(new CreatureRecord
                {
                    Uid = query.ColUInt(0),
                    ItemKey = query.ColUInt(1),
                    Experience = query.ColUInt(2),
                    Level = query.ColByte(3),
                    Stomach = query.ColDouble(4),
                    Name = validName,
                    NoCharge = query.ColInt(6) != 0,
                });
            }

            if (status != raw.SQLITE_DONE || rows.Count > byte.MaxValue)
                return false;

            result.Clear();
            result.AddRange(rows);
            return true;
        }
    }

    // ---------------- data/creature_experience.cpp ----------------

    /// <summary>
    /// 为当前出战且饱食度大于等于 1（或免充能）的宠物结算经验、升级及自动进化（对应 creature_experience.cpp GainCreatureExperience）。
    /// </summary>
    public bool GainCreatureExperience(
        long accountId,
        long characterId,
        uint uid,
        uint amount,
        byte maximumLevel,
        IReadOnlyList<uint> thresholds,
        out CreatureRecord result)
        => GainCreatureExperience(accountId, characterId, uid, amount, maximumLevel, thresholds, null, out result, out _);

    public bool GainCreatureExperience(
        long accountId,
        long characterId,
        uint uid,
        uint amount,
        byte maximumLevel,
        IReadOnlyList<uint> thresholds,
        Func<uint, byte, CreatureEvolutionTarget>? resolveEvolution,
        out CreatureRecord result,
        out byte evolvedSpecies)
    {
        result = new CreatureRecord();
        evolvedSpecies = 0;

        lock (_mutex)
        {
            if (_db is null ||
                thresholds is null ||
                accountId <= 0 ||
                characterId <= 0 ||
                uid == 0 ||
                amount == 0 ||
                amount > int.MaxValue ||
                maximumLevel == 0 ||
                thresholds.Count < maximumLevel ||
                thresholds[0] != 0 ||
                !IsNonDecreasing(thresholds))
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            CreatureRecord next;
            using (var get = Prepare(
                "SELECT p.item_key,p.experience,p.level,p.stomach,p.no_charge FROM character_creatures p " +
                "JOIN characters c ON c.character_id=p.character_id JOIN character_items i ON i.creature_uid=p.creature_uid " +
                "AND i.character_id=p.character_id WHERE c.account_id=?1 AND p.character_id=?2 AND p.creature_uid=?3 " +
                "AND i.item_space=3 AND i.slot_index=19 AND (i.expires_at=0 OR i.expires_at>CAST(strftime('%s','now') AS INTEGER));"))
            {
                if (!get.IsValid)
                    return false;
                get.BindInt64(1, accountId);
                get.BindInt64(2, characterId);
                get.BindInt64(3, uid);
                if (!get.StepRow())
                    return false;

                next = new CreatureRecord
                {
                    Uid = uid,
                    ItemKey = get.ColUInt(0),
                    Experience = get.ColUInt(1),
                    Level = get.ColByte(2),
                    Stomach = get.ColDouble(3),
                    NoCharge = get.ColInt(4) != 0,
                };
            }

            uint originalItemKey = next.ItemKey;
            ulong cap = Math.Min((ulong)thresholds[maximumLevel - 1], (ulong)int.MaxValue);
            bool gainAllowed = next.Level < maximumLevel && (next.NoCharge || next.Stomach >= 1.0);
            bool modified = false;

            if (gainAllowed || next.Experience > cap)
            {
                next.Experience = gainAllowed
                    ? (uint)Math.Min(cap, (ulong)next.Experience + amount)
                    : (uint)cap;
                next.Level = Math.Max(next.Level, UpperBoundLevel(thresholds, maximumLevel, next.Experience));
                modified = true;
            }

            if (resolveEvolution is not null && (next.NoCharge || next.Stomach >= 1.0))
            {
                CreatureEvolutionTarget target = resolveEvolution(next.ItemKey, next.Level);
                if (target.Evolved && target.ItemKey != 0)
                {
                    next.ItemKey = target.ItemKey;
                    evolvedSpecies = (byte)target.Species;
                    if (target.StartLevel > next.Level && target.StartLevel <= thresholds.Count)
                    {
                        next.Level = target.StartLevel;
                        next.Experience = Math.Max(next.Experience, thresholds[next.Level - 1]);
                    }
                    modified = true;
                }
            }

            if (modified)
            {
                using (var update = Prepare(
                    "UPDATE character_creatures SET item_key=?2,experience=?3,level=?4 WHERE creature_uid=?1 AND character_id=?5;"))
                {
                    if (!update.IsValid)
                        return false;
                    update.BindInt64(1, uid);
                    update.BindInt64(2, next.ItemKey);
                    update.BindInt64(3, next.Experience);
                    update.BindInt(4, next.Level);
                    update.BindInt64(5, characterId);
                    if (!update.StepDone() || Changes() != 1)
                        return false;
                }

                if (next.ItemKey != originalItemKey)
                {
                    using var updateItem = Prepare(
                        "UPDATE character_items SET item_key=?1 WHERE character_id=?2 AND item_space=3 AND slot_index=19 AND creature_uid=?3 AND item_key=?4;");
                    if (!updateItem.IsValid)
                        return false;
                    updateItem.BindInt64(1, next.ItemKey);
                    updateItem.BindInt64(2, characterId);
                    updateItem.BindInt64(3, uid);
                    updateItem.BindInt64(4, originalItemKey);
                    if (!updateItem.StepDone() || Changes() != 1)
                        return false;
                }
            }

            if (!tx.Commit())
                return false;

            result = next;
            return true;
        }
    }

    private static bool IsNonDecreasing(IReadOnlyList<uint> values)
    {
        for (int i = 1; i < values.Count; i++)
        {
            if (values[i] < values[i - 1])
                return false;
        }
        return true;
    }

    private static byte UpperBoundLevel(IReadOnlyList<uint> thresholds, byte maximumLevel, uint experience)
    {
        int lo = 0;
        int hi = maximumLevel;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (thresholds[mid] <= experience)
                lo = mid + 1;
            else
                hi = mid;
        }
        return (byte)lo;
    }

    // ---------------- data/creature_feeding.cpp ----------------

    /// <summary>
    /// 城镇内唤醒饱食度耗尽的穿戴宠物，将饱食度保底恢复至 1（对应 creature_feeding.cpp ReviveCreatureInTown）。
    /// </summary>
    public bool ReviveCreatureInTown(long accountId, long characterId, uint uid, out double stomach)
    {
        stomach = 0;

        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || uid == 0)
                return false;

            using var update = Prepare(
                "UPDATE character_creatures SET stomach=MAX(1,stomach) WHERE creature_uid=?1 AND character_id=?2 " +
                "AND EXISTS(SELECT 1 FROM characters WHERE character_id=?2 AND account_id=?3) " +
                "AND EXISTS(SELECT 1 FROM character_items WHERE character_id=?2 AND creature_uid=?1 AND item_space=3 AND slot_index=19) RETURNING stomach;");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, uid);
            update.BindInt64(2, characterId);
            update.BindInt64(3, accountId);

            if (!update.StepRow())
                return false;
            double value = update.ColDouble(0);
            if (!update.StepDone())
                return false;

            stomach = value;
            return true;
        }
    }

    /// <summary>
    /// 按经过毫秒数推进宠物饱食度消耗（副本内出战）或恢复（城镇/宠物栏休息）（对应 creature_feeding.cpp UpdateCreatureStomach）。
    /// </summary>
    public bool UpdateCreatureStomach(
        long accountId,
        long characterId,
        uint uid,
        ulong elapsedMilliseconds,
        bool consuming,
        CreatureCommonRule rule,
        out double stomach)
    {
        stomach = 0;

        lock (_mutex)
        {
            if (_db is null ||
                rule is null ||
                !rule.Valid ||
                uid == 0 ||
                accountId <= 0 ||
                characterId <= 0 ||
                elapsedMilliseconds > 86_400_000UL)
            {
                return false;
            }

            double delta = (double)elapsedMilliseconds / (1000.0 * (consuming ? rule.SpendSeconds : rule.ChargeSeconds));

            using var update = Prepare(
                "UPDATE character_creatures SET stomach=CASE WHEN no_charge<>0 THEN ?5 ELSE MAX(0,MIN(?5,stomach+?4)) END WHERE creature_uid=?1 AND character_id=?2 " +
                "AND EXISTS(SELECT 1 FROM characters WHERE character_id=?2 AND account_id=?3) " +
                "AND EXISTS(SELECT 1 FROM character_items WHERE character_id=?2 AND creature_uid=?1 " +
                "AND ((item_space=3 AND slot_index=19) OR (?6=0 AND item_space=7 AND slot_index BETWEEN 0 AND 139))) " +
                "RETURNING stomach;");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, uid);
            update.BindInt64(2, characterId);
            update.BindInt64(3, accountId);
            update.BindDouble(4, consuming ? -delta : delta);
            update.BindInt(5, (int)rule.Maximum);
            update.BindInt(6, consuming ? 1 : 0);

            if (!update.StepRow())
                return false;
            double value = update.ColDouble(0);
            if (!update.StepDone())
                return false;

            stomach = value;
            return true;
        }
    }

    /// <summary>
    /// 投喂宠物饲料：检查饲料槽位与冷却时间、扣减饲料、恢复饱食度并写入饲料加速效果（对应 creature_feeding.cpp FeedCreature）。
    /// </summary>
    public bool FeedCreature(
        long accountId,
        long characterId,
        uint uid,
        CharacterItem feed,
        CreatureFeedRule rule,
        byte maximum,
        out double stomach)
    {
        stomach = 0;

        lock (_mutex)
        {
            if (_db is null ||
                feed is null ||
                rule is null ||
                accountId <= 0 ||
                characterId <= 0 ||
                uid == 0 ||
                !rule.Valid ||
                maximum == 0 ||
                feed.Space != 7 ||
                feed.SlotIndex is < 189 or > 237 ||
                feed.ItemKey == 0 ||
                feed.ItemCount == 0)
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            double after;
            using (var current = Prepare(
                "SELECT p.stomach FROM character_creatures p JOIN characters c ON c.character_id=p.character_id " +
                "JOIN character_items i ON i.creature_uid=p.creature_uid AND i.character_id=p.character_id " +
                "LEFT JOIN creature_feed_effects f ON f.creature_uid=p.creature_uid " +
                "WHERE c.account_id=?1 AND p.character_id=?2 AND p.creature_uid=?3 AND p.level>=?4 " +
                "AND i.item_space=3 AND i.slot_index=19 AND COALESCE(f.cooldown_until_ms,0)<=?5;"))
            {
                if (!current.IsValid)
                    return false;
                current.BindInt64(1, accountId);
                current.BindInt64(2, characterId);
                current.BindInt64(3, uid);
                current.BindInt(4, (int)rule.MinimumLevel);
                // 预留 500ms 客户端帧率与网络抖动容差，防止冷却刚结束连点第二次喂食被误拒
                current.BindInt64(5, now + 500L);
                if (!current.StepRow())
                    return false;
                after = Math.Min((double)maximum, current.ColDouble(0) + rule.Restore);
            }

            using (var consume = Prepare(feed.ItemCount == 1
                ? "DELETE FROM character_items WHERE character_id=?1 AND item_space=7 AND slot_index=?2 AND item_key=?3 AND item_count=?4;"
                : "UPDATE character_items SET item_count=item_count-1 WHERE character_id=?1 AND item_space=7 AND slot_index=?2 AND item_key=?3 AND item_count=?4;"))
            {
                if (!consume.IsValid)
                    return false;
                consume.BindInt64(1, characterId);
                consume.BindInt64(2, feed.SlotIndex);
                consume.BindInt64(3, feed.ItemKey);
                consume.BindInt64(4, feed.ItemCount);
                if (!consume.StepDone() || Changes() != 1)
                    return false;
            }

            using (var update = Prepare(
                "UPDATE character_creatures SET stomach=?2 WHERE creature_uid=?1 AND character_id=?3;"))
            using (var effect = Prepare(
                "INSERT INTO creature_feed_effects(creature_uid,expires_at_ms,cooldown_until_ms,charge_rate) " +
                "VALUES(?1,?2,?3,?4) ON CONFLICT(creature_uid) DO UPDATE SET expires_at_ms=excluded.expires_at_ms," +
                "cooldown_until_ms=excluded.cooldown_until_ms,charge_rate=excluded.charge_rate;"))
            {
                if (!update.IsValid || !effect.IsValid)
                    return false;

                update.BindInt64(1, uid);
                update.BindDouble(2, after);
                update.BindInt64(3, characterId);
                if (!update.StepDone() || Changes() != 1)
                    return false;

                effect.BindInt64(1, uid);
                effect.BindInt64(2, now + (long)rule.Duration * 1000L);
                effect.BindInt64(3, now + rule.CoolTime);
                effect.BindInt(4, rule.ChargeRate);
                if (!effect.StepDone())
                    return false;
            }

            if (!tx.Commit())
                return false;

            stomach = after;
            return true;
        }
    }

    /// <summary>
    /// s220 宠物权限书（item 7761）：把角色名下所有「体验版（限时，expires_at&gt;0）」宠物变成永久（expires_at=0），
    /// 并消耗 1 张权限书。覆盖两类行：已装备/已孵化宠物（item_space=3 AND slot_index=19 AND creature_uid&gt;0）、
    /// 宠物栏里的宠物蛋/未装备宠物（item_space=7 AND slot_index&lt;140）。没有体验版宠物时返回 false（不扣书）。
    /// converted 返回被转为永久的槽位（Space/SlotIndex/ItemKey/ExpiresAt=原到期时间）。
    /// </summary>
    public bool UseCreatureMaintenanceBook(
        long accountId,
        long characterId,
        CharacterItem book,
        out List<CharacterItem> converted)
    {
        converted = [];

        lock (_mutex)
        {
            if (_db is null ||
                book is null ||
                accountId <= 0 ||
                characterId <= 0 ||
                book.Space != 0 ||
                book.ItemKey == 0 ||
                book.ItemCount == 0)
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            const string trialWhere =
                "i.item_space IN (3,7) AND i.expires_at>0 AND " +
                "((i.item_space=3 AND i.slot_index=19 AND i.creature_uid>0) OR (i.item_space=7 AND i.slot_index<140))";

            var changed = new List<CharacterItem>();
            using (var select = Prepare(
                "SELECT i.item_space,i.slot_index,i.item_key,i.expires_at FROM character_items i " +
                "JOIN characters c ON c.character_id=i.character_id " +
                "WHERE c.account_id=?1 AND i.character_id=?2 AND " + trialWhere + " " +
                "ORDER BY i.item_space,i.slot_index;"))
            {
                if (!select.IsValid)
                    return false;
                select.BindInt64(1, accountId);
                select.BindInt64(2, characterId);
                while (select.StepRow())
                {
                    changed.Add(new CharacterItem
                    {
                        Space = select.ColByte(0),
                        SlotIndex = (uint)select.ColInt(1),
                        ItemKey = (uint)select.ColInt(2),
                        ExpiresAt = select.ColInt64(3),
                    });
                }
            }

            if (changed.Count == 0)
                return false;

            using (var update = Prepare(
                "UPDATE character_items SET expires_at=0 WHERE character_id=?1 AND expires_at>0 AND " +
                "((item_space=3 AND slot_index=19 AND creature_uid>0) OR (item_space=7 AND slot_index<140));"))
            {
                if (!update.IsValid)
                    return false;
                update.BindInt64(1, characterId);
                if (!update.StepDone() || Changes() != changed.Count)
                    return false;
            }

            using (var consume = Prepare(book.ItemCount == 1
                ? "DELETE FROM character_items WHERE character_id=?1 AND item_space=0 AND slot_index=?2 AND item_key=?3 AND item_count=?4;"
                : "UPDATE character_items SET item_count=item_count-1 WHERE character_id=?1 AND item_space=0 AND slot_index=?2 AND item_key=?3 AND item_count=?4;"))
            {
                if (!consume.IsValid)
                    return false;
                consume.BindInt64(1, characterId);
                consume.BindInt64(2, book.SlotIndex);
                consume.BindInt64(3, book.ItemKey);
                consume.BindInt64(4, book.ItemCount);
                if (!consume.StepDone() || Changes() != 1)
                    return false;
            }

            if (!tx.Commit())
                return false;

            converted = changed;
            return true;
        }
    }
}
