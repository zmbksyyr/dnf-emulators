namespace Citris60.Server;

/// <summary>
/// 死亡之塔/迷妄之塔专属临时道具清理、关卡状态推进（DEATHTOWER_STAGE_COMMAND）与楼层推进处理器
/// （对应 C++ handlers/tower.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool clearTowerItems(bool notify)
    {
        if (!character.selectedCharacterValid || character.characterLease is null)
            return true;
        if (!character.characterLease.IsActive ||
            character.characterLease.CharacterId != character.selectedCharacter.CharacterId)
        {
            return false;
        }

        var removed = new List<CharacterItem>();
        if (!services.Characters.RemoveTowerItems(character.selectedCharacter.CharacterId, removed))
            return false;
        if (removed.Count == 0)
            return true;

        DnfLog.Info(
            "server",
            $"Citris tower item cleanup character={character.selectedCharacter.CharacterId} slots={removed.Count} notify={(notify ? 1u : 0u)}");

        if (!notify)
            return true;

        var codec = new WireCodec(services.Config.Mode);
        ReadOnlySpan<byte> spaces = [0, 3];
        foreach (byte space in spaces)
        {
            var rows = new List<CharacterItem>();
            foreach (CharacterItem rawItem in removed)
            {
                if (rawItem.Space != space)
                    continue;
                CharacterItem item = rawItem.Clone();
                item.ItemKey = uint.MaxValue;
                item.ItemCount = 0;
                rows.Add(item);
            }

            if (rows.Count == 0)
                continue;

            var frame = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(space, rows),
            };
            byte[] bytes = codec.EncodeServer(frame);
            if (!TcpServer.SendAll(client, bytes))
                return false;
        }

        return true;
    }

    internal DispatchResult Handle_DEATHTOWER_STAGE_COMMAND(WireFrame frame)
    {
        DungeonSessionState dungeon = character.dungeon;
        DungeonWorldState world = dungeon.World();
        byte error = 19;

        bool actorOrPartyAlive = dungeon.partyRun is not null
            ? dungeon.partyRun.Members.Any(static m => m.Active && m.Character != 0 && m.Alive)
            : !dungeon.characterDead;

        if (character.selectedCharacterValid &&
            dungeon.activeDungeonId != 0 &&
            dungeon.towerFloor != 0 &&
            actorOrPartyAlive &&
            !dungeon.dungeonLoadingPending &&
            frame.Body.Length > 0)
        {
            byte state = frame.Body[0];
            bool cleared = world.roomLiveUids.TryGetValue(world.currentRoomKey, out List<ushort>? roomLive) &&
                           roomLive.Count == 0;
            byte previous = world.towerStageState;

            if (DungeonEntryRules.AdvanceTowerStage(ref world.towerStageState, state, cleared))
            {
                if (state == 2 && previous != 2 && world.roomPlayStarted != 0)
                {
                    world.dungeonPlayMs += TickMs() - world.roomPlayStarted;
                    world.roomPlayStarted = 0;
                }
                error = 0;
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = error != 0 ? [0, error] : WorldAndPvpPackets.BuildCommandOk(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        DnfLog.Info("server", $"Citris tower stage floor={dungeon.towerFloor} state={world.towerStageState} error={error}");
        return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult moveTowerFloor()
    {
        DungeonSessionState dungeon = character.dungeon;
        DungeonWorldState world = dungeon.World();

        if (dungeon.partyRun is not null && (dungeon.partyRun.Loading || dungeon.partyRun.Returning))
            return DispatchResult.Continue;

        DungeonWorldState? previousWorld = dungeon.partyRun is not null ? world.Clone() : null;
        ushort previousFloor = dungeon.towerFloor;

        var next = new TutorialDungeonDefinition();
        bool cleared = world.roomLiveUids.TryGetValue(world.currentRoomKey, out List<ushort>? roomLive) &&
                       roomLive.Count == 0;

        bool partyOrSoloAlive = dungeon.partyRun is not null
            ? dungeon.partyRun.Members.Any(static m => m.Active && m.Character != 0 && m.Alive)
            : !dungeon.characterDead;

        bool valid = character.selectedCharacterValid &&
                     partyOrSoloAlive &&
                     !dungeon.dungeonLoadingPending &&
                     world.towerStageState == 2 &&
                     cleared &&
                     dungeon.towerFloor < dungeon.specialEntry.TowerMaps.Count &&
                     services.Pvf is not null &&
                     DungeonLoader.LoadSpecialRoom(
                         services.Pvf,
                         dungeon.activeDungeonId,
                         dungeon.specialEntry.TowerMaps[dungeon.towerFloor],
                         out next) &&
                     DungeonAndTowerPackets.CanBuildDungeonRoom(next, world.nextDungeonObjectId);

        var codec = new WireCodec(services.Config.Mode);
        var packet = new WireFrame();

        if (!valid)
        {
            packet.Type = 1;
            packet.ProtocolId = (ushort)ClientCommand.MOVE_MAP;
            packet.Body = [0, (byte)(!partyOrSoloAlive ? 22 : 19)];
        }
        else
        {
            if (world.roomPlayStarted != 0)
                world.dungeonPlayMs += TickMs() - world.roomPlayStarted;
            world.roomPlayStarted = 0;
            world.towerFloorStartMs = world.dungeonPlayMs;
            dungeon.towerFloor++;
            world.towerStageState = 0;

            world.runtimeToTemplate.Clear();
            world.runtimeToLevel.Clear();
            world.runtimeToKind.Clear();
            world.runtimeToCamp.Clear();
            world.runtimeDropCounts.Clear();
            world.conditionalMonsters.Clear();
            world.hellMonsters.Clear();
            world.hellGroups.Clear();
            world.bossHunt.Clear();
            world.questRoom = default;
            world.dummyRoute.Clear();
            world.dummyPosition = 0;
            world.reloadRooms.Clear();
            world.dummyBosses.Clear();
            world.bossChecks.Clear();
            world.monsterRoom.Clear();
            world.roomLiveUids.Clear();
            world.groundItems.Clear();
            world.groundGold.Clear();

            world.currentRoomKey = dungeon.towerFloor;
            var ids = new List<ushort>();
            world.roomLiveUids[world.currentRoomKey] = ids;

            packet.Type = 0;
            packet.ProtocolId = 155;
            ushort firstActor = world.nextDungeonObjectId;
            packet.Body = DungeonAndTowerPackets.BuildTutorialStartMap(
                next,
                world.RoomSeed(dungeon.towerFloor),
                ref world.nextDungeonObjectId,
                world.runtimeToTemplate,
                ids,
                false,
                world.runtimeToLevel,
                world.bossChecks,
                world.runtimeToKind,
                [],
                world.runtimeDropCounts,
                world.conditionalMonsters,
                dungeon.towerFloor);

            for (int i = 0; i < next.Monsters.Count; i++)
            {
                ushort uid = (ushort)(firstActor + i);
                world.monsterRoom[uid] = world.currentRoomKey;
                world.runtimeToCamp[uid] = next.Monsters[i].Camp;
            }

            dungeon.dungeonLoadingPending = true;
        }

        if (valid && dungeon.partyRun is not null)
        {
            if (beginPartyRoom(packet, false))
                return DispatchResult.Continue;

            if (previousWorld is not null)
                world.CopyFrom(previousWorld);
            dungeon.towerFloor = previousFloor;
            dungeon.dungeonLoadingPending = false;
            return DispatchResult.Disconnect;
        }

        byte[] bytes = codec.EncodeServer(packet);
        DnfLog.Info("server", $"Citris tower move floor={dungeon.towerFloor} map={next.MapId} valid={(valid ? 1u : 0u)}");
        return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }
}
