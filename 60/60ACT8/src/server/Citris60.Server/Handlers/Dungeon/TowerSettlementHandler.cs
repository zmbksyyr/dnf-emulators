namespace Citris60.Server;

/// <summary>
/// 死亡之塔/迷妄之塔通关与全灭分段结算（排行榜 DEATHTOWER_RANKING、翻牌奖励 DEATHTOWER_REWARD、EPLP 提示与自动返回城镇）处理器
/// （对应 C++ handlers/tower_settlement.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool beginTowerSettlement()
    {
        DungeonSessionState dungeon = character.dungeon;
        TowerRewardState reward = dungeon.towerReward;
        if (reward.Phase != 0)
            return true;

        int slot = partyRunSlot();
        if (dungeon.partyRun is not null && slot < 0)
            return false;

        reward.PreviousLevel = character.selectedCharacter.Level;
        DungeonWorldState world = dungeon.World();
        if (services.Pvf is null ||
            !character.selectedCharacterValid ||
            dungeon.towerFloor == 0 ||
            world.towerSettlementDeadline == 0 ||
            TickMs() < world.towerSettlementDeadline ||
            dungeon.dungeonLoadingPending)
        {
            return false;
        }

        bool cleared = !world.towerSettlementFailed;
        // A66 失败结算使用上一层及其进入时刻耗时，最低记为第 1 层。
        ulong elapsed = cleared ? world.dungeonPlayMs : world.towerFloorStartMs;
        if (elapsed > uint.MaxValue)
            return false;

        var current = new TowerRecord
        {
            CharacterId = character.selectedCharacter.CharacterId,
            Name = character.selectedCharacter.Name,
            Job = character.selectedCharacter.Job,
            Grow = character.selectedCharacter.GrowType,
            Floor = cleared ? dungeon.towerFloor : Math.Max((ushort)1, (ushort)(dungeon.towerFloor - 1)),
            Milliseconds = (uint)elapsed,
        };

        if (!services.Characters.ReadTowerRecords(dungeon.activeDungeonId, current, out TowerRecord best, out List<TowerRecord> top))
            return false;

        bool newBest = best.CharacterId != 0 && TowerRewardHelper.BetterTowerRecord(current, best);
        bool newTop = top.Count > 0 && TowerRewardHelper.BetterTowerRecord(current, top[0]);

        if (!DungeonLoader.FindListPath(services.Pvf.ReadText("dungeon/dungeon.lst"), dungeon.activeDungeonId, out string path))
            return false;

        uint recordFlags = cleared ? (newBest ? 1u : 0u) + 2u * (newTop ? 1u : 0u) : 0u;
        if (!TowerRewardHelper.ReadTowerRewardRules(
                services.Pvf.ReadText("etc/deathtower.etc"),
                services.Pvf.ReadText("dungeon/" + DungeonLoader.LowerPath(path)),
                current.Floor,
                recordFlags,
                out TowerRewardRules rules) ||
            !services.RollTowerCards(character.selectedCharacter.Level, rules, reward.Cards))
        {
            return false;
        }

        if (!services.Characters.GetMonsterRewardExp(character.selectedCharacter.Level, out uint baseExp))
            return false;

        double raw = (double)((float)((ulong)baseExp * current.Floor)) * rules.ExpWeight;
        if (!double.IsFinite(raw) || raw < 0.0 || raw > uint.MaxValue)
            return false;

        ulong experience = (uint)raw;
        uint basic = (uint)raw;

        if (!services.ActiveEventEffects(out EventEffects events))
            return false;

        experience += (ulong)basic * events.ClearExperiencePercent / 100UL;

        LookupSessionChannelBonus(dungeon.activeDungeonId, out byte channel);
        if (channel != 0)
            experience += Math.Max(1UL, (ulong)basic * channel / 100UL);

        var premiums = new List<PremiumState>();
        if (!services.Characters.LoadPremiums(accountId, premiums))
            return false;

        long nowSec = UnixNow();
        ReadOnlySpan<PremiumKind> kinds = [PremiumKind.BlackDiamond, PremiumKind.QqPcRoom];
        foreach (PremiumKind kind in kinds)
        {
            if (!PremiumRules.PremiumActive(premiums, kind, nowSec))
                continue;

            ushort defKey = kind == PremiumKind.BlackDiamond
                ? PremiumRules.CitrisPremiumKind((ushort)kind)
                : (ushort)kind;

            if (!services.PremiumDefinitions().TryGetValue(defKey, out PremiumDefinition? definition))
                return false;

            uint percent = definition.ExperiencePercent;
            if (percent != 0)
                experience += Math.Max(1UL, (ulong)basic * percent / 100UL);
        }

        if (!services.Characters.ReadCofPoints(character.selectedCharacter.CharacterId, out uint cofPoints))
            return false;
        character.selectedCharacter.CofPoints = cofPoints;

        reward.Experience = CofRules.Experience(
            (uint)Math.Min(1_100_000UL, experience),
            character.selectedCharacter.CofPoints);
        reward.Experience = ExperienceAndFatigueRules.CappedExperienceGain(
            character.selectedCharacter.Level,
            character.selectedCharacter.Exp,
            reward.Experience,
            services.ExperienceThresholds);

        var grants = new List<QuestItemGrant>();
        ulong gold = 0;
        foreach (GeneratedDrop card in reward.Cards)
        {
            if (card.ItemId == uint.MaxValue)
                continue;
            if (card.ItemId == 0)
            {
                gold += card.AddInfo;
                continue;
            }

            if (PvfScriptHelpers.IsTowerTemporaryItem(card.ItemId) ||
                !services.EquipmentList.ContainsKey(card.ItemId) ||
                !ItemRewardGrantRules.MakeItemRewardGrant(services, card.ItemId, card.AddInfo, out QuestItemGrant grant))
            {
                return false;
            }

            grant.Item.Durability = card.Durability;
            grant.Item.Sealed = card.Sealed;
            grant.Item.QualitySeed = card.QualitySeed;
            grant.Item.EnhanceType = card.Upgrade;
            grant.Item.EnhanceValue = card.UpgradeValue;
            grants.Add(grant);
        }

        if (gold > int.MaxValue ||
            !services.Characters.AllocateTowerReward(current.CharacterId, dungeon.activeDungeonId, out long runId))
        {
            return false;
        }
        reward.Run = runId;

        var commit = new TowerRewardCommit
        {
            Run = reward.Run,
            Dungeon = dungeon.activeDungeonId,
            Record = current,
            Experience = reward.Experience,
            Thresholds = services.ExperienceThresholds,
        };
        var owner = new AccountTrade
        {
            AccountId = accountId,
            TowerReward = commit,
        };

        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        StoreItemResult status = services.Characters.TradeItems(
            current.CharacterId,
            [],
            [],
            [],
            0,
            (uint)gold,
            grants,
            delivered,
            consumed,
            out _,
            owner);

        if (status != StoreItemResult.Ok)
        {
            DnfLog.Err("server", $"Citris tower reward transaction failed run={reward.Run} result={(uint)status}");
            return false;
        }

        reward.Delivered = delivered;
        for (int i = 0; i < reward.Cards.Count; i++)
        {
            DnfLog.Info(
                "server",
                $"Citris tower reward card run={reward.Run} index={i} item={reward.Cards[i].ItemId} addInfo={reward.Cards[i].AddInfo}");
        }

        foreach (CharacterItem item in reward.Delivered)
        {
            DnfLog.Info(
                "server",
                $"Citris tower reward delivered run={reward.Run} space={item.Space} slot={item.SlotIndex} item={item.ItemKey} count={item.ItemCount}");
        }

        if (!services.Characters.ReadTowerRecords(dungeon.activeDungeonId, current, out best, out top))
            return false;

        world.dungeonPlayMs = elapsed;
        world.roomPlayStarted = 0;
        world.dungeonClearSent = true;
        dungeon.playResultSent = true;
        dungeon.clearExperienceAwarded = true;
        reward.Phase = 1;
        reward.Deadline = TickMs() + 1000UL;

        if (dungeon.partyRun is not null)
        {
            PartyDungeonMember member = dungeon.partyRun.Members[slot];
            member.TowerCards = [.. reward.Cards];
            member.TowerRewardReady = true;
        }

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.DEATHTOWER_RANKING,
            Body = DungeonAndTowerPackets.BuildTowerRanking(current, newBest, best, top),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(notice);

        DnfLog.Info(
            "server",
            $"Citris tower clear committed run={reward.Run} dungeon={dungeon.activeDungeonId} floor={current.Floor} " +
            $"cards={reward.Cards.Count} exp={reward.Experience} gold={gold} playMs={current.Milliseconds} " +
            $"character={current.CharacterId} actor={character.selectedActorId} seat={(slot < 0 ? 0 : slot)}");

        return TcpServer.SendAll(client, bytes) && (!cleared || advanceQuestObjectives(0, true));
    }

    internal bool tickTowerSettlement()
    {
        DungeonSessionState dungeon = character.dungeon;
        TowerRewardState reward = dungeon.towerReward;
        if (dungeon.towerFloor == 0)
            return true;

        if (reward.Phase == 0)
        {
            if (dungeon.dungeonLoadingPending)
                return true;

            DungeonWorldState world = dungeon.World();
            bool allDead = dungeon.partyRun is not null
                ? !dungeon.partyRun.Members.Any(static member => member.Active && member.Alive)
                : dungeon.characterDead;

            bool cleared = world.towerStageState == 2 &&
                           dungeon.towerFloor == dungeon.specialEntry.TowerMaps.Count &&
                           world.roomLiveUids.TryGetValue(world.currentRoomKey, out List<ushort>? live) &&
                           live.Count == 0;

            if (!allDead && !cleared)
            {
                world.towerSettlementDeadline = 0;
                return true;
            }

            if (world.towerSettlementDeadline == 0)
            {
                world.towerSettlementFailed = allDead;
                ulong deathDeadline = dungeon.partyRun is not null
                    ? dungeon.partyRun.DeathDeadline
                    : dungeon.deathReturnDeadline;
                world.towerSettlementDeadline = allDead && deathDeadline != 0
                    ? deathDeadline
                    : TickMs() + 5000UL;

                if (world.roomPlayStarted != 0)
                    world.dungeonPlayMs += TickMs() - world.roomPlayStarted;
                world.roomPlayStarted = 0;
            }

            if (TickMs() >= world.towerSettlementDeadline)
                return beginTowerSettlement();

            return true;
        }

        if (TickMs() < reward.Deadline)
            return true;

        if (reward.Phase == 3)
        {
            PartyDungeonRun? run = dungeon.partyRun;
            if (run is not null && (run.Returning || partyRunSlot() != run.Leader))
                return true;

            var request = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.EPLP_COMMAND,
                Body = [1, 2],
            };
            return Handle_GIVEUP_GAME(request) != DispatchResult.Disconnect;
        }

        var notice = new WireFrame { Type = 0 };
        if (reward.Phase == 1)
        {
            notice.ProtocolId = (ushort)ServerNotification.DEATHTOWER_REWARD;
            IReadOnlyList<GeneratedDrop>?[] cards = [[], [], [], []];
            int displaySeat = dungeon.partyRun is not null ? partyRunSlot() : 0;

            if (dungeon.partyRun is not null)
            {
                // 各会话独立提交高塔奖励；若任一在场队员尚未准备完毕，暂缓展示组队奖励面板。
                for (int i = 0; i < cards.Length; i++)
                {
                    PartyDungeonMember member = dungeon.partyRun.Members[i];
                    if (!member.Active)
                        continue;
                    if (!member.TowerRewardReady)
                        return true;
                    cards[i] = member.TowerCards;
                }
            }
            else
            {
                if (!services.Parties.HostSlot(services.Town, character.actorConnection, out byte seat) ||
                    seat >= cards.Length)
                {
                    return false;
                }
                displaySeat = seat;
                cards[seat] = reward.Cards;
            }

            notice.Body = DungeonAndTowerPackets.BuildTowerRewards(reward.Experience, cards);
            if (notice.Body.Length == 0)
                return false;

            DnfLog.Info(
                "server",
                $"Citris tower reward display character={character.selectedCharacter.CharacterId} actor={character.selectedActorId} " +
                $"seat={displaySeat} exp={reward.Experience} " +
                $"cards={(cards[0]?.Count ?? 0)},{(cards[1]?.Count ?? 0)},{(cards[2]?.Count ?? 0)},{(cards[3]?.Count ?? 0)}");
        }
        else
        {
            notice.ProtocolId = (ushort)ServerNotification.DEATHTOWER_EPLP;
            if (services.Pvf is null ||
                !DungeonLoader.FindListPath(services.Pvf.ReadText("dungeon/dungeon.lst"), dungeon.activeDungeonId, out string path) ||
                !DungeonEntryRules.ReadDungeonEntryRequirement(services.Pvf.ReadText("dungeon/" + DungeonLoader.LowerPath(path)), out DungeonEntryRequirement requirement))
            {
                return false;
            }

            ulong count = 0;
            foreach (CharacterItem item in services.Characters.ListItems(character.selectedCharacter.CharacterId))
            {
                if (item.Space == 0 && item.ItemKey == requirement.Item)
                    count += item.ItemCount;
            }

            notice.Body = [requirement.Item == 0 || count >= requirement.Count ? (byte)1 : (byte)0];
        }

        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(notice);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        reward.Phase++;
        reward.Deadline = TickMs() + (reward.Phase == 2 ? 5000UL : 60000UL);

        if (reward.Phase == 3)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) ||
                !syncTradeInventory(reward.Delivered, character.selectedCharacter.Gold))
            {
                return false;
            }

            notice.ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_37;
            notice.Body = WorldAndPvpPackets.BuildProgressUpdate(character.selectedCharacter);
            byte[] progress = codec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, progress))
                return false;

            if (character.selectedCharacter.Level > reward.PreviousLevel &&
                (!recoverStaminaOnLevelUp() || !sendUpdatedStats()))
            {
                return false;
            }
        }

        DnfLog.Info("server", $"Citris tower settlement run={reward.Run} phase={reward.Phase}");
        return true;
    }
}
