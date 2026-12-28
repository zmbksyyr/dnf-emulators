namespace Citris60.Server;

/// <summary>
/// 极限祭坛（血色副本）波次驱动、狂暴词缀下发、死亡上报（Handle_ALTAR）与分段翻牌结算处理器
/// （对应 C++ handlers/altar.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool prepareAltarReward(byte seat)
    {
        AltarRunState? altarPtr = character.dungeon.World().Altar;
        if (altarPtr is null)
            return false;

        AltarRunState a = altarPtr;
        if (a.Prepared[seat])
            return true;

        long recipient = a.Finish.RewardRecipients()[seat].Character;
        long account = a.Accounts[seat];
        List<CharacterRecord> roster = services.Characters.List(account);
        CharacterRecord? current = null;
        foreach (CharacterRecord c in roster)
        {
            if (c.CharacterId == recipient)
            {
                current = c;
                break;
            }
        }

        if (current is null || services.Pvf is null)
            return false;

        if (!AltarRules.ReadAltarRewardRules(
                services.Pvf.ReadText("etc/bloodclearreward.etc"),
                a.Finish.CompletedRounds(),
                a.Finish.MaxRounds(),
                a.Entries[seat],
                out AltarRewardRules rules))
        {
            return false;
        }

        if (!services.Characters.GetMonsterRewardExp(current.Level, out uint mob) ||
            !AltarRules.AltarBaseExperience(mob, a.Finish.CompletedRounds(), rules, out uint baseExp))
        {
            return false;
        }

        var input = new ExperienceRewardInput
        {
            BaseMonsterExp = baseExp,
            KilledMonsterCount = 2,
        };

        if (!services.ActiveEventEffects(out EventEffects events))
            return false;

        input.EventBonusPercent = events.ClearExperiencePercent;
        if (events.BurningFatigue)
            input.BurningBonusPercent = services.Characters.BurningExperiencePercent(current.CumulativeFatigue);

        LookupSessionChannelBonus(
            character.dungeon.activeDungeonId,
            out byte channelBonus);
        input.ChannelBonusPercent = channelBonus;

        long nowSec = UnixNow();
        List<CharacterItem> items = services.Characters.ListItems(current.CharacterId);

        bool HasAvatar(IReadOnlyList<CharacterItem> equipped)
        {
            foreach (CharacterItem item in equipped)
            {
                if (item.Space == 3 && item.SlotIndex <= 8 && item.ItemKey != 0 &&
                    (item.ExpiresAt == 0 || item.ExpiresAt > nowSec))
                {
                    return true;
                }
            }
            return false;
        }

        bool hasAvatar = HasAvatar(items);
        if (character.dungeon.partyRun is not null && !hasAvatar)
        {
            foreach (PartyDungeonMember member in character.dungeon.partyRun.Members)
            {
                if (member.Active && HasAvatar(services.Characters.ListItems(member.Character)))
                {
                    hasAvatar = true;
                    break;
                }
            }
        }

        input.AvatarBonusPercent = hasAvatar ? (partyRunCount() > 1 ? (ushort)5 : (ushort)2) : (ushort)0;

        bool hasPet = false;
        foreach (CharacterItem item in items)
        {
            if (item.Space == 3 && item.SlotIndex == 19 && item.CreatureUid != 0 && item.ItemKey != 0 &&
                (item.ExpiresAt == 0 || item.ExpiresAt > nowSec))
            {
                hasPet = true;
                break;
            }
        }
        input.PetBonusPercent = hasPet ? (ushort)5 : (ushort)0;

        var premiums = new List<PremiumState>();
        if (!services.Characters.LoadPremiums(account, premiums))
            return false;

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

            if (kind == PremiumKind.BlackDiamond)
                input.PremiumBonusPercent = definition.ExperiencePercent;
            else
                input.PcRoomBonusPercent = definition.ExperiencePercent;
        }

        if (!ExperienceAndFatigueRules.CalculateCitrisBaseClearExp(input, out ClearExperienceReward experience))
            return false;

        if (character.dungeon.dungeonUsesCof)
        {
            if (!services.Characters.ReadCofPoints(current.CharacterId, out uint cof))
                return false;
            ExperienceAndFatigueRules.ApplyCofPenalty(experience, cof);
        }

        var reward = new AltarMemberReward
        {
            Character = current.CharacterId,
            Experience = ExperienceAndFatigueRules.CappedExperienceGain(
                current.Level,
                current.Exp,
                Math.Min(1_000_000u, experience.Total),
                services.ExperienceThresholds),
        };

        if (!services.Characters.UpdateAltarRecord(
                account,
                current.CharacterId,
                a.Finish.CompletedRounds(),
                a.Finish.Milliseconds(),
                out uint bestRound,
                out uint bestTime))
        {
            return false;
        }
        reward.BestRound = bestRound;
        reward.BestTime = bestTime;

        var cardsRule = new TowerRewardRules
        {
            GoldProbability = rules.GoldProbability,
            ItemProbability = rules.ItemProbability,
            GoldWeight = rules.GoldWeight,
            Cards = rules.Cards,
        };

        if (!services.RollTowerCards(current.Level, cardsRule, out List<GeneratedDrop> rolled))
            return false;

        ulong gold = 0;
        var grants = new List<QuestItemGrant>();
        foreach (GeneratedDrop item in rolled)
        {
            reward.Items.Add(new AltarItemReward(item.ItemId, item.AdditionalInfo()));
            if (item.ItemId == uint.MaxValue)
                continue;
            if (item.ItemId == 0)
            {
                gold += item.AddInfo;
                continue;
            }

            if (!ItemRewardGrantRules.MakeItemRewardGrant(services, item.ItemId, item.AddInfo, out QuestItemGrant grant))
                return false;

            grant.Item.Durability = item.Durability;
            grant.Item.Sealed = item.Sealed;
            grant.Item.QualitySeed = item.QualitySeed;
            grant.Item.EnhanceType = item.Upgrade;
            grant.Item.EnhanceValue = item.UpgradeValue;
            grants.Add(grant);
        }

        if (gold > int.MaxValue)
            return false;

        a.Rewards[seat] = reward;
        a.Grants[seat] = grants;
        a.Gold[seat] = (uint)gold;
        a.Prepared[seat] = true;
        return true;
    }

    internal DispatchResult Handle_ALTAR(WireFrame frame)
    {
        DungeonSessionState d = character.dungeon;
        AltarRunState? a = d.World().Altar;

        if (a is null ||
            !character.selectedCharacterValid ||
            d.dungeonLoadingPending ||
            (d.partyRun is not null && (d.partyRun.Loading || d.partyRun.Returning || partyRunSlot() < 0)) ||
            a.Finish.CurrentPhase() != AltarFinishState.Phase.Fighting)
        {
            return DispatchResult.Continue;
        }

        if (!tickAltar())
            return DispatchResult.Disconnect;

        if (frame.ProtocolId == (ushort)ClientCommand.BLOOD_ROUND_UI_PREPARE_FINISH)
        {
            for (int i = 0; i < frame.Body.Length; i++)
            {
                if (frame.Body[i] != 0)
                    return DispatchResult.Continue;
            }

            if (d.partyRun is not null && partyRunSlot() != d.partyRun.Leader)
                return DispatchResult.Continue;

            if (a.Waves.Begin(TickMs()))
            {
                var b = new ByteBuffer(5);
                b.U8((byte)(((a.Room >> 8) & 255u) * 5u + 1u));
                b.U32(a.Waves.Countdown());
                var packet = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 229,
                    Body = b.Raw(),
                };
                if (!sendDungeonPacket(packet))
                    return DispatchResult.Disconnect;
            }
        }
        else
        {
            if (frame.Body.Length == 0)
                return DispatchResult.Continue;

            int size = 1 + frame.Body[0] * 2;
            int padded = (size + 15) & ~15;
            if (frame.Body.Length != size && frame.Body.Length != padded)
                return DispatchResult.Continue;
            if (frame.Body.Length < size)
                return DispatchResult.Continue;

            for (int i = size; i < frame.Body.Length; i++)
            {
                if (frame.Body[i] != 0)
                    return DispatchResult.Continue;
            }

            uint killed = 0;
            for (int i = 0; i < frame.Body[0]; i++)
            {
                if (a.Waves.Kill(BinaryHelpers.RdU16(frame.Body, 1 + 2 * i)))
                    killed++;
            }

            DnfLog.Info("server", $"Citris altar deaths accepted={killed} living={a.Waves.Living().Count} round={a.Waves.CurrentRound()}");
        }

        return tickAltar() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    /// <summary>s286：祭坛 224 刷怪包（含疯狂词缀 227）统一出口，波次 Tick 与内辅秒杀补刷共用。</summary>
    internal bool SendAltarSpawn(AltarWaveState.Spawn spawn)
    {
        AltarWavePhase p = spawn.Phase;
        if (spawn.Crazy)
        {
            var crazy = new ByteBuffer(5);
            crazy.U32(p.Monster);
            crazy.U8(p.Attribute);
            if (!sendDungeonPacket(new WireFrame { Type = 0, ProtocolId = 227, Body = crazy.Raw() }))
                return false;
        }

        var b = new ByteBuffer(4 + spawn.Count * 15);
        b.U16(spawn.Count);
        for (uint i = 0; i < spawn.Count; i++)
        {
            b.U8(i != 0 ? (byte)19 : p.Attribute);
            b.U16((ushort)(spawn.First + i));
            b.U16(p.Monster);
            b.U8(spawn.Interval == ushort.MaxValue ? (byte)3 : (byte)0);
            b.U8(60);
            b.U16(p.Scale);
            b.U16(p.X);
            b.U16(p.Y);
            b.U16(p.Z);
        }
        b.U16(spawn.Interval);
        return sendDungeonPacket(new WireFrame { Type = 0, ProtocolId = 224, Body = b.Raw() });
    }

    internal bool tickAltar(ulong now = 0)
    {
        if (now == 0)
            now = TickMs();

        DungeonSessionState d = character.dungeon;
        DungeonWorldState world = d.World();
        AltarRunState? a = world.Altar;

        if (a is null ||
            !character.selectedCharacterValid ||
            services.Pvf is null ||
            d.dungeonLoadingPending ||
            (d.partyRun is not null &&
             (d.partyRun.Loading || (d.partyRun.Returning && a.Finish.CurrentPhase() != AltarFinishState.Phase.Finished))))
        {
            return true;
        }

        int seat = d.partyRun is not null ? partyRunSlot() : a.SoloSeat;
        if (seat is < 0 or > 3)
            return false;

        bool Send(ushort id, byte[] body)
        {
            return sendDungeonPacket(new WireFrame
            {
                Type = 0,
                ProtocolId = id,
                Body = body,
            });
        }

        if (a.Finish.CurrentPhase() == AltarFinishState.Phase.Fighting)
        {
            if (d.partyRun is not null)
            {
                for (byte i = 0; i < 4; i++)
                {
                    if (d.partyRun.Members[i].Active)
                        a.Finish.SetAlive(i, d.partyRun.Members[i].Alive, now);
                }
            }
            else
            {
                a.Finish.SetAlive((byte)seat, !d.characterDead, now);
            }

            if (a.Room != world.currentRoomKey)
            {
                if (!world.roomMaps.TryGetValue(world.currentRoomKey, out ushort mapId))
                    return false;
                if (!DungeonLoader.FindListPath(services.Pvf.ReadText("map/map.lst"), mapId, out string path))
                    return false;

                bool boss = ((world.currentRoomKey >> 8) & 255u) == 2u;
                if (!AltarWaveRules.ReadAltarWavePlan(services.Pvf.ReadText("map/" + DungeonLoader.LowerPath(path)), boss, out AltarWavePlan plan))
                    return false;

                foreach (AltarWavePhase p in plan.Phases)
                {
                    if (!services.MonsterListIndex.ContainsKey(p.Monster))
                        return false;
                }

                var random = new Random(unchecked((int)world.RoomSeed(world.currentRoomKey)));
                if (!a.Waves.Load(plan, ref world.nextDungeonObjectId, random))
                    return false;

                a.Room = world.currentRoomKey;
            }

            /* s284c：客户端进入极限祭坛后不会主动发 277（BLOOD_ROUND_UI_PREPARE_FINISH），
             * 导致波次状态机永远不 Begin、224 刷怪包不发 → 场内无怪。房间波次计划加载完成后由服务端自动开始第 1 轮。 */
            if (!a.Waves.IsStarted())
            {
                if (a.Waves.Begin(now))
                {
                    DnfLog.Info("server", $"Citris altar waves auto-started room={world.currentRoomKey} round={a.Waves.CurrentRound()} countdown={a.Waves.Countdown()}");
                    var startRound = new ByteBuffer(5);
                    startRound.U8((byte)(((world.currentRoomKey >> 8) & 255u) * 5u + 1u));
                    startRound.U32(a.Waves.Countdown());
                    if (!Send(229, startRound.Raw()))
                        return false;
                }
            }

            if (!a.Waves.Tick(now, SendAltarSpawn))
            {
                return false;
            }

            if (a.Waves.RoundComplete() && !a.Waves.MapComplete())
            {
                byte round = (byte)(((world.currentRoomKey >> 8) & 255u) * 5u + a.Waves.CurrentRound());
                if (now < a.Waves.RoundStart() ||
                    now - a.Waves.RoundStart() > uint.MaxValue ||
                    !a.Finish.CompleteRound(round, (uint)(now - a.Waves.RoundStart())))
                {
                    return false;
                }

                if (!a.Waves.NextRound(now))
                    return false;

                DnfLog.Info("server", $"Citris altar round cleared={round} mapComplete={(a.Waves.MapComplete() ? 1u : 0u)}");

                if (!a.Waves.MapComplete())
                {
                    var b = new ByteBuffer(5);
                    b.U8((byte)(round + 1));
                    b.U32(a.Waves.Countdown());
                    if (!Send(229, b.Raw()))
                        return false;
                }
            }

            if (a.Finish.Begin(now, a.Finish.CompletedRounds() == a.Finish.MaxRounds()))
            {
                world.dungeonClearSent = true;
                world.bossClearDeadline = 0;
            }
        }

        if (a.Finish.CurrentPhase() == AltarFinishState.Phase.Fighting)
            return true;
        if (now < a.RetryAt)
            return true;

        if (!a.BatchReady)
        {
            var recipients = a.Finish.RewardRecipients();
            for (byte i = 0; i < 4; i++)
            {
                if (recipients[i].Present && !prepareAltarReward(i))
                {
                    a.RetryAt = now + 1000UL;
                    return true;
                }
            }

            if (!a.Batch.Prepare(a.Finish, a.Rewards))
                return false;
            a.BatchReady = true;
        }

        var codec = new WireCodec(services.Config.Mode);
        if (!a.ResultSent[seat])
        {
            var result = new WireFrame
            {
                Type = 0,
                ProtocolId = 222,
                Body = a.Batch.ResultPacket((byte)seat),
            };
            byte[] bytes = codec.EncodeServer(result);
            if (!TcpServer.SendAll(client, bytes))
                return false;
            a.ResultSent[seat] = true;
        }

        var rewardRecipients = a.Finish.RewardRecipients();
        for (int i = 0; i < 4; i++)
        {
            if (rewardRecipients[i].Present &&
                (d.partyRun is null || d.partyRun.Members[i].Active) &&
                !a.ResultSent[i])
            {
                return true;
            }
        }

        if (a.ResultsAt == 0)
            a.ResultsAt = now;

        if (now >= a.ResultsAt &&
            now - a.ResultsAt >= 8000UL &&
            a.Finish.ShowItems(now) &&
            !Send(223, a.Batch.ItemsPacket()))
        {
            return false;
        }

        if (a.Finish.CanAward(now))
        {
            bool awarded = a.Batch.Award(a.Finish, now, (run, member, reward) =>
            {
                return services.Characters.StoreAltarReward(
                           a.Accounts[member],
                           reward.Character,
                           run,
                           a.Grants[member],
                           a.Gold[member],
                           reward.Experience,
                           services.ExperienceThresholds,
                           a.Delivered[member],
                           out _) == StoreItemResult.Ok;
            });

            if (!awarded)
            {
                a.RetryAt = now + 1000UL;
                return true;
            }

            a.ReturnAt = now + 60000UL;
        }

        if (a.Finish.CurrentPhase() == AltarFinishState.Phase.Finished)
        {
            if (!a.Synced[seat])
            {
                byte previousLevel = character.selectedCharacter.Level;
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) ||
                    !syncTradeInventory(a.Delivered[seat], character.selectedCharacter.Gold) ||
                    !syncMail())
                {
                    return false;
                }

                var progress = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 37,
                    Body = WorldAndPvpPackets.BuildProgressUpdate(character.selectedCharacter),
                };
                byte[] bytes = codec.EncodeServer(progress);
                if (!TcpServer.SendAll(client, bytes) ||
                    (character.selectedCharacter.Level > previousLevel &&
                     (!recoverStaminaOnLevelUp() || !sendUpdatedStats())))
                {
                    return false;
                }

                a.Synced[seat] = true;
                d.playResultSent = true;
                d.clearExperienceAwarded = true;
            }

            if (now >= a.ReturnAt &&
                (d.partyRun is null || (!d.partyRun.Returning && seat == d.partyRun.Leader)))
            {
                var exit = new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.EPLP_COMMAND,
                    Body = [1, 2],
                };
                return Handle_GIVEUP_GAME(exit) != DispatchResult.Disconnect;
            }
        }

        return true;
    }
}
