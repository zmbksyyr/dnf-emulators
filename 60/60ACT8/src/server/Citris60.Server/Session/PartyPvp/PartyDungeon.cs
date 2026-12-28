namespace Citris60.Server;

#region TownPresence 组队副本传送队列分片 (session/party_dungeon.cpp L4-L33)

public sealed partial class TownPresence
{
    public bool SendDungeonTransfers(
        IReadOnlyList<(Connection? Connection, PartyDungeonTransfer? Transfer)> transfers)
    {
        if (transfers is null || transfers.Count == 0 || transfers.Count > 4)
            return false;

        lock (_mutex)
        {
            for (int i = 0; i < transfers.Count; i++)
            {
                var (conn, transfer) = transfers[i];
                if (conn is null ||
                    conn.IsClosed ||
                    transfer is null ||
                    conn.Disconnect ||
                    conn.Overflow ||
                    conn.DungeonTransfer is not null ||
                    conn.Pending.Count >= 4096 ||
                    conn.State.CharacterId != transfer.CharacterId)
                {
                    return false;
                }
            }

            for (int i = 0; i < transfers.Count; i++)
            {
                var (conn, transfer) = transfers[i];
                conn!.DungeonTransfer = transfer;
                conn.Pending.AddLast(new Connection.PendingPacket
                {
                    Frame = new WireFrame(),
                    AreaScoped = false,
                    IsDungeonTransfer = true,
                });
            }
            return true;
        }
    }

    public PartyDungeonTransfer? TakeDungeonTransfer(Connection? target, bool ordered = false)
    {
        if (target is null)
            return null;

        lock (_mutex)
        {
            if (ordered && (target.Pending.Count == 0 || !target.Pending.First!.Value.IsDungeonTransfer))
                return null;

            var node = target.Pending.First;
            while (node is not null)
            {
                var next = node.Next;
                if (node.Value.IsDungeonTransfer)
                    target.Pending.Remove(node);
                node = next;
            }

            PartyDungeonTransfer? result = target.DungeonTransfer;
            target.DungeonTransfer = null;
            return result;
        }
    }
}

#endregion

/// <summary>
/// 组队过图房间切换、组队副本入场传送包分发、接收与选图界面全队退回城镇
/// （1:1 对应 C++ session/party_room.cpp 与 session/party_dungeon.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal static DungeonWorldState CloneWorldState(DungeonWorldState source)
    {
        var copy = new DungeonWorldState
        {
            SecretShop = new SecretShopPlan
            {
                Npc = source.SecretShop.Npc,
                Sales = [.. source.SecretShop.Sales],
            },
            Altar = source.Altar,
            questRoom = source.questRoom,
            mazeScript = source.mazeScript,
            EventMonsterPlanKnown = source.EventMonsterPlanKnown,
            BossX = source.BossX,
            BossY = source.BossY,
            dummyPosition = source.dummyPosition,
            towerStageState = source.towerStageState,
            towerFloorStartMs = source.towerFloorStartMs,
            towerSettlementDeadline = source.towerSettlementDeadline,
            towerSettlementFailed = source.towerSettlementFailed,
            RevivalLimit = source.RevivalLimit,
            HellRevivalLimit = source.HellRevivalLimit,
            HellCleared = source.HellCleared,
            HellActive = source.HellActive,
            HellAncient = source.HellAncient,
            HellProgress = source.HellProgress,
            HellDifficulty = source.HellDifficulty,
            RevivalsUsed = source.RevivalsUsed,
            nextDungeonObjectId = source.nextDungeonObjectId,
            dungeonKillCount = source.dungeonKillCount,
            championMarks = source.championMarks,
            dungeonClearSent = source.dungeonClearSent,
            bossClearDeadline = source.bossClearDeadline,
            bossClearRoom = source.bossClearRoom,
            roomPlayStarted = source.roomPlayStarted,
            dungeonPlayMs = source.dungeonPlayMs,
            nextGroundItemId = source.nextGroundItemId,
            currentRoomKey = source.currentRoomKey,
        };

        foreach (var kv in source.SecretShop.Purchased)
            copy.SecretShop.Purchased[kv.Key] = new Dictionary<uint, uint>(kv.Value);

        foreach (var kv in source.roomSeeds)
            copy.roomSeeds[kv.Key] = kv.Value;

        foreach (var kv in source.EventMonsterPlan)
            copy.EventMonsterPlan[kv.Key] = kv.Value;

        copy.clearConditionProgress.AddRange(source.clearConditionProgress);
        foreach (uint room in source.clearConditionRooms)
            copy.clearConditionRooms.Add(room);

        copy.dummyRoute.AddRange(source.dummyRoute);

        foreach (var kv in source.reloadRooms)
            copy.reloadRooms[kv.Key] = kv.Value;

        foreach (var kv in source.dummyBosses)
            copy.dummyBosses[kv.Key] = kv.Value;

        foreach (BossHuntCondition cond in source.bossHunt)
        {
            copy.bossHunt.Add(new BossHuntCondition
            {
                Monster = cond.Monster,
                Required = cond.Required,
                Killed = cond.Killed,
                Rooms = [.. cond.Rooms],
            });
        }

        foreach (var kv in source.hellMonsters)
            copy.hellMonsters[kv.Key] = kv.Value;

        foreach (var kv in source.hellGroups)
            copy.hellGroups[kv.Key] = kv.Value;

        foreach (var kv in source.runtimeToTemplate)
            copy.runtimeToTemplate[kv.Key] = kv.Value;

        foreach (var kv in source.runtimeToLevel)
            copy.runtimeToLevel[kv.Key] = kv.Value;

        foreach (var kv in source.runtimeToKind)
            copy.runtimeToKind[kv.Key] = kv.Value;

        foreach (var kv in source.runtimeToCamp)
            copy.runtimeToCamp[kv.Key] = kv.Value;

        foreach (var kv in source.runtimeDropCounts)
            copy.runtimeDropCounts[kv.Key] = kv.Value;

        foreach (var kv in source.conditionalMonsters)
            copy.conditionalMonsters[kv.Key] = kv.Value;

        int killsCount = Math.Min(copy.dungeonKillsByKind.Length, source.dungeonKillsByKind.Length);
        for (int i = 0; i < killsCount; i++)
            copy.dungeonKillsByKind[i] = source.dungeonKillsByKind[i];

        foreach (var kv in source.bossChecks)
            copy.bossChecks[kv.Key] = kv.Value;

        foreach (var kv in source.groundItems)
        {
            copy.groundItems[kv.Key] = new DungeonWorldState.GroundItem
            {
                Item = kv.Value.Item.Clone(),
                Room = kv.Value.Room,
            };
        }

        foreach (var kv in source.groundGold)
            copy.groundGold[kv.Key] = kv.Value;

        foreach (var kv in source.roomLiveUids)
            copy.roomLiveUids[kv.Key] = [.. kv.Value];

        foreach (var kv in source.roomMaps)
            copy.roomMaps[kv.Key] = kv.Value;

        foreach (var kv in source.monsterRoom)
            copy.monsterRoom[kv.Key] = kv.Value;

        foreach (uint cofRoom in source.cofRooms)
            copy.cofRooms.Add(cofRoom);

        return copy;
    }

    internal static ClearCards CloneClearCards(ClearCards source)
    {
        return new ClearCards
        {
            Allocation = source.Allocation,
            Ready = source.Ready,
            ScoreScrolled = source.ScoreScrolled,
            SelectionStarted = source.SelectionStarted,
            SelectionClosed = source.SelectionClosed,
            SelectionDeadline = source.SelectionDeadline,
            ReturnDeadline = source.ReturnDeadline,
            Cost = source.Cost,
            Free = source.Free.Clone(),
            Paid = source.Paid.Clone(),
            Premium = source.Premium.Clone(),
            DoublePaidReward = source.DoublePaidReward,
            HasPremium = source.HasPremium,
            FreeSelection = source.FreeSelection,
            PaidSelection = source.PaidSelection,
            Experience = new ClearExperienceReward
            {
                Base = source.Experience.Base,
                Rank = source.Experience.Rank,
                Channel = source.Experience.Channel,
                Total = source.Experience.Total,
                PcRoom = source.Experience.PcRoom,
                Premium = source.Experience.Premium,
                Item = source.Experience.Item,
                Event = source.Experience.Event,
                Burning = source.Experience.Burning,
                PartyEvent = source.Experience.PartyEvent,
                Avatar = source.Experience.Avatar,
                Pet = source.Experience.Pet,
            },
            PartyExperience = source.PartyExperience,
            AvatarExperience = source.AvatarExperience,
            EventType = source.EventType,
            EventExperience = source.EventExperience,
            PartyEventExperience = source.PartyEventExperience,
            EventFallbackExperience = source.EventFallbackExperience,
            PremiumExperience = source.PremiumExperience,
            SupplementalExperience = source.SupplementalExperience,
            PcRoomExperience = source.PcRoomExperience,
            MentorExperience = source.MentorExperience,
            PetExperience = source.PetExperience,
        };
    }

    private static DungeonSessionState CloneDungeonForPartyTransfer(DungeonSessionState source)
    {
        DungeonSessionState copy = source.CloneForTransfer();
        copy.LocalWorld = new DungeonWorldState();
        copy.clearCards = CloneClearCards(source.clearCards);
        copy.towerReward = new TowerRewardState
        {
            Phase = source.towerReward.Phase,
            PreviousLevel = source.towerReward.PreviousLevel,
            Deadline = source.towerReward.Deadline,
            Run = source.towerReward.Run,
            Experience = source.towerReward.Experience,
            Cards = source.towerReward.Cards.Select(static c => c.Clone()).ToList(),
            Delivered = source.towerReward.Delivered.Select(static i => i.Clone()).ToList(),
        };
        return copy;
    }

    /// <summary>
    /// 开启组队下一房间加载栅栏并按需全队扣除过图疲劳（对应 session/party_room.cpp: beginPartyRoom）。
    /// </summary>
    internal bool beginPartyRoom(WireFrame packet, bool chargeFatigue)
    {
        PartyDungeonRun? run = character.dungeon.partyRun;
        if (run is null || run.Loading)
            return false;

        Span<long> characters = stackalloc long[4];
        var loading = new PartyDungeonLoading();
        for (int i = 0; i < 4; i++)
        {
            PartyDungeonMember member = run.Members[i];
            if (!member.Active)
                continue;

            TownPresence.Connection? conn = member.Connection is not null && !member.Connection.IsClosed
                ? member.Connection
                : null;
            loading.Members[i] = conn;
            if (conn is null)
                return false;

            characters[i] = member.Character;
        }

        if (chargeFatigue && !services.Characters.ChargePartyRoom(characters))
            return false;

        run.Loading = true;
        run.LoadingBarrier = loading;
        for (int i = 0; i < run.Members.Length; i++)
        {
            PartyDungeonMember member = run.Members[i];
            if (!member.Active)
                continue;

            member.Events.Enqueue(new PartyDungeonEvent
            {
                Type = PartyDungeonEvent.Kind.Room,
                Loading = loading,
                Packet = packet.Clone(),
                Floor = character.dungeon.towerFloor,
                Alive = chargeFatigue && member.Alive,
            });
        }

        DnfLog.Info(
            "server",
            $"Citris party room dungeon={character.dungeon.activeDungeonId} room={run.World.currentRoomKey} " +
            $"members={partyRunCount()} charged={(chargeFatigue ? 1u : 0u)}");
        return true;
    }

    /// <summary>
    /// 构建共享组队地下城实例并将入场同步包投递给全部参战成员（对应 session/party_dungeon.cpp: sendPartyDungeon）。
    /// </summary>
    internal bool sendPartyDungeon(
        PartyEntrySnapshot members,
        IReadOnlyList<DungeonEntryCharge> charges,
        IReadOnlyList<WireFrame> packets)
    {
        var loading = new PartyDungeonLoading();
        var run = new PartyDungeonRun
        {
            World = CloneWorldState(character.dungeon.World()),
            Leader = members.Leader,
            LoadingBarrier = loading,
        };

        Span<long> identities = stackalloc long[4];
        var details = new List<WireFrame>(4);
        SecretShopRules? secretShopRules = run.World.SecretShop.Npc != 0 && services.Pvf is not null
            ? SecretShopRules.Read(services.Pvf.ReadText("etc/secretshop.etc"))
            : null;

        for (int slot = 0; slot < members.Members.Length; slot++)
        {
            PartyEntryMember member = members.Members[slot];
            if (member.Connection is null || member.Connection.IsClosed)
                continue;

            if (!services.Characters.Get(member.State.AccountId, member.State.Slot, out CharacterRecord current) ||
                current.CharacterId != member.State.CharacterId)
            {
                return false;
            }

            details.Add(new WireFrame
            {
                ProtocolId = 2,
                Body = WorldAndPvpPackets.BuildCharacterDetails(
                    current,
                    member.Connection.ActorId,
                    services.Characters.ListItems(current.CharacterId),
                    member.State.Channel),
            });

            loading.Members[slot] = member.Connection;
            PartyDungeonMember peer = run.Members[slot];
            peer.Connection = member.Connection;
            peer.Account = member.State.AccountId;
            peer.Character = member.State.CharacterId;
            peer.Slot = member.State.Slot;
            peer.Actor = member.Connection.ActorId;
            peer.Active = true;
            peer.SecretShop = secretShopRules is not null
                ? secretShopRules.RollForNpc(
                    run.World.SecretShop.Npc,
                    character.dungeon.activeDungeonId,
                    character.dungeon.activeBasisLevel,
                    Random.Shared)
                : new SecretShopPlan { Npc = run.World.SecretShop.Npc };
            peer.SecretShopOpen = false;
            identities[slot] = peer.Character;
        }

        run.Allocation = new ClearCardAllocation(identities);

        var transfers = new List<(TownPresence.Connection? Connection, PartyDungeonTransfer? Transfer)>(4);
        foreach (PartyEntryMember member in members.Members)
        {
            if (member.Connection is null)
                continue;

            DungeonEntryCharge? charge = null;
            for (int i = 0; i < charges.Count; i++)
            {
                if (charges[i].Character == member.State.CharacterId)
                {
                    charge = charges[i];
                    break;
                }
            }
            if (charge is null)
                return false;

            DungeonSessionState memberDungeon = CloneDungeonForPartyTransfer(character.dungeon);
            memberDungeon.partyLoading = loading;
            memberDungeon.partyRun = run;
            memberDungeon.dungeonLoadingPending = true;
            memberDungeon.eventDungeonTicketConsumed = charge.Changed.Count > 0;

            var transfer = new PartyDungeonTransfer
            {
                CharacterId = member.State.CharacterId,
                Dungeon = memberDungeon,
            };

            if (charge.Changed.Count > 0)
            {
                transfer.Packets.Add(new WireFrame
                {
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(0, charge.Changed),
                });
            }

            foreach (WireFrame detail in details)
                transfer.Packets.Add(detail.Clone());

            foreach (WireFrame packet in packets)
            {
                if (packet.ProtocolId != 2)
                    transfer.Packets.Add(packet.Clone());
            }

            transfers.Add((member.Connection, transfer));
        }

        bool sent = services.Town.SendDungeonTransfers(transfers);
        DnfLog.Info(
            "server",
            $"Citris party dungeon entry dungeon={character.dungeon.activeDungeonId} members={transfers.Count} queued={(sent ? 1u : 0u)}");
        return sent;
    }

    /// <summary>
    /// 消费当前连接排队的组队入场或选图退回传送对象（对应 session/party_dungeon.cpp: receivePartyDungeon）。
    /// </summary>
    internal bool receivePartyDungeon()
    {
        PartyDungeonTransfer? transfer = services.Town.TakeDungeonTransfer(character.actorConnection, ordered: true);
        if (transfer is null)
            return true;

        if (!character.selectedCharacterValid ||
            character.characterLease is null ||
            !character.characterLease.IsActive ||
            character.characterLease.CharacterId != transfer.CharacterId ||
            character.selectedCharacter.CharacterId != transfer.CharacterId)
        {
            return false;
        }

        if (transfer.ReturnFromSelection)
        {
            if (!ReferenceEquals(services.Parties.Get(character.selectedActorId), transfer.SelectionParty) ||
                character.dungeon.activeDungeonId != 0 ||
                character.dungeon.partyRun is not null ||
                character.dungeon.dungeonLoadingPending)
            {
                return true;
            }

            DnfLog.Info(
                "server",
                $"Citris party selection return delivered character={transfer.CharacterId} actor={character.selectedActorId}");
            return returnToTown();
        }

        character.dungeon = CloneDungeonForPartyTransfer(transfer.Dungeon);
        character.dungeon.partyRun = transfer.Dungeon.partyRun;
        character.dungeon.partyLoading = transfer.Dungeon.partyLoading;

        using PartyRunGuard partyGuard = lockPartyRun();
        if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current) ||
            current.CharacterId != transfer.CharacterId)
        {
            return false;
        }

        character.selectedCharacter = current;
        character.moduleDungeonRequestPending = false;
        character.moduleDungeonSelectPending = false;

        var codec = new WireCodec(services.Config.Mode);
        foreach (WireFrame packet in transfer.Packets)
        {
            byte[] bytes = codec.EncodeServer(packet);
            if (!TcpServer.SendAll(client, bytes))
                return false;

            DnfLog.Info(
                "server",
                $"Citris party entry packet character={transfer.CharacterId} opcode={packet.ProtocolId} bytes={packet.Body.Length}");
        }

        DnfLog.Info(
            "server",
            $"Citris party dungeon entry delivered character={transfer.CharacterId} dungeon={character.dungeon.activeDungeonId} packets={transfer.Packets.Count}");
        return true;
    }

    /// <summary>
    /// 队长在组队选图界面取消选图时将全队退回城镇（对应 session/party_dungeon.cpp: returnPartySelection）。
    /// </summary>
    internal bool returnPartySelection(PartyEntrySnapshot members)
    {
        using PartyEntryLock guard = services.Parties.LockEntry(services.Town, character.actorConnection, members);
        if (!guard.OwnsLock)
            return false;

        var transfers = new List<(TownPresence.Connection? Connection, PartyDungeonTransfer? Transfer)>(4);
        foreach (PartyEntryMember member in members.Members)
        {
            if (member.Connection is null)
                continue;

            transfers.Add((
                member.Connection,
                new PartyDungeonTransfer
                {
                    CharacterId = member.State.CharacterId,
                    ReturnFromSelection = true,
                    SelectionParty = members.Identity,
                }));
        }

        bool queued = services.Town.SendDungeonTransfers(transfers);
        DnfLog.Info(
            "server",
            $"Citris party selection return leader={character.selectedActorId} members={transfers.Count} queued={(queued ? 1u : 0u)}");
        return queued;
    }
}
