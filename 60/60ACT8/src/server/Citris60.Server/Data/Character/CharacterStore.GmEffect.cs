using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 角色 GM 强化/增幅/锻造必成等一次性效果待触发标志存储（对应 C++ data/gm_effect_store.cpp）。
/// </summary>
public sealed partial class CharacterStore
{
    public bool SetGmEffect(long accountId, long characterId, byte effect)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || effect is < 1 or > 3)
                return false;

            using var write = Prepare(
                "INSERT INTO character_gm_effects(character_id,effect,pending) SELECT ?2,?3,1 " +
                "WHERE EXISTS(SELECT 1 FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                "WHERE c.character_id=?2 AND a.account_id=?1 AND a.gm_enabled=1) " +
                "ON CONFLICT(character_id,effect) DO UPDATE SET pending=1;");
            if (!write.IsValid)
                return false;

            write.BindInt64(1, accountId);
            write.BindInt64(2, characterId);
            write.BindInt(3, effect);
            return write.StepDone() && Changes() == 1;
        }
    }

    public bool GmEffectPending(long accountId, long characterId, byte effect, out bool pending)
    {
        pending = false;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || effect is < 1 or > 3)
                return false;

            using var read = Prepare(
                "SELECT coalesce(g.pending,0)*a.gm_enabled FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                "LEFT JOIN character_gm_effects g ON g.character_id=c.character_id AND g.effect=?3 " +
                "WHERE a.account_id=?1 AND c.character_id=?2;");
            if (!read.IsValid)
                return false;

            read.BindInt64(1, accountId);
            read.BindInt64(2, characterId);
            read.BindInt(3, effect);
            if (!read.StepRow())
                return false;

            pending = read.ColInt(0) == 1;
            return true;
        }
    }

    public bool ClearGmEffects(long accountId, long characterId)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0)
                return false;

            using var check = Prepare(
                "SELECT 1 FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                "WHERE c.character_id=?2 AND a.account_id=?1 AND a.gm_enabled=1;");
            if (!check.IsValid) return false;
            check.BindInt64(1, accountId);
            check.BindInt64(2, characterId);
            if (!check.StepRow()) return false;

            using var clear = Prepare("UPDATE character_gm_effects SET pending=0 WHERE character_id=?1;");
            if (!clear.IsValid) return false;
            clear.BindInt64(1, characterId);
            return clear.StepDone();
        }
    }

    public bool SetGmPvpGrade(long accountId, long characterId, byte grade, uint exp)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || grade > 34 || exp > int.MaxValue)
                return false;

            using var update = Prepare(
                "UPDATE characters SET pvp_grade=?3,pvp_exp=?4,updated_at=CURRENT_TIMESTAMP " +
                "WHERE character_id=?2 AND account_id=?1 " +
                "AND EXISTS(SELECT 1 FROM accounts WHERE account_id=?1 AND gm_enabled=1);");
            if (!update.IsValid) return false;
            update.BindInt64(1, accountId);
            update.BindInt64(2, characterId);
            update.BindInt(3, grade);
            update.BindInt64(4, exp);
            return update.StepDone() && Changes() == 1;
        }
    }

    public bool SetGmFatigueAndStamina(long accountId, long characterId, int? remainingFatigue, out ushort maxFatigue, out ushort usedFatigue, out long staminaUpdatedAt)
    {
        maxFatigue = 156;
        usedFatigue = 0;
        staminaUpdatedAt = 0;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok) return false;

            using (var read = Prepare(
                "SELECT c.max_fatigue FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                "WHERE c.character_id=?2 AND a.account_id=?1 AND a.gm_enabled=1;"))
            {
                if (!read.IsValid) return false;
                read.BindInt64(1, accountId);
                read.BindInt64(2, characterId);
                if (!read.StepRow()) return false;
                maxFatigue = (ushort)Math.Clamp(read.ColInt(0), 1, 65535);
            }

            int targetRemaining = remainingFatigue.HasValue
                ? Math.Clamp(remainingFatigue.Value, 0, maxFatigue)
                : maxFatigue;
            usedFatigue = (ushort)(maxFatigue - targetRemaining);

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using (var update = Prepare(
                "UPDATE characters SET used_fatigue=?3,stamina=100,stamina_updated_at=?4,updated_at=CURRENT_TIMESTAMP " +
                "WHERE character_id=?2 AND account_id=?1;"))
            {
                if (!update.IsValid) return false;
                update.BindInt64(1, accountId);
                update.BindInt64(2, characterId);
                update.BindInt(3, usedFatigue);
                update.BindInt64(4, now);
                if (!update.StepDone() || Changes() != 1) return false;
            }

            if (!tx.Commit()) return false;
            staminaUpdatedAt = now;
            return true;
        }
    }

    public bool AddGmExpertExperience(long accountId, long characterId, uint amount, out uint newExp)
        => AddGmExpertExperience(accountId, characterId, amount, out newExp, out _);

    public bool AddGmExpertExperience(
        long accountId,
        long characterId,
        uint amount,
        out uint newExp,
        out bool skillsChanged,
        uint maxExperience = 0,
        Func<byte, byte, uint, List<CharacterSkill>?>? resolveSkills = null)
    {
        newExp = 0;
        skillsChanged = false;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || amount == 0 || amount > int.MaxValue)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok) return false;

            byte job;
            byte expertJob;
            uint currentExp;
            using (var read = Prepare(
                "SELECT c.job,c.expert_job,c.expert_exp FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                "WHERE c.character_id=?2 AND a.account_id=?1 AND a.gm_enabled=1;"))
            {
                if (!read.IsValid) return false;
                read.BindInt64(1, accountId);
                read.BindInt64(2, characterId);
                if (!read.StepRow()) return false;
                job = read.ColByte(0);
                expertJob = read.ColByte(1);
                if (expertJob == 0 || expertJob > 4) return false;
                currentExp = read.ColUInt(2);
            }

            ulong cap = maxExperience > 0
                ? Math.Min((ulong)maxExperience, (ulong)int.MaxValue)
                : (ulong)int.MaxValue;
            newExp = (uint)Math.Min(cap, (ulong)currentExp + amount);

            using (var update = Prepare(
                "UPDATE characters SET expert_exp=?3,expert_revision=expert_revision+1,updated_at=CURRENT_TIMESTAMP " +
                "WHERE character_id=?2 AND account_id=?1;"))
            {
                if (!update.IsValid) return false;
                update.BindInt64(1, accountId);
                update.BindInt64(2, characterId);
                update.BindInt64(3, newExp);
                if (!update.StepDone() || Changes() != 1) return false;
            }

            List<CharacterSkill>? resolved = resolveSkills?.Invoke(job, expertJob, newExp);
            if (resolved is { Count: > 0 })
            {
                var grants = new List<CharacterSkill>(resolved);
                if (!GrantSkillsLocked(characterId, grants))
                    return false;
                skillsChanged = grants.Count > 0;
            }

            return tx.Commit();
        }
    }

    public bool AdjustGmGuildLevel(
        long accountId,
        long characterId,
        int delta,
        out uint guildId,
        out byte newLevel,
        IReadOnlyList<GuildLevelCost>? levels = null,
        List<long>? members = null)
    {
        guildId = 0;
        newLevel = 0;
        members?.Clear();
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || delta == 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok) return false;

            int currentLevel;
            long currentExp;
            int currentGsp;
            using (var read = Prepare(
                "SELECT m.guild_id,s.level,s.experience,s.skill_points FROM guild_members m " +
                "JOIN guild_state s ON s.guild_id=m.guild_id " +
                "JOIN characters c ON c.character_id=m.character_id " +
                "JOIN accounts a ON a.account_id=c.account_id " +
                "WHERE m.character_id=?2 AND a.account_id=?1 AND a.gm_enabled=1;"))
            {
                if (!read.IsValid) return false;
                read.BindInt64(1, accountId);
                read.BindInt64(2, characterId);
                if (!read.StepRow()) return false;
                guildId = read.ColUInt(0);
                currentLevel = read.ColInt(1);
                currentExp = read.ColInt64(2);
                currentGsp = read.ColInt(3);
            }

            int maxLevelIndex = levels is { Count: > 0 } ? Math.Min(levels.Count - 1, 16) : 16;
            int target = currentLevel + delta;
            if (target < 0 || target > maxLevelIndex)
                return false;
            newLevel = (byte)target;

            int nextGsp = Math.Clamp(currentGsp + delta, 0, ushort.MaxValue);
            long nextExp = currentExp;
            if (levels is { Count: > 0 })
            {
                if (delta > 0 && target > 0 && target - 1 < levels.Count)
                    nextExp = Math.Max(nextExp, levels[target - 1].Experience);
                else if (delta < 0 && target < levels.Count)
                    nextExp = Math.Min(nextExp, levels[target].Experience);
            }

            using (var update = Prepare("UPDATE guild_state SET level=?2,experience=?3,skill_points=?4 WHERE guild_id=?1;"))
            {
                if (!update.IsValid) return false;
                update.BindInt64(1, guildId);
                update.BindInt(2, newLevel);
                update.BindInt64(3, nextExp);
                update.BindInt(4, nextGsp);
                if (!update.StepDone() || Changes() != 1) return false;
            }

            if (members is not null)
            {
                using var roster = Prepare("SELECT character_id FROM guild_members WHERE guild_id=?1;");
                if (!roster.IsValid) return false;
                roster.BindInt64(1, guildId);
                int row;
                while ((row = roster.Step()) == raw.SQLITE_ROW)
                    members.Add(roster.ColInt64(0));
                if (row != raw.SQLITE_DONE)
                    return false;
            }

            return tx.Commit();
        }
    }

    public bool UpdateGmEquippedCreature(
        long accountId,
        long characterId,
        uint creatureUid,
        uint? addExp,
        byte? maxLevel,
        IReadOnlyList<uint>? thresholds,
        double? setStomach,
        bool evolveToMax,
        out CreatureRecord result,
        Func<uint, byte, CreatureEvolutionTarget>? resolveEvolution = null)
        => UpdateGmEquippedCreature(
            accountId,
            characterId,
            creatureUid,
            addExp,
            maxLevel,
            thresholds,
            setStomach,
            evolveToMax,
            resolveEvolution,
            out result,
            out _,
            out _);

    public bool UpdateGmEquippedCreature(
        long accountId,
        long characterId,
        uint creatureUid,
        uint? addExp,
        byte? maxLevel,
        IReadOnlyList<uint>? thresholds,
        double? setStomach,
        bool evolveToMax,
        Func<uint, byte, CreatureEvolutionTarget>? resolveEvolution,
        out CreatureRecord result,
        out byte evolvedSpecies,
        out bool pendingQuestEvolution)
    {
        result = new CreatureRecord();
        evolvedSpecies = 0;
        pendingQuestEvolution = false;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || creatureUid == 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok) return false;

            CreatureRecord next;
            using (var read = Prepare(
                "SELECT p.item_key,p.experience,p.level,p.stomach,p.no_charge FROM character_creatures p " +
                "JOIN characters c ON c.character_id=p.character_id " +
                "JOIN accounts a ON a.account_id=c.account_id " +
                "JOIN character_items i ON i.creature_uid=p.creature_uid AND i.character_id=p.character_id " +
                "WHERE a.account_id=?1 AND a.gm_enabled=1 AND p.character_id=?2 AND p.creature_uid=?3 " +
                "AND i.item_space=3 AND i.slot_index=19;"))
            {
                if (!read.IsValid) return false;
                read.BindInt64(1, accountId);
                read.BindInt64(2, characterId);
                read.BindInt64(3, creatureUid);
                if (!read.StepRow()) return false;

                next = new CreatureRecord
                {
                    Uid = creatureUid,
                    ItemKey = read.ColUInt(0),
                    Experience = read.ColUInt(1),
                    Level = read.ColByte(2),
                    Stomach = read.ColDouble(3),
                    NoCharge = read.ColInt(4) != 0,
                };
            }

            uint originalItemKey = next.ItemKey;

            if (evolveToMax && maxLevel.HasValue && thresholds is not null && thresholds.Count >= maxLevel.Value && maxLevel.Value > 0)
            {
                byte effectiveMax = maxLevel.Value;
                if (resolveEvolution is not null)
                {
                    CreatureEvolutionTarget target = resolveEvolution(next.ItemKey, next.Level);
                    if (target.Evolved && target.ItemKey != 0)
                    {
                        next.ItemKey = target.ItemKey;
                        evolvedSpecies = (byte)target.Species;
                        if (target.MaximumLevel > 0)
                            effectiveMax = target.MaximumLevel;
                    }
                }
                if (thresholds.Count >= effectiveMax && effectiveMax > 0)
                {
                    next.Level = effectiveMax;
                    next.Experience = thresholds[effectiveMax - 1];
                }
            }
            else if (addExp.HasValue && maxLevel.HasValue && thresholds is not null && thresholds.Count >= maxLevel.Value && maxLevel.Value > 0)
            {
                ulong cap = Math.Min((ulong)thresholds[maxLevel.Value - 1], (ulong)int.MaxValue);
                ulong total = Math.Min(cap, (ulong)next.Experience + addExp.Value);
                next.Experience = (uint)total;
                byte lv = 1;
                for (int i = 0; i < maxLevel.Value; i++)
                {
                    if (next.Experience >= thresholds[i])
                        lv = (byte)(i + 1);
                    else
                        break;
                }
                next.Level = Math.Max(next.Level, lv);

                if (resolveEvolution is not null)
                {
                    CreatureEvolutionTarget target = resolveEvolution(next.ItemKey, next.Level);
                    pendingQuestEvolution = target.PendingQuestEvolution;
                    if (target.Evolved && target.ItemKey != 0)
                    {
                        next.ItemKey = target.ItemKey;
                        evolvedSpecies = (byte)target.Species;
                        if (target.StartLevel > next.Level && target.StartLevel <= thresholds.Count)
                        {
                            next.Level = target.StartLevel;
                            next.Experience = Math.Max(next.Experience, thresholds[next.Level - 1]);
                        }
                        if (target.MaximumLevel > 0 && target.MaximumLevel <= thresholds.Count)
                        {
                            ulong nextCap = Math.Min((ulong)thresholds[target.MaximumLevel - 1], (ulong)int.MaxValue);
                            if (next.Experience > nextCap)
                                next.Experience = (uint)nextCap;
                            if (next.Level > target.MaximumLevel)
                                next.Level = target.MaximumLevel;
                        }
                    }
                }
            }

            if (setStomach.HasValue)
                next.Stomach = Math.Clamp(setStomach.Value, 0.0, 100.0);

            using (var update = Prepare(
                "UPDATE character_creatures SET item_key=?2,experience=?3,level=?4,stomach=?5 WHERE creature_uid=?1 AND character_id=?6;"))
            {
                if (!update.IsValid) return false;
                update.BindInt64(1, creatureUid);
                update.BindInt64(2, next.ItemKey);
                update.BindInt64(3, next.Experience);
                update.BindInt(4, next.Level);
                update.BindDouble(5, next.Stomach);
                update.BindInt64(6, characterId);
                if (!update.StepDone() || Changes() != 1) return false;
            }

            // 若发生进化，在同一事务内同步更新穿戴槽 (space=3, slot=19) 的 item_key，保证两表严格一致
            if (next.ItemKey != originalItemKey)
            {
                using var updateItem = Prepare(
                    "UPDATE character_items SET item_key=?1 WHERE character_id=?2 AND item_space=3 AND slot_index=19 AND creature_uid=?3 AND item_key=?4;");
                if (!updateItem.IsValid) return false;
                updateItem.BindInt64(1, next.ItemKey);
                updateItem.BindInt64(2, characterId);
                updateItem.BindInt64(3, creatureUid);
                updateItem.BindInt64(4, originalItemKey);
                if (!updateItem.StepDone() || Changes() != 1) return false;
            }

            if (!tx.Commit()) return false;
            result = next;
            return true;
        }
    }

    /// <summary>
    /// 2026-12-24 s235 巅峰模式模块1「宠物等级」：把出战宠物整级设到 targetLevel
    /// （level=目标等级；experience=该等级的经验阈值 thresholds[targetLevel-1]，与客户端升级判定同口径）。
    /// 门禁同 UpdateGmEquippedCreature：accounts.gm_enabled=1 且该宠物穿在角色装备栏 space3/slot19。
    /// </summary>
    public bool SetGmEquippedCreatureLevel(
        long accountId,
        long characterId,
        uint creatureUid,
        byte targetLevel,
        byte maxLevel,
        IReadOnlyList<uint>? thresholds,
        out CreatureRecord result)
    {
        result = new CreatureRecord();
        if (accountId <= 0 || characterId <= 0 || creatureUid == 0) return false;
        if (targetLevel < 1 || maxLevel < 1 || targetLevel > maxLevel) return false;
        if (thresholds is null || thresholds.Count < targetLevel) return false;
        lock (_mutex)
        {
            if (_db is null) return false;

            using var tx = BeginWrite();
            if (!tx.Ok) return false;

            CreatureRecord next;
            using (var read = Prepare(
                "SELECT p.item_key,p.experience,p.level,p.stomach,p.no_charge FROM character_creatures p " +
                "JOIN characters c ON c.character_id=p.character_id " +
                "JOIN accounts a ON a.account_id=c.account_id " +
                "JOIN character_items i ON i.creature_uid=p.creature_uid AND i.character_id=p.character_id " +
                "WHERE a.account_id=?1 AND a.gm_enabled=1 AND p.character_id=?2 AND p.creature_uid=?3 " +
                "AND i.item_space=3 AND i.slot_index=19;"))
            {
                if (!read.IsValid) return false;
                read.BindInt64(1, accountId);
                read.BindInt64(2, characterId);
                read.BindInt64(3, creatureUid);
                if (!read.StepRow()) return false;

                next = new CreatureRecord
                {
                    Uid = creatureUid,
                    ItemKey = read.ColUInt(0),
                    Experience = read.ColUInt(1),
                    Level = read.ColByte(2),
                    Stomach = read.ColDouble(3),
                    NoCharge = read.ColInt(4) != 0,
                };
            }

            next.Level = targetLevel;
            next.Experience = thresholds[targetLevel - 1];

            using (var update = Prepare(
                "UPDATE character_creatures SET experience=?2,level=?3 WHERE creature_uid=?1;"))
            {
                if (!update.IsValid) return false;
                update.BindInt64(1, creatureUid);
                update.BindInt64(2, next.Experience);
                update.BindInt(3, next.Level);
                if (!update.StepDone() || Changes() != 1) return false;
            }

            if (!tx.Commit()) return false;
            result = next;
            return true;
        }
    }
}
