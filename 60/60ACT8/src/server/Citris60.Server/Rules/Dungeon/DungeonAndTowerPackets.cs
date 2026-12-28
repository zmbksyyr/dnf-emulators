using System.Globalization;

namespace Citris60.Server;

/// <summary>
/// 地下城进入、房间刷怪、通关评级得分、翻牌结算与死亡之塔排行/奖励协议数据包构建器
/// （对应 proto/play_result.h、proto/dungeon_packets.cpp、proto/tower_packets.cpp）。
/// </summary>
public static class DungeonAndTowerPackets
{
    public static uint RoomKey(ushort dungeonId, byte x, byte y) =>
        ((uint)dungeonId << 16) | ((uint)x << 8) | y;

    /// <summary>
    /// 构建通关评级得分通知包（Notification 34，对应 proto/play_result.h: BuildPlayResult）。
    /// 不提取 rankBonusIndex 的重载仅要求 [rank grade] 非空。
    /// </summary>
    public static bool BuildPlayResult(
        string script,
        ushort dungeon,
        byte difficulty,
        byte score,
        uint elapsed,
        out byte[] body) =>
        BuildPlayResultCore(script, dungeon, difficulty, score, elapsed, requireRankBonusIndex: false, out body, out _);

    /// <summary>
    /// 构建通关评级得分通知包并计算经验/难度解锁评级档位索引（Notification 34，对应 proto/play_result.h: BuildPlayResult）。
    /// </summary>
    public static bool BuildPlayResult(
        string script,
        ushort dungeon,
        byte difficulty,
        byte score,
        uint elapsed,
        out byte[] body,
        out int rankBonusIndex) =>
        BuildPlayResultCore(script, dungeon, difficulty, score, elapsed, requireRankBonusIndex: true, out body, out rankBonusIndex);

    private static bool BuildPlayResultCore(
        string script,
        ushort dungeon,
        byte difficulty,
        byte score,
        uint elapsed,
        bool requireRankBonusIndex,
        out byte[] body,
        out int rankBonusIndex)
    {
        body = [];
        rankBonusIndex = -1;
        if (score > 100 || difficulty > 4 || string.IsNullOrEmpty(script))
            return false;

        string section = string.Empty;
        long average = 0;
        var grades = new List<int>();
        var bonuses = new List<(long Threshold, int Bonus)>();

        using var reader = new StringReader(script);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine;
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0)
                line = line[..comment];

            line = line.Trim(' ', '\t', '\r');
            if (line.Length == 0)
                continue;

            if (line[0] == '[')
            {
                section = line;
                continue;
            }

            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (section == "[rank grade]")
            {
                foreach (string part in parts)
                {
                    if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int grade) ||
                        grade < 0 || grade > 255 ||
                        (grades.Count > 0 && grade >= grades[^1]))
                    {
                        return false;
                    }
                    grades.Add(grade);
                }
            }
            else if (section == "[dungeon clear time average]")
            {
                if (parts.Length < 7 ||
                    !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ||
                    !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int party) ||
                    !long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long v0) ||
                    !long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out long v1) ||
                    !long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out long v2) ||
                    !long.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out long v3) ||
                    !long.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out long v4))
                {
                    return false;
                }
                if (id == dungeon && party == 1)
                {
                    ReadOnlySpan<long> values = [v0, v1, v2, v3, v4];
                    average = values[difficulty];
                }
            }
            else if (section == "[dungeon clear time reduction bonus]")
            {
                if (parts.Length < 2 ||
                    !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long threshold) ||
                    !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int bonusVal) ||
                    bonusVal < 0 || bonusVal > 255 ||
                    (bonuses.Count > 0 && threshold <= bonuses[^1].Threshold))
                {
                    return false;
                }
                bonuses.Add((threshold, bonusVal));
            }
        }

        if (grades.Count == 0 || bonuses.Count == 0)
            return false;

        int bonus = 0;
        if (average > 0 && elapsed > 0)
        {
            long reduction = average - elapsed;
            foreach (var entry in bonuses)
            {
                if (entry.Threshold <= reduction)
                    bonus = entry.Bonus;
            }
        }

        if (requireRankBonusIndex)
        {
            if (grades.Count < 5)
                return false;
            for (int i = 0; i < 5; i++)
            {
                if (grades[i] <= score + bonus)
                {
                    rankBonusIndex = 4 - i;
                    break;
                }
            }
        }

        int rank = 0;
        foreach (int grade in grades)
        {
            if (grade <= score + bonus)
            {
                rank = grade;
                break;
            }
        }

        var output = new ByteBuffer(7);
        output.U8((byte)rank);
        output.U32(elapsed);
        output.U8((byte)bonus);
        output.U8(score);
        body = output.Raw();
        return true;
    }

    /// <summary>
    /// 构建新手引导固定选图通知包（Notification 27，对应 proto/dungeon_packets.cpp: BuildTutorialSelection）。
    /// </summary>
    public static byte[] BuildTutorialSelection(int hellEnabled = 0, uint hellPercent = 0)
    {
        var output = new ByteBuffer(12);
        output.U32(hellPercent);
        output.U8(hellEnabled != 0 ? (byte)1 : (byte)0);
        output.U8(0);
        output.U8(0);
        output.U32(0);
        output.U8(0);
        return output.Raw();
    }

    /// <summary>
    /// 构建地下城进入信息通知包（Notification 28，8 字节主体 + 4 字节兼容余量 = 12 字节，对应 proto/dungeon_packets.cpp: BuildTutorialDungeonInfo）。
    /// </summary>
    public static byte[] BuildTutorialDungeonInfo(
        TutorialDungeonDefinition dungeon,
        byte difficulty,
        byte sealX = 0,
        byte sealY = 0)
    {
        var output = new ByteBuffer(12);
        output.U16(dungeon.DungeonId);
        output.U8(difficulty);
        output.U8(dungeon.MazeIndex);
        output.U8(dungeon.BossX);
        output.U8(dungeon.BossY);
        output.U8(sealX);
        output.U8(sealY);
        output.U32(0);
        return output.Raw();
    }

    /// <summary>
    /// 校验房间怪物数量、掉落数量与运行时 UID 容量上限（对应 proto/dungeon_packets.cpp: CanBuildDungeonRoom）。
    /// </summary>
    public static bool CanBuildDungeonRoom(
        TutorialDungeonDefinition dungeon,
        ushort nextObjectId,
        int dropCount = 0)
    {
        int count = dungeon.Monsters.Count;
        uint available = nextObjectId != 0 ? (uint)ushort.MaxValue - nextObjectId + 1u : 0u;
        if (count <= byte.MaxValue && dropCount >= 0 && dropCount <= byte.MaxValue && (uint)count <= available)
            return true;

        DnfLog.Err("server", $"Citris room capacity rejected dungeon={dungeon.DungeonId} map={dungeon.MapId} monsters={count} drops={dropCount} nextUid={nextObjectId} available={available}");
        return false;
    }

    /// <summary>
    /// 构建进入房间/高塔楼层刷怪与建筑掉落通知包（Notification 29，对应 proto/dungeon_packets.cpp: BuildTutorialStartMap）。
    /// </summary>
    public static byte[] BuildTutorialStartMap(
        TutorialDungeonDefinition dungeon,
        uint roomSeed,
        ref ushort nextObjectId,
        Dictionary<ushort, ushort>? uidToTemplate = null,
        List<ushort>? outUids = null,
        bool revisit = false,
        Dictionary<ushort, byte>? uidToLevel = null,
        Dictionary<ushort, bool>? bossChecks = null,
        Dictionary<ushort, byte>? uidToKind = null,
        IReadOnlyList<BoundObjectDrop>? objectDrops = null,
        Dictionary<ushort, (byte RandomDropCount, byte SpecificDropCount)>? dropCounts = null,
        Dictionary<ushort, bool>? conditional = null,
        ushort towerFloor = 0,
        Dictionary<ushort, HellMonsterReward>? hellMonsters = null,
        Dictionary<ulong, ushort>? hellGroups = null,
        Dictionary<ushort, bool>? dummyBosses = null)
    {
        var drops = objectDrops ?? [];
        if ((!revisit || towerFloor != 0) && !CanBuildDungeonRoom(dungeon, nextObjectId, drops.Count))
            throw new InvalidOperationException("Citris room exceeds packet or runtime object capacity");

        var output = new ByteBuffer(64 + dungeon.Monsters.Count * 16 + drops.Count * 16);
        if (towerFloor != 0)
        {
            output.U16(towerFloor);
            output.U32(roomSeed);
        }
        else
        {
            output.U8(dungeon.StartX);
            output.U8(dungeon.StartY);
            output.U32(roomSeed);
            output.U8(dungeon.HellDifficulty);
            output.U8(revisit ? (byte)0 : dungeon.Reload ? (byte)2 : (byte)1);
            if (revisit)
                return output.Raw();
        }

        output.U16(dungeon.MapId);
        output.U8((byte)dungeon.Monsters.Count);

        for (int i = 0; i < dungeon.Monsters.Count; i++)
        {
            var monster = dungeon.Monsters[i];
            if (towerFloor == 0)
                output.U16(monster.HellWave);

            uint placement = monster.PlacementIndex == uint.MaxValue ? (uint)i : monster.PlacementIndex;
            output.U32(placement);

            ushort monsterUid = nextObjectId++;
            output.U16(monsterUid);

            if (monster.HellWave != 0 && hellMonsters is not null && hellGroups is not null)
            {
                ulong key = ((ulong)RoomKey(dungeon.DungeonId, dungeon.StartX, dungeon.StartY) << 16) | monster.HellWave;
                hellMonsters[monsterUid] = new HellMonsterReward
                {
                    GroupKey = key,
                    Experience = monster.HellExperience,
                    Difficulty = dungeon.HellDifficulty,
                    LastInGroup = false,
                };
                hellGroups[key] = (ushort)(hellGroups.GetValueOrDefault(key) + 1);
            }

            if (uidToTemplate is not null)
                uidToTemplate[monsterUid] = monster.TemplateId;
            if (dummyBosses is not null && monster.DummyBoss)
                dummyBosses[monsterUid] = false;
            if (bossChecks is not null && monster.IsBoss && monster.Camp == 100)
                bossChecks[monsterUid] = false;
            if (uidToLevel is not null)
                uidToLevel[monsterUid] = (byte)monster.Level;
            if (uidToKind is not null)
                uidToKind[monsterUid] = monster.Kind;
            if (dropCounts is not null)
                dropCounts[monsterUid] = (monster.RandomDropCount, monster.SpecificDropCount);
            if (conditional is not null)
                conditional[monsterUid] = monster.SpecialObjectIndex >= 0;

            DnfLog.Info("server", $"Citris monster-spawn dungeon={dungeon.DungeonId} map={dungeon.MapId} uid={monsterUid} template={monster.TemplateId} level={monster.Level} relative={(monster.RelativeLevel ? 1 : 0)} parameter={monster.LevelParameter} boss={(monster.IsBoss ? 1 : 0)} kind={monster.Kind} camp={monster.Camp} placement={placement}");

            if (outUids is not null && monster.Camp == 100)
                outUids.Add(monsterUid);

            output.U16(monster.TemplateId);
            output.U8((byte)monster.Level);
            output.U8(monster.DummyBoss ? (byte)3 : monster.Kind);
            output.U8(monster.SpecialObjectIndex >= 0 ? (byte)1 : (byte)0);
            output.U8(monster.SpecialObjectIndex >= 0 ? (byte)monster.SpecialObjectIndex : (byte)0);
        }

        // 两个强制尾字段：建筑掉落计数及列表 + 非高塔模式下的深渊激活标志位
        output.U8((byte)drops.Count);
        foreach (var drop in drops)
        {
            output.U8(drop.Binding);
            output.U16(drop.Uid);
            output.U32(drop.Item.ItemId);
            output.U32(drop.Item.AdditionalInfo());
            output.U16(drop.Item.Durability);
            output.U8(drop.Item.Upgrade);
            output.U16(drop.Item.UpgradeValue);
        }

        if (towerFloor == 0)
            output.U8(dungeon.HellEnabled ? (byte)1 : (byte)0);

        return output.Raw();
    }

    private static void AppendTowerRecord(ByteBuffer output, TowerRecord record)
    {
        for (uint member = 0; member < 4; member++)
        {
            if (member == 0)
            {
                byte[] nameBytes;
                if (record.EncodedName is { Length: > 0 })
                {
                    nameBytes = record.EncodedName;
                }
                else if (!string.IsNullOrEmpty(record.Name) && ClientText.EncodeClientText(record.Name, 30, out byte[] encoded))
                {
                    nameBytes = encoded;
                }
                else
                {
                    nameBytes = [];
                }
                output.U32((uint)nameBytes.Length);
                output.Append(nameBytes);
                output.U8(record.Job);
                output.U8(record.Grow);
            }
            else
            {
                output.U32(0);
                output.U8(0);
                output.U8(0);
            }
        }
        output.U16(record.Floor);
        output.U32(record.Milliseconds);
        output.U32(record.Rank);
    }

    /// <summary>
    /// 构建死亡之塔/迷妄之塔排行结算包（Notification 156，对应 proto/tower_packets.cpp: BuildTowerRanking）。
    /// </summary>
    public static byte[] BuildTowerRanking(
        TowerRecord current,
        bool newBest,
        TowerRecord best,
        IReadOnlyList<TowerRecord> top)
    {
        var emptyRecord = new TowerRecord();
        var output = new ByteBuffer(256);
        output.U32(current.Milliseconds);
        output.U32(current.Floor);
        output.U8(newBest ? (byte)1 : (byte)0);
        output.U32(current.Rank);
        output.U8(best.CharacterId != 0 ? (byte)1 : (byte)0);
        if (best.CharacterId != 0)
            AppendTowerRecord(output, best);

        for (int i = 0; i < 5; i++)
            AppendTowerRecord(output, i < top.Count ? top[i] : emptyRecord);

        return output.Raw();
    }

    /// <summary>
    /// 构建单人死亡之塔结算翻牌包（Notification 157，对应 proto/tower_packets.cpp: BuildTowerRewards）。
    /// </summary>
    public static byte[] BuildTowerRewards(uint experience, IReadOnlyList<GeneratedDrop> cards) =>
        BuildTowerRewards(experience, [cards, [], [], []]);

    /// <summary>
    /// 构建 4 席位死亡之塔结算翻牌包（Notification 157，对应 proto/tower_packets.cpp: BuildTowerRewards）。
    /// </summary>
    public static byte[] BuildTowerRewards(uint experience, IReadOnlyList<IReadOnlyList<GeneratedDrop>?> cards)
    {
        var output = new ByteBuffer(64);
        output.U32(experience);
        for (int seat = 0; seat < 4; seat++)
        {
            var member = seat < cards.Count ? cards[seat] : null;
            int count = member?.Count ?? 0;
            if (count > 10)
                return [];
            output.U8((byte)count);
            if (member is not null)
            {
                for (int i = 0; i < count; i++)
                {
                    var card = member[i];
                    output.U32(card.ItemId);
                    output.U32(card.AdditionalInfo());
                }
            }
        }
        return output.Raw();
    }

    // --- 统一协议包构建器便捷转发入口 ---

    public static void AppendClearCard(ByteBuffer output, ClearCard card) =>
        ClearRewardRules.AppendClearCard(output, card);

    public static byte[] BuildClearReward(
        ClearCards cards,
        IReadOnlyList<ClearCards?> members,
        uint hellPercent = 0,
        bool partyEventField = false) =>
        ClearRewardRules.BuildClearReward(cards, members, hellPercent, partyEventField);

    public static byte[] BuildClearReward(ClearCards cards, bool partyEventField = false) =>
        ClearRewardRules.BuildClearReward(cards, partyEventField);

    public static byte[] BuildCardSelection(IReadOnlyList<ClearCards?> members) =>
        ClearRewardRules.BuildCardSelection(members);

    public static byte[] BuildCardSelection(ClearCards cards) =>
        ClearRewardRules.BuildCardSelection(cards);

    public static byte[] BuildDungeonPermissions(IReadOnlyCollection<(ushort DungeonId, byte Difficulty)> permissions) =>
        DungeonPermissionRules.BuildDungeonPermissions(permissions);
}
