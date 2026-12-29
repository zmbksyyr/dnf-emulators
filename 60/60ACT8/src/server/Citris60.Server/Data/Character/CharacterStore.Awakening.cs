using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 角色觉醒交付、副职业就职与 GM 一键转职/觉醒重建（对应 C++ data/character_awakening.cpp、GmChangeCareer 及 ApplyExpertJobLocked）。
/// </summary>
public sealed partial class CharacterStore
{
    public bool GmChangeCareer(
        long accountId,
        long characterId,
        byte ownJob,
        byte targetGrow,
        byte targetAwakening,
        IReadOnlyList<CharacterSkill> skills,
        IReadOnlyList<uint> thresholds)
    {
        if (skills is null || thresholds is null)
            return false;

        lock (_mutex)
        {
            // 合法性校验：分支 0..4；觉醒 0..2 且觉醒必须已转职（grow > 0）。job 自身不变。
            if (_db is null || accountId <= 0 || characterId <= 0 ||
                targetGrow > 4 || targetAwakening > 2 ||
                (targetAwakening > 0 && targetGrow == 0))
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            int previousGrow;
            int previousAwakening;
            int level;
            uint exp;
            long permanent;
            {
                using var read = Prepare(
                    "SELECT c.grow_type,c.awakening_type,c.level,c.exp," +
                    "COALESCE((SELECT SUM(amount*used_count) FROM character_permanent_items " +
                    "WHERE character_id=c.character_id AND effect=0),0) FROM characters c " +
                    "JOIN accounts a ON a.account_id=c.account_id WHERE c.character_id=?1 AND c.account_id=?2 " +
                    "AND c.job=?3 AND a.gm_enabled=1;");
                if (!read.IsValid)
                    return false;

                read.BindInt64(1, characterId);
                read.BindInt64(2, accountId);
                read.BindInt(3, ownJob);
                if (!read.StepRow())
                    return false;

                previousGrow = read.ColInt(0);
                previousAwakening = read.ColInt(1);
                level = read.ColInt(2);
                exp = read.ColUInt(3);
                permanent = read.ColInt64(4);
            }

            if (previousGrow == targetGrow && previousAwakening == targetAwakening)
                return false;
            if (level < 1 || permanent < 0 || skills.Count > 448)
                return false;

            // 将当前分支在当前等级的累计属性成长替换为目标分支的累计属性成长差额。
            var oldGrowth = new List<int>(CharacterGrowthAndSkillRules.GrowthColumns.Length);
            var newGrowth = new List<int>(CharacterGrowthAndSkillRules.GrowthColumns.Length);
            if (!CareerGrowthDeltaLocked(ownJob, (byte)previousGrow, 1, level, oldGrowth) ||
                !CareerGrowthDeltaLocked(ownJob, targetGrow, 1, level, newGrowth) ||
                oldGrowth.Count != newGrowth.Count)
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

            using (var grow = Prepare("UPDATE characters SET grow_type=?2,awakening_type=?3 WHERE character_id=?1;"))
            {
                if (!grow.IsValid)
                    return false;
                grow.BindInt64(1, characterId);
                grow.BindInt(2, targetGrow);
                grow.BindInt(3, targetAwakening);
                if (!grow.StepDone() || Changes() != 1)
                    return false;
            }

            // 按当前经验应得 SP + 永久属性任务/药水加成重算总 SP，并整套重建技能表。
            if (!CharacterGrowthAndSkillRules.SkillPointsAtExperience(exp, thresholds, _skillPointTable, out uint earned) ||
                (ulong)earned + (ulong)permanent > ushort.MaxValue)
            {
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
            clearPremium.BindInt64(1, characterId);
            if (!points.StepDone() || !remove.StepDone() || !clearPremium.StepDone())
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

            return tx.Commit();
        }
    }

    internal bool ApplyAwakeningLocked(long characterId, QuestCareerChange change)
    {
        if (change is null ||
            change.RewardType != 2 ||
            change.PreviousGrow == 0 || change.PreviousGrow > 4 ||
            change.PreviousAwakening >= 2 ||
            change.TargetGrow != change.PreviousAwakening + 1)
        {
            return false;
        }

        using (var update = Prepare(
            "UPDATE characters SET awakening_type=?5 WHERE character_id=?1 AND account_id=?2 " +
            "AND job=?3 AND grow_type=?4 AND awakening_type=?6;"))
        {
            if (!update.IsValid)
                return false;
            update.BindInt64(1, characterId);
            update.BindInt64(2, change.AccountId);
            update.BindInt(3, change.Job);
            update.BindInt(4, change.PreviousGrow);
            update.BindInt(5, change.TargetGrow);
            update.BindInt(6, change.PreviousAwakening);
            if (!update.StepDone() || Changes() != 1)
                return false;
        }

        return GrantSkillsLocked(characterId, change.Skills);
    }

    internal bool ApplyExpertJobLocked(long characterId, QuestCareerChange change)
    {
        if (change is null ||
            change.RewardType != 20 ||
            change.TargetGrow == 0 || change.TargetGrow > 4 ||
            change.Skills.Count == 0 ||
            change.InitialEndurance > int.MaxValue)
        {
            return false;
        }

        using (var update = Prepare(
            "UPDATE characters SET expert_job=?4,expert_exp=0,expert_revision=expert_revision+1," +
            "expert_machine_level=1,expert_endurance=?5 WHERE character_id=?1 AND account_id=?2 AND job=?3 AND expert_job=0;"))
        {
            if (!update.IsValid)
                return false;
            update.BindInt64(1, characterId);
            update.BindInt64(2, change.AccountId);
            update.BindInt(3, change.Job);
            update.BindInt(4, change.TargetGrow);
            update.BindInt64(5, change.InitialEndurance);
            if (!update.StepDone() || Changes() != 1)
                return false;
        }

        return GrantSkillsLocked(characterId, change.Skills);
    }
}
