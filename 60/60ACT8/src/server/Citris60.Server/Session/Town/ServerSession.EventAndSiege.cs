namespace Citris60.Server;

/// <summary>
/// 疲劳值、每日日程、运营活动与怪物攻城（Village Siege）同步及处理器
/// （1:1 对应 C++ session/event_sync.cpp 与 session/village_siege.inc）。
/// 【口径 s323/s324】60ACT8 客户端无怪物攻城——该玩法是 ACT9 外传《城镇保卫战》(2010-10-27) 才加入的，
/// 服务端 VillageSiege* 是 Citris60(ACT12) 移植；真机 257/258 与旧号 238/239 两套协议号客户端都刷不出攻城怪。
/// 本模块默认关闭（village_siege.ini Enabled=0），关闭态零发包：syncVillageSiege 在 open=false 时直接返回，
/// 不向客户端发任何攻城通知；代码原样保留。
/// </summary>
public sealed partial class ServerSession
{
    // s252：活动 67「天界的神力」配置版本。首次 syncEvents 只记录基线；之后每次变化（且不在加载副本/未选角时）立刻重发角色面板。
    private long _eventGodRevision = -1;
    // s258：活动 29「层层阻力，寸步难行」配置/黑名单人数版本。变化时重读当前角色有效黑名单层数并重发角色面板。
    private long _eventStubbornRevision = -1;
    // s321/s324：攻城已定性为「60ACT8 客户端无此玩法」——关闭态只在进程内首次同步打一行 [siege] disabled，之后零日志、零发包。
    private static volatile bool siegeDisabledLogged;

    internal bool syncFatigue(bool inDungeonRoom = false, bool forceSend = false)
    {
        ushort previousBuff = character.selectedCharacter.FatigueBuff;
        if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
            return false;

        character.selectedCharacter.CumulativeFatigue = current.CumulativeFatigue;
        character.selectedCharacter.UsedFatigue = current.UsedFatigue;
        character.selectedCharacter.MaxFatigue = current.MaxFatigue;
        character.selectedCharacter.Fatigue = current.Fatigue;
        character.selectedCharacter.FatigueBuff = current.FatigueBuff;

        var events = new EventRuntime();
        if (!services.Characters.ReadEvents(UnixNow(), events))
            return false;

        // 客户端 NOTI 36 (FATIGUE) 处理逻辑会调用状态栏 Reset(1)，在副本过门时无条件重发会清空角色技能 BUFF 图标；
        // 副本房间内仅在燃烧疲劳跨越阶段阈值改变 FatigueBuff 时才补发通知，回城或 //pl 显式调疲劳时完整同步。
        if (!forceSend && inDungeonRoom && (!events.Effects.BurningFatigue || current.FatigueBuff == previousBuff))
            return true;

        if (!forceSend && events.Effects.UnlimitedFatigue && !events.Effects.BurningFatigue)
        {
            DnfLog.Info(
                "server",
                $"Citris fatigue sync retained unlimited event display character={character.selectedCharacter.CharacterId} " +
                $"used={character.selectedCharacter.UsedFatigue} max={character.selectedCharacter.MaxFatigue}");
            return true;
        }

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.FATIGUE,
            Body = WorldAndPvpPackets.BuildFatigue(character.selectedCharacter),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(notice);
        return TcpServer.SendAll(client, bytes);
    }

    internal bool syncSchedules(bool force)
    {
        _ = force;
        ulong now = TickMs();
        if (now < character.nextScheduleSync)
            return true;

        var codec = new WireCodec(services.Config.Mode);
        foreach ((uint type, uint id) in services.OpenSchedules())
        {
            var body = new ByteBuffer(16);
            body.U32(type);
            body.U32(2);
            body.U32(id);
            body.U32(86400);

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.DAILY_SCHEDULE,
                Body = body.Raw(),
            };
            byte[] bytes = codec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, bytes))
                return false;
        }

        character.nextScheduleSync = now + 3_600_000UL;
        return true;
    }

    internal bool syncEvents(bool force)
    {
        if (!syncSchedules(force))
            return false;

        if (!services.EventPacket(out byte[] body))
            return false;

#if !VANILLA
        // s252：活动 67「天界的神力」属性/频道被 WebGM 修改后，事件通知包本身可能完全没变，需要单独比较配置版本并即时重发面板。
        long godRevision = EventGodStatsRules.Revision;
        if (_eventGodRevision != godRevision)
        {
            bool baselineKnown = _eventGodRevision >= 0;
            bool canRefresh = !force && baselineKnown && character.selectedCharacterValid &&
                              character.areaInitialized && !character.dungeon.dungeonLoadingPending;
            if (!baselineKnown || force || canRefresh)
            {
                _eventGodRevision = godRevision;
                if (canRefresh)
                {
                    if (!sendUpdatedStats())
                        return false;
                    DnfLog.Info("event", $"divine power stats synced character={character.selectedCharacter.CharacterId} channel={channelId:00} revision={godRevision}");
                }
            }
        }
#endif

        // s258：活动 29「层层阻力，寸步难行」—— 配置保存 / 黑名单人数变化后，重读当前角色有效黑名单层数并重发角色面板
        long stubbornRevision = EventStubbornRules.Revision;
        if (_eventStubbornRevision != stubbornRevision)
        {
            bool stubbornBaselineKnown = _eventStubbornRevision >= 0;
            bool canRefreshStubborn = !force && stubbornBaselineKnown && character.selectedCharacterValid &&
                                      character.areaInitialized && !character.dungeon.dungeonLoadingPending;
            if (!stubbornBaselineKnown || force || canRefreshStubborn)
            {
                _eventStubbornRevision = stubbornRevision;
                if (character.selectedCharacterValid)
                {
                    uint points = services.Characters.GetBlacklistPoints(character.selectedCharacter.CharacterId);
                    bool pointsChanged = character.selectedCharacter.BlacklistPoints != points;
                    character.selectedCharacter.BlacklistPoints = points;
                    character.lastStubbornBlacklistPoints = points;
                    if (canRefreshStubborn)
                    {
                        if (!sendUpdatedStats())
                            return false;
                        DnfLog.Info("event", $"stubborn stats synced character={character.selectedCharacter.CharacterId} blacklist={points} changed={(pointsChanged ? 1u : 0u)} revision={stubbornRevision}");
                    }
                }
            }
        }

        if (!force && body.AsSpan().SequenceEqual(character.eventPacket))
            return true;

        var notification = new WireFrame
        {
            Type = 0,
            ProtocolId = 120,
            Body = body,
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(notification);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        bool unlimitedEnded = EventStateHelpers.EventStateContains(character.eventPacket, 1) &&
                              !EventStateHelpers.EventStateContains(body, 1);
        bool decorationChanged = EventStateHelpers.EventStateContains(character.eventPacket, 76) !=
                                 EventStateHelpers.EventStateContains(body, 76);
        character.eventPacket = body;

        // id=2 最大疲劳值活动切换：上限变了立刻重读角色并补发 FATIGUE（城镇内生效；副本内在下次 syncFatigue 时刷新）。
        if (services.ActiveEventEffects(out EventEffects liveEffects) &&
            liveEffects.MaxFatigueBonus != character.lastMaxFatigueBonus)
        {
            character.lastMaxFatigueBonus = liveEffects.MaxFatigueBonus;
            if (character.dungeon.activeDungeonId == 0 && character.dungeon.towerFloor == 0 &&
                !syncFatigue(forceSend: true))
            {
                return false;
            }
            DnfLog.Info("event", $"max-fatigue event bonus changed bonus={liveEffects.MaxFatigueBonus} character={character.selectedCharacter.CharacterId} max={character.selectedCharacter.MaxFatigue} used={character.selectedCharacter.UsedFatigue}");
        }

        if (decorationChanged)
        {
            var quests = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.ACCEPTABLE_QUEST_LIST,
                Body = WorldAndPvpPackets.BuildAcceptableQuests(character.selectedCharacter.Level, availableQuests()),
            };
            byte[] questBytes = codec.EncodeServer(quests);
            if (!TcpServer.SendAll(client, questBytes))
                return false;
        }

        if (unlimitedEnded)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
                return false;

            character.selectedCharacter.UsedFatigue = current.UsedFatigue;
            character.selectedCharacter.MaxFatigue = current.MaxFatigue;
            character.selectedCharacter.Fatigue = current.Fatigue;
            character.selectedCharacter.FatigueBuff = current.FatigueBuff;
            if (!syncFatigue(character.dungeon.activeDungeonId != 0 && !character.dungeon.dungeonLoadingPending))
                return false;
        }

        ushort activeCount = character.eventPacket.Length >= 2
            ? BinaryHelpers.RdU16(character.eventPacket.AsSpan(0, 2))
            : (ushort)0;
        DnfLog.Info("server", $"Citris active events synchronized character={character.selectedCharacter.CharacterId} count={activeCount}");
        return true;
    }

    internal bool syncVillageSiege(bool force = false)
    {
        if (!character.selectedCharacterValid || services.Pvf is null)
            return true;

        // 旧版 PVF 无怪物攻城目录，进城不得强依赖该可选目录或向老客户端下发新版攻城通知。
        if (services.Pvf.Find("etc/villageattacked.etc") is null)
            return true;

        if (character.dungeon.activeDungeonId != 0 || character.dungeon.dungeonLoadingPending)
        {
            siegeAreaKey = uint.MaxValue;
            return true;
        }

        ulong now = TickMs();
        if (!force && now < nextSiegeSync)
            return true;
        nextSiegeSync = now + 1000UL;

        if (!services.Town.Snapshot(character.actorConnection, out TownPresenceState location))
            return true;

        if (!services.Characters.ReadVillageSiegeGhost(character.selectedCharacter.CharacterId, out long ghostUntil))
            return false;

        long nowSec = UnixNow();
        bool ghost = ghostUntil > nowSec;
        if (!ghost)
            ghostUntil = 0;
        character.selectedCharacter.VillageSiegeGhostUntil = ghostUntil;

        if (ghost != location.VillageSiegeGhost || (force && ghost))
        {
            refreshTownPresence(true);
            services.Town.SetTownGhost(character.actorConnection, ghost);
        }

        VillageSiegePolicy policy = VillageSiegePolicy.Load(services.Config.DatabasePath);
        DateTime local = DateTime.Now;
        uint key = VillageSiegeRuntime.Key(location.Channel, location.Town, location.Area);
        bool open = policy.Open(local);

        // s323/s324：ACT8 客户端（60 级上限，2010）没有怪物攻城系统——该玩法是 ACT9 外传《城镇保卫战》(2010-10-27) 才加的，
        // 且 60ACT8 客户端在 ACT12 号段(257/258) 与台服 60 系旧号段(238/239) 下都刷不出攻城怪（s321/s322 真机各测一次）。
        // 所以关闭态（默认 Enabled=0）不再下发任何攻城通知：原实现每次切区都会发 257 空列表，而 ACT8 线上 257 是
        // 「分解机升级公告」号（BUG-028 实证），有误弹公告风险。进程内只在首次同步打一行 [siege] disabled（不再逐次诊断刷日志）。
        if (!open)
        {
            if (!siegeDisabledLogged)
            {
                siegeDisabledLogged = true;
                DnfLog.Info("siege", $"disabled enabled={policy.Enabled} always={policy.AlwaysOpen} valid={policy.Valid} windows={policy.Windows.Count}; 60ACT8 client has no village siege - zero packets");
            }
            siegeAnnounced = false;
            siegeAreaKey = uint.MaxValue;
            if (siegeSnapshot.Length != 0)
                siegeSnapshot = [];
            return true;
        }

        if (!services.Siege.Snapshot(services.Pvf, policy, local, key, now, out List<VillageSiegeSpawn> monsters))
        {
            DnfLog.Err("siege", $"village siege catalog invalid character={character.selectedCharacter.CharacterId} town={location.Town} area={location.Area}");
            return false;
        }

        var codec = new WireCodec(services.Config.Mode);

        bool SendNotice(ushort id, byte[] body)
        {
            var packet = new WireFrame { ProtocolId = id, Body = body };
            byte[] encoded = codec.EncodeServer(packet);
            return TcpServer.SendAll(client, encoded);
        }

        if (!services.Characters.ReadVillageSiegeProgress(
                character.selectedCharacter.CharacterId,
                nowSec,
                out uint wins,
                out uint entries))
        {
            return false;
        }

        if (open && (!siegeAnnounced || wins < siegeWindowWins))
        {
            var status = new ByteBuffer(16);
            status.U32(0);
            status.U32(0);
            status.U32(0);
            status.U32(wins);
            if (!SendNotice(267, status.Raw()))
                return false;
        }
        else if (!open && siegeAnnounced)
        {
            if (!SendNotice(261, []))
                return false;
        }

        if (entries != siegeRevengeEntries)
        {
            long remaining = services.Characters.VillageSiegePeriod(nowSec) + VillageSiegeRewardClock.Interval - nowSec;
            var revenge = new ByteBuffer(10);
            revenge.U8(0);
            revenge.U8(entries != 0 ? (byte)1 : (byte)2);
            revenge.U32(entries != 0 ? (uint)Math.Max(0L, remaining) : 0u);
            revenge.U32(0);
            if (!SendNotice(286, revenge.Raw()))
                return false;

            if (character.selectedCharacter.RevengeRemaining != entries)
            {
                character.selectedCharacter.RevengeRemaining = (byte)entries;
                if (!SendNotice(
                        2,
                        WorldAndPvpPackets.BuildCharacterDetails(
                            character.selectedCharacter,
                            character.selectedActorId,
                            services.Characters.ListItems(character.selectedCharacter.CharacterId),
                            channelId)))
                {
                    return false;
                }
            }
        }

        if (!open || location.PrivateOwner != 0)
            monsters.Clear();

        var list = new ByteBuffer(1 + monsters.Count * 9);
        list.U8((byte)monsters.Count);
        foreach (VillageSiegeSpawn monster in monsters)
        {
            list.U16(monster.Uid);
            list.U16(monster.Template);
            list.U8(monster.State);
            list.U16(monster.X);
            list.U16(monster.Y);
        }

        byte[] listRaw = list.Raw();
        if (force || key != siegeAreaKey || !listRaw.AsSpan().SequenceEqual(siegeSnapshot))
        {
            bool positionsOnly = !force &&
                                 key == siegeAreaKey &&
                                 listRaw.Length == siegeSnapshot.Length &&
                                 siegeSnapshot.Length > 0 &&
                                 listRaw[0] == siegeSnapshot[0];

            if (positionsOnly)
            {
                for (int at = 1; at < listRaw.Length; at += 9)
                {
                    if (!listRaw.AsSpan(at, 5).SequenceEqual(siegeSnapshot.AsSpan(at, 5)))
                    {
                        positionsOnly = false;
                        break;
                    }
                }
            }

            if (positionsOnly)
            {
                var positions = new ByteBuffer(1 + monsters.Count * 6);
                positions.U8(0);
                byte count = 0;
                for (int at = 1; at < listRaw.Length; at += 9)
                {
                    if (listRaw.AsSpan(at + 5, 4).SequenceEqual(siegeSnapshot.AsSpan(at + 5, 4)))
                        continue;

                    positions.U16(BinaryHelpers.RdU16(listRaw.AsSpan(at, 2)));
                    positions.U16(BinaryHelpers.RdU16(listRaw.AsSpan(at + 5, 2)));
                    positions.U16(BinaryHelpers.RdU16(listRaw.AsSpan(at + 7, 2)));
                    count++;
                }

                positions.RawList[0] = count;
                if (count != 0 && !SendNotice(258, positions.Raw()))
                    return false;
            }
            else if (!SendNotice(257, listRaw))
            {
                return false;
            }

            siegeSnapshot = listRaw;
        }

        siegeAreaKey = key;
        siegeAnnounced = open;
        siegeWindowWins = wins;
        siegeRevengeEntries = entries;
        return true;
    }

    internal bool finishVillageSiege(bool notify = true)
    {
        VillageSiegeFight? fight = character.dungeon.siegeFight;
        if (fight is null)
            return true;

        bool won = character.dungeon.World().dungeonClearSent && fight.ClearedAt > 0;
        var rewards = new Dictionary<uint, QuestItemGrant>();
        ReadOnlySpan<uint> rewardIds = [2680514u, 2680515u, 2680516u, 2680541u, 2680542u];
        foreach (uint id in rewardIds)
        {
            if (!ItemRewardGrantRules.MakeItemRewardGrant(services, id, 1, out QuestItemGrant grant))
                return false;
            rewards[id] = grant;
        }

        long returnedAt = UnixNow();
        long settledAt = won ? fight.ClearedAt : returnedAt;
        if (!services.Characters.LoadTimedItems(
                character.selectedCharacter.CharacterId,
                1,
                returnedAt,
                out List<(uint ItemId, uint RemainingSeconds)> effects))
        {
            return false;
        }

        uint beforeMorale = 0;
        foreach ((uint itemId, uint remainingSeconds) in effects)
        {
            if (itemId == 7745u)
                beforeMorale = remainingSeconds;
        }

        if (!services.Characters.SettleVillageSiege(
                character.selectedCharacter.CharacterId,
                fight.Identity,
                won,
                settledAt,
                rewards,
                out List<CharacterItem> delivered))
        {
            return false;
        }

        if (!services.Characters.ReadVillageSiegeGhost(
                character.selectedCharacter.CharacterId,
                out long ghostUntil))
        {
            return false;
        }
        character.selectedCharacter.VillageSiegeGhostUntil = ghostUntil;

        if (!notify)
        {
            if (won)
                services.Siege.Defeated(fight);
            fight.Release();
            character.dungeon.siegeFight = null;
            return true;
        }

        if (delivered.Count > 0 && !syncTradeInventory(delivered, character.selectedCharacter.Gold))
            return false;

        if (!services.Characters.LoadTimedItems(
                character.selectedCharacter.CharacterId,
                1,
                returnedAt,
                out effects))
        {
            return false;
        }

        uint afterMorale = 0;
        foreach ((uint itemId, uint remainingSeconds) in effects)
        {
            if (itemId == 7745u)
                afterMorale = remainingSeconds;
        }

        var codec = new WireCodec(services.Config.Mode);
        if (afterMorale > beforeMorale)
        {
            var body = new ByteBuffer(9);
            body.U8(1);
            body.U32(7745);
            body.U32(afterMorale);
            var buff = new WireFrame
            {
                ProtocolId = 273,
                Body = body.Raw(),
            };
            byte[] buffBytes = codec.EncodeServer(buff);
            if (!TcpServer.SendAll(client, buffBytes))
                return false;
        }

        var result = new WireFrame
        {
            ProtocolId = 268,
            Body = [won ? (byte)1 : (byte)0],
        };
        byte[] bytes = codec.EncodeServer(result);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        if (won)
            services.Siege.Defeated(fight);

        fight.Release();
        character.dungeon.siegeFight = null;
        siegeAreaKey = uint.MaxValue;
        nextSiegeSync = 0;
        return true;
    }

    internal DispatchResult Handle_VILLAGE_SIEGE(WireFrame frame)
    {
        DispatchResult Reply(byte error)
        {
            var result = new WireFrame
            {
                Type = 1,
                ProtocolId = frame.ProtocolId,
                Body = error != 0 ? [0, error] : [1],
            };
            byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(result);
            return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if (!character.selectedCharacterValid || services.Pvf is null)
            return Reply(3);

        if (services.Pvf.Find("etc/villageattacked.etc") is null)
            return Reply(3);

        // Citris 282 失败回复会清空客户端攻城标志，已入场的战斗忽略后续重复点击。
        if (frame.ProtocolId == 282 && character.dungeon.siegeFight is not null)
        {
            DnfLog.Info(
                "server",
                $"Citris repeated village challenge ignored character={character.selectedCharacter.CharacterId} " +
                $"dungeon={character.dungeon.activeDungeonId} loading={(character.dungeon.dungeonLoadingPending ? 1u : 0u)}");
            return DispatchResult.Continue;
        }

        if (frame.ProtocolId == 283)
        {
            if ((frame.Body.Length != 0 &&
                 (frame.Body.Length != 16 || !ItemScriptSectionHelpers.AllZero(frame.Body))) ||
                character.dungeon.siegeFight is null ||
                character.dungeon.dungeonLoadingPending)
            {
                return Reply(3);
            }

            PartyDungeonRun? run = character.dungeon.partyRun;
            if (run is not null && !run.Returning)
            {
                run.Returning = true;
                foreach (PartyDungeonMember member in run.Members)
                {
                    if (member.Active && member.Character != character.selectedCharacter.CharacterId)
                    {
                        var ev = new PartyDungeonEvent
                        {
                            Type = PartyDungeonEvent.Kind.ReturnAction,
                            Packet = frame.Clone(),
                        };
                        member.Events.Enqueue(ev);
                    }
                }
            }

            character.dungeon.partyReturnTogether = run is not null;
            if (!returnToTown())
                return DispatchResult.Disconnect;
            return Reply(0);
        }

        if ((frame.Body.Length != 2 && frame.Body.Length != 16) ||
            !ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(2)) ||
            character.dungeon.activeDungeonId != 0 ||
            character.dungeon.dungeonLoadingPending ||
            character.dungeon.partyRun is not null ||
            character.disjointShop.Open)
        {
            return Reply(3);
        }

        long nowSec = UnixNow();
        if (!services.Characters.ReadVillageSiegeGhost(character.selectedCharacter.CharacterId, out long ghostUntil) ||
            ghostUntil > nowSec)
        {
            return Reply(3);
        }

        if (!services.Town.Snapshot(character.actorConnection, out TownPresenceState location) ||
            location.PrivateOwner != 0)
        {
            return Reply(3);
        }

        VillageSiegePolicy policy = VillageSiegePolicy.Load(services.Config.DatabasePath);
        DateTime local = DateTime.Now;
        if (!policy.Open(local))
            return Reply(3);

        uint key = VillageSiegeRuntime.Key(location.Channel, location.Town, location.Area);
        if (!services.Siege.Snapshot(services.Pvf, policy, local, key, TickMs(), out _))
            return Reply(3);

        PartyIdentity? party = services.Parties.Get(character.selectedActorId);
        if (party is not null && party.Leader != character.selectedCharacter.CharacterId)
            return Reply(3);

        if (party is not null && services.Parties.Count(character.selectedActorId) > 1)
        {
            if (!services.Parties.EntrySnapshot(services.Town, character.actorConnection, out PartyEntrySnapshot members))
                return Reply(3);

            foreach (PartyEntryMember member in members.Members)
            {
                if (member.Connection is not null &&
                    (member.State.Channel != location.Channel ||
                     member.State.Town != location.Town ||
                     member.State.Area != location.Area ||
                     member.State.PrivateOwner != 0))
                {
                    return Reply(3);
                }
            }

            foreach (PartyEntryMember member in members.Members)
            {
                if (member.Connection is not null &&
                    (!services.Characters.ReadVillageSiegeGhost(member.State.CharacterId, out long memberGhost) ||
                     memberGhost > nowSec))
                {
                    return Reply(3);
                }
            }
        }

        ushort uid = BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2));
        VillageSiegeFight? fight = services.Siege.Claim(key, uid, location.X, location.Y, out byte claimError);
        if (fight is null)
            return Reply(claimError);

        character.dungeon.siegeFight = fight;
        character.tutorialActive = false;
        character.moduleDungeonSelectPending = false;
        character.moduleDungeonRequestPending = false;

        var selectBody = new ByteBuffer(4);
        selectBody.U16(fight.Dungeon);
        selectBody.U8(0);
        selectBody.U8(0);
        var select = new WireFrame
        {
            ProtocolId = 16,
            Body = selectBody.Raw(),
        };

        DispatchResult selectResult = Handle_SELECT_DUNGEON(select);
        if (selectResult == DispatchResult.Disconnect || !character.dungeon.dungeonLoadingPending)
        {
            fight.Release();
            character.dungeon.siegeFight = null;
        }
        return selectResult;
    }
}
