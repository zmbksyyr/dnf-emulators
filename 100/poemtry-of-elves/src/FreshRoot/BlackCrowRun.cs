using System;

namespace FreshRoot;

// 黑鸦之境 (S100 里只有 op 名, 没有玩法实现; 见 blackcrow-s100-behavior-20261207.md).
// 本文件只做本服自己的最小 run 状态: 入口图 + 模式, 供组队路由/撤退/放弃共用.
//   周常讨伐 100000521: 强制 4 人, 30 疲劳, 周入场 3 / 周奖励 2, 最终奖励日 1.
//   每日 4 副本 100000522-525: 各 1 次特殊翻牌/日, 1 疲劳 (通用 op16 扣费).
//   单人 100002663 (Black_Purgatory_1p.dgn): 30 疲劳.
// 副本 ID / 地图 / 房间数据: 521-525/663 在 Packets.DungeonRooms 里
// 无任何房间数据 -> 进去是空图, 无 Boss 结算, 无 op46. 这是关键 blocker,
// 结算 (GrantBlackCrowLootAsync) 已写好但目前到不了.
// 周常核心玩法 (3 岔路动态难度 / APC 救助 op1852 / 商人波尔夏 op1853 /
// 阿斯特罗斯 / 按阶段翻牌) 在 S100 里没有实现, op1851/1852/1853/1856/1857
// 只有枚举名没有线格式, 需要真客户端抓包才能做, 这里不做.
// 遴选 op1734 有完整线格式, 见 GameServer.BlackCrow.HandleRemodelAsync (stub).
public sealed class BlackCrowRun
{
    public const uint Weekly = 100000521u;
    public const uint DailyRuined = 100000522u;
    public const uint DailyLosChest = 100000523u;
    public const uint DailyFear = 100000524u;
    public const uint DailyDespair = 100000525u;
    public const uint Guide = 100000526u;
    public const uint Squad = 100000527u;
    public const uint Solo = 100002663u;

    // Aligned with Script.pvf etc/dungeonetc/dungeonincountinfo.etc (daily 1 / weekly 2)
    // and etc/dungeonspecialreward.etc (weekly reward 1).
    public const int DailyEntryCap = 1;
    public const int WeeklyEntryCap = 2;
    public const int WeeklyRewardCap = 1;
    public const int FinalRewardDailyCap = 1;
    public const int FatigueCost = 30;

    public static bool IsBlackCrowDungeon(uint id) => id is Weekly or DailyRuined or DailyLosChest or DailyFear or DailyDespair or Guide or Squad or Solo;
    public static bool IsWeeklyDungeon(uint id) => id == Weekly;
    public static bool IsSoloDungeon(uint id) => id is Guide or Squad or Solo;
    public static bool IsDailyDungeon(uint id) => id is DailyRuined or DailyLosChest or DailyFear or DailyDespair;
    // 30 疲劳在入场时 (op16) 一次性扣: 周常 + 引导 + 小队 + 单人. 每日只走通用 op16 的 1 疲劳.
    public static bool IsChargedDungeon(uint id) => id is Weekly or Guide or Squad or Solo;

    // N537 DUNGEON_ENTER_COUNT_INFO (6B): U32 dungeonId + U8 dailyRemaining + U8 weeklyRemaining.
    // Client 0x03059760 recognizes 100000521 and broadcasts remaining counts to all 4 shared IDs
    // (100000521/100000526/100000527/100002663) from DungeonIncountInfo.etc.
    public static byte[] EntryCounts537(CharStore.DungeonCounts c)
    {
        var body = new byte[6];
        BitConverter.GetBytes(Weekly).CopyTo(body, 0);
        body[4] = (byte)Math.Clamp(DailyEntryCap - c.BlackCrowDaily, 0, DailyEntryCap);
        body[5] = (byte)Math.Clamp(WeeklyEntryCap - c.BlackCrowWeekly, 0, WeeklyEntryCap);
        return body;
    }

    public uint EntryDungeon { get; }
    public ushort Mode { get; }
    public DateTimeOffset StartedAt { get; }

    public BlackCrowRun(uint entryDungeon, ushort mode, DateTimeOffset now)
    {
        EntryDungeon = entryDungeon;
        Mode = mode;
        StartedAt = now;
    }

    public bool CanEnter(uint dungeonId) => dungeonId == EntryDungeon;
}
