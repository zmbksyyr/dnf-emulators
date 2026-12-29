namespace Citris60.Server;

/// <summary>
/// 地下城房间运行时状态管理、非阻挡 APC 判定、护送/清图任务检查与房间随机种子/清理逻辑
/// （对应 C++ session/dungeon_world.cpp）。
/// </summary>
public sealed partial class DungeonWorldState
{
    [ThreadStatic]
    private static Random? t_random;

    private static Random ThreadRandom => t_random ??= new Random();

    public bool IsNonBlockingApc(ushort uid)
    {
        if (!runtimeToTemplate.ContainsKey(uid) ||
            !runtimeToKind.TryGetValue(uid, out byte kind) ||
            kind < 5 || kind > 8 ||
            !monsterRoom.TryGetValue(uid, out uint room))
        {
            return false;
        }

        return roomLiveUids.TryGetValue(room, out List<ushort>? live) && !live.Contains(uid);
    }

    public bool CanReportActorDeath(ushort uid)
    {
        return runtimeToTemplate.ContainsKey(uid) &&
               monsterRoom.TryGetValue(uid, out uint room) &&
               roomLiveUids.ContainsKey(room) &&
               (room == currentRoomKey || IsNonBlockingApc(uid));
    }

    public bool RemoveNonBlockingActor(ushort uid)
    {
        if (!CanReportActorDeath(uid))
            return false;

        if (!monsterRoom.TryGetValue(uid, out uint room) ||
            !roomLiveUids.TryGetValue(room, out List<ushort>? live) ||
            live.Contains(uid))
        {
            return false;
        }

        runtimeToTemplate.Remove(uid);
        runtimeToLevel.Remove(uid);
        runtimeToKind.Remove(uid);
        runtimeToCamp.Remove(uid);
        runtimeDropCounts.Remove(uid);
        conditionalMonsters.Remove(uid);
        monsterRoom.Remove(uid);
        return true;
    }

    public bool CanCompleteMapQuest(IReadOnlyList<int> targets, bool requireApcs)
    {
        if (targets is null || targets.Count == 0 || (requireApcs && targets.Count < 2))
            return false;

        if (!roomMaps.TryGetValue(currentRoomKey, out ushort map) ||
            map != targets[0] ||
            !roomLiveUids.TryGetValue(currentRoomKey, out List<ushort>? live))
        {
            return false;
        }

        foreach (ushort uid in live)
        {
            if (!conditionalMonsters.TryGetValue(uid, out bool dormant) || !dormant)
                return false;
        }

        if (!requireApcs)
            return true;

        int matches = 0;
        for (int i = 1; i < targets.Count; i++)
        {
            foreach (var actor in runtimeToTemplate)
            {
                if (actor.Value == targets[i] &&
                    monsterRoom.ContainsKey(actor.Key) &&
                    runtimeToKind.TryGetValue(actor.Key, out byte kind) &&
                    kind >= 5 && kind <= 8)
                {
                    matches++;
                }
            }
        }

        return matches == targets.Count - 1;
    }

    public uint RoomSeed(uint room)
    {
        if (roomSeeds.TryGetValue(room, out uint existing))
            return existing;

        uint seed = DungeonRandom.NextUInt32Inclusive(ThreadRandom, 0u, 0x7FFFFFFFu) & ~0x40000u;
        roomSeeds[room] = seed;
        DnfLog.Info("server", $"Citris room random seed room={room} seed={seed}");
        return seed;
    }

    public void DiscardRoom(uint room)
    {
        List<ushort>? monstersToRemove = null;
        foreach (var kv in monsterRoom)
        {
            if (kv.Value == room)
            {
                monstersToRemove ??= [];
                monstersToRemove.Add(kv.Key);
            }
        }

        if (monstersToRemove is not null)
        {
            foreach (ushort uid in monstersToRemove)
            {
                runtimeToTemplate.Remove(uid);
                runtimeToLevel.Remove(uid);
                runtimeToKind.Remove(uid);
                runtimeToCamp.Remove(uid);
                runtimeDropCounts.Remove(uid);
                conditionalMonsters.Remove(uid);
                bossChecks.Remove(uid);
                dummyBosses.Remove(uid);

                if (hellMonsters.TryGetValue(uid, out HellMonsterReward hell))
                {
                    if (hellGroups.TryGetValue(hell.GroupKey, out ushort groupCount))
                    {
                        if (groupCount <= 1)
                            hellGroups.Remove(hell.GroupKey);
                        else
                            hellGroups[hell.GroupKey] = (ushort)(groupCount - 1);
                    }
                    hellMonsters.Remove(uid);
                }

                monsterRoom.Remove(uid);
            }
        }

        List<ushort>? itemsToRemove = null;
        foreach (var kv in groundItems)
        {
            if (kv.Value.Room == room)
            {
                itemsToRemove ??= [];
                itemsToRemove.Add(kv.Key);
            }
        }
        if (itemsToRemove is not null)
        {
            foreach (ushort uid in itemsToRemove)
                groundItems.Remove(uid);
        }

        List<ushort>? goldToRemove = null;
        foreach (var kv in groundGold)
        {
            if (kv.Value.Room == room)
            {
                goldToRemove ??= [];
                goldToRemove.Add(kv.Key);
            }
        }
        if (goldToRemove is not null)
        {
            foreach (ushort uid in goldToRemove)
                groundGold.Remove(uid);
        }

        roomLiveUids.Remove(room);
        roomMaps.Remove(room);
        roomSeeds.Remove(room);
    }

    /// <summary>
    /// 深拷贝当前地下城世界状态快照（对齐 C++ 值拷贝语义，保留 Altar / HellProgress 共享实例引用）。
    /// </summary>
    public DungeonWorldState Clone()
    {
        var copy = new DungeonWorldState();
        copy.CopyFrom(this);
        return copy;
    }

    /// <summary>
    /// 原地还原地下城世界状态快照（用于组队过图或高塔上楼失败时的无损回滚，不改变共享实例引用）。
    /// </summary>
    public void CopyFrom(DungeonWorldState other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (ReferenceEquals(this, other))
            return;

        var clonedShop = new SecretShopPlan
        {
            Npc = other.SecretShop.Npc,
            Sales = [.. other.SecretShop.Sales],
        };
        foreach (var kv in other.SecretShop.Purchased)
            clonedShop.Purchased[kv.Key] = new Dictionary<uint, uint>(kv.Value);
        SecretShop = clonedShop;

        Altar = other.Altar;

        roomSeeds.Clear();
        foreach (var kv in other.roomSeeds)
            roomSeeds[kv.Key] = kv.Value;

        questRoom = other.questRoom;
        mazeScript = other.mazeScript;
        EventMonsterPlanKnown = other.EventMonsterPlanKnown;
        EventMonsterPlan = new SortedDictionary<ushort, EventMonsterRow>(other.EventMonsterPlan);

        clearConditionProgress.Clear();
        clearConditionProgress.AddRange(other.clearConditionProgress);

        clearConditionRooms.Clear();
        foreach (uint room in other.clearConditionRooms)
            clearConditionRooms.Add(room);

        BossX = other.BossX;
        BossY = other.BossY;

        dummyRoute.Clear();
        dummyRoute.AddRange(other.dummyRoute);
        dummyPosition = other.dummyPosition;

        reloadRooms.Clear();
        foreach (var kv in other.reloadRooms)
            reloadRooms[kv.Key] = kv.Value;

        dummyBosses.Clear();
        foreach (var kv in other.dummyBosses)
            dummyBosses[kv.Key] = kv.Value;

        towerStageState = other.towerStageState;
        towerFloorStartMs = other.towerFloorStartMs;
        towerSettlementDeadline = other.towerSettlementDeadline;
        towerSettlementFailed = other.towerSettlementFailed;

        RevivalLimit = other.RevivalLimit;
        HellRevivalLimit = other.HellRevivalLimit;
        HellCleared = other.HellCleared;
        HellActive = other.HellActive;
        HellAncient = other.HellAncient;
        HellProgress = other.HellProgress;

        bossHunt.Clear();
        foreach (BossHuntCondition cond in other.bossHunt)
        {
            bossHunt.Add(new BossHuntCondition
            {
                Monster = cond.Monster,
                Required = cond.Required,
                Killed = cond.Killed,
                Rooms = [.. cond.Rooms],
            });
        }

        HellDifficulty = other.HellDifficulty;

        hellMonsters.Clear();
        foreach (var kv in other.hellMonsters)
            hellMonsters[kv.Key] = kv.Value;

        hellGroups.Clear();
        foreach (var kv in other.hellGroups)
            hellGroups[kv.Key] = kv.Value;

        RevivalsUsed = other.RevivalsUsed;
        nextDungeonObjectId = other.nextDungeonObjectId;

        runtimeToTemplate.Clear();
        foreach (var kv in other.runtimeToTemplate)
            runtimeToTemplate[kv.Key] = kv.Value;

        runtimeToLevel.Clear();
        foreach (var kv in other.runtimeToLevel)
            runtimeToLevel[kv.Key] = kv.Value;

        runtimeToKind.Clear();
        foreach (var kv in other.runtimeToKind)
            runtimeToKind[kv.Key] = kv.Value;

        runtimeToCamp.Clear();
        foreach (var kv in other.runtimeToCamp)
            runtimeToCamp[kv.Key] = kv.Value;

        runtimeDropCounts.Clear();
        foreach (var kv in other.runtimeDropCounts)
            runtimeDropCounts[kv.Key] = kv.Value;

        conditionalMonsters.Clear();
        foreach (var kv in other.conditionalMonsters)
            conditionalMonsters[kv.Key] = kv.Value;

        dungeonKillCount = other.dungeonKillCount;
        championMarks = other.championMarks;
        Array.Copy(other.dungeonKillsByKind, dungeonKillsByKind, Math.Min(other.dungeonKillsByKind.Length, dungeonKillsByKind.Length));

        bossChecks.Clear();
        foreach (var kv in other.bossChecks)
            bossChecks[kv.Key] = kv.Value;

        dungeonClearSent = other.dungeonClearSent;
        bossClearDeadline = other.bossClearDeadline;
        bossClearRoom = other.bossClearRoom;
        roomPlayStarted = other.roomPlayStarted;
        dungeonPlayMs = other.dungeonPlayMs;

        groundItems.Clear();
        foreach (var kv in other.groundItems)
        {
            groundItems[kv.Key] = new GroundItem
            {
                Item = kv.Value.Item.Clone(),
                Room = kv.Value.Room,
            };
        }

        groundGold.Clear();
        foreach (var kv in other.groundGold)
            groundGold[kv.Key] = kv.Value;

        nextGroundItemId = other.nextGroundItemId;

        roomLiveUids.Clear();
        foreach (var kv in other.roomLiveUids)
            roomLiveUids[kv.Key] = [.. kv.Value];

        roomMaps.Clear();
        foreach (var kv in other.roomMaps)
            roomMaps[kv.Key] = kv.Value;

        monsterRoom.Clear();
        foreach (var kv in other.monsterRoom)
            monsterRoom[kv.Key] = kv.Value;

        currentRoomKey = other.currentRoomKey;

        cofRooms.Clear();
        foreach (uint room in other.cofRooms)
            cofRooms.Add(room);
    }
}
