namespace Citris60.Server;

/// <summary>
/// GM 一键批量完成任务（/gm questclear [all|main|sub|daily|repeat|achieve]）。
/// 按 ACT8 自身任务规则（PVF [grade] 分级：epic=主线 / common unique=支线 / daily=每日 / normaly repeat=重复 / achievement=成就）
/// 逐轮把「当前可接 + 进行中」的任务全部走正常任务结算（FinishItemQuest：经验/金币/物品奖励、记录完成）；
/// 背包放不下的物品奖励改为系统邮件补发（任务照常完成，经验/金币照发）。
/// </summary>
public sealed partial class ServerSession
{
    private const int GmQuestClearMaxPasses = 4096;

    private enum GmQuestClearOutcome
    {
        Done,
        Mailed,
        SkippedSpecial,
        SkippedInvalid,
        Failed,
    }

    internal static string GmQuestGradeKey(IReadOnlyDictionary<string, List<List<string>>> fields)
    {
        List<string> grade = QuestRules.QuestValues(fields, "[grade]");
        if (grade.Count == 0)
            return "other";
        return grade[0] switch
        {
            "`[epic]`" => "epic",
            "`[common unique]`" => "common",
            "`[daily]`" or "`[special daily]`" => "daily",
            "`[normaly repeat]`" => "repeat",
            "`[achievement]`" => "achieve",
            _ => "other",
        };
    }

    private static bool GmQuestGradeMatches(IReadOnlyDictionary<string, List<List<string>>> fields, string mode)
    {
        if (mode == "all")
            return true;
        return GmQuestGradeKey(fields) == mode;
    }

    internal bool Handle_GmQuestClear(string mode, out string summary)
    {
        summary = string.Empty;
        // 2026-12-20 phase12 深渊燃魂：mode=="abyss" 是玩家侧功能（内辅「深渊模式全局开关」），不要求账号 GM 权限。
#if !VANILLA
        if (services.Pvf is null || !character.selectedCharacterValid || (mode != "abyss" && !services.Characters.GmEnabled(accountId)))
#else
        if (services.Pvf is null || !character.selectedCharacterValid || !services.Characters.GmEnabled(accountId))
#endif
        {
            summary = "[GM任务] 角色未就绪或当前账号没有 GM 权限。";
            return false;
        }

        long characterId = character.selectedCharacter.CharacterId;
        if (character.dungeon.activeDungeonId != 0)
        {
            summary = "[GM任务] 请先回城（当前在副本/决斗场中），再使用一键完成任务。";
            return false;
        }

        string label = mode switch
        {
            "epic" => "主线任务",
            "common" => "支线任务",
            "daily" => "每日任务",
            "repeat" => "重复任务",
            "achieve" => "成就任务",
            "abyss" => "深渊任务",
            _ => "全部任务",
        };

        if (!services.Characters.RefreshDailyQuests(
                characterId,
                ExperienceAndFatigueRules.CurrentGameDay(),
                services.DailyQuestIds,
                out _))
        {
            summary = "[GM任务] 每日任务刷新失败。";
            return false;
        }

        if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
        {
            summary = "[GM任务] 读取角色数据失败。";
            return false;
        }

        string questParameters = services.Pvf.ReadText("quest/questparameter.etc");
        string questListText = services.Pvf.ReadText("quest/quest.lst");
        byte startLevel = character.selectedCharacter.Level;
        uint startGold = character.selectedCharacter.Gold;

        List<ushort> doneIds = services.Characters.CompletedQuests(characterId);
        var completed = new HashSet<ushort>(doneIds);
        var attempted = new HashSet<ushort>();

        var pending = new List<ushort>();
        foreach (var kv in services.QuestCatalog)
        {
#if VANILLA
            if (GmQuestGradeMatches(kv.Value, mode))
                pending.Add(kv.Key);
#else
            if (mode == "abyss" ? services.Abyss.IsHellQuest(kv.Key) : GmQuestGradeMatches(kv.Value, mode))
                pending.Add(kv.Key);
#endif
        }

        int completedCount = 0;
        int mailedQuestCount = 0;
        int mailedItemCount = 0;
        int skippedSpecial = 0;
        int skippedInvalid = 0;
        int failedCount = 0;
        uint totalExp = 0;
        uint totalGold = 0;
        var touchedSpaces = new HashSet<byte> { 0 };

        for (int pass = 0; pass < GmQuestClearMaxPasses; pass++)
        {
            var candidates = new List<ushort>();
            foreach (ushort questId in pending)
            {
                if (attempted.Contains(questId) || completed.Contains(questId))
                    continue;
                if (!services.QuestCatalog.TryGetValue(questId, out var fields))
                    continue;

                bool active = false;
                for (int i = 0; i < character.selectedCharacter.Quests.Count; i++)
                {
                    if (character.selectedCharacter.Quests[i].Id == questId)
                    {
                        active = true;
                        break;
                    }
                }

                if (!active && !QuestRules.QuestAvailable(questId, fields, character.selectedCharacter, completed, eventEnabled: false))
                    continue;
                candidates.Add(questId);
            }

            if (candidates.Count == 0)
                break;

            bool passProgress = false;
            foreach (ushort questId in candidates)
            {
                attempted.Add(questId);
                if (!services.QuestCatalog.TryGetValue(questId, out var fields))
                    continue;

                if (!DungeonLoader.FindListPath(questListText, questId, out string path))
                {
                    skippedInvalid++;
                    continue;
                }

                string questScript = services.Pvf.ReadText("quest/" + DungeonLoader.LowerPath(path));
                if (!QuestRules.ReadQuestDefinition(QuestRules.ReadQuestFields(questScript), out QuestDefinition definition) ||
                    !QuestRules.CalculateQuestBasicReward(
                        questScript,
                        questParameters,
                        character.selectedCharacter.Level,
                        out uint questExperience,
                        out uint gold))
                {
                    skippedInvalid++;
                    continue;
                }

                // 转职/觉醒/副职/深渊资格等特殊奖励任务会改写职业与技能树，不参与批量结单。
                if (definition.RewardType != 0)
                {
                    skippedSpecial++;
                    continue;
                }

                if (definition.Repeatable)
                    questExperience = 0;
                questExperience = ExperienceAndFatigueRules.CappedExperienceGain(
                    character.selectedCharacter.Level,
                    character.selectedCharacter.Exp,
                    questExperience,
                    services.ExperienceThresholds);

                var rewards = new List<QuestItemReward>(QuestRules.QuestRewardsForCharacter(definition, completed));
                if (definition.Choices.Count > 0)
                    rewards.Add(definition.Choices[0]);

                bool hasGold = false;
                foreach (QuestItemReward reward in rewards)
                {
                    if (reward.Id == 0)
                    {
                        hasGold = true;
                        break;
                    }
                }
                if (!hasGold)
                    gold = 0;

                var grants = new List<QuestItemGrant>();
                bool grantsValid = true;
                foreach (QuestItemReward reward in rewards)
                {
                    if (reward.Id == 0 || reward.Count == 0)
                        continue;
                    if (!ItemRewardGrantRules.AppendItemRewardGrants(services, reward.Id, reward.Count, grants))
                    {
                        grantsValid = false;
                        break;
                    }
                    byte lastSpace = grants[^1].Item.Space;
                    if (lastSpace is not (0 or 1 or 7))
                    {
                        grantsValid = false;
                        break;
                    }
                }
                if (!grantsValid)
                {
                    skippedInvalid++;
                    continue;
                }

                GmQuestClearOutcome outcome = GmQuestClearOneQuest(
                    characterId,
                    questId,
                    definition,
                    gold,
                    questExperience,
                    grants,
                    out uint updatedGold,
                    out int mailsSent,
                    out List<CharacterItem> deliveredItems,
                    out byte deliveredSpace);

                if (outcome is GmQuestClearOutcome.Done or GmQuestClearOutcome.Mailed)
                {
                    completedCount++;
                    totalExp += questExperience;
                    totalGold += updatedGold >= startGold ? updatedGold - startGold : 0;
                    startGold = updatedGold;
                    character.selectedCharacter.Gold = updatedGold;
                    if (outcome == GmQuestClearOutcome.Mailed)
                    {
                        mailedQuestCount++;
                        mailedItemCount += mailsSent;
                    }
                    foreach (CharacterItem item in deliveredItems)
                        touchedSpaces.Add(item.Space);
                    if (deliveredSpace is 1 or 7)
                        touchedSpaces.Add(deliveredSpace);

                    // 可重复任务完成后不会写入 completed 表，但仍标记为已尝试，避免本轮重复扫到。
                    completed.Add(questId);

                    if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
                    {
                        summary = $"[GM任务] 完成 {questId} 后重新读取角色失败。";
                        return false;
                    }
                    passProgress = true;
                }
                else if (outcome == GmQuestClearOutcome.SkippedSpecial)
                {
                    skippedSpecial++;
                }
                else if (outcome == GmQuestClearOutcome.SkippedInvalid)
                {
                    skippedInvalid++;
                }
                else
                {
                    failedCount++;
                }
            }

            if (!passProgress)
                break;
        }

        // 结算后把客户端状态同步到位：背包/金币、等级经验进度、角色面板与可接任务列表。
        if (completedCount > 0)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
                return false;

            var codec = new WireCodec(services.Config.Mode);
            List<CharacterItem> allItems = services.Characters.ListItems(characterId);
            foreach (byte space in touchedSpaces)
            {
                byte[] body = InventoryPackets.BuildCharacterInventorySync(space, character.selectedCharacter, allItems);
                if (body.Length == 0)
                    continue;
                var inv = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.ITEM_LIST,
                    Body = body,
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(inv)))
                    return false;
            }

            var progress = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_37,
                Body = WorldAndPvpPackets.BuildProgressUpdate(character.selectedCharacter),
            };
            if (!TcpServer.SendAll(client, codec.EncodeServer(progress)))
                return false;

            if (character.selectedCharacter.Level > startLevel && !recoverStaminaOnLevelUp())
                return false;
            if (!sendUpdatedStats())
                return false;
        }

#if !VANILLA
        if (mode == "abyss")
        {
            // 深渊燃魂「深渊模式全局开关」：按角色永久解锁（不可撤销），服务端对全部地图深渊准入放行（bypassQuest）。
            bool newly = services.Abyss.Unlock(characterId);
            DnfLog.Info("abyss",
                $"character={characterId} abyss global unlock newly={newly} hellQuests={services.Abyss.HellQuestIds.Count} questsDone={completedCount}");
        }
#endif

        summary =
            $"[GM任务] 一键完成{label}：完成 {completedCount} 个（累计经验 +{totalExp}，金币 +{totalGold}）" +
            (mailedQuestCount > 0 ? $"，背包已满转邮件 {mailedQuestCount} 个任务 / {mailedItemCount} 封" : string.Empty) +
            (skippedSpecial > 0 ? $"，跳过转职觉醒类特殊任务 {skippedSpecial} 个" : string.Empty) +
            (skippedInvalid > 0 ? $"，跳过无效定义 {skippedInvalid} 个" : string.Empty) +
            (failedCount > 0 ? $"，失败 {failedCount} 个" : string.Empty) +
            "。";

        DnfLog.Info(
            "gm",
            $"GM questclear character={characterId} mode={mode} done={completedCount} exp={totalExp} gold={totalGold} " +
            $"mailedQuests={mailedQuestCount} mails={mailedItemCount} skippedSpecial={skippedSpecial} skippedInvalid={skippedInvalid} failed={failedCount} " +
            $"level={startLevel}->{character.selectedCharacter.Level}");
#if VANILLA
        return completedCount > 0;
#else
        return completedCount > 0 || mode == "abyss";
#endif
    }

    /// <summary>
    /// 按正常任务结算路径完成单个任务；背包放不下物品时，改为「空物品完成（经验/金币照发）」并把物品奖励转系统邮件。
    /// </summary>
    private GmQuestClearOutcome GmQuestClearOneQuest(
        long characterId,
        ushort questId,
        QuestDefinition definition,
        uint gold,
        uint experience,
        List<QuestItemGrant> grants,
        out uint updatedGold,
        out int mailsSent,
        out List<CharacterItem> deliveredItems,
        out byte deliveredSpace)
    {
        updatedGold = 0;
        mailsSent = 0;
        deliveredItems = [];
        deliveredSpace = 0;

        var consume = new List<(uint ItemId, uint Count)>();
        var granted = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        StoreItemResult result = StoreItemResult.Invalid;
        bool ok = services.Characters.FinishItemQuest(
            characterId,
            questId,
            gold,
            experience,
            services.ExperienceThresholds,
            consume,
            grants,
            granted,
            consumed,
            out uint balance,
            definition.Repeatable,
            career: null,
            gmAccountId: accountId,
            out result);

        if (ok)
        {
            updatedGold = balance;
            deliveredItems = granted;
            if (granted.Count > 0)
                deliveredSpace = granted[0].Space;
            return GmQuestClearOutcome.Done;
        }

        if (result != StoreItemResult.Full || grants.Count == 0)
            return GmQuestClearOutcome.Failed;

        // 背包已满：任务照常完成并发放经验/金币（不带物品），物品奖励逐件改走系统邮件补发。
        var noGrants = new List<QuestItemGrant>();
        var noGrantDelivered = new List<CharacterItem>();
        var noGrantConsumed = new List<CharacterItem>();
        if (!services.Characters.FinishItemQuest(
                characterId,
                questId,
                gold,
                experience,
                services.ExperienceThresholds,
                consume,
                noGrants,
                noGrantDelivered,
                noGrantConsumed,
                out uint mailBalance,
                definition.Repeatable,
                career: null,
                gmAccountId: accountId,
                out StoreItemResult mailResult) ||
            mailResult != StoreItemResult.Ok)
        {
            return GmQuestClearOutcome.Failed;
        }

        updatedGold = mailBalance;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool anyMail = false;
        foreach (QuestItemGrant grant in grants)
        {
            uint remaining = grant.Item.ItemCount;
            if (remaining == 0)
                continue;
            while (remaining > 0)
            {
                uint count = grant.Stackable ? Math.Min(remaining, grant.StackLimit == 0 ? remaining : grant.StackLimit) : 1u;
                if (count == 0)
                    break;
                CharacterItem item = grant.Item.Clone();
                item.ItemCount = count;
                item.SlotIndex = 0;
                var mail = new MailAttachment
                {
                    Item = item,
                    Sender = "GM",
                    Subject = $"任务奖励补发（任务 #{questId}）",
                    Body = "一键完成任务时背包已满，任务物品奖励改由邮件发放，请查收。",
                    CreatedAt = now,
                };
                string sourceKey = $"gmquestclear:{questId}:{grant.Item.ItemKey}:{mailDoneSeq++}:{Guid.NewGuid():N}";
                if (services.Characters.CreateSystemMail(characterId, sourceKey[..Math.Min(sourceKey.Length, 200)], mail))
                {
                    mailsSent++;
                    anyMail = true;
                }
                remaining -= count;
            }
        }

        return anyMail || grants.Count == 0 ? GmQuestClearOutcome.Mailed : GmQuestClearOutcome.Failed;
    }

    private int mailDoneSeq;
}