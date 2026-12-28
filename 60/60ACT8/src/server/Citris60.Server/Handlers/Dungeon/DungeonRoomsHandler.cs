namespace Citris60.Server;

/// <summary>
/// 地下城房间门移动（MOVE_MAP）、假领主路由推进、活动怪物乱入与建筑/条件掉落生成处理器
/// （对应 C++ handlers/dungeon_rooms.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    private static bool AppendEventMonsters(GameServices services, DungeonWorldState world, TutorialDungeonDefinition room)
    {
        var random = new Random(unchecked((int)world.RoomSeed(DungeonLoader.RoomKey(room.DungeonId, room.StartX, room.StartY))));
        if (!world.EventMonsterPlanKnown)
        {
            if (!services.ActiveEventEffects(out EventEffects effects))
                return false;

            if (effects.EventMonsters)
            {
                if (!QuestRules.QuestNumbers(QuestRules.ReadQuestFields(world.mazeScript), "[event monster]", out List<int> values))
                    return false;
                if (!EventMonsterPlanner.ReadEventMonsterRules(values, out EventMonsterRules rules))
                    return false;

                if (rules.Attempts != 0 && rules.Chance != 0)
                {
                    if (!DungeonLoader.ReadIntPair(world.mazeScript, "size", out int width, out int height) ||
                        width < 1 || height < 1 || width > 256 || height > 256)
                    {
                        return false;
                    }

                    var rooms = new List<ushort>();
                    for (int y = 0; y < height; y++)
                    {
                        for (int x = 0; x < width; x++)
                        {
                            if (DungeonLoader.ParseDungeonRoomCode(world.mazeScript, x, y, out string code) && code != "AA")
                                rooms.Add((ushort)((x << 8) | y));
                        }
                    }

                    foreach (EventMonsterRow row in rules.Rows)
                    {
                        if (!services.MonsterListIndex.ContainsKey(row.Monster))
                            return false;
                    }

                    world.EventMonsterPlan = EventMonsterPlanner.PlanEventMonsters(rules, rooms, random);
                }
            }

            world.EventMonsterPlanKnown = true;
        }

        if (!world.EventMonsterPlan.TryGetValue((ushort)((room.StartX << 8) | room.StartY), out EventMonsterRow found) ||
            room.Monsters.Count == 0)
        {
            return true;
        }

        int existing = room.Monsters.Count;
        int count = Math.Min(found.Count, existing);
        if (existing + count > byte.MaxValue)
            return false;

        for (int i = 0; i < count; i++)
        {
            int index = DungeonRandom.NextInt32Inclusive(random, 0, existing - 1);
            DungeonMonsterDefinition position = room.Monsters[index];
            var monster = new DungeonMonsterDefinition
            {
                TemplateId = found.Monster,
                Level = room.BasisLevel,
                RelativeLevel = false,
                LevelParameter = room.BasisLevel,
                X = position.X,
                Y = position.Y,
                Z = position.Z,
                PlacementIndex = position.PlacementIndex == uint.MaxValue ? (uint)index : position.PlacementIndex,
                RandomDropCount = found.RandomDrops,
                SpecificDropCount = found.SpecificDrops,
            };
            room.Monsters.Add(monster);
        }

        return true;
    }

    internal DispatchResult Handle_MOVE_MAP(WireFrame frame)
    {
        if (!character.selectedCharacterValid || character.dungeon.dungeonLoadingPending)
            return DispatchResult.Continue;

        // 过图切房间时清理可能残留的城镇 COS 变身状态
        if (character.selectedCharacter.DisguiseType != 0)
        {
            character.selectedCharacter.DisguiseType = 0;
            character.selectedCharacter.DisguiseTargetId = 0;
            character.selectedCharacter.DisguiseExpiresAt = 0;
        }

        AltarRunState? altar = character.dungeon.World().Altar;
        if (altar is not null)
        {
            uint x = (character.dungeon.World().currentRoomKey >> 8) & 255u;
            if (!altar.Waves.MapComplete() ||
                altar.Finish.CurrentPhase() != AltarFinishState.Phase.Fighting ||
                frame.Body.Length < 2 ||
                frame.Body[0] != x + 1 ||
                frame.Body[1] != 0 ||
                x >= 2)
            {
                return DispatchResult.Continue;
            }
        }

        if (character.dungeon.partyRun is not null &&
            (character.dungeon.partyRun.Loading ||
             !character.dungeon.partyRun.Members.Any(static m => m.Active && m.Character != 0 && m.Alive)))
        {
            return DispatchResult.Continue;
        }

        if (character.dungeon.towerFloor != 0 && character.dungeon.activeDungeonId != 0)
            return moveTowerFloor();

        if (character.dungeon.World().dungeonClearSent)
        {
            var denied = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.MOVE_MAP,
                Body = [0, 19],
            };
            var codec = new WireCodec(services.Config.Mode);
            byte[] bytes = codec.EncodeServer(denied);
            TcpServer.SendAll(client, bytes);
            DnfLog.Info("server", "Citris move-map denied after dungeon clear");
            return DispatchResult.Continue;
        }

        byte errorCode = 0;
        bool haveTarget = frame.Body.Length >= 2 &&
                          character.dungeon.activeDungeonId != 0 &&
                          services.Pvf is not null &&
                          services.Pvf.Ok;

        if (haveTarget)
        {
            byte targetX = frame.Body[0];
            byte targetY = frame.Body[1];

            if (targetX == character.dungeon.World().BossX &&
                targetY == character.dungeon.World().BossY &&
                character.dungeon.World().bossHunt.Any(static c => c.Killed < c.Required))
            {
                var denied = new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.MOVE_MAP,
                    Body = [0, 7],
                };
                var codecDenied = new WireCodec(services.Config.Mode);
                byte[] bytes = codecDenied.EncodeServer(denied);
                return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
            }

            if (character.dungeon.partyRun is not null)
            {
                DungeonWorldState partyWorld = character.dungeon.World();
                bool hasCurrent = partyWorld.roomLiveUids.TryGetValue(partyWorld.currentRoomKey, out List<ushort>? currentLive);
                int x = (int)((partyWorld.currentRoomKey >> 8) & 255u);
                int y = (int)(partyWorld.currentRoomKey & 255u);

                bool hasBlocking = false;
                if (hasCurrent && currentLive is not null)
                {
                    foreach (ushort uid in currentLive)
                    {
                        if (!partyWorld.conditionalMonsters.TryGetValue(uid, out bool dormant) || !dormant)
                        {
                            hasBlocking = true;
                            break;
                        }
                    }
                }

                if (Math.Abs(x - targetX) + Math.Abs(y - targetY) != 1 || !hasCurrent || hasBlocking)
                {
                    DnfLog.Warn(
                        "server",
                        $"Citris party move rejected character={character.selectedCharacter.CharacterId} room={partyWorld.currentRoomKey} " +
                        $"target={targetX},{targetY} live={(currentLive?.Count ?? 0)}");

                    if (currentLive is not null)
                    {
                        foreach (ushort uid in currentLive)
                        {
                            ushort tpl = partyWorld.runtimeToTemplate.GetValueOrDefault(uid);
                            bool dormant = partyWorld.conditionalMonsters.GetValueOrDefault(uid);
                            DnfLog.Warn("server", $"Citris party move remaining uid={uid} template={tpl} dormant={(dormant ? 1u : 0u)}");
                        }
                    }
                    return DispatchResult.Continue;
                }
            }

            uint currentRoom = character.dungeon.World().currentRoomKey;
            int currentX = (int)((currentRoom >> 8) & 255u);
            int currentY = (int)(currentRoom & 255u);
            if (Math.Abs(currentX - targetX) + Math.Abs(currentY - targetY) != 1)
                return DispatchResult.Continue;

            byte entrance = targetX < currentX ? (byte)1
                : targetX > currentX ? (byte)4
                : targetY > currentY ? (byte)2
                : (byte)8;

            ushort mapId = 0;
            var monsters = new List<DungeonMonsterDefinition>();
            var codec = new WireCodec(services.Config.Mode);
            bool roomLoaded;

            uint targetRoom = DungeonLoader.RoomKey(character.dungeon.activeDungeonId, targetX, targetY);
            DungeonWorldState world = character.dungeon.World();
            bool enterDummy = targetX == world.BossX &&
                              targetY == world.BossY &&
                              world.dummyPosition < world.dummyRoute.Count;
            bool reload = world.reloadRooms.ContainsKey(targetRoom);
            bool visited = world.roomMaps.TryGetValue(targetRoom, out ushort previousMapId);

            if (!enterDummy && !reload && visited)
            {
                mapId = previousMapId;
                roomLoaded = true;
            }
            else if (!enterDummy &&
                     !(targetX == world.BossX && targetY == world.BossY) &&
                     world.questRoom.Map != 0 &&
                     targetX == world.questRoom.X &&
                     targetY == world.questRoom.Y)
            {
                roomLoaded = DungeonLoader.LoadSpecialRoom(
                    services.Pvf!,
                    character.dungeon.activeDungeonId,
                    world.questRoom.Map,
                    out TutorialDungeonDefinition quest);
                mapId = quest.MapId;
                monsters = quest.Monsters;
            }
            else if (!enterDummy &&
                     !(targetX == world.BossX && targetY == world.BossY) &&
                     world.HellActive &&
                     targetX == character.dungeon.specialEntry.SealX &&
                     targetY == character.dungeon.specialEntry.SealY)
            {
                roomLoaded = DungeonLoader.LoadSpecialRoom(
                    services.Pvf!,
                    character.dungeon.activeDungeonId,
                    character.dungeon.specialEntry.SealMap,
                    out TutorialDungeonDefinition seal);
                mapId = seal.MapId;
                monsters = seal.Monsters;
            }
            else
            {
                roomLoaded = DungeonLoader.LoadDungeonRoomAt(
                    services.Pvf!,
                    character.dungeon.activeDungeonId,
                    targetX,
                    targetY,
                    world.BossX,
                    world.BossY,
                    entrance,
                    out mapId,
                    monsters,
                    enterDummy,
                    world.mazeScript);
            }

            if (roomLoaded)
            {
                uint roomKey = DungeonLoader.RoomKey(character.dungeon.activeDungeonId, targetX, targetY);
                bool alreadyAnnounced = !enterDummy && !reload && world.roomLiveUids.ContainsKey(roomKey);

                if (!character.selectedCharacterValid ||
                    character.dungeon.dungeonLoadingPending ||
                    roomKey == world.currentRoomKey)
                {
                    DnfLog.Warn(
                        "server",
                        $"Citris move-map ignored target={roomKey} current={world.currentRoomKey} pending={(character.dungeon.dungeonLoadingPending ? 1u : 0u)}");
                    return DispatchResult.Continue;
                }

                var room = new TutorialDungeonDefinition
                {
                    Valid = true,
                    DungeonId = character.dungeon.activeDungeonId,
                    MapId = mapId,
                    StartX = targetX,
                    StartY = targetY,
                    HellDifficulty = world.HellDifficulty,
                    Reload = visited && !alreadyAnnounced,
                };
                if (!alreadyAnnounced)
                    room.Monsters = monsters;

                DungeonWorldState? previousWorld = character.dungeon.partyRun is not null ? world.Clone() : null;
                if (visited && !alreadyAnnounced)
                    world.DiscardRoom(roomKey);
                world.reloadRooms.Remove(roomKey);

                if (enterDummy)
                {
                    var next = world.dummyRoute[world.dummyPosition++];
                    world.BossX = next.X;
                    world.BossY = next.Y;
                    uint nextRoom = DungeonLoader.RoomKey(character.dungeon.activeDungeonId, next.X, next.Y);
                    if (world.roomMaps.ContainsKey(nextRoom))
                        world.reloadRooms[nextRoom] = true;

                    DnfLog.Info(
                        "server",
                        $"Citris dummy route room={roomKey} nextBoss={world.BossX},{world.BossY} stage={world.dummyPosition}/{world.dummyRoute.Count}");
                }

                List<BoundObjectDrop> objectDrops = prepareObjectDrops(room, alreadyAnnounced, partyRunCount());
                if (!room.Valid)
                {
                    if (previousWorld is not null)
                        world.CopyFrom(previousWorld);
                    return DispatchResult.Disconnect;
                }

                if (character.dungeon.partyRun is null &&
                    !visited &&
                    !character.tutorialActive &&
                    character.dungeon.dungeonUsesFatigue)
                {
                    if (services.Characters.AddUsedFatigue(
                            character.selectedCharacter.CharacterId,
                            1,
                            out ushort roomUsed,
                            out ushort roomRemaining,
                            out ushort roomMaximum,
                            out ushort roomPrevUsed,
                            requireRemaining: false,
                            applyUnlimitedEvent: true))
                    {
                        character.selectedCharacter.UsedFatigue = roomUsed;
                        character.selectedCharacter.Fatigue = roomRemaining;
                        character.selectedCharacter.MaxFatigue = roomMaximum;
                        character.dungeon.pendingCreatureExperience = 1;
                        DnfLog.Info("server", $"Citris move-map fatigue charged old={roomPrevUsed} used={roomUsed} max={roomMaximum} remaining={roomRemaining}");
                        // id=41 角色日活动（原版 CCharacterDayEvent）：按原版 FatigueUp → _processCharacterDayEvent(prevFatigue, v) 触发判定。
                        if (roomUsed > roomPrevUsed)
                        {
                            services.NotifyCharacterDayFatigue(character.selectedCharacter, roomPrevUsed, roomUsed);
                            // s260：id=72 五罐朝贺 —— 活动生效期间按本次实际消耗疲劳差值累计，每满 X 点发五色袖珍罐各 N 个。
                            services.TickFivePotsFatigue(character.selectedCharacter.CharacterId, roomUsed - roomPrevUsed);
                        }
                    }
                    else
                    {
                        DnfLog.Warn("server", $"Citris move-map fatigue charge failed character={character.selectedCharacter.CharacterId}");
                        return DispatchResult.Disconnect;
                    }
                }

                world.currentRoomKey = roomKey;
                if (world.roomPlayStarted != 0)
                {
                    world.dungeonPlayMs += TickMs() - world.roomPlayStarted;
                    world.roomPlayStarted = 0;
                }

                bool sent;
                {
                    var announcedUids = new List<ushort>();
                    ushort firstActor = world.nextDungeonObjectId;
                    var notice = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = world.Altar is not null ? (ushort)225 : (ushort)ServerNotification.START_MAP,
                        Body = DungeonAndTowerPackets.BuildTutorialStartMap(
                            room,
                            world.RoomSeed(roomKey),
                            ref world.nextDungeonObjectId,
                            world.runtimeToTemplate,
                            announcedUids,
                            alreadyAnnounced,
                            world.runtimeToLevel,
                            world.bossChecks,
                            world.runtimeToKind,
                            objectDrops,
                            world.runtimeDropCounts,
                            world.conditionalMonsters,
                            0,
                            world.hellMonsters,
                            world.hellGroups,
                            world.dummyBosses),
                    };

                    if (!alreadyAnnounced)
                    {
                        world.roomLiveUids[roomKey] = announcedUids;
                        world.roomMaps[roomKey] = mapId;
                        for (int i = 0; i < room.Monsters.Count; i++)
                        {
                            ushort uid = (ushort)(firstActor + i);
                            world.monsterRoom[uid] = roomKey;
                            world.runtimeToCamp[uid] = room.Monsters[i].Camp;
                        }
                    }

                    if (character.dungeon.partyRun is not null)
                    {
                        sent = beginPartyRoom(
                            notice,
                            !visited && !character.tutorialActive && character.dungeon.dungeonUsesFatigue);
                    }
                    else
                    {
                        byte[] bytes = codec.EncodeServer(notice);
                        sent = TcpServer.SendAll(client, bytes);
                    }

                    if (!sent)
                    {
                        if (previousWorld is not null)
                            world.CopyFrom(previousWorld);
                        return DispatchResult.Disconnect;
                    }

                    DnfLog.Info(
                        "server",
                        $"Citris move-map command 48 -> room ({targetX},{targetY}) map={mapId} monsters={room.Monsters.Count} " +
                        $"revisit={(alreadyAnnounced ? 1u : 0u)} ok={(sent ? 1u : 0u)} body={BinaryHelpers.HexPrefix(notice.Body, 64)}");
                }

                character.dungeon.dungeonLoadingPending = sent;
            }
            else
            {
                errorCode = 19;
                DnfLog.Warn("server", $"Citris move-map command 48 no room at ({targetX},{targetY})");
            }

            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.MOVE_MAP,
                Body = [0, errorCode],
            };
            byte[] replyBytes = codec.EncodeServer(reply);
            bool replySent = TcpServer.SendAll(client, replyBytes);
            DnfLog.Info("server", $"Citris move-map command 48 reply error={errorCode} ok={(replySent ? 1u : 0u)}");
        }
        else
        {
            DnfLog.Warn("server", $"Citris move-map command 48 ignored len={frame.Body.Length} dungeon={character.dungeon.activeDungeonId}");
        }

        return DispatchResult.Continue;
    }

    internal List<BoundObjectDrop> prepareObjectDrops(TutorialDungeonDefinition room, bool revisit, byte members)
    {
        var drops = new List<BoundObjectDrop>();
        DungeonWorldState world = character.dungeon.World();

        if (character.dungeon.towerFloor != 0)
        {
            room.Valid = room.Valid && DungeonAndTowerPackets.CanBuildDungeonRoom(room, world.nextDungeonObjectId);
            return drops;
        }

        if (revisit || !room.Valid)
            return drops;

        room.BasisLevel = character.dungeon.activeBasisLevel;
        room.HellEnabled = world.HellActive;
        room.HellDifficulty = world.HellDifficulty;

        if (services.Pvf is null || !DungeonLoader.AppendBossHuntMonsters(services.Pvf, room, world.bossHunt))
        {
            room.Valid = false;
            DnfLog.Err("server", $"Citris boss hunt room rejected dungeon={room.DungeonId} map={room.MapId}");
            return drops;
        }

        if (!DungeonLoader.ExpandMapMonsterCounts(room.Monsters, members))
        {
            room.Valid = false;
            DnfLog.Err("server", $"Citris monster count expansion rejected dungeon={room.DungeonId} map={room.MapId} members={members}");
            return drops;
        }

        if (!DungeonLoader.ApplyDungeonChampions(services.Pvf, room, character.dungeon.dungeonDifficulty, services.MonsterListIndex))
            DnfLog.Warn("server", $"Citris champion configuration rejected dungeon={room.DungeonId} map={room.MapId}");

        // s306 兜底：地图脚本里直接声明 [champion]/[super champion] 的悬空模板 ID（monster.lst 里没有，如 grim_low 的 61403/56403）
        // 同样会让客户端加载房间时闪退，统一降级为普通怪。
        foreach (DungeonMonsterDefinition m in room.Monsters)
        {
            if (m.Kind is 1 or 2 && !services.MonsterListIndex.ContainsKey(m.TemplateId))
            {
                DnfLog.Warn("server", $"Citris champion template missing in monster.lst, downgraded dungeon={room.DungeonId} map={room.MapId} template={m.TemplateId} kind={m.Kind}");
                m.Kind = 0;
            }
        }

        if (!character.tutorialActive && !AppendEventMonsters(services, world, room))
        {
            room.Valid = false;
            return drops;
        }

        var buildingMonsters = new List<BuildingMonster>();
        var hellChoices = new List<BuildingHellChoice>();
        if (!services.GenerateBuildingDrops(
                room.MapId,
                room.DungeonId,
                character.dungeon.activeBasisLevel,
                character.dungeon.dungeonDifficulty,
                drops,
                buildingMonsters,
                hellChoices))
        {
            DnfLog.Err("server", $"Citris object drop configuration rejected map={room.MapId} dungeon={room.DungeonId}");
            drops.Clear();
            room.Valid = false;
            return drops;
        }

        foreach (BuildingMonster source in buildingMonsters)
        {
            if (room.Monsters.Count == byte.MaxValue || !services.MonsterListIndex.ContainsKey(source.TemplateId))
            {
                DnfLog.Err("server", $"Citris conditional monster rejected map={room.MapId} template={source.TemplateId}");
                continue;
            }

            var monster = new DungeonMonsterDefinition
            {
                TemplateId = source.TemplateId,
                Level = source.Level,
                RelativeLevel = false,
                LevelParameter = source.Level,
                SpecialObjectIndex = source.ObjectIndex,
            };
            room.Monsters.Add(monster);
            DnfLog.Info("server", $"Citris conditional monster map={room.MapId} object={source.ObjectIndex} template={source.TemplateId} level={source.Level}");
        }

        if (world.HellActive && room.MapId == character.dungeon.specialEntry.SealMap)
        {
            if (!HellPartyRoomBuilder.PrepareHellRoom(
                    services.Pvf,
                    room,
                    hellChoices,
                    ref world.HellDifficulty,
                    character.dungeon.dungeonMode == 1))
            {
                room.Valid = false;
                DnfLog.Err("server", $"Citris hell room preparation failed dungeon={room.DungeonId} map={room.MapId}");
                return [];
            }
        }

        if (character.dungeon.siegeFight is not null)
        {
            foreach (DungeonMonsterDefinition monster in room.Monsters)
                monster.Level = character.dungeon.activeBasisLevel;
        }

        const int capacity = byte.MaxValue;
        if (drops.Count > capacity)
        {
            DnfLog.Err("server", $"Citris object drop packet capacity exceeded map={room.MapId} count={drops.Count} capacity={capacity}");
            drops.RemoveRange(capacity, drops.Count - capacity);
        }

        if (!DungeonAndTowerPackets.CanBuildDungeonRoom(room, world.nextDungeonObjectId, drops.Count))
        {
            room.Valid = false;
            return [];
        }

        uint key = DungeonLoader.RoomKey(room.DungeonId, room.StartX, room.StartY);
        for (int i = 0; i < drops.Count; i++)
        {
            BoundObjectDrop drop = drops[i];
            drop.Uid = allocateGroundUid();
            if (drop.Uid == 0)
            {
                drops.RemoveRange(i, drops.Count - i);
                break;
            }

            if (drop.Item.ItemId == 1199 && drop.Item.AddInfo <= 1)
            {
                uint fallbackLevel = character.dungeon.activeBasisLevel != 0
                    ? character.dungeon.activeBasisLevel
                    : (room.BasisLevel != 0
                        ? room.BasisLevel
                        : Math.Max(1u, (uint)character.selectedCharacter.Level));
                drop.Item.AddInfo = services.DropRules.RollGoldBundleAmount(fallbackLevel);
            }

            if (drop.Item.ItemId == 1199)
                drop.Item.ItemId = 0; // s308：金币袋对客户端按普通金币下发（物品房掉落：显示 NNNG、拾取直接加金币）

            if (drop.Item.ItemId == 0 || drop.Item.ItemId == 1199)
            {
                world.groundGold[drop.Uid] = new DungeonWorldState.GroundGold
                {
                    Amount = drop.Item.AddInfo,
                    Room = key,
                };
            }
            else
            {
                var item = new DungeonWorldState.GroundItem
                {
                    Room = key,
                    Item = new CharacterItem
                    {
                        ItemKey = drop.Item.ItemId,
                        ItemCount = drop.Item.AddInfo,
                        QualitySeed = drop.Item.QualitySeed,
                        Durability = drop.Item.Durability,
                        EnhanceType = drop.Item.Upgrade,
                        EnhanceValue = drop.Item.UpgradeValue,
                        Sealed = drop.Item.Sealed,
                    },
                };
                world.groundItems[drop.Uid] = item;
            }

            DnfLog.Info(
                "server",
                $"Citris object-drop map={room.MapId} binding={drop.Binding} uid={drop.Uid} item={drop.Item.ItemId} " +
                $"addInfo={drop.Item.AddInfo} source={drop.Item.Source}");
        }

        return drops;
    }
}
