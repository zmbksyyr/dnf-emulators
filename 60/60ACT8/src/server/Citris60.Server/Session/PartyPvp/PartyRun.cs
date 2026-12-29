namespace Citris60.Server;

/// <summary>
/// 组队地下城共享实例锁、席位查询、事件广播入队、成员离队善后与事件流冲刷
/// （1:1 对应 C++ session/party_run.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal PartyRunGuard lockPartyRun() => new(character.dungeon.partyRun);

    internal int partyRunSlot()
    {
        PartyDungeonRun? run = character.dungeon.partyRun;
        if (run is null)
            return -1;

        for (int i = 0; i < run.Members.Length; i++)
        {
            PartyDungeonMember member = run.Members[i];
            TownPresence.Connection? conn = member.Connection is not null && !member.Connection.IsClosed
                ? member.Connection
                : null;
            if (member.Active &&
                member.Character == character.selectedCharacter.CharacterId &&
                conn is not null &&
                ReferenceEquals(conn, character.actorConnection))
            {
                return i;
            }
        }
        return -1;
    }

    internal byte partyRunCount()
    {
        PartyDungeonRun? run = character.dungeon.partyRun;
        if (run is null)
            return 1;

        byte count = 0;
        for (int i = 0; i < run.Members.Length; i++)
        {
            if (run.Members[i].Active)
                count++;
        }
        return count;
    }

    internal void queuePartyEvent(PartyDungeonEvent ev)
    {
        PartyDungeonRun? run = character.dungeon.partyRun;
        if (run is null || ev is null)
            return;

        byte members = partyRunCount();
        for (int i = 0; i < run.Members.Length; i++)
        {
            PartyDungeonMember member = run.Members[i];
            if (member.Active)
            {
                PartyDungeonEvent copy = ev.Clone();
                copy.Members = members;
                copy.Alive = member.Alive;
                member.Events.Enqueue(copy);
            }
        }
    }

    internal bool sendDungeonPacket(WireFrame packet)
    {
        if (character.dungeon.partyRun is not null)
        {
            queuePartyEvent(new PartyDungeonEvent
            {
                Type = PartyDungeonEvent.Kind.Packet,
                Packet = packet.Clone(),
            });
            return true;
        }

        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(packet);
        return TcpServer.SendAll(client, bytes);
    }

    internal void leavePartyRun()
    {
        if (character.dungeon.partyRun is null)
        {
            PartyDungeonTransfer? pending = services.Town.TakeDungeonTransfer(character.actorConnection);
            if (pending is not null &&
                !pending.ReturnFromSelection &&
                pending.CharacterId == character.selectedCharacter.CharacterId)
            {
                character.dungeon = pending.Dungeon;
            }
        }

        using PartyRunGuard guard = lockPartyRun();
        PartyDungeonRun? run = character.dungeon.partyRun;
        if (run is null)
            return;

        int slot = partyRunSlot();
        SecretShopPlan? memberSecretShop = null;
        if (slot >= 0)
        {
            PartyDungeonMember member = run.Members[slot];
            member.Active = false;
            member.Alive = false;
            member.SecretShopOpen = false;
            memberSecretShop = member.SecretShop;
            run.World.Altar?.Finish.RemoveMember((byte)slot, TickMs());
            member.Events.Clear();

            bool allDead = true;
            for (int i = 0; i < run.Members.Length; i++)
            {
                if (run.Members[i].Active && run.Members[i].Alive)
                {
                    allDead = false;
                    break;
                }
            }

            if (allDead && partyRunCount() > 0 && run.DeathDeadline == 0 && !run.World.dungeonClearSent)
            {
                run.DeathDeadline = TickMs() + (character.dungeon.towerFloor != 0 ? 5000UL : 10000UL);
            }

            bool leaderChanged = run.Leader == slot;
            if (leaderChanged)
            {
                for (byte i = 0; i < 4; i++)
                {
                    if (run.Members[i].Active)
                    {
                        run.Leader = i;
                        break;
                    }
                }
            }

            if (!run.ScoreKnown && run.Members[run.Leader].Active && run.Members[run.Leader].HasScore)
            {
                run.Score = run.Members[run.Leader].Score;
                run.ScoreKnown = true;
            }

            if (leaderChanged && !run.Returning)
            {
                sendDungeonPacket(new WireFrame
                {
                    ProtocolId = (ushort)ServerNotification.HOST_INFO,
                    Body = [run.Leader],
                });
            }

            if (run.LoadingBarrier is not null)
            {
                PartyDungeonLoading loading = run.LoadingBarrier;
                lock (loading.Mutex)
                {
                    loading.Members[slot] = null;
                    bool ready = true;
                    for (int i = 0; i < 4; i++)
                    {
                        if (loading.Members[i] is not null && !loading.Members[i]!.IsClosed && !loading.Ready[i])
                            ready = false;
                    }

                    if (ready && !loading.Committed)
                    {
                        if (partyRunCount() > 0 && !commitCofRoom())
                        {
                            for (int i = 0; i < 4; i++)
                            {
                                TownPresence.Connection? peer = loading.Members[i];
                                if (peer is not null && !peer.IsClosed)
                                    services.Town.DisconnectPlayer(peer);
                            }
                        }

                        loading.Committed = true;
                        run.Loading = false;

                        var commit = new WireFrame
                        {
                            ProtocolId = 30,
                            Body = new byte[4],
                        };
                        for (int i = 0; i < 4; i++)
                        {
                            TownPresence.Connection? peer = loading.Members[i];
                            if (peer is not null && !peer.IsClosed)
                                services.Town.Send(peer, commit.Clone());
                        }
                    }
                }
            }
        }

        // 深拷贝当前世界快照，避免当前玩家随后在 returnToTown() 中清空字典时破坏其余仍在副本内队友共享的 run.World
        character.dungeon.LocalWorld = CloneWorldState(run.World);
        if (memberSecretShop is not null)
        {
            var clonedMemberShop = new SecretShopPlan
            {
                Npc = memberSecretShop.Npc,
                Sales = [.. memberSecretShop.Sales],
            };
            foreach (var kv in memberSecretShop.Purchased)
                clonedMemberShop.Purchased[kv.Key] = new Dictionary<uint, uint>(kv.Value);
            character.dungeon.LocalWorld.SecretShop = clonedMemberShop;
        }
        character.dungeon.partyRun = null;
        character.dungeon.partyLoading = null;
    }

    internal bool flushPartyDungeon()
    {
        using PartyRunGuard guard = lockPartyRun();
        PartyDungeonRun? run = character.dungeon.partyRun;
        if (run is null)
            return true;

        int slot = partyRunSlot();
        if (slot < 0)
            return false;

        PartyDungeonMember member = run.Members[slot];
        if (character.dungeon.characterDead)
            character.dungeon.deathReturnDeadline = run.DeathDeadline != 0 ? run.DeathDeadline : ulong.MaxValue;

        var codec = new WireCodec(services.Config.Mode);
        if (!syncPartyCards())
            return false;

        while (member.Events.Count > 0)
        {
            PartyDungeonEvent ev = member.Events.Peek();
            switch (ev.Type)
            {
                case PartyDungeonEvent.Kind.Kill:
                    if (!awardMonsterKill(
                            ev.Monster,
                            ev.Level,
                            ev.MonsterKind,
                            ev.Members,
                            ev.Alive,
                            ev.ExperienceMultiplier,
                            ev.TowerPoints))
                    {
                        return false;
                    }
                    break;

                case PartyDungeonEvent.Kind.Clear:
                    if (!sendSecretShopItems() || !advanceQuestObjectives(0, true))
                        return false;
                    break;

                case PartyDungeonEvent.Kind.RoomCleared:
                    if (!awardCreatureExperience())
                        return false;
                    break;

                case PartyDungeonEvent.Kind.Room:
                    character.dungeon.partyLoading = ev.Loading;
                    character.dungeon.dungeonLoadingPending = true;
                    character.dungeon.towerFloor = ev.Floor;
                    character.dungeon.pendingCreatureExperience = ev.Alive ? 1u : 0u;
                    if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
                        return false;
                    break;

                case PartyDungeonEvent.Kind.Revive:
                    character.dungeon.characterDead = false;
                    character.dungeon.deathReturnDeadline = 0;
                    break;

                case PartyDungeonEvent.Kind.Reload:
                    if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
                        return false;
                    break;

                case PartyDungeonEvent.Kind.ReturnAction:
                {
                    if (ev.Packet.ProtocolId == 283)
                    {
                        WireFrame siegeRequest = ev.Packet.Clone();
                        member.Events.Dequeue();
                        return Handle_VILLAGE_SIEGE(siegeRequest) != DispatchResult.Disconnect;
                    }

                    if (!character.dungeon.playResultSent && run.ScoreKnown)
                    {
                        var score = new WireFrame { Body = [run.Score] };
                        if (Handle_SET_PLAY_RESULT(score) == DispatchResult.Disconnect)
                            return false;
                    }

                    if (run.World.Altar is null && character.dungeon.towerFloor == 0 && !sendPartySettlement())
                        return false;
                    if (run.World.Altar is null && character.dungeon.towerFloor == 0 && !character.dungeon.clearCards.SelectionClosed)
                        return true;
                    if (run.World.Altar is not null && !run.World.Altar.Synced[slot])
                        return true;
                    if (character.dungeon.towerFloor != 0 && character.dungeon.towerReward.Phase != 3)
                        return true;

                    character.dungeon.partyReturnTogether = true;
                    WireFrame request = ev.Packet.Clone();
                    member.Events.Dequeue();
                    return Handle_GIVEUP_GAME(request) != DispatchResult.Disconnect;
                }

                case PartyDungeonEvent.Kind.Settlement:
                {
                    var request = new WireFrame { Body = [ev.Score] };
                    if (Handle_SET_PLAY_RESULT(request) == DispatchResult.Disconnect)
                        return false;
                    break;
                }
            }

            if (ev.Type is PartyDungeonEvent.Kind.Packet or PartyDungeonEvent.Kind.Room)
            {
                byte[] bytes = codec.EncodeServer(ev.Packet);
                if (!TcpServer.SendAll(client, bytes))
                    return false;
            }

            member.Events.Dequeue();
        }

        if (run.ScoreKnown && !character.dungeon.playResultSent)
        {
            var request = new WireFrame { Body = [run.Score] };
            if (Handle_SET_PLAY_RESULT(request) == DispatchResult.Disconnect)
                return false;
        }

        if (run.World.Altar is null && character.dungeon.playResultSent && !sendPartySettlement())
            return false;

        return syncPartyCards();
    }
}
