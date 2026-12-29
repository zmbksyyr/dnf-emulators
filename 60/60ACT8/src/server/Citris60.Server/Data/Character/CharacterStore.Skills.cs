using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 角色技能学习、双天赋切换、技能槽位移动、转职/觉醒技能合并发放、GM 技能设置与洗点重置（对应 C++ data/character_skills.cpp 与重置部分）。
/// </summary>
public sealed partial class CharacterStore
{
    public bool ChangeSkillStyle(long accountId, long characterId, byte expected)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || expected > 1)
                return false;

            // A66 command 264 携带当前生效树编号，先比对再翻转，防止重放请求二次切换。
            using var change = Prepare(
                "UPDATE characters SET skill_style=1-skill_style " +
                "WHERE account_id=?1 AND character_id=?2 AND skill_style=?3;");
            if (!change.IsValid)
                return false;

            change.BindInt64(1, accountId);
            change.BindInt64(2, characterId);
            change.BindInt(3, expected);
            return change.StepDone() && Changes() == 1;
        }
    }

    public bool LearnSkill(
        long characterId,
        CharacterSkill skill,
        byte previousLevel,
        ushort cost,
        out ushort remainingSp,
        ushort requiredLevel = 0,
        ushort allowance = 0)
    {
        remainingSp = 0;
        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || skill.Tree >= 2 || skill.Slot >= 222 ||
                skill.Level == 0 || skill.Level != (uint)previousLevel + 1)
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            bool premiumRank = false;
            if (requiredLevel != 0)
            {
                using var eligibility = Prepare(
                    "SELECT c.level,COALESCE(p.expires_at,0) FROM characters c " +
                    "LEFT JOIN account_premiums p ON p.account_id=c.account_id AND p.service_id=27 WHERE c.character_id=?1;");
                if (!eligibility.IsValid)
                    return false;

                eligibility.BindInt64(1, characterId);
                if (!eligibility.StepRow())
                    return false;

                int level = eligibility.ColInt(0);
                long expiresAt = eligibility.ColInt64(1);
                premiumRank = level < requiredLevel;
                if (premiumRank &&
                    (allowance == 0 || requiredLevel > level + allowance ||
                     expiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                {
                    return false;
                }
            }

            string column = skill.Tree == 0 ? "skill_points" : "skill_points2";
            using (var charge = Prepare($"UPDATE characters SET {column}={column}-?2 WHERE character_id=?1 AND {column}>=?2;"))
            using (var change = Prepare(previousLevel == 0
                ? "INSERT INTO character_skills(character_id,tree_index,slot_index,skill_id,skill_level) " +
                  "SELECT ?1,?2,?3,?4,?5 WHERE NOT EXISTS(SELECT 1 FROM character_skills " +
                  "WHERE character_id=?1 AND tree_index=?2 AND skill_id=?4);"
                : "UPDATE character_skills SET skill_level=?5 WHERE character_id=?1 AND tree_index=?2 " +
                  "AND slot_index=?3 AND skill_id=?4 AND skill_level=?6;"))
            {
                if (!charge.IsValid || !change.IsValid)
                    return false;

                charge.BindInt64(1, characterId);
                charge.BindInt(2, cost);
                if (!charge.StepDone() || Changes() != 1)
                    return false;

                change.BindInt64(1, characterId);
                change.BindInt(2, skill.Tree);
                change.BindInt(3, skill.Slot);
                change.BindInt(4, skill.SkillId);
                change.BindInt(5, skill.Level);
                if (previousLevel != 0)
                    change.BindInt(6, previousLevel);

                if (!change.StepDone() || Changes() != 1)
                    return false;
            }

            if (premiumRank)
            {
                using var ledger = Prepare(
                    "INSERT INTO character_premium_skill_costs " +
                    "(character_id,tree_index,skill_id,skill_level,required_level,sp_cost) VALUES(?1,?2,?3,?4,?5,?6);");
                if (!ledger.IsValid)
                    return false;

                ledger.BindInt64(1, characterId);
                ledger.BindInt(2, skill.Tree);
                ledger.BindInt(3, skill.SkillId);
                ledger.BindInt(4, skill.Level);
                ledger.BindInt(5, requiredLevel);
                ledger.BindInt(6, cost);
                if (!ledger.StepDone())
                    return false;
            }

            int points;
            using (var read = Prepare($"SELECT {column} FROM characters WHERE character_id=?1;"))
            {
                if (!read.IsValid)
                    return false;
                read.BindInt64(1, characterId);
                if (!read.StepRow())
                    return false;
                points = read.ColInt(0);
            }

            if (points < 0 || points > ushort.MaxValue || !tx.Commit())
                return false;

            remainingSp = (ushort)points;
            return true;
        }
    }

    public bool MoveSkillSlot(long characterId, byte tree, byte from, byte to)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || tree >= 2 || from >= 222 || to >= 222)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            bool source = false;
            bool destination = false;
            {
                using var read = Prepare(
                    "SELECT slot_index FROM character_skills WHERE character_id=?1 AND tree_index=?2 " +
                    "AND slot_index IN(?3,?4);");
                if (!read.IsValid)
                    return false;

                read.BindInt64(1, characterId);
                read.BindInt(2, tree);
                read.BindInt(3, from);
                read.BindInt(4, to);

                int status;
                while ((status = read.Step()) == raw.SQLITE_ROW)
                {
                    int slot = read.ColInt(0);
                    source = source || slot == from;
                    destination = destination || slot == to;
                }

                if (status != raw.SQLITE_DONE || (!source && !destination))
                    return false;
            }

            if (from == to)
                return tx.Commit();

            using var move = Prepare(
                "UPDATE character_skills SET slot_index=?1 " +
                "WHERE character_id=?2 AND tree_index=?3 AND slot_index=?4;");
            if (!move.IsValid)
                return false;

            bool UpdateSlot(int newSlot, int oldSlot)
            {
                move.Reset();
                move.BindInt(1, newSlot);
                move.BindInt64(2, characterId);
                move.BindInt(3, tree);
                move.BindInt(4, oldSlot);
                return move.StepDone() && Changes() == 1;
            }

            // A66 SkillSlot::skill_move 支持任意一端为空的技能槽交换。
            bool moved = source
                ? UpdateSlot(-1, from) && (!destination || UpdateSlot(from, to)) && UpdateSlot(to, -1)
                : UpdateSlot(from, to);

            return moved && tx.Commit();
        }
    }

    internal bool GrantSkillsLocked(long characterId, List<CharacterSkill> grants)
    {
        if (grants is null)
            return false;

        var current = new CharacterRecord();
        if (!ReadSkills(characterId, current))
            return false;

        if (!CharacterGrowthAndSkillRules.MergeGrantedSkills(current.Skills, grants, out List<CharacterSkill> updates))
            return false;

        using var write = Prepare(
            "INSERT INTO character_skills(character_id,tree_index,slot_index,skill_id,skill_level) " +
            "VALUES(?1,?2,?3,?4,?5) ON CONFLICT(character_id,tree_index,slot_index) DO UPDATE SET " +
            "skill_level=excluded.skill_level WHERE skill_id=excluded.skill_id;");
        if (!write.IsValid)
            return false;

        foreach (CharacterSkill skill in updates)
        {
            write.Reset();
            write.BindInt64(1, characterId);
            write.BindInt(2, skill.Tree);
            write.BindInt(3, skill.Slot);
            write.BindInt(4, skill.SkillId);
            write.BindInt(5, skill.Level);
            if (!write.StepDone() || Changes() != 1)
                return false;
        }

        grants.Clear();
        grants.AddRange(updates);
        return true;
    }

    public bool SetGmSkill(long accountId, long characterId, CharacterRecord expected, CharacterSkill skill)
    {
        if (expected is null)
            return false;

        lock (_mutex)
        {
            if (_db is null || characterId != expected.CharacterId || skill.Tree > 1 || skill.Slot >= 222)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            {
                using var owner = Prepare(
                    "SELECT 1 FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                    "WHERE c.character_id=?1 AND c.account_id=?2 AND c.job=?3 AND c.grow_type=?4 AND a.gm_enabled=1;");
                if (!owner.IsValid)
                    return false;
                owner.BindInt64(1, characterId);
                owner.BindInt64(2, accountId);
                owner.BindInt(3, expected.Job);
                owner.BindInt(4, expected.GrowType);
                if (!owner.StepRow())
                    return false;
            }

            var current = new CharacterRecord();
            if (!ReadSkills(characterId, current) || current.Skills.Count != expected.Skills.Count)
                return false;

            for (int i = 0; i < current.Skills.Count; i++)
            {
                CharacterSkill a = current.Skills[i];
                CharacterSkill b = expected.Skills[i];
                if (a.Tree != b.Tree || a.Slot != b.Slot || a.SkillId != b.SkillId || a.Level != b.Level)
                    return false;
            }

            using (var remove = Prepare(
                "DELETE FROM character_skills WHERE character_id=?1 AND tree_index=?2 AND skill_id=?3 AND ?4=0;"))
            {
                if (!remove.IsValid)
                    return false;
                remove.BindInt64(1, characterId);
                remove.BindInt(2, skill.Tree);
                remove.BindInt(3, skill.SkillId);
                remove.BindInt(4, skill.Level);
                if (!remove.StepDone())
                    return false;
            }

            using (var clearPremiumCosts = Prepare(
                "DELETE FROM character_premium_skill_costs " +
                "WHERE character_id=?1 AND tree_index=?2 AND skill_id=?3 AND skill_level>?4;"))
            {
                if (!clearPremiumCosts.IsValid)
                    return false;
                clearPremiumCosts.BindInt64(1, characterId);
                clearPremiumCosts.BindInt(2, skill.Tree);
                clearPremiumCosts.BindInt(3, skill.SkillId);
                clearPremiumCosts.BindInt(4, skill.Level);
                if (!clearPremiumCosts.StepDone())
                    return false;
            }

            if (skill.Level != 0)
            {
                using var insert = Prepare(
                    "INSERT INTO character_skills(character_id,tree_index,slot_index,skill_id,skill_level) VALUES(?1,?2,?3,?4,?5) " +
                    "ON CONFLICT(character_id,tree_index,slot_index) DO UPDATE SET skill_level=excluded.skill_level " +
                    "WHERE skill_id=excluded.skill_id;");
                if (!insert.IsValid)
                    return false;
                insert.BindInt64(1, characterId);
                insert.BindInt(2, skill.Tree);
                insert.BindInt(3, skill.Slot);
                insert.BindInt(4, skill.SkillId);
                insert.BindInt(5, skill.Level);
                if (!insert.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }

    public bool ResetCharacterSkills(
        long accountId,
        long characterId,
        byte expectedJob,
        byte expectedGrow,
        IReadOnlyList<CharacterSkill> skills,
        IReadOnlyList<uint> thresholds,
        CharacterItem? consumed = null,
        byte targetGrow = byte.MaxValue)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            {
                using var allowed = Prepare(
                    "SELECT 1 FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                    "WHERE c.character_id=?1 AND c.account_id=?2 AND (a.gm_enabled=1 OR ?3=1);");
                if (!allowed.IsValid)
                    return false;
                allowed.BindInt64(1, characterId);
                allowed.BindInt64(2, accountId);
                allowed.BindInt(3, consumed is not null ? 1 : 0);
                if (!allowed.StepRow())
                    return false;
            }

            if (!ResetCharacterSkillsLocked(accountId, characterId, expectedJob, expectedGrow, skills, thresholds, consumed, targetGrow))
                return false;

            return tx.Commit();
        }
    }

    internal bool ResetCharacterSkillsLocked(
        long accountId,
        long characterId,
        byte expectedJob,
        byte expectedGrow,
        IReadOnlyList<CharacterSkill> skills,
        IReadOnlyList<uint> thresholds,
        CharacterItem? consumed,
        byte targetGrow)
    {
        if (skills is null || thresholds is null)
            return false;

        uint exp;
        long permanent;
        int level;
        {
            using var read = Prepare(
                "SELECT exp,COALESCE((SELECT SUM(amount*used_count) FROM character_permanent_items " +
                "WHERE character_id=c.character_id AND effect=0),0),level FROM characters c " +
                "JOIN accounts a ON a.account_id=c.account_id WHERE c.character_id=?1 AND c.account_id=?2 " +
                "AND c.job=?3 AND c.grow_type=?4;");
            if (!read.IsValid)
                return false;

            read.BindInt64(1, characterId);
            read.BindInt64(2, accountId);
            read.BindInt(3, expectedJob);
            read.BindInt(4, expectedGrow);
            if (!read.StepRow())
                return false;

            exp = read.ColUInt(0);
            permanent = read.ColInt64(1);
            level = read.ColInt(2);
        }

        if (!CharacterGrowthAndSkillRules.SkillPointsAtExperience(exp, thresholds, _skillPointTable, out uint earned))
            return false;

        if (permanent < 0 || (ulong)earned + (ulong)permanent > ushort.MaxValue)
            return false;

        if (targetGrow != byte.MaxValue && targetGrow != expectedGrow)
        {
            if (consumed is not null || targetGrow > 4)
                return false;

            var oldGrowth = new List<int>(CharacterGrowthAndSkillRules.GrowthColumns.Length);
            var newGrowth = new List<int>(CharacterGrowthAndSkillRules.GrowthColumns.Length);
            if (!CareerGrowthDeltaLocked(expectedJob, expectedGrow, 1, level, oldGrowth) ||
                !CareerGrowthDeltaLocked(expectedJob, targetGrow, 1, level, newGrowth))
            {
                return false;
            }

            for (int i = 0; i < newGrowth.Count; i++)
            {
                long value = (long)newGrowth[i] - oldGrowth[i];
                if (value < int.MinValue || value > int.MaxValue)
                    return false;
                newGrowth[i] = (int)value;
            }

            if (!ApplyLevelGrowthLocked(characterId, level - 1, level, newGrowth))
                return false;

            using var grow = Prepare("UPDATE characters SET grow_type=?2,awakening_type=0 WHERE character_id=?1;");
            if (!grow.IsValid)
                return false;
            grow.BindInt64(1, characterId);
            grow.BindInt(2, targetGrow);
            if (!grow.StepDone())
                return false;
        }

        using var points = Prepare("UPDATE characters SET skill_points=?2,skill_points2=?2 WHERE character_id=?1;");
        using var remove = Prepare("DELETE FROM character_skills WHERE character_id=?1;");
        using var insert = Prepare(
            "INSERT INTO character_skills(character_id,tree_index,slot_index,skill_id,skill_level) " +
            "VALUES(?1,?2,?3,?4,?5);");
        using var clearPremium = Prepare("DELETE FROM character_premium_skill_costs WHERE character_id=?1;");

        if (!points.IsValid || !remove.IsValid || !insert.IsValid || !clearPremium.IsValid)
            return false;

        points.BindInt64(1, characterId);
        points.BindInt64(2, earned + permanent);
        remove.BindInt64(1, characterId);
        if (!points.StepDone() || !remove.StepDone())
            return false;

        clearPremium.BindInt64(1, characterId);
        if (!clearPremium.StepDone())
            return false;

        bool[,] ids = new bool[2, 256];
        foreach (CharacterSkill skill in skills)
        {
            if (skill.Tree > 1 || skill.Slot >= 222 || skill.Level == 0 || ids[skill.Tree, skill.SkillId])
                return false;

            ids[skill.Tree, skill.SkillId] = true;
            insert.Reset();
            insert.BindInt64(1, characterId);
            insert.BindInt(2, skill.Tree);
            insert.BindInt(3, skill.Slot);
            insert.BindInt(4, skill.SkillId);
            insert.BindInt(5, skill.Level);
            if (!insert.StepDone())
                return false;
        }

        if (consumed is not null &&
            (consumed.Space != 0 ||
             consumed.SlotIndex > ushort.MaxValue ||
             !ConsumeStackLocked(characterId, (ushort)consumed.SlotIndex, consumed.ItemKey, consumed.ItemCount)))
        {
            return false;
        }

        if ((consumed is not null || (targetGrow != byte.MaxValue && targetGrow != expectedGrow)) &&
            !ClearLetheSnapshotLocked(characterId))
        {
            return false;
        }

        return true;
    }
}
