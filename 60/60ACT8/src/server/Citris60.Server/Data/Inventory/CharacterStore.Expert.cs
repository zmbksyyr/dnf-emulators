using SQLitePCL;

namespace Citris60.Server;

public sealed partial class CharacterStore
{
    // ---------------- data/expert_store.cpp ----------------

    /// <summary>
    /// 已持锁状态下读取角色已学习的副职业配方列表（对应 expert_store.cpp ReadExpertRecipesLocked）。
    /// </summary>
    internal bool ReadExpertRecipesLocked(long characterId, List<uint> recipes)
    {
        ArgumentNullException.ThrowIfNull(recipes);

        using var read = Prepare("SELECT recipe_id FROM character_expert_recipes WHERE character_id=?1 ORDER BY recipe_id;");
        if (!read.IsValid)
            return false;

        read.BindInt64(1, characterId);
        var rows = new List<uint>();
        int status;
        while ((status = read.Step()) == raw.SQLITE_ROW)
        {
            if (rows.Count >= byte.MaxValue)
                return false;
            rows.Add(read.ColUInt(0));
        }

        if (status != raw.SQLITE_DONE)
            return false;

        recipes.Clear();
        recipes.AddRange(rows);
        return true;
    }

    /// <summary>
    /// 校验归属权并读取角色已学习的副职业配方列表（对应 expert_store.cpp ExpertRecipes）。
    /// </summary>
    public bool ExpertRecipes(long accountId, long characterId, List<uint> recipes)
    {
        ArgumentNullException.ThrowIfNull(recipes);

        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0)
                return false;

            using var owner = Prepare("SELECT 1 FROM characters WHERE character_id=?1 AND account_id=?2;");
            if (!owner.IsValid)
                return false;

            owner.BindInt64(1, characterId);
            owner.BindInt64(2, accountId);
            return owner.StepRow() && ReadExpertRecipesLocked(characterId, recipes);
        }
    }

    /// <summary>
    /// 已持锁状态下提交副职业分解机磨损、附魔师附魔、配方学习/校验及熟练度与被动技能晋升（对应 expert_store.cpp CommitExpertTradeLocked）。
    /// </summary>
    internal bool CommitExpertTradeLocked(long characterId, ExpertTrade trade)
    {
        bool clampingOverCap = trade is not null &&
                               trade.ExperienceCap > 0 &&
                               trade.PreviousExperience > trade.ExperienceCap &&
                               trade.Experience == trade.ExperienceCap;
        if (trade is null ||
            trade.Job == 0 ||
            trade.Job > 4 ||
            (!trade.Disjoint && trade.Recipe == 0) ||
            trade.Recipe > int.MaxValue ||
            (!clampingOverCap && trade.Experience < trade.PreviousExperience) ||
            trade.Experience > int.MaxValue ||
            trade.Revision >= int.MaxValue ||
            (trade.Learn && !clampingOverCap && trade.Experience != trade.PreviousExperience))
        {
            return false;
        }

        if (trade.Disjoint)
        {
            if (trade.Job != 3 ||
                trade.Learn ||
                trade.Enchant ||
                trade.Recipe != 0 ||
                trade.MachineLevel == 0 ||
                trade.PreviousEndurance == 0 ||
                trade.Endurance >= trade.PreviousEndurance)
            {
                return false;
            }

            using var wear = Prepare(
                "UPDATE characters SET expert_endurance=?4 WHERE character_id=?1 AND expert_job=3 " +
                "AND expert_machine_level=?2 AND expert_endurance=?3 AND expert_revision=?5;");
            if (!wear.IsValid)
                return false;

            wear.BindInt64(1, characterId);
            wear.BindInt64(2, trade.MachineLevel);
            wear.BindInt64(3, trade.PreviousEndurance);
            wear.BindInt64(4, trade.Endurance);
            wear.BindInt64(5, trade.Revision);

            if (!wear.StepDone() || Changes() != 1)
                return false;
        }

        if (trade.Enchant)
        {
            CharacterItem item = trade.Equipment;
            bool validEquipSlot = item is not null &&
                                  ((item.Space == 0 && item.SlotIndex is >= 3 and <= 231) ||
                                   (item.Space == 3 && item.SlotIndex <= 22));
            if (item is null ||
                trade.Job != 1 ||
                trade.Learn ||
                !validEquipSlot ||
                item.ItemCount == 0 ||
                item.CreatureUid != 0 ||
                trade.EnchantCard > int.MaxValue ||
                (trade.EnchantCard == 0 && !clampingOverCap && trade.Experience != trade.PreviousExperience))
            {
                return false;
            }

            using var enchant = Prepare(
                "UPDATE character_items SET enchant_card=?12 WHERE character_id=?1 AND item_space=?13 " +
                "AND slot_index=?2 AND item_key=?3 AND item_count=?11 AND durability=?4 AND enhance_type=?5 AND enhance_value=?6 " +
                "AND sealed=?7 AND item_attr=?8 AND expires_at=?9 AND creature_uid=0 AND enchant_card=?10 " +
                "AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER));");
            if (!enchant.IsValid)
                return false;

            ReadOnlySpan<long> values =
            [
                characterId,
                item.SlotIndex,
                item.ItemKey,
                item.Durability,
                item.EnhanceType,
                item.EnhanceValue,
                item.Sealed ? 1L : 0L,
                item.ItemAttr,
                item.ExpiresAt,
                item.EnchantCard,
                item.ItemCount,
                trade.EnchantCard != 0 ? trade.EnchantCard : item.EnchantCard,
                item.Space,
            ];

            for (int i = 0; i < values.Length; i++)
                enchant.BindInt64(i + 1, values[i]);

            if (!enchant.StepDone() || Changes() != 1)
                return false;
        }

        using (var update = Prepare(
            "UPDATE characters SET expert_exp=?5,expert_revision=expert_revision+1 " +
            "WHERE character_id=?1 AND expert_job=?2 AND expert_exp=?3 AND expert_revision=?4;"))
        {
            if (!update.IsValid)
                return false;

            update.BindInt64(1, characterId);
            update.BindInt(2, trade.Job);
            update.BindInt64(3, trade.PreviousExperience);
            update.BindInt64(4, trade.Revision);
            update.BindInt64(5, trade.Experience);

            if (!update.StepDone() || Changes() != 1)
                return false;
        }

        if (trade.Disjoint || (trade.Enchant && trade.DirectCardEnchant))
            return trade.Skills.Count == 0 || GrantSkillsLocked(characterId, trade.Skills);

        using (var recipe = Prepare(trade.Learn
            ? "INSERT INTO character_expert_recipes(character_id,recipe_id) SELECT ?1,?2 WHERE " +
              "(SELECT COUNT(*) FROM character_expert_recipes WHERE character_id=?1)<255;"
            : "SELECT 1 FROM character_expert_recipes WHERE character_id=?1 AND recipe_id=?2;"))
        {
            if (!recipe.IsValid)
                return false;

            recipe.BindInt64(1, characterId);
            recipe.BindInt64(2, trade.Recipe);

            if (trade.Learn)
            {
                if (!recipe.StepDone() || Changes() != 1)
                    return false;
            }
            else if (!recipe.StepRow())
            {
                return false;
            }
        }

        return trade.Skills.Count == 0 || GrantSkillsLocked(characterId, trade.Skills);
    }

    /// <summary>
    /// 跨玩家使用他人分解机执行付费分解：在单一 SQLite 写事务内原子完成买家扣装备/扣手续费/发晶体、摊主入账手续费及磨损/熟练度更新。
    /// 返回 0 表示成功，4 表示买家背包已满，10 表示摊主金币达上限，19/21 表示状态失效或金币不足。
    /// </summary>
    public byte DisjointAtPlayerShop(
        long customerAccountId,
        long customerCharacterId,
        CharacterItem item,
        IReadOnlyList<QuestItemGrant> grants,
        uint fee,
        long sellerAccountId,
        long sellerCharacterId,
        uint sellerGoldLimit,
        ExpertTrade sellerExpert,
        List<CharacterItem> delivered,
        List<CharacterItem> consumed,
        out uint customerUpdatedGold,
        out uint sellerUpdatedGold)
    {
        customerUpdatedGold = 0;
        sellerUpdatedGold = 0;

        if (customerAccountId <= 0 ||
            customerCharacterId <= 0 ||
            sellerAccountId <= 0 ||
            sellerCharacterId <= 0 ||
            customerCharacterId == sellerCharacterId ||
            item is null ||
            grants is null ||
            grants.Count == 0 ||
            fee > int.MaxValue ||
            sellerGoldLimit > int.MaxValue ||
            sellerExpert is null ||
            !sellerExpert.Disjoint)
        {
            return 19;
        }

        lock (_mutex)
        {
            if (_db is null)
                return 19;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 19;

            // 先校验摊主金币上限，避免买家物品无谓操作；若超限直接返回 10 触发收摊通知
            using (var checkSeller = Prepare("SELECT gold FROM characters WHERE character_id=?1 AND account_id=?2;"))
            {
                if (!checkSeller.IsValid)
                    return 19;
                checkSeller.BindInt64(1, sellerCharacterId);
                checkSeller.BindInt64(2, sellerAccountId);
                if (!checkSeller.StepRow())
                    return 19;

                ulong projected = (ulong)checkSeller.ColUInt(0) + fee;
                if (fee > 0 && projected > sellerGoldLimit)
                    return 10;
            }

            var customerOwner = new AccountTrade { AccountId = customerAccountId };
            StoreItemResult buyerStatus = TradeItemsLocked(
                customerCharacterId,
                [item],
                [item.ItemCount],
                [],
                fee,
                0,
                grants,
                delivered,
                consumed,
                out customerUpdatedGold,
                customerOwner,
                transaction: false);

            if (buyerStatus == StoreItemResult.Full)
                return 4;
            if (buyerStatus != StoreItemResult.Ok)
                return 19;

            using (var creditSeller = Prepare(
                "UPDATE characters SET gold=gold+?3,updated_at=CURRENT_TIMESTAMP " +
                "WHERE character_id=?1 AND account_id=?2 AND gold+?3<=?4 RETURNING gold;"))
            {
                if (!creditSeller.IsValid)
                    return 19;
                creditSeller.BindInt64(1, sellerCharacterId);
                creditSeller.BindInt64(2, sellerAccountId);
                creditSeller.BindInt64(3, fee);
                creditSeller.BindInt64(4, Math.Max(sellerGoldLimit, fee == 0 ? (uint)int.MaxValue : sellerGoldLimit));
                if (!creditSeller.StepRow())
                    return 10;
                sellerUpdatedGold = creditSeller.ColUInt(0);
                if (!creditSeller.StepDone())
                    return 19;
            }

            if (!CommitExpertTradeLocked(sellerCharacterId, sellerExpert))
                return 19;

            if (!tx.Commit())
                return 19;

            return 0;
        }
    }

    // ---------------- data/expert_machine.cpp ----------------

    /// <summary>
    /// 副职业分解师便携分解机升级或修理耐久度（对应 expert_machine.cpp ChangeExpertMachine）。
    /// </summary>
    public byte ChangeExpertMachine(
        long accountId,
        long characterId,
        uint revision,
        ExpertProductionRules rules,
        bool upgrade,
        out uint gold,
        out uint level,
        out uint endurance)
    {
        gold = 0;
        level = 0;
        endurance = 0;

        lock (_mutex)
        {
            if (_db is null || rules is null || accountId <= 0 || characterId <= 0 || revision >= int.MaxValue)
                return 19;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 19;

            uint oldGold;
            uint experience;
            uint oldLevel;
            uint oldEndurance;
            using (var read = Prepare(
                "SELECT gold,expert_exp,expert_machine_level,expert_endurance FROM characters " +
                "WHERE character_id=?1 AND account_id=?2 AND expert_job=3 AND expert_revision=?3;"))
            {
                if (!read.IsValid)
                    return 19;
                read.BindInt64(1, characterId);
                read.BindInt64(2, accountId);
                read.BindInt64(3, revision);
                if (!read.StepRow())
                    return 19;

                oldGold = read.ColUInt(0);
                experience = read.ColUInt(1);
                oldLevel = read.ColUInt(2);
                oldEndurance = read.ColUInt(3);
            }

            byte error = ExpertJobRules.PlanExpertMachine(
                rules, experience, oldLevel, oldEndurance, oldGold, upgrade,
                out uint fee, out uint newLevel, out uint newEndurance);
            if (error != 0)
                return error;

            using (var update = Prepare(
                "UPDATE characters SET gold=gold-?4,expert_machine_level=?5,expert_endurance=?6," +
                "expert_revision=expert_revision+1 WHERE character_id=?1 AND account_id=?2 AND expert_job=3 " +
                "AND expert_revision=?3 AND gold>=?4;"))
            {
                if (!update.IsValid)
                    return 19;
                update.BindInt64(1, characterId);
                update.BindInt64(2, accountId);
                update.BindInt64(3, revision);
                update.BindInt64(4, fee);
                update.BindInt64(5, newLevel);
                update.BindInt64(6, newEndurance);
                if (!update.StepDone() || Changes() != 1)
                    return 19;
            }

            if (!tx.Commit())
                return 19;

            gold = oldGold - fee;
            level = newLevel;
            endurance = newEndurance;
            return 0;
        }
    }

    // ---------------- data/expert_giveup.cpp ----------------

    /// <summary>
    /// s187 巅峰模式模块6「副职业专职」（GM）：直接设置角色的副职业 / 熟练度经验 / 分解机等级 / 耐久度。
    /// 切换到另一副职时：删除旧副职初始技能 + 清空已学配方，再发放新副职初始技能（同一事务）；同副职只改数值。
    /// 需账号 gm_enabled=1（与 SetGmSkill 同口径），角色等级≥60 的业务校验在调用方（QolInternalHandlers.Peak）完成。
    /// </summary>
    public bool GmSetExpertJob(
        long accountId,
        long characterId,
        byte job,
        byte oldExpertJob,
        IReadOnlyList<CharacterSkill>? oldSkills,
        byte newExpertJob,
        uint expertExp,
        uint machineLevel,
        uint endurance,
        List<CharacterSkill> newSkills)
    {
        if (accountId <= 0 || characterId <= 0 || newExpertJob < 1 || newExpertJob > 4 ||
            newSkills is null || newSkills.Count == 0)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            {
                using var owner = Prepare(
                    "SELECT 1 FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                    "WHERE c.character_id=?1 AND c.account_id=?2 AND c.job=?3 AND a.gm_enabled=1;");
                if (!owner.IsValid)
                    return false;
                owner.BindInt64(1, characterId);
                owner.BindInt64(2, accountId);
                owner.BindInt(3, job);
                if (!owner.StepRow())
                    return false;
                owner.StepDone();
            }

            bool switching = oldExpertJob != newExpertJob;
            if (switching)
            {
                if (oldSkills is not null && oldSkills.Count > 0)
                {
                    using var removeSkill = Prepare(
                        "DELETE FROM character_skills WHERE character_id=?1 AND tree_index=?2 AND skill_id=?3;");
                    if (!removeSkill.IsValid)
                        return false;
                    foreach (CharacterSkill skill in oldSkills)
                    {
                        if (skill.Tree > 1)
                            return false;
                        removeSkill.Reset();
                        removeSkill.BindInt64(1, characterId);
                        removeSkill.BindInt(2, skill.Tree);
                        removeSkill.BindInt(3, skill.SkillId);
                        if (!removeSkill.StepDone())
                            return false;
                    }
                }

                using var recipes = Prepare("DELETE FROM character_expert_recipes WHERE character_id=?1;");
                if (!recipes.IsValid)
                    return false;
                recipes.BindInt64(1, characterId);
                if (!recipes.StepDone())
                    return false;
            }

            using (var update = Prepare(
                "UPDATE characters SET expert_job=?4,expert_exp=?5,expert_revision=expert_revision+1," +
                "expert_machine_level=?6,expert_endurance=?7 WHERE character_id=?1 AND account_id=?2 AND job=?3;"))
            {
                if (!update.IsValid)
                    return false;
                update.BindInt64(1, characterId);
                update.BindInt64(2, accountId);
                update.BindInt(3, job);
                update.BindInt(4, newExpertJob);
                update.BindInt64(5, expertExp);
                update.BindInt64(6, machineLevel);
                update.BindInt64(7, endurance);
                if (!update.StepDone() || Changes() != 1)
                    return false;
            }

            if (switching)
            {
                List<CharacterSkill> grants = [.. newSkills];
                if (!GrantSkillsLocked(characterId, grants))
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 放弃当前副职业：扣除阶梯手续费，重置熟练度、分解机等级、专属技能、配方及转职任务完成标记（对应 expert_giveup.cpp GiveupExpertJob）。
    /// </summary>
    public byte GiveupExpertJob(
        long accountId,
        CharacterRecord expected,
        ExpertProductionRules rules,
        IReadOnlyList<CharacterSkill> skills,
        out uint gold,
        out byte count)
    {
        gold = 0;
        count = 0;

        lock (_mutex)
        {
            if (_db is null ||
                expected is null ||
                rules is null ||
                skills is null ||
                accountId <= 0 ||
                expected.CharacterId <= 0 ||
                expected.ExpertJob == 0 ||
                expected.ExpertJob > 4 ||
                expected.ExpertRevision >= int.MaxValue ||
                rules.GiveupCosts.Count == 0 ||
                rules.GiveupCosts.Count > 256 ||
                expected.ExpertGiveupCount >= rules.GiveupCosts.Count ||
                skills.Count == 0)
            {
                return 19;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 19;

            uint fee = rules.GiveupCosts[expected.ExpertGiveupCount];
            byte next = (byte)Math.Min(expected.ExpertGiveupCount + 1, rules.GiveupCosts.Count - 1);

            uint balance;
            using (var update = Prepare(
                "UPDATE characters SET gold=gold-?7,expert_job=0,expert_exp=0,expert_machine_level=1," +
                "expert_endurance=0,expert_giveup_count=?8,expert_revision=expert_revision+1 WHERE character_id=?1 " +
                "AND account_id=?2 AND job=?3 AND expert_job=?4 AND expert_revision=?5 AND expert_giveup_count=?6 " +
                "AND gold>=?7 RETURNING gold;"))
            {
                if (!update.IsValid)
                    return 19;

                update.BindInt64(1, expected.CharacterId);
                update.BindInt64(2, accountId);
                update.BindInt(3, expected.Job);
                update.BindInt(4, expected.ExpertJob);
                update.BindInt64(5, expected.ExpertRevision);
                update.BindInt(6, expected.ExpertGiveupCount);
                update.BindInt64(7, fee);
                update.BindInt(8, next);

                if (!update.StepRow())
                    return 10;
                balance = update.ColUInt(0);
                if (!update.StepDone())
                    return 19;
            }

            using (var removeSkill = Prepare(
                "DELETE FROM character_skills WHERE character_id=?1 AND tree_index=?2 AND skill_id=?3;"))
            {
                if (!removeSkill.IsValid)
                    return 19;

                foreach (CharacterSkill skill in skills)
                {
                    if (skill.Tree > 1)
                        return 19;
                    removeSkill.Reset();
                    removeSkill.BindInt64(1, expected.CharacterId);
                    removeSkill.BindInt(2, skill.Tree);
                    removeSkill.BindInt(3, skill.SkillId);
                    if (!removeSkill.StepDone())
                        return 19;
                }
            }

            using (var recipes = Prepare("DELETE FROM character_expert_recipes WHERE character_id=?1;"))
            {
                if (!recipes.IsValid)
                    return 19;
                recipes.BindInt64(1, expected.CharacterId);
                if (!recipes.StepDone())
                    return 19;
            }

            using (var quest = Prepare("DELETE FROM character_completed_quests WHERE character_id=?1 AND quest_id=?2;"))
            {
                if (!quest.IsValid)
                    return 19;

                foreach (ushort id in rules.ClearQuests)
                {
                    quest.Reset();
                    quest.BindInt64(1, expected.CharacterId);
                    quest.BindInt(2, id);
                    if (!quest.StepDone())
                        return 19;
                }
            }

            if (!tx.Commit())
                return 19;

            gold = balance;
            count = next;
            return 0;
        }
    }

    /// <summary>
    /// 跨玩家双人附魔原子结算事务：在单一 SQLite 写事务内完成手续费划转、放卡方扣卡、附魔师扣副职辅助材料、客户目标装备写附魔宝珠及附魔师涨熟练度。
    /// </summary>
    public byte ExecuteMutualEnchant(
        long enchanterAccountId,
        long enchanterCharacterId,
        ExpertTrade enchanterExpert,
        IReadOnlyList<EntryItemCost> enchanterMaterials,
        uint enchanterGoldLimit,
        long customerAccountId,
        long customerCharacterId,
        CharacterItem customerEquipment,
        CharacterItem? customerCard,
        uint goldFee,
        uint appliedEnchantCard,
        List<CharacterItem> enchanterConsumed,
        List<CharacterItem> customerConsumed,
        out uint enchanterUpdatedGold,
        out uint customerUpdatedGold)
    {
        enchanterUpdatedGold = 0;
        customerUpdatedGold = 0;

        if (enchanterAccountId <= 0 ||
            enchanterCharacterId <= 0 ||
            customerAccountId <= 0 ||
            customerCharacterId <= 0 ||
            enchanterCharacterId == customerCharacterId ||
            enchanterExpert is null ||
            enchanterMaterials is null ||
            customerEquipment is null ||
            goldFee > int.MaxValue ||
            enchanterGoldLimit > int.MaxValue)
        {
            return 19;
        }

        bool validEquipSlot = (customerEquipment.Space == 0 && customerEquipment.SlotIndex is >= 3 and <= 231) ||
                              (customerEquipment.Space == 3 && customerEquipment.SlotIndex <= 22);
        if (!validEquipSlot || customerEquipment.ItemCount == 0 || customerEquipment.CreatureUid != 0)
            return 19;

        lock (_mutex)
        {
            if (_db is null)
                return 19;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 19;

            long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            // 1) 校验客户目标装备与自带附魔卡未被锁定
            using (var lockCheck = Prepare(
                "SELECT 1 FROM character_item_locks WHERE character_id=?1 AND item_space=?2 AND slot_index=?3 " +
                "AND (unlock_at=0 OR unlock_at>?4) LIMIT 1;"))
            {
                if (!lockCheck.IsValid)
                    return 19;
                lockCheck.BindInt64(1, customerCharacterId);
                lockCheck.BindInt(2, customerEquipment.Space);
                lockCheck.BindInt64(3, customerEquipment.SlotIndex);
                lockCheck.BindInt64(4, nowSec);
                if (lockCheck.StepRow())
                    return 23;

                if (customerCard is not null)
                {
                    lockCheck.Reset();
                    lockCheck.BindInt64(1, customerCharacterId);
                    lockCheck.BindInt(2, customerCard.Space);
                    lockCheck.BindInt64(3, customerCard.SlotIndex);
                    lockCheck.BindInt64(4, nowSec);
                    if (lockCheck.StepRow())
                        return 23;
                }
            }

            // 2) 校验附魔师身份与金币携带上限
            using (var checkEnchanter = Prepare(
                "SELECT gold FROM characters WHERE character_id=?1 AND account_id=?2 AND expert_job=1;"))
            {
                if (!checkEnchanter.IsValid)
                    return 19;
                checkEnchanter.BindInt64(1, enchanterCharacterId);
                checkEnchanter.BindInt64(2, enchanterAccountId);
                if (!checkEnchanter.StepRow())
                    return 19;

                ulong projected = (ulong)checkEnchanter.ColUInt(0) + goldFee;
                if (goldFee > 0 && projected > enchanterGoldLimit)
                    return 10;
            }

            // 3) 扣减客户手续费与（若客户供卡）1 张附魔卡
            var customerDelivered = new List<CharacterItem>();
            IReadOnlyList<CharacterItem> custExpected = customerCard is not null ? [customerCard] : [];
            IReadOnlyList<uint> custAmounts = customerCard is not null ? [1u] : [];
            var customerOwner = new AccountTrade { AccountId = customerAccountId };
            StoreItemResult custStatus = TradeItemsLocked(
                customerCharacterId,
                custExpected,
                custAmounts,
                [],
                goldFee,
                0,
                [],
                customerDelivered,
                customerConsumed,
                out customerUpdatedGold,
                customerOwner,
                transaction: false);
            if (custStatus != StoreItemResult.Ok)
                return 21;

            // 4) 扣减附魔师材料并入账手续费
            var enchanterDelivered = new List<CharacterItem>();
            var enchanterOwner = new AccountTrade { AccountId = enchanterAccountId };
            StoreItemResult enchStatus = TradeItemsLocked(
                enchanterCharacterId,
                [],
                [],
                enchanterMaterials,
                0,
                goldFee,
                [],
                enchanterDelivered,
                enchanterConsumed,
                out enchanterUpdatedGold,
                enchanterOwner,
                transaction: false);
            if (enchStatus != StoreItemResult.Ok)
                return 21;

            // 5) 校验客户目标装备仍在原槽位未变更，并在成功时写入新附魔属性
            using (var enchant = Prepare(
                "UPDATE character_items SET enchant_card=?12 WHERE character_id=?1 AND item_space=?13 " +
                "AND slot_index=?2 AND item_key=?3 AND item_count=?11 AND durability=?4 AND enhance_type=?5 AND enhance_value=?6 " +
                "AND sealed=?7 AND item_attr=?8 AND expires_at=?9 AND creature_uid=0 AND enchant_card=?10 " +
                "AND (expires_at=0 OR expires_at>?14);"))
            {
                if (!enchant.IsValid)
                    return 19;

                uint nextCard = appliedEnchantCard != 0 ? appliedEnchantCard : customerEquipment.EnchantCard;
                ReadOnlySpan<long> values =
                [
                    customerCharacterId,
                    customerEquipment.SlotIndex,
                    customerEquipment.ItemKey,
                    customerEquipment.Durability,
                    customerEquipment.EnhanceType,
                    customerEquipment.EnhanceValue,
                    customerEquipment.Sealed ? 1L : 0L,
                    customerEquipment.ItemAttr,
                    customerEquipment.ExpiresAt,
                    customerEquipment.EnchantCard,
                    customerEquipment.ItemCount,
                    nextCard,
                    customerEquipment.Space,
                    nowSec,
                ];
                for (int i = 0; i < values.Length; i++)
                    enchant.BindInt64(i + 1, values[i]);

                if (!enchant.StepDone() || Changes() != 1)
                    return 19;
            }

            // 6) 更新附魔师副职经验与等级技能
            using (var updateExp = Prepare(
                "UPDATE characters SET expert_exp=?5,expert_revision=expert_revision+1 " +
                "WHERE character_id=?1 AND expert_job=1 AND expert_exp=?2 AND expert_revision=?3 AND account_id=?4;"))
            {
                if (!updateExp.IsValid)
                    return 19;
                updateExp.BindInt64(1, enchanterCharacterId);
                updateExp.BindInt64(2, enchanterExpert.PreviousExperience);
                updateExp.BindInt64(3, enchanterExpert.Revision);
                updateExp.BindInt64(4, enchanterAccountId);
                updateExp.BindInt64(5, enchanterExpert.Experience);
                if (!updateExp.StepDone() || Changes() != 1)
                    return 19;
            }

            if (enchanterExpert.Skills.Count > 0 && !GrantSkillsLocked(enchanterCharacterId, enchanterExpert.Skills))
                return 19;

            if (!tx.Commit())
                return 19;

            return 0;
        }
    }

    /// <summary>
    /// 规范化历史超限的副职业经验与滞后的副职业被动技能等级（兼容老存档上线自愈）。
    /// </summary>
    public bool NormalizeExpertProgress(
        long accountId,
        long characterId,
        byte expertJob,
        uint maxExperience,
        List<CharacterSkill>? expectedSkills)
    {
        if (accountId <= 0 || characterId <= 0 || expertJob == 0 || expertJob > 4 || maxExperience == 0 || maxExperience > int.MaxValue)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            uint currentExp;
            using (var read = Prepare(
                "SELECT c.expert_job,c.expert_exp FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                "WHERE c.character_id=?2 AND a.account_id=?1;"))
            {
                if (!read.IsValid)
                    return false;
                read.BindInt64(1, accountId);
                read.BindInt64(2, characterId);
                if (!read.StepRow() || read.ColInt(0) != expertJob)
                    return false;
                currentExp = read.ColUInt(1);
            }

            bool changed = false;
            if (currentExp > maxExperience)
            {
                using var update = Prepare(
                    "UPDATE characters SET expert_exp=?3,expert_revision=expert_revision+1,updated_at=CURRENT_TIMESTAMP " +
                    "WHERE character_id=?2 AND account_id=?1 AND expert_job=?4;");
                if (!update.IsValid)
                    return false;
                update.BindInt64(1, accountId);
                update.BindInt64(2, characterId);
                update.BindInt64(3, maxExperience);
                update.BindInt(4, expertJob);
                if (!update.StepDone() || Changes() != 1)
                    return false;
                changed = true;
            }

            if (expectedSkills is { Count: > 0 })
            {
                var grants = new List<CharacterSkill>(expectedSkills);
                if (!GrantSkillsLocked(characterId, grants))
                    return false;
                if (grants.Count > 0)
                    changed = true;
            }

            return changed && tx.Commit();
        }
    }
}
