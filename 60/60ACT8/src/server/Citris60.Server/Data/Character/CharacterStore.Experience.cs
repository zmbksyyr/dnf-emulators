namespace Citris60.Server;

/// <summary>
/// 怪物基础经验字典表种子、角色升级经验与 SP 增长、GM 等级调整及胜点奖励（对应 C++ data/character_experience.cpp 及 AddVictoryPoints）。
/// </summary>
public sealed partial class CharacterStore
{
    internal bool InitializeMonsterRewardsLocked()
    {
        // A66 Desktop/TW/taiwan_game.sql: monster_reward_ref, levels 1..99。
        // 仅补齐缺失等级行，保留已有数据库中的运维手动覆写配置。
        using var sp = Savepoint("monster_reward_seed");
        if (!sp.Ok)
            return false;

        return Exec(
                   "CREATE TABLE IF NOT EXISTS monster_reward_ref(" +
                   "level INTEGER PRIMARY KEY CHECK(level BETWEEN 1 AND 255)," +
                   "exp INTEGER NOT NULL CHECK(exp BETWEEN 0 AND 2147483647));") &&
               Exec(
                   "INSERT INTO monster_reward_ref(level,exp) VALUES " +
                   "(1,30),(2,40),(3,50),(4,60),(5,70),(6,80),(7,90),(8,100),(9,110),(10,120)," +
                   "(11,130),(12,140),(13,150),(14,160),(15,170),(16,185),(17,201),(18,218),(19,235),(20,253)," +
                   "(21,271),(22,290),(23,310),(24,330),(25,351),(26,372),(27,394),(28,417),(29,440),(30,464)," +
                   "(31,488),(32,513),(33,539),(34,565),(35,592),(36,619),(37,647),(38,676),(39,705),(40,735)," +
                   "(41,765),(42,796),(43,828),(44,860),(45,893),(46,926),(47,960),(48,995),(49,1030),(50,1066)," +
                   "(51,1102),(52,1139),(53,1177),(54,1215),(55,1254),(56,1293),(57,1333),(58,1374),(59,1415),(60,1457)," +
                   "(61,1499),(62,1542),(63,1586),(64,1630),(65,1675),(66,1720),(67,1766),(68,1813),(69,1860),(70,1908)," +
                   "(71,1956),(72,2005),(73,2055),(74,2105),(75,2156),(76,2207),(77,2259),(78,2312),(79,2365),(80,2419)," +
                   "(81,2473),(82,2528),(83,2584),(84,2640),(85,2697),(86,2754),(87,2812),(88,2871),(89,2930),(90,2990)," +
                   "(91,3050),(92,3111),(93,3173),(94,3235),(95,3298),(96,3361),(97,3425),(98,3490),(99,3555)" +
                   " ON CONFLICT(level) DO NOTHING;") &&
               sp.Release();
    }

    public bool GetMonsterRewardExp(byte level, out uint expOut)
    {
        expOut = 0;
        lock (_mutex)
        {
            if (_db is null || level == 0)
                return false;

            using var read = Prepare("SELECT exp,typeof(exp)='integer' FROM monster_reward_ref WHERE level=?1;");
            if (!read.IsValid)
                return false;

            read.BindInt(1, level);
            if (!read.StepRow() || read.ColInt(1) != 1)
                return false;

            long value = read.ColInt64(0);
            if (value < 0 || value > int.MaxValue || !read.StepDone())
                return false;

            expOut = (uint)value;
            return true;
        }
    }

    public bool AddExperience(
        long characterId,
        uint delta,
        out uint totalOut,
        IReadOnlyList<uint> thresholds,
        out byte levelOut)
    {
        lock (_mutex)
        {
            return AddExperienceLocked(characterId, delta, out totalOut, thresholds, out levelOut);
        }
    }

    internal bool AddExperienceLocked(
        long characterId,
        uint delta,
        out uint totalOut,
        IReadOnlyList<uint> thresholds,
        out byte levelOut)
    {
        totalOut = 0;
        levelOut = 0;
        if (_db is null || characterId <= 0 || thresholds is null || thresholds.Count == 0)
            return false;

        using var spGuard = Savepoint("award_experience");
        if (!spGuard.Ok)
            return false;

        using var update = Prepare(
            "UPDATE characters SET exp=exp+?2,updated_at=CURRENT_TIMESTAMP " +
            "WHERE character_id=?1 AND typeof(exp)='integer' " +
            "AND exp>=0 AND exp<=4294967295-?2;");
        if (!update.IsValid)
            return false;

        long total;
        int previousLevel;
        int job;
        int growType;
        {
            using var read = Prepare(
                "SELECT exp,level,job,grow_type,typeof(exp)='integer' FROM characters WHERE character_id=?1;");
            if (!read.IsValid)
                return false;

            read.BindInt64(1, characterId);
            if (!read.StepRow())
                return false;

            total = read.ColInt64(0);
            previousLevel = read.ColInt(1);
            job = read.ColInt(2);
            growType = read.ColInt(3);
            bool isInteger = read.ColInt(4) == 1;

            if (!isInteger ||
                total < 0 || total > uint.MaxValue ||
                previousLevel < 1 || previousLevel > byte.MaxValue ||
                job < 0 || job > byte.MaxValue ||
                growType < 0 || growType > byte.MaxValue ||
                !read.StepDone())
            {
                return false;
            }
        }

        delta = ExperienceAndFatigueRules.CappedExperienceGain((byte)previousLevel, (uint)total, delta, thresholds);
        update.BindInt64(1, characterId);
        update.BindInt64(2, delta);
        if (!update.StepDone() || Changes() != 1)
            return false;

        total += delta;
        byte level = Math.Max((byte)previousLevel, ExperienceAndFatigueRules.ExperienceLevel((uint)total, thresholds));

        if (_skillPointTable.Count > 0)
        {
            if (!CharacterGrowthAndSkillRules.SkillPointsAtExperience((uint)total - delta, thresholds, _skillPointTable, out uint before) ||
                !CharacterGrowthAndSkillRules.SkillPointsAtExperience((uint)total, thresholds, _skillPointTable, out uint after) ||
                after < before)
            {
                return false;
            }

            using var sp = Prepare(
                "UPDATE characters SET skill_points=skill_points+?2,skill_points2=skill_points2+?2 " +
                "WHERE character_id=?1 AND skill_points BETWEEN 0 AND 65535-?2 " +
                "AND skill_points2 BETWEEN 0 AND 65535-?2;");
            if (!sp.IsValid)
                return false;

            sp.BindInt64(1, characterId);
            sp.BindInt64(2, after - before);
            if (!sp.StepDone() || Changes() != 1)
                return false;
        }

        ushort growthKey = (ushort)((job << 8) | growType);
        if (level > previousLevel && _growth.ContainsKey(growthKey))
        {
            var change = new List<int>(CharacterGrowthAndSkillRules.GrowthColumns.Length);
            if (!CareerGrowthDeltaLocked((byte)job, (byte)growType, previousLevel, level, change) ||
                !ApplyLevelGrowthLocked(characterId, level - 1, level, change))
            {
                return false;
            }
        }
        else if (level > previousLevel)
        {
            DnfLog.Warn("database", $"character growth unavailable id={characterId} job={job} grow={growType} oldLevel={previousLevel} level={level}");
        }

        using (var updateLevel = Prepare("UPDATE characters SET level=?2 WHERE character_id=?1;"))
        {
            if (!updateLevel.IsValid)
                return false;
            updateLevel.BindInt64(1, characterId);
            updateLevel.BindInt(2, level);
            if (!updateLevel.StepDone() || !spGuard.Release())
                return false;
        }

        totalOut = (uint)total;
        levelOut = level;
        return true;
    }

    /// <summary>
    /// GM / 管家（巅峰模式模块1）改等级统一存储实现（s221 联动职业/技能/SP/副职业）：
    ///   升级：只把 SP 补足到该等级应得总量（已学技能不动，职业/副职业不变）；
    ///   降级（downgradeSkills 必传）：等同「遗忘河水滴」洗点——清空已学技能、SP 重置为该等级应得总量（+永久 SP 加成）、
    ///         按回退后的职业/觉醒重新发放初始技能，并清除遗忘之契约快照；职业/觉醒只允许回退
    ///         （downgradeGrow 只能为 0 或不变，downgradeAwakening 不得高于当前）；clearExpertJob=true 时清空副职业为待转职。
    ///   同级：无变化直接成功。
    /// </summary>
    public bool SetGmLevel(
        long accountId,
        long characterId,
        byte level,
        IReadOnlyList<uint> thresholds,
        IReadOnlyList<CharacterSkill>? downgradeSkills = null,
        byte downgradeGrow = byte.MaxValue,
        byte downgradeAwakening = byte.MaxValue,
        bool clearExpertJob = false,
        IReadOnlyList<ushort>? clearExpertQuests = null)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || level == 0 ||
                thresholds is null || thresholds.Count == 0 ||
                level > ExperienceAndFatigueRules.CharacterLevelLimit ||
                level > thresholds.Count + 1)
            {
                return false;
            }

            using var spGuard = Savepoint("gm_level");
            if (!spGuard.Ok)
                return false;

            uint previousExp;
            int previousLevel;
            int job;
            int growType;
            int awakeningType;
            int expertJob;
            {
                using var read = Prepare(
                    "SELECT c.exp,c.level,c.job,c.grow_type,c.awakening_type,c.expert_job FROM characters c " +
                    "JOIN accounts a ON a.account_id=c.account_id WHERE c.character_id=?1 AND a.account_id=?2 AND a.gm_enabled=1;");
                if (!read.IsValid)
                    return false;

                read.BindInt64(1, characterId);
                read.BindInt64(2, accountId);
                if (!read.StepRow())
                    return false;

                previousExp = read.ColUInt(0);
                previousLevel = read.ColInt(1);
                job = read.ColInt(2);
                growType = read.ColInt(3);
                awakeningType = read.ColInt(4);
                expertJob = read.ColInt(5);
            }

            if (job < 0 || job > byte.MaxValue || growType < 0 || growType > 4 ||
                awakeningType < 0 || awakeningType > 2 || (awakeningType > 0 && growType == 0))
            {
                return false;
            }

            if (level == previousLevel)
                return spGuard.Release();

            bool downgrade = level < previousLevel;
            int nextGrow = growType;
            int nextAwakening = awakeningType;
            if (downgrade)
            {
                if (downgradeSkills is null)
                    return false; // s221：降级必洗点，未提供初始技能集合一律拒绝
                if (downgradeGrow != byte.MaxValue) nextGrow = downgradeGrow;
                if (downgradeAwakening != byte.MaxValue) nextAwakening = downgradeAwakening;
                if (nextGrow > 4 || nextAwakening > 2 || (nextAwakening > 0 && nextGrow == 0) ||
                    nextGrow > growType || (nextGrow == growType && nextAwakening > awakeningType) ||
                    (nextGrow != growType && (nextGrow != 0 || nextAwakening != 0)))
                {
                    return false; // 只允许按等级上限回退（转职→基础职业、觉醒→未觉醒），不允许借降级升职业
                }
            }
            else if (downgradeSkills is not null || downgradeGrow != byte.MaxValue ||
                     downgradeAwakening != byte.MaxValue || clearExpertJob)
            {
                return false; // 升级只补 SP：不改职业、不洗点、不动副职业
            }

            bool careerChanged = nextGrow != growType || nextAwakening != awakeningType;
            uint nextExp = level == 1 ? 0u : thresholds[level - 2];
            if (!_growth.ContainsKey((ushort)((job << 8) | growType)) ||
                !_growth.ContainsKey((ushort)((job << 8) | nextGrow)))
            {
                return false;
            }

            if (downgrade)
            {
                // ---------- 降级：遗忘河水滴式洗点 ----------
                if (downgradeSkills.Count > 448 ||
                    !CharacterGrowthAndSkillRules.SkillPointsAtExperience(nextExp, thresholds, _skillPointTable, out uint earned))
                {
                    return false;
                }

                long permanent = 0;
                {
                    using var readPermanent = Prepare(
                        "SELECT COALESCE((SELECT SUM(amount*used_count) FROM character_permanent_items " +
                        "WHERE character_id=?1 AND effect=0),0);");
                    if (!readPermanent.IsValid)
                        return false;
                    readPermanent.BindInt64(1, characterId);
                    if (!readPermanent.StepRow())
                        return false;
                    permanent = readPermanent.ColInt64(0);
                }

                if (permanent < 0 || (ulong)earned + (ulong)permanent > ushort.MaxValue)
                    return false;

                long respecSp = earned + permanent;
                using (var reset = Prepare("UPDATE characters SET exp=?2,skill_points=?3,skill_points2=?3 WHERE character_id=?1;"))
                {
                    if (!reset.IsValid)
                        return false;
                    reset.BindInt64(1, characterId);
                    reset.BindInt64(2, nextExp);
                    reset.BindInt64(3, respecSp);
                    if (!reset.StepDone() || Changes() != 1)
                    {
                        DnfLog.Warn("database", $"SetGmLevel respec sp update failed character={characterId} level={previousLevel}->{level} sp={respecSp}");
                        return false;
                    }
                }

                using (var removeSkills = Prepare("DELETE FROM character_skills WHERE character_id=?1;"))
                using (var clearCosts = Prepare("DELETE FROM character_premium_skill_costs WHERE character_id=?1;"))
                using (var insertSkill = Prepare(
                    "INSERT INTO character_skills(character_id,tree_index,slot_index,skill_id,skill_level) VALUES(?1,?2,?3,?4,?5);"))
                {
                    if (!removeSkills.IsValid || !clearCosts.IsValid || !insertSkill.IsValid)
                        return false;

                    removeSkills.BindInt64(1, characterId);
                    clearCosts.BindInt64(1, characterId);
                    if (!removeSkills.StepDone() || !clearCosts.StepDone())
                        return false;

                    bool[,] ids = new bool[2, 256];
                    foreach (CharacterSkill skill in downgradeSkills)
                    {
                        if (skill.Tree > 1 || skill.Slot >= 222 || skill.Level == 0 || ids[skill.Tree, skill.SkillId])
                            return false;

                        ids[skill.Tree, skill.SkillId] = true;
                        insertSkill.Reset();
                        insertSkill.BindInt64(1, characterId);
                        insertSkill.BindInt(2, skill.Tree);
                        insertSkill.BindInt(3, skill.Slot);
                        insertSkill.BindInt(4, skill.SkillId);
                        insertSkill.BindInt(5, skill.Level);
                        if (!insertSkill.StepDone())
                            return false;
                    }
                }

                // 洗点后旧的遗忘之契约快照已不适用（与消耗遗忘河水滴时同口径清除）
                if (!ClearLetheSnapshotLocked(characterId))
                    return false;

                if (clearExpertJob && expertJob != 0)
                {
                    // 副职业需 60 级才能持有：降级后清空为待转职（同 GiveupExpertJob 的字段口径，不扣手续费、不加放弃次数）
                    using (var clearExpert = Prepare(
                        "UPDATE characters SET expert_job=0,expert_exp=0,expert_machine_level=1,expert_endurance=0," +
                        "expert_revision=expert_revision+1 WHERE character_id=?1 AND expert_job=?2;"))
                    {
                        if (!clearExpert.IsValid)
                            return false;
                        clearExpert.BindInt64(1, characterId);
                        clearExpert.BindInt(2, expertJob);
                        if (!clearExpert.StepDone() || Changes() != 1)
                            return false;
                    }

                    using (var recipes = Prepare("DELETE FROM character_expert_recipes WHERE character_id=?1;"))
                    {
                        if (!recipes.IsValid)
                            return false;
                        recipes.BindInt64(1, characterId);
                        if (!recipes.StepDone())
                            return false;
                    }

                    if (clearExpertQuests is { Count: > 0 })
                    {
                        using var quest = Prepare("DELETE FROM character_completed_quests WHERE character_id=?1 AND quest_id=?2;");
                        if (!quest.IsValid)
                            return false;
                        foreach (ushort questId in clearExpertQuests)
                        {
                            quest.Reset();
                            quest.BindInt64(1, characterId);
                            quest.BindInt(2, questId);
                            if (!quest.StepDone())
                                return false;
                        }
                    }
                }
            }
            else
            {
                // ---------- 升级：只补足 SP 差额（已学技能、加点不受影响） ----------
                if (!CharacterGrowthAndSkillRules.SkillPointsAtExperience(previousExp, thresholds, _skillPointTable, out uint before) ||
                    !CharacterGrowthAndSkillRules.SkillPointsAtExperience(nextExp, thresholds, _skillPointTable, out uint after))
                {
                    return false;
                }

                // s213：降级（内辅/GM 把等级往回调，如 60→59）时 SP 回收量可能大于剩余可用 SP（已加点花掉），
                // 原 SQL 的 BETWEEN 0 AND 65535 会让 UPDATE 命中 0 行、整次改级失败；现改为不足时扣到 0，上限仍守 65535。
                long spDelta = (long)after - before;
                using (var update = Prepare(
                    "UPDATE characters SET exp=?2," +
                    "skill_points=CASE WHEN skill_points+?3<0 THEN 0 ELSE skill_points+?3 END," +
                    "skill_points2=CASE WHEN skill_points2+?3<0 THEN 0 ELSE skill_points2+?3 END " +
                    "WHERE character_id=?1 AND skill_points+?3<=65535 AND skill_points2+?3<=65535;"))
                {
                    if (!update.IsValid)
                        return false;

                    update.BindInt64(1, characterId);
                    update.BindInt64(2, nextExp);
                    update.BindInt64(3, spDelta);
                    if (!update.StepDone() || Changes() != 1)
                    {
                        DnfLog.Warn("database", $"SetGmLevel sp update failed character={characterId} level={previousLevel}->{level} spDelta={spDelta}");
                        return false;
                    }
                }
            }

            if (careerChanged)
            {
                using (var grow = Prepare(
                    "UPDATE characters SET grow_type=?2,awakening_type=?3 WHERE character_id=?1 AND grow_type=?4 AND awakening_type=?5;"))
                {
                    if (!grow.IsValid)
                        return false;
                    grow.BindInt64(1, characterId);
                    grow.BindInt(2, nextGrow);
                    grow.BindInt(3, nextAwakening);
                    grow.BindInt(4, growType);
                    grow.BindInt(5, awakeningType);
                    if (!grow.StepDone() || Changes() != 1)
                    {
                        DnfLog.Warn("database", $"SetGmLevel career update failed character={characterId} grow={growType}->{nextGrow} awaken={awakeningType}->{nextAwakening}");
                        return false;
                    }
                }

                // 先把「当前等级」下旧职业分支的累计属性成长换成新分支（与 GmChangeCareer 同口径）
                var oldGrowth = new List<int>(CharacterGrowthAndSkillRules.GrowthColumns.Length);
                var newGrowth = new List<int>(CharacterGrowthAndSkillRules.GrowthColumns.Length);
                if (!CareerGrowthDeltaLocked((byte)job, (byte)growType, 1, previousLevel, oldGrowth) ||
                    !CareerGrowthDeltaLocked((byte)job, (byte)nextGrow, 1, previousLevel, newGrowth) ||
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

                if (!ApplyLevelGrowthLocked(characterId, previousLevel - 1, previousLevel, newGrowth))
                {
                    DnfLog.Warn("database", $"SetGmLevel career growth apply failed character={characterId} job={job} grow={growType}->{nextGrow} level={previousLevel}");
                    return false;
                }
            }

            var change = new List<int>(CharacterGrowthAndSkillRules.GrowthColumns.Length);
            if (!CareerGrowthDeltaLocked((byte)job, (byte)nextGrow, previousLevel, level, change))
            {
                DnfLog.Warn("database", $"SetGmLevel career growth delta failed character={characterId} job={job} grow={nextGrow} {previousLevel}->{level}");
                return false;
            }
            if (!ApplyLevelGrowthLocked(characterId, level - 1, level, change))
            {
                DnfLog.Warn("database", $"SetGmLevel apply level growth failed character={characterId} job={job} grow={nextGrow} {previousLevel}->{level}");
                return false;
            }

            return spGuard.Release();
        }
    }

    public bool AddVictoryPoints(long characterId, uint amount, out uint total)
    {
        total = 0;
        lock (_mutex)
        {
            if (_db is null || amount == 0 || amount > int.MaxValue)
                return false;

            using var update = Prepare(
                "UPDATE characters SET win_points=win_points+?2 WHERE character_id=?1 " +
                "AND win_points<=2147483647-?2 RETURNING win_points;");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, characterId);
            update.BindInt64(2, amount);
            if (!update.StepRow())
                return false;

            uint value = update.ColUInt(0);
            if (!update.StepDone())
                return false;

            total = value;
            return true;
        }
    }
}
