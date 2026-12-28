namespace Citris60.Server;

/// <summary>
/// 任务可接列表计算、接取、放弃、触发器确认、完成交接与击杀/通关任务目标推进处理器
/// （对应 C++ handlers/quests.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    [ThreadStatic]
    private static Random? t_questRandom;

    private static Random QuestRandom => t_questRandom ??= new Random();

    internal DispatchResult Handle_ACCEPT_QUEST(WireFrame frame)
    {
        byte error = 0x12;
        var quest = new CharacterQuest(0, 0);
        var supplied = new List<CharacterItem>();

        if (character.selectedCharacterValid &&
            frame.Body.Length >= 4 &&
            BinaryHelpers.RdU16(frame.Body) == 33 &&
            services.Pvf is not null &&
            services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
        {
            quest.Id = BinaryHelpers.RdU16(frame.Body, 2);
            if (DungeonLoader.FindListPath(services.Pvf.ReadText("quest/quest.lst"), quest.Id, out string path))
            {
                string text = CharacterGrowthAndSkillRules.LearningText(
                    services.Pvf.ReadText("quest/" + DungeonLoader.LowerPath(path)));
                List<ushort> available = availableQuests();
                var fields = QuestRules.ReadQuestFields(text);
                bool availableNow = available.Contains(quest.Id);
                if (!availableNow &&
                    quest.Id == 1016 &&
                    services.QuestCatalog.TryGetValue(1016, out var tutorialIntroFields))
                {
                    // Citris 2009 完成森林新手教程返回赛丽亚房间时会自动发送 CMD 33 接取 Q1016（《与赛丽亚的初次见面》），
                    // 该任务在 PVF 中标记 [exposed by npc] 0，不在普通 NPC 列表暴露，但允许按等级/重复规则隐式接取。
                    var completedSet = new HashSet<ushort>(
                        services.Characters.CompletedQuests(character.selectedCharacter.CharacterId));
                    availableNow = QuestRules.QuestAvailable(
                        1016,
                        tutorialIntroFields,
                        character.selectedCharacter,
                        completedSet,
                        eventEnabled: true);
                }
                bool parsed = QuestRules.ReadQuestDefinition(fields, out QuestDefinition definition);

                var supplies = new List<QuestItemGrant>();
                bool eligible = availableNow && parsed;
                if (eligible)
                {
                    foreach (QuestItemReward item in definition.AcceptanceItems)
                    {
                        if (!ItemRewardGrantRules.AppendItemRewardGrants(services, item.Id, item.Count, supplies))
                        {
                            eligible = false;
                            break;
                        }
                    }
                }

                if (!eligible)
                {
                    DnfLog.Warn(
                        "server",
                        $"Citris quest accept rejected quest={quest.Id} available={(availableNow ? 1u : 0u)} parsed={(parsed ? 1u : 0u)} supplies={supplies.Count}");
                }

                quest.Progress = definition.InitialProgress;
                if (character.selectedCharacter.Quests.Count >= 10)
                {
                    error = 0x17;
                }
                else if (eligible)
                {
                    StoreItemResult result = services.Characters.AcceptQuest(
                        character.selectedCharacter.CharacterId,
                        quest,
                        definition.Repeatable,
                        supplies,
                        supplied);

                    if (result == StoreItemResult.Ok)
                    {
                        character.selectedCharacter.Quests.Add(quest);
                        error = 0;
                    }
                    else if (result == StoreItemResult.Full)
                    {
                        error = 0x11;
                    }
                }
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.ACCEPT_QUEST,
        };

        if (error == 0)
        {
            var body = new ByteBuffer(8 + supplied.Count * 10);
            body.U8(1);
            body.U16(quest.Id);
            body.U32(quest.Progress);
            body.U8((byte)supplied.Count);
            foreach (CharacterItem item in supplied)
            {
                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemKey);
                body.U32(item.ItemCount);
            }
            reply.Body = body.Raw();
        }
        else
        {
            reply.Body = [0, error];
        }

        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        DnfLog.Info(
            "server",
            $"Citris accept quest character={character.selectedCharacter.CharacterId} quest={quest.Id} progress={quest.Progress} error={error}");

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_GIVEUP_QUEST(WireFrame frame)
    {
        ushort id = frame.Body.Length >= 4 ? BinaryHelpers.RdU16(frame.Body, 2) : (ushort)0;
        bool hasCatalog = services.QuestCatalog.TryGetValue(id, out var foundFields);
        List<int> giveup = [];
        byte error = 0x13;

        bool allowed = character.selectedCharacterValid &&
                       frame.Body.Length >= 4 &&
                       BinaryHelpers.RdU16(frame.Body) == 34 &&
                       hasCatalog &&
                       foundFields is not null &&
                       QuestRules.QuestNumbers(foundFields, "[cant giveup]", out giveup) &&
                       giveup.Count <= 1 &&
                       services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter);

        if (allowed && giveup.Count > 0 && (giveup[0] == 1 || giveup[0] == 2))
        {
            int activeIdx = character.selectedCharacter.Quests.FindIndex(q => q.Id == id);
            // A66 UserQuest::giveup_quest 校验所选迷宫自身的 [quest connection]，而非可选的 appear-map 覆盖。
            bool validMaze = QuestRules.QuestNumbers(
                QuestRules.ReadQuestFields(character.dungeon.World().mazeScript),
                "[quest connection]",
                out List<int> connection);
            bool questMaze = connection.Count >= 2 && connection[1] == id;

            if (activeIdx >= 0)
                error = character.selectedCharacter.Quests[activeIdx].Progress == 0 ? (byte)0x12 : (byte)0x14;

            allowed = activeIdx >= 0 &&
                      character.selectedCharacter.Quests[activeIdx].Progress != 0 &&
                      (character.dungeon.activeDungeonId == 0 || (validMaze && !questMaze));
        }

        bool removed = allowed && services.Characters.AbandonQuest(character.selectedCharacter.CharacterId, id);
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.GIVEUP_QUEST,
        };

        if (removed)
        {
            var body = new ByteBuffer(3);
            body.U8(1);
            body.U16(id);
            reply.Body = body.Raw();
            services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter);
        }
        else
        {
            reply.Body = [0, error];
        }

        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (removed)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
                return DispatchResult.Disconnect;

            List<ushort> available = availableQuests();
            var quests = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.ACCEPTABLE_QUEST_LIST,
                Body = WorldAndPvpPackets.BuildAcceptableQuests(character.selectedCharacter.Level, available),
            };
            byte[] questBytes = codec.EncodeServer(quests);
            bool sent = TcpServer.SendAll(client, questBytes);
            DnfLog.Info(
                "server",
                $"Citris abandon quest={id} available={(available.Contains(id) ? 1u : 0u)} count={available.Count} sent={(sent ? 1u : 0u)}");
            if (!sent)
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_SET_QUEST_TRIGGER(WireFrame frame, bool gmComplete = false)
    {
        if (gmComplete &&
            (frame.ProtocolId != (ushort)ClientCommand.FINISH_QUEST || !services.Characters.GmEnabled(accountId)))
        {
            return DispatchResult.Continue;
        }

        ushort questId = frame.Body.Length >= 4 ? BinaryHelpers.RdU16(frame.Body, 2) : (ushort)0;
        byte error = 0x16;
        uint gold = 0;
        uint questExperience = 0;
        var otherContainerRewards = new List<CharacterItem>();
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
        };
        bool careerReset = false;
        bool gmNeedsQuestEntry = false;
        byte previousQuestLevel = 0;

        if (character.selectedCharacterValid &&
            !services.Characters.RefreshDailyQuests(
                character.selectedCharacter.CharacterId,
                ExperienceAndFatigueRules.CurrentGameDay(),
                services.DailyQuestIds,
                out _))
        {
            return DispatchResult.Disconnect;
        }

        if (character.selectedCharacterValid &&
            (QuestRules.CanSubmitQuestInScene(character.dungeon.activeDungeonId, character.dungeon.World().dungeonClearSent) ||
             frame.ProtocolId == (ushort)ClientCommand.SET_QUEST_TRIGGER) &&
            services.Pvf is not null &&
            frame.Body.Length >= 5 &&
            BinaryHelpers.RdU16(frame.Body) == frame.ProtocolId &&
            services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
        {
            previousQuestLevel = character.selectedCharacter.Level;
            if (gmComplete)
            {
                int foundIdx = character.selectedCharacter.Quests.FindIndex(q => q.Id == questId);
                if (foundIdx < 0)
                {
                    gmNeedsQuestEntry = true;
                    character.selectedCharacter.Quests.Add(new CharacterQuest(questId, 0));
                }
                else
                {
                    CharacterQuest updated = character.selectedCharacter.Quests[foundIdx];
                    updated.Progress = 0;
                    character.selectedCharacter.Quests[foundIdx] = updated;
                }
            }

            int activeIdx = character.selectedCharacter.Quests.FindIndex(q => q.Id == questId);
            if (activeIdx >= 0 &&
                DungeonLoader.FindListPath(services.Pvf.ReadText("quest/quest.lst"), questId, out string path))
            {
                string questScript = services.Pvf.ReadText("quest/" + DungeonLoader.LowerPath(path));
                if (QuestRules.ReadQuestDefinition(QuestRules.ReadQuestFields(questScript), out QuestDefinition definition) &&
                    QuestRules.CalculateQuestBasicReward(
                        questScript,
                        services.Pvf.ReadText("quest/questparameter.etc"),
                        character.selectedCharacter.Level,
                        out questExperience,
                        out gold))
                {
                    CharacterQuest active = character.selectedCharacter.Quests[activeIdx];
                    bool objectiveReady = active.Progress == 0 || definition.Type == 4;
                    if (definition.Repeatable)
                        questExperience = 0;

                    questExperience = ExperienceAndFatigueRules.CappedExperienceGain(
                        character.selectedCharacter.Level,
                        character.selectedCharacter.Exp,
                        questExperience,
                        services.ExperienceThresholds);

                    var consume = new List<(uint ItemId, uint Count)>();
                    if (definition.Type == 0)
                    {
                        objectiveReady = true;
                        List<CharacterItem> inventory = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                        for (int i = 0; i < definition.Targets.Count; i += 2)
                        {
                            uint id = (uint)definition.Targets[i];
                            uint count = (uint)definition.Targets[i + 1];
                            if (id == 0 || id == 2)
                            {
                                uint availableCurrency = id == 0
                                    ? character.selectedCharacter.Gold
                                    : character.selectedCharacter.WinPoints;
                                objectiveReady = objectiveReady && availableCurrency >= count;
                                consume.Add((id, count));
                                continue;
                            }

                            ItemDefinition item = services.ResolveItemDefinition(id);
                            ulong owned = 0;
                            foreach (CharacterItem row in inventory)
                            {
                                if (row.Space == 0 && row.SlotIndex >= 3 && row.ItemKey == id)
                                    owned += row.ItemCount;
                            }

                            objectiveReady = objectiveReady && item.Valid && item.Space == 0 && owned >= count;
                            consume.Add((id, count));
                        }
                    }

                    // 所有需求决斗等级（[pvp rank]）的任务已统一简化为 10 级（默认初始决斗等级 PvpGrade >= 0）即可完成。
                    if (definition.Type == 5)
                        objectiveReady = true;

                    if (gmComplete)
                    {
                        objectiveReady = true;
                        consume.Clear();
                    }

                    bool clientClearMetric = definition.Type == 1 &&
                                             (definition.SubType == 1 || definition.SubType == 2 || definition.SubType == 3);
                    bool scoreMetric = definition.Type == 1 && definition.SubType == 7;

                    if (!gmComplete &&
                        active.Progress != 0 &&
                        frame.ProtocolId == (ushort)ClientCommand.SET_QUEST_TRIGGER &&
                        frame.Body[4] == 0)
                    {
                        bool confirmed = false;
                        if ((clientClearMetric || scoreMetric) &&
                            character.dungeon.activeDungeonId != 0 &&
                            character.dungeon.World().dungeonClearSent &&
                            !character.dungeon.dungeonLoadingPending &&
                            (definition.Targets[0] == -1 || definition.Targets[0] == character.dungeon.activeDungeonId) &&
                            (definition.Targets[1] == -1 || character.dungeon.dungeonDifficulty >= definition.Targets[1]))
                        {
                            confirmed = clientClearMetric || character.dungeon.clearQuestScore >= definition.Targets[2];
                        }

                        if (definition.Type == 3 &&
                            character.dungeon.activeDungeonId != 0 &&
                            !character.dungeon.dungeonLoadingPending)
                        {
                            DungeonWorldState world = character.dungeon.World();
                            PartyDungeonRun? run = character.dungeon.partyRun;
                            confirmed = (run is null || (partyRunSlot() >= 0 && !run.Loading && !run.Returning)) &&
                                        world.CanCompleteMapQuest(definition.Targets, definition.SubType == 0);
                            if (definition.SubType == 0)
                            {
                                DnfLog.Info(
                                    "server",
                                    $"Citris escort condition character={character.selectedCharacter.CharacterId} quest={questId} room={world.currentRoomKey} " +
                                    $"targetMap={definition.Targets[0]} party={(run is not null ? 1u : 0u)} confirmed={(confirmed ? 1u : 0u)}");
                            }
                        }

                        if (confirmed)
                        {
                            if (!services.Characters.SetQuestProgress(
                                    character.selectedCharacter.CharacterId,
                                    questId,
                                    active.Progress,
                                    0))
                            {
                                return DispatchResult.Disconnect;
                            }

                            active.Progress = 0;
                            character.selectedCharacter.Quests[activeIdx] = active;
                            objectiveReady = true;
                            DnfLog.Info(
                                "server",
                                $"Citris quest condition character={character.selectedCharacter.CharacterId} quest={questId} type={definition.Type} " +
                                $"subtype={definition.SubType} clientMetric={(clientClearMetric ? 1u : 0u)} score={character.dungeon.clearQuestScore}");
                        }
                    }

                    bool serverProgress = definition.Type is 1 or 2 or 6;
                    byte trigger = frame.Body[4];
                    bool validTrigger = trigger == 0 ||
                                        (serverProgress && trigger != 0 && (trigger & ~0x70) == 0 &&
                                         (frame.Body.Length < 6 || frame.Body[5] == 0));

                    if (frame.ProtocolId == (ushort)ClientCommand.SET_QUEST_TRIGGER &&
                        validTrigger &&
                        !character.dungeon.dungeonLoadingPending)
                    {
                        PartyDungeonRun? run = character.dungeon.partyRun;
                        if (run is null || (partyRunSlot() >= 0 && !run.Loading && !run.Returning))
                        {
                            uint next = QuestRules.AdvanceBuildingQuestTrigger(
                                definition,
                                active.Progress,
                                character.dungeon.activeDungeonId,
                                character.dungeon.dungeonDifficulty,
                                trigger);

                            if (next != active.Progress)
                            {
                                if (!services.Characters.SetQuestProgress(
                                        character.selectedCharacter.CharacterId,
                                        questId,
                                        active.Progress,
                                        next))
                                {
                                    return DispatchResult.Disconnect;
                                }

                                DnfLog.Info(
                                    "server",
                                    $"Citris building quest character={character.selectedCharacter.CharacterId} quest={questId} " +
                                    $"dungeon={character.dungeon.activeDungeonId} trigger={trigger} progress={active.Progress}->{next}");
                                active.Progress = next;
                                character.selectedCharacter.Quests[activeIdx] = active;
                                objectiveReady = next == 0;
                            }
                        }
                    }

                    if (character.dungeon.activeDungeonId != 0 &&
                        character.dungeon.World().dungeonClearSent &&
                        !character.dungeon.dungeonLoadingPending &&
                        active.Progress != 0 &&
                        definition.Type == 1 &&
                        definition.SubType is 0 or 4 or 5 or 6)
                    {
                        byte participantCount = character.dungeon.partyRun is not null &&
                                                character.dungeon.partyRun.ClearMemberCount != 0
                            ? character.dungeon.partyRun.ClearMemberCount
                            : partyRunCount();
                        uint nextClearProgress = QuestRules.AdvanceQuestObjective(
                            definition,
                            active.Progress,
                            character.dungeon.activeDungeonId,
                            character.dungeon.dungeonDifficulty,
                            0,
                            true,
                            participantCount,
                            1,
                            character.dungeon.World().dungeonPlayMs,
                            character.dungeon.World().RevivalsUsed);
                        if (nextClearProgress != active.Progress)
                        {
                            if (!services.Characters.SetQuestProgress(
                                    character.selectedCharacter.CharacterId,
                                    questId,
                                    active.Progress,
                                    nextClearProgress))
                            {
                                return DispatchResult.Disconnect;
                            }

                            active.Progress = nextClearProgress;
                            character.selectedCharacter.Quests[activeIdx] = active;
                            objectiveReady = nextClearProgress == 0;
                        }
                    }

                    // 针对接取即发放任务目标物品（[depend give item] + [seeking]，如狂战士 809、鬼泣 803、阿修罗 834 等转职任务），
                    // 客户端不发送 SET_QUEST_TRIGGER(0) 而直接请求 FINISH_QUEST；满足目标时先将进度归零以对齐持久化约束。
                    if (!gmComplete &&
                        frame.ProtocolId == (ushort)ClientCommand.FINISH_QUEST &&
                        objectiveReady &&
                        !serverProgress &&
                        active.Progress != 0)
                    {
                        if (!services.Characters.SetQuestProgress(
                                character.selectedCharacter.CharacterId,
                                questId,
                                active.Progress,
                                0))
                        {
                            return DispatchResult.Disconnect;
                        }

                        active.Progress = 0;
                        character.selectedCharacter.Quests[activeIdx] = active;
                    }

                    bool restoreCondition = frame.ProtocolId == (ushort)ClientCommand.SET_QUEST_TRIGGER &&
                                            trigger == 1 &&
                                            (definition.Type == 0 || definition.Type == 5) &&
                                            !objectiveReady;

                    if (restoreCondition &&
                        (active.Progress != 0 ||
                         services.Characters.SetQuestProgress(character.selectedCharacter.CharacterId, questId, active.Progress, 1)))
                    {
                        active.Progress = 1;
                        character.selectedCharacter.Quests[activeIdx] = active;
                        var body = new ByteBuffer(7);
                        body.U8(1);
                        body.U16(questId);
                        body.U32(active.Progress);
                        reply.Body = body.Raw();
                        error = 0;
                    }
                    else if (frame.ProtocolId == (ushort)ClientCommand.SET_QUEST_TRIGGER &&
                             validTrigger &&
                             (objectiveReady || serverProgress) &&
                             (serverProgress ||
                              active.Progress == 0 ||
                              services.Characters.SetQuestProgress(character.selectedCharacter.CharacterId, questId, active.Progress, 0)))
                    {
                        if (!serverProgress && active.Progress != 0)
                        {
                            active.Progress = 0;
                            character.selectedCharacter.Quests[activeIdx] = active;
                        }

                        var body = new ByteBuffer(7);
                        body.U8(1);
                        body.U16(questId);
                        body.U32(serverProgress ? active.Progress : 0u);
                        reply.Body = body.Raw();
                        error = 0;
                    }
                    else if (frame.ProtocolId == (ushort)ClientCommand.FINISH_QUEST &&
                             frame.Body.Length >= 8 &&
                             BinaryHelpers.RdU16(frame.Body, 6) != 0 &&
                             (BinaryHelpers.RdU16(frame.Body, 6) == 1 || definition.Repeatable) &&
                             active.Progress == 0 &&
                             objectiveReady)
                    {
                        uint repetitions = BinaryHelpers.RdU16(frame.Body, 6);
                        List<ushort> completedIds = services.Characters.CompletedQuests(character.selectedCharacter.CharacterId);
                        var completedSet = new HashSet<ushort>(completedIds);
                        var rewards = new List<QuestItemReward>(QuestRules.QuestRewardsForCharacter(definition, completedSet));

                        ushort choice = BinaryHelpers.RdU16(frame.Body, 4);
                        bool valid = definition.Choices.Count == 0 || choice < definition.Choices.Count;
                        if (definition.Choices.Count > 0 && valid)
                            rewards.Add(definition.Choices[choice]);

                        void Scale(ref uint value)
                        {
                            ulong total = (ulong)value * repetitions;
                            if (total > uint.MaxValue)
                            {
                                valid = false;
                                return;
                            }
                            value = (uint)total;
                        }

                        for (int i = 0; i < consume.Count; i++)
                        {
                            uint scaledCount = consume[i].Count;
                            Scale(ref scaledCount);
                            consume[i] = (consume[i].ItemId, scaledCount);
                        }

                        for (int i = 0; i < rewards.Count; i++)
                        {
                            QuestItemReward r = rewards[i];
                            Scale(ref r.Count);
                            rewards[i] = r;
                        }

                        bool hasGold = false;
                        foreach (QuestItemReward r in rewards)
                        {
                            if (r.Id == 0)
                            {
                                hasGold = true;
                                break;
                            }
                        }
                        if (!hasGold)
                            gold = 0;
                        Scale(ref gold);

                        var grants = new List<QuestItemGrant>();
                        foreach (QuestItemReward reward in rewards)
                        {
                            if (reward.Id == 0 || reward.Count == 0)
                                continue;
                            if (!ItemRewardGrantRules.AppendItemRewardGrants(services, reward.Id, reward.Count, grants))
                            {
                                valid = false;
                                break;
                            }
                            byte lastSpace = grants[^1].Item.Space;
                            if (lastSpace is not (0 or 1 or 7))
                            {
                                valid = false;
                                break;
                            }
                        }

                        var career = new QuestCareerChange();
                        if (definition.RewardType is 1 or 2)
                        {
                            career.AccountId = accountId;
                            career.Job = character.selectedCharacter.Job;
                            career.PreviousGrow = character.selectedCharacter.GrowType;
                            career.TargetGrow = definition.RewardValue;
                            career.RewardType = definition.RewardType;
                            career.PreviousAwakening = character.selectedCharacter.AwakeningType;

                            var catalog = career.RewardType == 2 ? services.AwakeningSkills : services.CareerSkills;
                            ushort key = career.RewardType == 2
                                ? CharacterGrowthAndSkillRules.CareerSkillKey(career.Job, career.PreviousGrow, career.TargetGrow)
                                : CharacterGrowthAndSkillRules.CareerSkillKey(career.Job, career.TargetGrow);

                            bool foundInitial = catalog.TryGetValue(key, out List<CharacterSkill>? initialSkills);
                            valid = valid &&
                                    foundInitial &&
                                    (career.RewardType == 2
                                        ? career.PreviousGrow != 0 && career.TargetGrow == career.PreviousAwakening + 1
                                        : career.PreviousGrow == 0);

                            if (foundInitial && initialSkills is not null)
                                career.Skills = [.. initialSkills];

                            if (!valid)
                            {
                                DnfLog.Warn(
                                    "server",
                                    $"Citris quest career reward rejected quest={questId} job={career.Job} grow={career.PreviousGrow} " +
                                    $"awakening={career.PreviousAwakening} target={career.TargetGrow} rewardType={career.RewardType} catalog={(foundInitial ? 1u : 0u)}");
                            }

                            if (career.RewardType == 1)
                            {
                                // 重置已学技能并按 PVF 转职初始技能表分配槽位，自动将前 6 个主动技能填入快捷栏 (0..5)，
                                // 与新建角色、洗点水、遗忘之契约及 GM 转职保持一致。
                                valid = valid && services.ResetSkillSet(character.selectedCharacter, career.TargetGrow, career.Skills);
                            }
                        }

                        if (definition.RewardType == 20)
                        {
                            career.AccountId = accountId;
                            career.Job = character.selectedCharacter.Job;
                            career.RewardType = 20;
                            career.TargetGrow = definition.RewardValue;

                            bool hasRules = services.ExpertProduction.TryGetValue(career.TargetGrow, out ExpertProductionRules? rules);
                            bool hasSkills = services.ExpertSkills.TryGetValue(
                                CharacterGrowthAndSkillRules.CareerSkillKey(career.Job, career.TargetGrow),
                                out List<CharacterSkill>? initialExpert);

                            valid = valid && character.selectedCharacter.ExpertJob == 0 && hasRules && hasSkills;
                            if (hasSkills && initialExpert is not null)
                                career.Skills = [.. initialExpert];
                            if (hasRules && rules is not null)
                                career.InitialEndurance = rules.InitialEndurance;
                        }

                        var granted = new List<CharacterItem>();
                        var consumed = new List<CharacterItem>();
                        StoreItemResult rewardResult = StoreItemResult.Invalid;

                        if (valid &&
                            services.Characters.FinishItemQuest(
                                character.selectedCharacter.CharacterId,
                                questId,
                                gold,
                                questExperience,
                                services.ExperienceThresholds,
                                consume,
                                grants,
                                granted,
                                consumed,
                                out uint updatedGold,
                                definition.Repeatable,
                                definition.RewardType is 1 or 2 or 20 ? career : null,
                                gmComplete ? accountId : 0,
                                out rewardResult))
                        {
                            character.selectedCharacter.Gold = updatedGold;
                            var mainBagRewards = new List<CharacterItem>();
                            foreach (CharacterItem item in granted)
                            {
                                if (item.Space == 0)
                                    mainBagRewards.Add(item);
                                else
                                    otherContainerRewards.Add(item);
                            }

                            reply.Body = QuestRules.BuildItemQuestReward(
                                questId,
                                definition.Type,
                                questExperience,
                                gold,
                                mainBagRewards,
                                consumed,
                                definition.RewardType,
                                definition.RewardValue,
                                career.Skills);
                            careerReset = definition.RewardType == 1;
                            error = 0;
                            // s261：活动 73「勤劳的你」—— 仅玩家真实完成任务计入，GM 一键完成不计。
                            if (!gmComplete)
                                services.NotifyQuestCompleted(character.selectedCharacter.CharacterId, definition.Category);
                        }
                        else if (rewardResult == StoreItemResult.Full)
                        {
                            error = 4;
                        }
                    }
                }
            }
        }

        if (gmComplete && !services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
            return DispatchResult.Disconnect;

        if (error != 0)
            reply.Body = [0, error];

        var codec = new WireCodec(services.Config.Mode);
        if (error == 0 && gmNeedsQuestEntry)
        {
            // Citris FINISH_QUEST 仅在任务位于已接取列表中时标记完成，GM 直接结单需先补发一条 ACCEPT_QUEST 响应。
            var accepted = new ByteBuffer(8);
            accepted.U8(1);
            accepted.U16(questId);
            accepted.U32(0);
            accepted.U8(0);
            var entry = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.ACCEPT_QUEST,
                Body = accepted.Raw(),
            };
            byte[] entryBytes = codec.EncodeServer(entry);
            if (!TcpServer.SendAll(client, entryBytes))
                return DispatchResult.Disconnect;
        }

        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (error == 0 && frame.ProtocolId == (ushort)ClientCommand.FINISH_QUEST)
        {
            if (otherContainerRewards.Count > 0 &&
                !syncTradeInventory(otherContainerRewards, character.selectedCharacter.Gold))
            {
                return DispatchResult.Disconnect;
            }

            var money = new CharacterItem { ItemCount = character.selectedCharacter.Gold };
            reply.Type = 0;
            reply.ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST;
            reply.Body = InventoryPackets.BuildInventorySync(0, [money]);
            bytes = codec.EncodeServer(reply);
            if (!TcpServer.SendAll(client, bytes))
                return DispatchResult.Disconnect;

            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
                return DispatchResult.Disconnect;

            if (careerReset)
            {
                var skills = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_19,
                    Body = WorldAndPvpPackets.BuildSkillInfo(character.selectedCharacter),
                };
                bytes = codec.EncodeServer(skills);
                if (!TcpServer.SendAll(client, bytes))
                    return DispatchResult.Disconnect;
            }

            if (!syncExpertJob())
                return DispatchResult.Disconnect;

            // 必须按 NOTI 37（进度/等级更新）-> recoverStaminaOnLevelUp() -> sendUpdatedStats() 顺序下发：
            // 先置位客户端升级回血标记，再恢复体力至 100，最后下发含 Stamina=100 的 USERINFO(type=1) 补满 HP/MP 与上限。
            reply.ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_37;
            reply.Body = WorldAndPvpPackets.BuildProgressUpdate(character.selectedCharacter);
            bytes = codec.EncodeServer(reply);
            if (!TcpServer.SendAll(client, bytes))
                return DispatchResult.Disconnect;

            if (previousQuestLevel != 0 &&
                character.selectedCharacter.Level > previousQuestLevel &&
                !recoverStaminaOnLevelUp())
            {
                return DispatchResult.Disconnect;
            }

            if (!sendUpdatedStats())
                return DispatchResult.Disconnect;

            if (!character.dungeon.dungeonLoadingPending && !syncEvents(false))
                return DispatchResult.Disconnect;
            if (character.selectedCharacter.FatigueBuff != 0 &&
                !syncFatigue(character.dungeon.activeDungeonId != 0 && !character.dungeon.dungeonLoadingPending))
            {
                return DispatchResult.Disconnect;
            }
        }

        DnfLog.Info(
            "server",
            $"Citris quest action={frame.ProtocolId} character={character.selectedCharacter.CharacterId} quest={questId} " +
            $"rewardGold={gold} rewardExp={questExperience} error={error}");

        return DispatchResult.Continue;
    }

    internal List<ushort> availableQuests()
    {
        if (!services.Characters.RefreshDailyQuests(
                character.selectedCharacter.CharacterId,
                ExperienceAndFatigueRules.CurrentGameDay(),
                services.DailyQuestIds,
                out _))
        {
            DnfLog.Err("server", $"Citris daily quest refresh failed character={character.selectedCharacter.CharacterId}");
            return [];
        }

        List<ushort> ids = services.Characters.CompletedQuests(character.selectedCharacter.CharacterId);
        var completed = new HashSet<ushort>(ids);
        var events = new EventRuntime();
        if (!services.Characters.ReadEvents(UnixNow(), events))
            return [];

        bool valentine = false;
        foreach (EventState ev in events.Active)
        {
            if (ev.Id == 75)
            {
                valentine = true;
                break;
            }
        }

        var available = new List<ushort>();
        foreach (var quest in services.QuestCatalog)
        {
            bool eventEnabled = (valentine && quest.Key is >= 20546 and <= 20548) ||
                                (events.Effects.SeriaDecoration && quest.Key is >= 20539 and <= 20545);

            if (QuestRules.QuestAvailable(quest.Key, quest.Value, character.selectedCharacter, completed, eventEnabled))
                available.Add(quest.Key);
        }

        bool albert = available.Contains(1701);
        DnfLog.Info(
            "server",
            $"Citris Albert availability character={character.selectedCharacter.CharacterId} level={character.selectedCharacter.Level} " +
            $"job={character.selectedCharacter.Job} grow={character.selectedCharacter.GrowType} active={character.selectedCharacter.Quests.Count} " +
            $"completed={completed.Count} available={(albert ? 1u : 0u)} catalog={(services.QuestCatalog.ContainsKey(1701) ? 1u : 0u)}");

        return available;
    }

    internal bool advanceQuestObjectives(uint monster, bool cleared, byte enemyType = 1)
    {
        for (int qIdx = 0; qIdx < character.selectedCharacter.Quests.Count; qIdx++)
        {
            CharacterQuest active = character.selectedCharacter.Quests[qIdx];
            if (!services.QuestCatalog.TryGetValue(active.Id, out var questFields) ||
                !QuestRules.ReadQuestDefinition(questFields, out QuestDefinition quest))
            {
                continue;
            }

            if (monster != 0 && !cleared)
            {
                if (!QuestRules.ReadMonsterQuestRewards(questFields, out List<MonsterQuestReward> rewards))
                {
                    DnfLog.Warn("server", $"Citris invalid monster quest reward definition quest={active.Id}");
                    continue;
                }

                rewards = QuestRules.FilterMonsterQuestRewardsForDifficulty(
                    rewards,
                    enemyType,
                    monster,
                    character.dungeon.activeDungeonId,
                    character.dungeon.dungeonDifficulty);

                Random rng = QuestRandom;
                while (rewards.Count > 0)
                {
                    int index = DungeonRandom.NextInt32Inclusive(rng, 0, rewards.Count - 1);
                    MonsterQuestReward row = rewards[index];
                    uint count = 0;
                    for (uint trial = 0; trial < row.Trials; trial++)
                    {
                        if (DungeonRandom.NextUInt32Inclusive(rng, 0, 99) < row.Chance)
                            count++;
                    }

                    DnfLog.Info(
                        "server",
                        $"Citris quest-item roll character={character.selectedCharacter.CharacterId} quest={active.Id} enemy={monster} " +
                        $"type={enemyType} item={row.Item} trials={row.Trials} chance={row.Chance} hits={count}");

                    if (count == 0)
                        break;

                    if (!ItemRewardGrantRules.MakeItemRewardGrant(services, row.Item, count, out QuestItemGrant grant))
                        break;

                    var delivered = new List<CharacterItem>();
                    StoreItemResult result = services.Characters.GrantQuestItem(
                        character.selectedCharacter.CharacterId,
                        active.Id,
                        grant,
                        row.Limit,
                        delivered);

                    if (result == StoreItemResult.DatabaseError)
                        return false;
                    if (result != StoreItemResult.Ok)
                        break;

                    if (grant.Item.ItemCount == 0)
                    {
                        rewards.RemoveAt(index);
                        continue;
                    }

                    if (!syncTradeInventory(delivered, character.selectedCharacter.Gold))
                        return false;

                    DnfLog.Info(
                        "server",
                        $"Citris monster quest item character={character.selectedCharacter.CharacterId} quest={active.Id} monster={monster} " +
                        $"item={row.Item} count={grant.Item.ItemCount} slot={(delivered.Count == 0 ? 0u : delivered[0].SlotIndex)}");
                    break;
                }
            }

            if (cleared && active.Progress != 0 && character.dungeon.rewardedClearQuests.Add(active.Id))
            {
                if (!QuestRules.ReadClearQuestItemRewards(questFields, out List<ClearQuestItemReward> rewards))
                {
                    DnfLog.Warn("server", $"Citris invalid clear quest reward definition quest={active.Id}");
                    continue;
                }

                rewards = QuestRules.FilterClearQuestItemRewardsForDifficulty(
                    rewards,
                    character.dungeon.activeDungeonId,
                    character.dungeon.dungeonDifficulty);

                Random rng = QuestRandom;
                foreach (ClearQuestItemReward row in rewards)
                {

                    ItemDefinition item = services.ResolveItemDefinition(row.Item);
                    uint trials = item.Stackable ? row.Trials : 1u;
                    uint count = 0;
                    for (uint trial = 0; trial < trials; trial++)
                    {
                        if (DungeonRandom.NextUInt32Inclusive(rng, 0, 99) <= row.Chance)
                            count++;
                    }

                    if (count == 0)
                        continue;

                    if (!ItemRewardGrantRules.MakeItemRewardGrant(services, row.Item, count, out QuestItemGrant grant))
                        continue;

                    var delivered = new List<CharacterItem>();
                    StoreItemResult result = services.Characters.GrantQuestItem(
                        character.selectedCharacter.CharacterId,
                        active.Id,
                        grant,
                        row.Limit,
                        delivered);

                    if (result == StoreItemResult.DatabaseError)
                        return false;
                    if (result != StoreItemResult.Ok || delivered.Count == 0)
                        continue;

                    if (!syncTradeInventory(delivered, character.selectedCharacter.Gold))
                        return false;

                    DnfLog.Info(
                        "server",
                        $"Citris clear quest item character={character.selectedCharacter.CharacterId} quest={active.Id} " +
                        $"dungeon={row.Dungeon} item={row.Item} count={grant.Item.ItemCount}");
                }
            }

            byte participantCount = character.dungeon.partyRun is not null &&
                                    character.dungeon.partyRun.ClearMemberCount != 0 &&
                                    cleared
                ? character.dungeon.partyRun.ClearMemberCount
                : partyRunCount();

            uint next = QuestRules.AdvanceQuestObjective(
                quest,
                active.Progress,
                character.dungeon.activeDungeonId,
                character.dungeon.dungeonDifficulty,
                monster,
                cleared,
                participantCount,
                enemyType,
                character.dungeon.World().dungeonPlayMs,
                character.dungeon.World().RevivalsUsed);

            if (next == active.Progress)
                continue;

            if (!services.Characters.SetQuestProgress(character.selectedCharacter.CharacterId, active.Id, active.Progress, next))
                return false;

            active.Progress = next;
            character.selectedCharacter.Quests[qIdx] = active;
            DnfLog.Info(
                "server",
                $"Citris quest objective character={character.selectedCharacter.CharacterId} quest={active.Id} " +
                $"dungeon={character.dungeon.activeDungeonId} difficulty={character.dungeon.dungeonDifficulty} " +
                $"monster={monster} clear={(cleared ? 1u : 0u)} progress={next}");
        }

        return true;
    }
}
