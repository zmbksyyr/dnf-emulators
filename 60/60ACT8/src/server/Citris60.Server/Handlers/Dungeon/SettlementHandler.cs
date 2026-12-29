namespace Citris60.Server;

/// <summary>
/// 通关评分计算（SET_PLAY_RESULT -> 34/35/37/5）、结算经验多项加成汇总、难度解锁、
/// 得分滚动确认（SCORE_SCROLL_STATE）、翻牌权限同步（CARD_SELECT_RIGHT_STATE）与免费/黄金翻牌认领（SELECT_CARD）处理器
/// （对应 C++ handlers/settlement.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    /// <summary>
    /// 查询当前会话通关指定地下城可获得的频道经验加成百分比。
    /// Citris2009 单频道（ch01.Citris）客户端提示“通关[Citris]的任意地下城可获额外频道经验”，
    /// 因此对任意有效地下城统一生效 CitrisAllDungeonBonusPercent（默认 10%）；
    /// CitrisCore / Hf2009 多频道前端严格保留原版按频道区域标签匹配的规则。
    /// </summary>
    internal bool LookupSessionChannelBonus(ushort dungeonId, out byte percent)
    {
        if (_frontend.Profile == FrontendProfile.Citris2009)
        {
            percent = dungeonId != 0 ? services.CitrisAllDungeonBonusPercent : (byte)0;
            return dungeonId != 0;
        }

        return services.ChannelBonuses.Lookup(
            services.ChannelServerGroup,
            channelId,
            dungeonId,
            out percent);
    }

    /// <summary>
    /// 将 Citris 2009 原生评分总分（0..140，由 Style 0..70 + Technic 0..70 + 受击扣分构成）
    /// 按 DNF.exe 0x0052C470 评级档位（105/95/85/70/55/45/40/35）映射为 rank_system.etc 的 0..100 评分值。
    /// </summary>
    private static byte MapDungeonTotalToPlayResultScore(int total)
    {
        int clamped = Math.Clamp(total, 0, 140);
        if (clamped >= 105) return 100; // SSS (>= 99)
        if (clamped >= 95) return 98;   // SS  (>= 97)
        if (clamped >= 85) return 95;   // S   (>= 95)
        if (clamped >= 70) return 85;   // A   (>= 81)
        if (clamped >= 55) return 78;   // B   (>= 76)
        if (clamped >= 45) return 72;   // C   (>= 71)
        if (clamped >= 40) return 67;   // D   (>= 66)
        if (clamped >= 35) return 62;   // E   (>= 61)
        return (byte)Math.Clamp(clamped, 0, 60); // F
    }

    /// <summary>
    /// 解析 CMD 49 (SET_PLAY_RESULT) 载荷，兼容 CitrisCore 1 字节评分包与 Citris 2009 原版 28/32 字节评分报告，
    /// 并输出本角色未加锁原始分（用于组队共享基准，不污染队友）与叠加本角色 //style / //tech 锁分后的最终结算分。
    /// </summary>
    private bool ResolvePlayResultScores(
        ReadOnlySpan<byte> body,
        PartyDungeonRun? run,
        out byte sharedBaseScore,
        out byte effectiveScore)
    {
        sharedBaseScore = 0;
        effectiveScore = 0;
        if (body.Length == 0)
            return false;

        int lockedStyle = character.dungeon.lockedStyleScore;
        int lockedTech = character.dungeon.lockedTechnicScore;
        bool hasLocks = lockedStyle >= 0 || lockedTech >= 0;

        bool isLegacyReport = body.Length >= 22;
        if (isLegacyReport)
        {
            int hitAdjustment = Math.Clamp(unchecked((int)BinaryHelpers.RdU32(body.Slice(12, 4))), -70, 0);
            int rawStyle = Math.Clamp((int)BinaryHelpers.RdU16(body.Slice(16, 2)), 0, 70);
            int rawTech = Math.Clamp((int)BinaryHelpers.RdU16(body.Slice(18, 2)), 0, 70);

            sharedBaseScore = MapDungeonTotalToPlayResultScore(rawStyle + rawTech + hitAdjustment);
            if (run is not null && run.ScoreKnown && !hasLocks)
            {
                effectiveScore = run.Score;
                return true;
            }

            int finalStyle = lockedStyle >= 0 ? lockedStyle : rawStyle;
            int finalTech = lockedTech >= 0 ? lockedTech : rawTech;
            effectiveScore = hasLocks
                ? MapDungeonTotalToPlayResultScore(finalStyle + finalTech + hitAdjustment)
                : sharedBaseScore;
            return true;
        }

        byte rawScore = body[0];
        if (rawScore > 100)
            return false;

        sharedBaseScore = rawScore;
        if (run is not null && run.ScoreKnown)
        {
            int mySlot = partyRunSlot();
            byte memberBase = (mySlot >= 0 && run.Members[mySlot].HasScore)
                ? run.Members[mySlot].Score
                : run.Score;
            rawScore = hasLocks ? memberBase : run.Score;
        }

        if (!hasLocks)
        {
            effectiveScore = rawScore;
            return true;
        }

        int fallbackHalf = (int)Math.Round(rawScore * 0.7);
        int styleVal = lockedStyle >= 0 ? lockedStyle : fallbackHalf;
        int techVal = lockedTech >= 0 ? lockedTech : fallbackHalf;
        effectiveScore = MapDungeonTotalToPlayResultScore(styleVal + techVal);
        return true;
    }

    internal DispatchResult Handle_SET_PLAY_RESULT(WireFrame frame)
    {
        DungeonWorldState world = character.dungeon.World();
        if (world.Altar is not null)
            return DispatchResult.Continue;

        byte previousLevel = character.selectedCharacter.Level;
        if (!character.selectedCharacterValid ||
            !world.dungeonClearSent ||
            character.dungeon.playResultSent ||
            frame.Body.Length == 0 ||
            services.Pvf is null)
        {
            return DispatchResult.Continue;
        }

        PartyDungeonRun? run = character.dungeon.partyRun;
        if (!ResolvePlayResultScores(frame.Body, run, out byte sharedBaseScore, out byte effectiveScore))
        {
            DnfLog.Warn("server", "Citris play-result rejected: invalid score payload");
            return DispatchResult.Continue;
        }

#if !VANILLA
        // 2026-12-21 phase12 OP·105度游戏管家「副本固定 3S（评分200）」：按角色强制满分 100（SSS 档）。
        if (services.Qol.IsScore3s(character.selectedCharacter.CharacterId))
        {
            effectiveScore = 100;
            sharedBaseScore = 100;
        }
#endif

        bool channelRuleFound = LookupSessionChannelBonus(
            character.dungeon.activeDungeonId,
            out byte channelPercent);

        DnfLog.Info(
            "server",
            $"Citris clear-exp channel-rule group={services.ChannelServerGroup} channel={channelId} " +
            $"dungeon={character.dungeon.activeDungeonId} known={(channelRuleFound ? 1u : 0u)} percent={channelPercent}");

        if (world.dungeonPlayMs > uint.MaxValue ||
            !DungeonAndTowerPackets.BuildPlayResult(
                services.PlayResultRules,
                character.dungeon.activeDungeonId,
                character.dungeon.dungeonDifficulty,
                effectiveScore,
                (uint)world.dungeonPlayMs,
                out byte[] playResultBody,
                out int rankBonusIndex))
        {
            DnfLog.Warn("server", "Citris play-result rejected: invalid score, duration or PVF");
            return DispatchResult.Continue;
        }

        var result = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_34,
            Body = playResultBody,
        };

        if (run is not null && !run.ScoreKnown)
        {
            int slot = partyRunSlot();
            if (slot < 0)
                return DispatchResult.Disconnect;

            run.Members[slot].HasScore = true;
            run.Members[slot].Score = sharedBaseScore;
            if (slot != run.Leader)
                return DispatchResult.Continue;

            // 队内共享基准分始终记录队长未加锁的原始分，确保 //style / //tech 仅对本人本局生效、不波及队友。
            run.Score = sharedBaseScore;
            run.ScoreKnown = true;
        }

        character.dungeon.clearQuestScore = result.Body[5] + result.Body[6];
        var codec = new WireCodec(services.Config.Mode);

        if (!character.dungeon.clearCards.Ready)
        {
            if (!DungeonLoader.FindListPath(services.Pvf.ReadText("dungeon/dungeon.lst"), character.dungeon.activeDungeonId, out string dungeonPath))
                return DispatchResult.Continue;

            string dungeonText = string.IsNullOrEmpty(world.mazeScript)
                ? services.Pvf.ReadText("dungeon/" + dungeonPath)
                : world.mazeScript;

            if (!DungeonLoader.ReadIntPair(dungeonText, "size", out int width, out int height) ||
                width < 1 || height < 1 || width > 256 || height > 256)
            {
                return DispatchResult.Continue;
            }

            uint totalRooms = 0;
            uint clearedRooms = 0;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if (DungeonLoader.ParseDungeonRoomCode(dungeonText, x, y, out string code) && code != "AA")
                        totalRooms++;
                }
            }

            foreach (var room in world.roomLiveUids)
            {
                bool blocking = false;
                foreach (ushort uid in room.Value)
                {
                    if (!world.conditionalMonsters.TryGetValue(uid, out bool dormant) || !dormant)
                    {
                        blocking = true;
                        break;
                    }
                }
                if (!blocking)
                    clearedRooms++;
            }

            if (run is not null)
            {
                if (!preparePartyCards(rankBonusIndex, clearedRooms, totalRooms))
                    return DispatchResult.Continue;
            }
            else
            {
                float rankFactor = rankBonusIndex >= 0 ? services.ExperienceParametersData.Rank[rankBonusIndex] : 0f;
                if (!services.RollClearCards(
                        character.dungeon.activeBasisLevel,
                        character.dungeon.dungeonDifficulty,
                        clearedRooms,
                        totalRooms,
                        world.dungeonKillsByKind.AsSpan(),
                        rankFactor,
                        out ClearCards rolledCards,
                        1,
                        accountId))
                {
                    DnfLog.Err(
                        "server",
                        $"Citris clear card generation failed dungeon={character.dungeon.activeDungeonId} cleared={clearedRooms} rooms={totalRooms}");
                    return DispatchResult.Continue;
                }
                character.dungeon.clearCards = rolledCards;

                if (services.ActiveEventEffects(out EventEffects cardEvents))
                {
                    // id=19「黄金卡牌活动」自定义模拟：通关黄金翻牌免费。
                    if (cardEvents.FreeGoldCard && character.dungeon.clearCards.Cost != 0)
                    {
                        DnfLog.Info("event", $"free gold card event applied dungeon={character.dungeon.activeDungeonId} oldCost={character.dungeon.clearCards.Cost}");
                        character.dungeon.clearCards.Cost = 0;
                    }

                    // id=16「多送一张黄金卡牌」/ id=29「网吧卡牌活动」自定义模拟：按活动张数用邮件补发黄金翻牌奖励。
                    if (cardEvents.ExtraGoldCardMailCount > 0 &&
                        !MailExtraGoldCards(
                            character.dungeon.activeBasisLevel,
                            character.dungeon.dungeonDifficulty,
                            clearedRooms,
                            totalRooms,
                            world.dungeonKillsByKind.AsSpan(),
                            rankFactor,
                            cardEvents.ExtraGoldCardMailCount))
                    {
                        DnfLog.Warn("event", $"extra gold card mail failed dungeon={character.dungeon.activeDungeonId} count={cardEvents.ExtraGoldCardMailCount}");
                    }
                }
            }

            DnfLog.Info(
                "server",
                $"Citris clear cards prepared cleared={clearedRooms} rooms={totalRooms} gold={character.dungeon.clearCards.Free.Gold} " +
                $"freeItem={character.dungeon.clearCards.Free.Item.ItemId} paidItem={character.dungeon.clearCards.Paid.Item.ItemId} " +
                $"cost={character.dungeon.clearCards.Cost}");
        }

        if (character.dungeon.eventDungeonTicketConsumed && !character.dungeon.eventDungeonRewardAwarded)
        {
            if (!DungeonLoader.FindListPath(services.Pvf.ReadText("dungeon/dungeon.lst"), character.dungeon.activeDungeonId, out string path))
                return DispatchResult.Continue;

            var delivered = new List<CharacterItem>();
            uint gold = character.selectedCharacter.Gold;
            bool awarded = character.dungeon.eventDungeonRewardAwarded;
            if (!EventDungeonRewardRules.GrantEventDungeonClearReward(
                    character.selectedCharacter.CharacterId,
                    services.Pvf.ReadText("dungeon/" + DungeonLoader.LowerPath(path)),
                    true,
                    ref awarded,
                    delivered,
                    ref gold,
                    (uint itemId, uint count, out QuestItemGrant grant) =>
                        ItemRewardGrantRules.MakeItemRewardGrant(services, itemId, count, out grant),
                    services.Characters.StoreCardReward))
            {
                return DispatchResult.Continue;
            }

            character.dungeon.eventDungeonRewardAwarded = awarded;
            if (delivered.Count > 0 && !syncTradeInventory(delivered, gold))
                return DispatchResult.Disconnect;
        }

        if (!character.dungeon.clearExperienceAwarded)
        {
            if (!services.Characters.ReadCofPoints(character.selectedCharacter.CharacterId, out uint cofPoints))
                return DispatchResult.Disconnect;
            character.selectedCharacter.CofPoints = cofPoints;

            ExperienceParameters expParams = services.ExperienceParametersData;
            var input = new ExperienceRewardInput();
            if (!channelRuleFound ||
                character.dungeon.activeBasisLevel == 0 ||
                !expParams.Valid ||
                character.dungeon.dungeonDifficulty >= expParams.Difficulty.Length ||
                !services.Characters.GetMonsterRewardExp(character.dungeon.activeBasisLevel, out uint baseMonsterExp))
            {
                DnfLog.Warn(
                    "server",
                    $"Citris clear-exp missing reward inputs dungeon={character.dungeon.activeDungeonId} basis={character.dungeon.activeBasisLevel}");
                return DispatchResult.Continue;
            }

            input.BaseMonsterExp = baseMonsterExp;
            input.KilledMonsterCount = world.dungeonKillCount;
            input.PartyMemberCount = run is not null && run.ClearMemberCount != 0 ? run.ClearMemberCount : partyRunCount();
            input.PartyBonusRate = expParams.Party[input.PartyMemberCount - 1];
            input.DifficultyBonusRate = expParams.Difficulty[character.dungeon.dungeonDifficulty];
            input.DungeonExpWeight = character.dungeon.activeExperienceWeight;
            input.LevelPenaltyRate = ExperienceAndFatigueRules.Act8ExperiencePenalty(
                character.selectedCharacter.Level,
                character.dungeon.activeBasisLevel);
            input.RankBonusRate = rankBonusIndex >= 0 ? expParams.Rank[rankBonusIndex] : 0f;
            input.ChannelBonusPercent = channelPercent;

            // A66 CalcAvatarBonus：队内任意成员穿戴时装均可惠及全队；宠物经验加成仅检查角色自身装备的宠物。
            long nowSec = UnixNow();
            List<CharacterItem> equipped = services.Characters.ListItems(character.selectedCharacter.CharacterId);

            bool HasAvatar(IReadOnlyList<CharacterItem> items)
            {
                foreach (CharacterItem item in items)
                {
                    if (item.Space == 3 && item.SlotIndex <= 8 && item.ItemKey != 0 &&
                        (item.ExpiresAt == 0 || item.ExpiresAt > nowSec))
                    {
                        return true;
                    }
                }
                return false;
            }

            bool avatar = HasAvatar(equipped);
            if (run is not null && !avatar)
            {
                foreach (PartyDungeonMember member in run.Members)
                {
                    if (member.Active && member.Character != 0 && HasAvatar(services.Characters.ListItems(member.Character)))
                    {
                        avatar = true;
                        break;
                    }
                }
            }

            input.AvatarBonusPercent = avatar ? (partyRunCount() > 1 ? (ushort)5 : (ushort)2) : (ushort)0;

            bool hasPet = false;
            foreach (CharacterItem item in equipped)
            {
                if (item.Space == 3 && item.SlotIndex == 19 && item.CreatureUid != 0 && item.ItemKey != 0 &&
                    (item.ExpiresAt == 0 || item.ExpiresAt > nowSec))
                {
                    hasPet = true;
                    break;
                }
            }
            input.PetBonusPercent = hasPet ? (ushort)5 : (ushort)0;

            if (!timedItemExperience(out float itemBonusRate))
                return DispatchResult.Disconnect;
            input.ItemBonusRate = itemBonusRate;

            var rewardPremiums = new List<PremiumState>();
            if (!services.Characters.LoadPremiums(accountId, rewardPremiums))
                return DispatchResult.Disconnect;

            if (PremiumRules.PremiumActive(rewardPremiums, PremiumKind.BlackDiamond, nowSec))
            {
                var definitions = services.PremiumDefinitions();
                if (!definitions.TryGetValue(PremiumRules.CitrisPremiumKind((ushort)PremiumKind.BlackDiamond), out PremiumDefinition? bonus))
                    return DispatchResult.Disconnect;
                input.PremiumBonusPercent = bonus.ExperiencePercent;
            }

            if (PremiumRules.PremiumActive(rewardPremiums, PremiumKind.QqPcRoom, nowSec))
            {
                var definitions = services.PremiumDefinitions();
                if (!definitions.TryGetValue((ushort)PremiumKind.QqPcRoom, out PremiumDefinition? bonus))
                    return DispatchResult.Disconnect;
                input.PcRoomBonusPercent = bonus.ExperiencePercent;
            }

            DnfLog.Info(
                "server",
                $"Citris clear-exp inputs level={character.selectedCharacter.Level} basis={character.dungeon.activeBasisLevel} " +
                $"monsterExp={input.BaseMonsterExp} kills={input.KilledMonsterCount} difficulty={character.dungeon.dungeonDifficulty} " +
                $"difficultyRate={input.DifficultyBonusRate:G9} partyRate={input.PartyBonusRate:G9} dungeonWeight={input.DungeonExpWeight:G9} " +
                $"penalty={input.LevelPenaltyRate:G9} rankRate={input.RankBonusRate:G9} channel={input.ChannelBonusPercent}");

            EventEffects events;
            if (run is not null && run.ClearEventsKnown)
                events = run.ClearEvents;
            else if (!services.ActiveEventEffects(out events))
                return DispatchResult.Disconnect;

            // id=3 加倍经验值 + id=43「越战越勇」自定义模拟（全职业通关经验）+ id=6「引导频道」。
            // s196：id=6 在 GM 指定频道列表（GuideChannels，1 个或多个）内通关 +NoviceClearExpPercent%（不限等级，命中任一即生效）；
            //       未指定频道时沿用旧规则：Lv ≤ 18 的新手角色全频道 +NoviceClearExpPercent%。
            ushort guideChannelPercent = 0;
            if (events.NoviceClearExpPercent > 0)
            {
                bool guideHit = events.GuideChannels.Count > 0
                    ? events.GuideChannels.Contains(channelId)
                    : character.selectedCharacter.Level <= 18;
                if (guideHit)
                    guideChannelPercent = events.NoviceClearExpPercent;
                DnfLog.Info(
                    "server",
                    $"Citris guide-channel exp channel={channelId} configured={events.GuideChannels.Count} " +
                    $"hit={(guideHit ? 1u : 0u)} percent={events.NoviceClearExpPercent}");
            }
            input.EventBonusPercent = (ushort)Math.Min(ushort.MaxValue,
                events.ClearExperiencePercent + events.ClearExpBonusPercent + guideChannelPercent);
            // s158：成长之幸运光环（7451，type 2，value 20000 → +100% 通关经验），频道光环不跟随快照，按当前频道实时判定
            if (services.TryGetChannelAura(channelId, 2, out ChannelAuraEntry expAura) && expAura.Value > 10000)
            {
                uint auraPercent = (expAura.Value - 10000) / 100;
                input.EventBonusPercent = (ushort)Math.Min(ushort.MaxValue, input.EventBonusPercent + auraPercent);
            }
            if (events.BurningFatigue && character.dungeon.towerFloor == 0)
            {
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
                    return DispatchResult.Disconnect;
                input.BurningBonusPercent = services.Characters.BurningExperiencePercent(current.CumulativeFatigue);
            }

            if (run is not null && input.PartyMemberCount > 1)
            {
                if (!run.ClearEventsKnown)
                    return DispatchResult.Continue;
                input.PartyEventBonusPercent = run.ClearPartyEventPercent;
            }

            if (events.SuppressExperienceItem)
                input.ItemBonusRate = 0f;

            if (!ExperienceAndFatigueRules.CalculateCitrisBaseClearExp(input, out ClearExperienceReward reward))
            {
                DnfLog.Warn("server", $"Citris clear-exp calculation rejected dungeon={character.dungeon.activeDungeonId}");
                return DispatchResult.Continue;
            }

            if (character.dungeon.dungeonUsesCof)
                ExperienceAndFatigueRules.ApplyCofPenalty(reward, character.selectedCharacter.CofPoints, events.CofPenaltyReliefPercent);

            if (!guildSkillExperience(reward.Base, out uint guildSkillBonus) ||
                (ulong)reward.Total + guildSkillBonus > uint.MaxValue)
            {
                return DispatchResult.Disconnect;
            }

            reward.Total += guildSkillBonus;
            DnfLog.Info(
                "guild",
                $"skill experience character={character.selectedCharacter.CharacterId} base={reward.Base} bonus={guildSkillBonus}");

            GuildRules guildRules = SocialAndGuildRules.ReadGuildRules(services.Pvf.ReadText("etc/guild.etc"));
            if (!guildRules.Valid)
                return DispatchResult.Disconnect;

            bool guildEligible = input.LevelPenaltyRate >= 1.0f;
            if (DungeonLoader.FindListPath(services.Pvf.ReadText("dungeon/dungeon.lst"), character.dungeon.activeDungeonId, out string guildDungeonPath))
            {
                var fields = QuestRules.ReadQuestFields(services.Pvf.ReadText("dungeon/" + DungeonLoader.LowerPath(guildDungeonPath)));
                if (!QuestRules.QuestNumbers(fields, "[risk dungeon]", out List<int> risk) || risk.Count > 1)
                    return DispatchResult.Disconnect;
                guildEligible = guildEligible || (risk.Count > 0 && risk[0] != 0);
            }

            var guildMembers = new List<long>();
            if (!services.Characters.CompleteGuildExperience(
                    character.selectedCharacter.CharacterId,
                    guildEligible,
                    guildRules.Levels,
                    guildMembers,
                    out uint guildAdded,
                    events.GuildExpPercent))
            {
                return DispatchResult.Disconnect;
            }

            if (guildAdded > 0)
                character.guildExperienceDirty = true;

            if (guildMembers.Count > 0)
                services.Town.MarkGuildChanged(guildMembers);

            DnfLog.Info(
                "guild",
                $"clear character={character.selectedCharacter.CharacterId} eligible={(guildEligible ? 1u : 0u)} added={guildAdded}");

            if (character.selectedCharacter.Level >= ExperienceAndFatigueRules.CharacterLevelLimit)
                reward = new ClearExperienceReward();

            uint total = character.selectedCharacter.Exp;
            uint mentorBonus = 0;
            if (reward.Total != 0)
            {
                if (!services.Mentors.AwardExperience(
                        services,
                        character.actorConnection,
                        reward.Total,
                        reward.Base,
                        true,
                        out mentorBonus,
                        out uint nextTotal,
                        out byte nextLevel))
                {
                    DnfLog.Warn("server", "Citris clear-exp database update failed");
                    return DispatchResult.Continue;
                }
                total = nextTotal;
                character.selectedCharacter.Level = nextLevel;
            }

            character.dungeon.clearExperienceAwarded = true;
            character.selectedCharacter.Exp = total;
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
                return DispatchResult.Disconnect;

            reward.Total += mentorBonus;
            character.dungeon.clearCards.MentorExperience = mentorBonus;
            character.dungeon.clearCards.AvatarExperience = reward.Avatar;
            character.dungeon.clearCards.PetExperience = reward.Pet;

            DnfLog.Info(
                "server",
                $"Citris equipment clear-exp character={character.selectedCharacter.CharacterId} " +
                $"avatarRate={input.AvatarBonusPercent} avatar={reward.Avatar} petRate={input.PetBonusPercent} pet={reward.Pet}");

            character.dungeon.clearCards.Experience = reward;
            character.dungeon.clearCards.EventFallbackExperience = reward.Item;
            character.dungeon.clearCards.EventType = reward.Event != 0 ? (byte)1 : (byte)0;
            character.dungeon.clearCards.EventExperience = reward.Event;
            character.dungeon.clearCards.EventFallbackExperience = reward.Burning;
            character.dungeon.clearCards.PartyEventExperience = reward.PartyEvent;

            DnfLog.Info(
                "server",
                $"Citris item clear-exp character={character.selectedCharacter.CharacterId} rate={input.ItemBonusRate} base={reward.Base} bonus={reward.Item}");

            character.dungeon.clearCards.PartyExperience = input.PartyBonusRate > 1.0f
                ? reward.Base - (uint)(reward.Base / (double)input.PartyBonusRate)
                : 0u;
            character.dungeon.clearCards.PcRoomExperience = reward.PcRoom;
            character.dungeon.clearCards.PremiumExperience = reward.Premium;

            DnfLog.Info(
                "server",
                $"Citris black diamond clear-exp account={accountId} rate={input.PremiumBonusPercent} base={reward.Base} bonus={reward.Premium}");
            DnfLog.Info(
                "server",
                $"Citris QQ PC room clear-exp account={accountId} rate={input.PcRoomBonusPercent} base={reward.Base} bonus={reward.PcRoom}");

            // s256：活动 16「一个人怕孤单」—— 本轮活动生效期间实际通关时判定好友/公会组队与地区并累计/发奖（每人本局只结算一次）
            if (!AwardEventPartyClear(run))
                return DispatchResult.Disconnect;

            character.dungeon.clearExperienceAwarded = true;
            DnfLog.Info(
                "server",
                $"Citris clear-exp committed dungeon={character.dungeon.activeDungeonId} basis={character.dungeon.activeBasisLevel} " +
                $"kills={world.dungeonKillCount} base={reward.Base} rank={reward.Rank} channel={reward.Channel} " +
                $"eventRate={input.EventBonusPercent} event={reward.Event} " +
                $"gained={reward.Total} total={total}");
        }

        byte unlockedDifficulty = character.tutorialActive
            ? (byte)0
            : DungeonPermissionRules.UnlockedDungeonDifficulty(character.dungeon.dungeonDifficulty, rankBonusIndex);

        if (unlockedDifficulty != 0)
        {
            if (!DungeonLoader.FindListPath(services.Pvf.ReadText("dungeon/dungeon.lst"), character.dungeon.activeDungeonId, out string dungeonPath))
                return DispatchResult.Continue;

            List<int> minimum = CharacterGrowthAndSkillRules.LearningNumbers(
                CharacterGrowthAndSkillRules.LearningText(services.Pvf.ReadText("dungeon/" + DungeonLoader.LowerPath(dungeonPath))),
                "minimum required level");

            var permissions = services.Characters.DungeonPermissions(accountId);
            byte previous = DungeonPermissionRules.HighestDungeonDifficulty(permissions, character.dungeon.activeDungeonId);

            if (minimum.Count == 1 &&
                minimum[0] >= 0 &&
                character.selectedCharacter.Level >= minimum[0] &&
                unlockedDifficulty > previous)
            {
                if (!services.Characters.RaiseDungeonPermission(
                        character.selectedCharacter.CharacterId,
                        character.dungeon.activeDungeonId,
                        unlockedDifficulty))
                {
                    DnfLog.Err(
                        "server",
                        $"Citris dungeon unlock database failure character={character.selectedCharacter.CharacterId} dungeon={character.dungeon.activeDungeonId}");
                    return DispatchResult.Continue;
                }

                var permission = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_5,
                    Body = DungeonAndTowerPackets.BuildDungeonPermissions([(character.dungeon.activeDungeonId, unlockedDifficulty)]),
                };
                byte[] permissionBytes = codec.EncodeServer(permission);
                if (!TcpServer.SendAll(client, permissionBytes))
                    return DispatchResult.Disconnect;

                DnfLog.Info(
                    "server",
                    $"Citris dungeon unlocked account={accountId} character={character.selectedCharacter.CharacterId} " +
                    $"dungeon={character.dungeon.activeDungeonId} cleared={character.dungeon.dungeonDifficulty} " +
                    $"score={effectiveScore} rankIndex={rankBonusIndex} previous={previous} unlocked={unlockedDifficulty}");
            }
        }

        var expNotice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_37,
            Body = WorldAndPvpPackets.BuildProgressUpdate(character.selectedCharacter),
        };
        byte[] expBytes = codec.EncodeServer(expNotice);
        if (!TcpServer.SendAll(client, expBytes))
            return DispatchResult.Continue;

        if (character.selectedCharacter.Level > previousLevel &&
            (!recoverStaminaOnLevelUp() || !sendUpdatedStats()))
        {
            return DispatchResult.Continue;
        }

        byte[] bytes = codec.EncodeServer(result);
        bool scoreSent = TcpServer.SendAll(client, bytes);
        if (scoreSent)
        {
            if (run is not null)
            {
                int slot = partyRunSlot();
                if (slot < 0)
                    return DispatchResult.Disconnect;

                run.Members[slot].Cards = CloneClearCards(character.dungeon.clearCards);
                run.Members[slot].ResultRequested = true;
                character.dungeon.playResultSent = true;
                return sendPartySettlement() ? DispatchResult.Continue : DispatchResult.Disconnect;
            }

            var settlement = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_35,
                Body = DungeonAndTowerPackets.BuildClearReward(
                    character.dungeon.clearCards,
                    EventStateHelpers.HasPartyEventExperienceField(character.eventPacket)),
            };
            byte[] settlementBytes = codec.EncodeServer(settlement);
            character.dungeon.playResultSent = TcpServer.SendAll(client, settlementBytes);
            DnfLog.Info(
                "server",
                $"Citris clear reward 35 sent={(character.dungeon.playResultSent ? 1u : 0u)} body={BinaryHelpers.HexPrefix(settlement.Body, 192)}");
        }

        DnfLog.Info(
            "server",
            $"Citris play-result 49 -> 34 score={effectiveScore} base={sharedBaseScore} " +
            $"lockStyle={character.dungeon.lockedStyleScore} lockTech={character.dungeon.lockedTechnicScore} " +
            $"elapsed={world.dungeonPlayMs} body={BinaryHelpers.HexPrefix(result.Body)} ok={(character.dungeon.playResultSent ? 1u : 0u)}");

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_SCORE_SCROLL_STATE(WireFrame frame)
    {
        if (!character.selectedCharacterValid ||
            !character.dungeon.clearCards.Ready ||
            !character.dungeon.playResultSent ||
            character.dungeon.clearCards.ScoreScrolled)
        {
            return DispatchResult.Continue;
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.SCORE_SCROLL_STATE,
            Body = [1],
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        character.dungeon.clearCards.ScoreScrolled = true;
        DnfLog.Info("server", "Citris score scroll acknowledged (72)");
        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_CARD_SELECT_RIGHT_STATE(WireFrame frame)
    {
        if (!character.selectedCharacterValid ||
            !character.dungeon.clearCards.Ready ||
            !character.dungeon.playResultSent ||
            !character.dungeon.clearCards.ScoreScrolled ||
            character.dungeon.clearCards.SelectionClosed)
        {
            return DispatchResult.Continue;
        }

        var ready = new ByteBuffer(9);
        ready.U8(1);
        if (character.dungeon.partyRun is not null)
        {
            foreach (PartyDungeonMember member in character.dungeon.partyRun.Members)
            {
                if (!member.Active)
                {
                    ready.U16(ushort.MaxValue);
                    continue;
                }

                if (!services.Characters.Get(member.Account, member.Slot, out CharacterRecord current) ||
                    current.CharacterId != member.Character)
                {
                    return DispatchResult.Disconnect;
                }

                ready.U16(current.UsedFatigue >= current.MaxFatigue ? (ushort)0 : (ushort)1);
            }
        }
        else
        {
            ready.U16(character.selectedCharacter.UsedFatigue >= character.selectedCharacter.MaxFatigue ? (ushort)0 : (ushort)1);
            for (int member = 1; member < 4; member++)
                ready.U16(ushort.MaxValue);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.CARD_SELECT_RIGHT_STATE,
            Body = ready.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (!character.dungeon.clearCards.SelectionStarted)
        {
            ulong selectionNow = TickMs();
            character.dungeon.clearCards.StartSelection(selectionNow);
            if (character.dungeon.partyRun is not null)
            {
                // 2026-12-21 phase13 双人组队验收发现：原逻辑取「第一个就绪成员」的 deadline 作为全队 deadline，
                // 队友若晚 1 秒多才弹翻牌界面就只剩 ~2.9 秒可翻（实测 char3→char2 相隔 1138ms）。
                // 改为取全员最晚的 deadline，保证每个成员从自己界面就绪起都有完整的 4000ms 翻牌窗口。
                ulong ownDeadline = character.dungeon.clearCards.SelectionDeadline;
                if (character.dungeon.partyRun.SelectionDeadline < ownDeadline)
                    character.dungeon.partyRun.SelectionDeadline = ownDeadline;
                character.dungeon.clearCards.SelectionDeadline = character.dungeon.partyRun.SelectionDeadline;
            }
            DnfLog.Info("server", $"Citris card selection ready; deadline in {character.dungeon.clearCards.SelectionDeadline - selectionNow} ms");
        }

        if (!syncPartyCards())
            return DispatchResult.Disconnect;

#if !VANILLA
        // 2026-12-21 phase12 自动翻牌：内辅设置 auto_card=1..4 时，翻牌权就绪后立刻替玩家翻第 N 张免费卡。
        if (character.dungeon.partyRun is null && character.dungeon.clearCards.FreeSelection == -1)
        {
            int autoCard = services.Qol.AutoCard(character.selectedCharacter.CharacterId);
            if (autoCard >= 1 && autoCard <= 4)
            {
                DnfLog.Info("qol", $"auto card select character={character.selectedCharacter.CharacterId} card={autoCard}");
                if (!claimClearCard(0, (byte)(autoCard - 1)))
                    DnfLog.Warn("qol", $"auto card select rejected character={character.selectedCharacter.CharacterId} card={autoCard}");
            }
        }
#endif

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_SELECT_CARD(WireFrame frame)
    {
        if (!character.dungeon.clearCards.SelectionStarted ||
            character.dungeon.clearCards.SelectionClosed ||
            frame.Body.Length < 2)
        {
            return DispatchResult.Continue;
        }

        ulong now = TickMs();
        if (character.dungeon.clearCards.SelectionExpired(now))
        {
            if (character.dungeon.clearCards.FreeSelection != -1 || claimClearCard(0, 0, true))
                character.dungeon.clearCards.FinishSelection(now);
            return DispatchResult.Continue;
        }

        if (!claimClearCard(frame.Body[0], frame.Body[1]))
        {
            var unchanged = new WireFrame
            {
                Type = 1,
                ProtocolId = frame.ProtocolId,
                Body = currentCardSelection(),
            };
            var codec = new WireCodec(services.Config.Mode);
            byte[] bytes = codec.EncodeServer(unchanged);
            if (!TcpServer.SendAll(client, bytes))
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }

    internal bool claimClearCard(byte type, byte cardIndex, bool automatic = false)
    {
        if (!character.selectedCharacterValid ||
            !character.dungeon.World().dungeonClearSent ||
            !character.dungeon.playResultSent ||
            !character.dungeon.clearCards.Ready ||
            type > 1 ||
            cardIndex > 3 ||
            (automatic && type != 0))
        {
            return false;
        }

        bool paid = type != 0;
        ref int selection = ref (paid
            ? ref character.dungeon.clearCards.PaidSelection
            : ref character.dungeon.clearCards.FreeSelection);
        var codec = new WireCodec(services.Config.Mode);

        if (paid && selection == -1)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
                return false;

            character.selectedCharacter.Gold = current.Gold;
            if (current.Gold < character.dungeon.clearCards.Cost)
            {
                List<CharacterItem> rows = InventoryPackets.CharacterCurrencyItems(current);
                var gold = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(0, rows),
                };
                byte[] goldBytes = codec.EncodeServer(gold);
                TcpServer.SendAll(client, goldBytes);

                var unchanged = new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.SELECT_CARD,
                    Body = currentCardSelection(),
                };
                byte[] unchangedBytes = codec.EncodeServer(unchanged);
                TcpServer.SendAll(client, unchangedBytes);

                DnfLog.Info("server", $"Citris gold card denied before reveal balance={current.Gold} cost={character.dungeon.clearCards.Cost}");
                return false;
            }
        }

        if (selection == -1)
        {
            ClearCard card = paid ? character.dungeon.clearCards.Paid : character.dungeon.clearCards.Free;
            var grants = new List<QuestItemGrant>();

            bool AppendCardReward(ClearCard reward)
            {
                if (reward.Item.ItemId == 0)
                    return true;
                if (!ItemRewardGrantRules.MakeItemRewardGrant(services, reward.Item.ItemId, reward.Item.AddInfo, out QuestItemGrant grant))
                    return false;

                grant.Item.Durability = reward.Item.Durability;
                grant.Item.QualitySeed = reward.Item.QualitySeed;
                grant.Item.EnhanceType = reward.Item.Upgrade;
                grant.Item.EnhanceValue = reward.Item.UpgradeValue;
                grant.Item.Sealed = reward.Item.Sealed;
                grants.Add(grant);
                return true;
            }

            if (!AppendCardReward(card) ||
                (!paid && character.dungeon.clearCards.HasPremium && !AppendCardReward(character.dungeon.clearCards.Premium)))
            {
                return false;
            }

            if (paid && character.dungeon.clearCards.DoublePaidReward && !AppendCardReward(card))
                return false;

            ulong rewardGold = (ulong)card.Gold * (paid && character.dungeon.clearCards.DoublePaidReward ? 2UL : 1UL);
            if (rewardGold > int.MaxValue)
                return false;

            uint balance = 0;
            var delivered = new List<CharacterItem>();
            character.dungeon.clearCards.Allocation ??= new ClearCardAllocation(
                [character.selectedCharacter.CharacterId, 0, 0, 0]);

            StoreItemResult stored = StoreItemResult.Invalid;
            int chosen = character.dungeon.clearCards.Allocation.Claim(
                character.selectedCharacter.CharacterId,
                type,
                automatic ? -1 : cardIndex,
                () =>
                {
                    stored = services.Characters.StoreCardReward(
                        character.selectedCharacter.CharacterId,
                        grants,
                        (uint)rewardGold,
                        paid ? character.dungeon.clearCards.Cost : 0u,
                        out balance,
                        delivered);
                    return stored == StoreItemResult.Ok;
                });

            if (chosen < 0 || stored != StoreItemResult.Ok)
            {
                DnfLog.Warn(
                    "server",
                    $"Citris clear card claim rejected paid={(paid ? 1u : 0u)} item={card.Item.ItemId} storage={(uint)stored}");
                return false;
            }

            selection = chosen;
            character.selectedCharacter.Gold = balance;

            // Notification 14 根据正向金币差额展示获得金币特效；黄金牌翻出金币时先发布扣费后余额，避免净亏掩盖金币奖励特效。
            if (paid && rewardGold != 0)
            {
                var coins = new CharacterItem
                {
                    ItemKey = 0,
                    ItemCount = balance - (uint)rewardGold,
                };
                var fee = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(0, [coins]),
                };
                byte[] feeBytes = codec.EncodeServer(fee);
                if (!TcpServer.SendAll(client, feeBytes))
                    return false;
            }

            if (!syncTradeInventory(delivered, balance))
                return false;

            DnfLog.Info("server", $"Citris card inventory delta type={type} slots={delivered.Count} gold={balance}");
            DnfLog.Info(
                "server",
                $"Citris clear card claimed type={type} card={(uint)chosen} item={card.Item.ItemId} " +
                $"premiumItem={(!paid && character.dungeon.clearCards.HasPremium ? character.dungeon.clearCards.Premium.Item.ItemId : 0u)} " +
                $"gold={(uint)rewardGold} cost={(paid ? character.dungeon.clearCards.Cost : 0u)} balance={balance}");
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.SELECT_CARD,
            Body = currentCardSelection(),
        };
        byte[] bytes = codec.EncodeServer(reply);
        bool sent = character.dungeon.partyRun is not null
            ? publishPartyCards()
            : TcpServer.SendAll(client, bytes);

        if (sent && character.dungeon.clearCards.FreeSelection >= 0 && character.dungeon.clearCards.PaidSelection >= 0)
            character.dungeon.clearCards.FinishSelection(TickMs());

        DnfLog.Info(
            "server",
            $"Citris card reply 74 requestType={type} requestCard={cardIndex} " +
            $"free={character.dungeon.clearCards.FreeSelection} paid={character.dungeon.clearCards.PaidSelection} " +
            $"sent={(sent ? 1u : 0u)} body={BinaryHelpers.HexPrefix(reply.Body, 128)}");

        return sent;
    }

    /// <summary>
    /// id=16 / 29 自定义模拟：每次通关按活动张数额外掷黄金翻牌奖励，并通过系统邮件补发给角色。
    /// </summary>
    private bool MailExtraGoldCards(
        uint level,
        uint difficulty,
        uint clearedRooms,
        uint totalRooms,
        ReadOnlySpan<uint> killsByKind,
        float rankFactor,
        ushort count)
    {
        long characterId = character.selectedCharacter.CharacterId;
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        for (int i = 0; i < count; i++)
        {
            if (!services.RollClearCards(level, difficulty, clearedRooms, totalRooms, killsByKind, rankFactor, out ClearCards extraCards, 1, accountId))
                return false;

            ClearCard paidCard = extraCards.Paid;
            var attachment = new MailAttachment
            {
                Sender = "活动奖励",
                Subject = "黄金卡牌活动奖励",
                Body = "活动期间通关，系统为您补发 1 张黄金翻牌奖励。",
                Gold = paidCard.Gold,
            };
            if (paidCard.Item.ItemId != 0)
            {
                if (!ItemRewardGrantRules.MakeItemRewardGrant(services, paidCard.Item.ItemId, paidCard.Item.AddInfo, out QuestItemGrant grant))
                    return false;
                grant.Item.Durability = paidCard.Item.Durability;
                grant.Item.QualitySeed = paidCard.Item.QualitySeed;
                grant.Item.EnhanceType = paidCard.Item.Upgrade;
                grant.Item.EnhanceValue = paidCard.Item.UpgradeValue;
                grant.Item.Sealed = paidCard.Item.Sealed;
                attachment.Item = grant.Item;
            }
            if (!services.Characters.CreateSystemMail(characterId, $"evgoldcard:{characterId}:{nowMs}:{i}", attachment))
                return false;
        }

        DnfLog.Info("event", $"extra gold cards mailed character={characterId} count={count} dungeon={character.dungeon.activeDungeonId}");
        return true;
    }
}
