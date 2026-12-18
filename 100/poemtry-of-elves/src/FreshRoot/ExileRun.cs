using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// 流放者山脉战役 (S100 MtRangeOfExile 协议行为参考, 只看行为, 不抄代码).
// 战役地图用任务版 ID 100000491-495: 只有这 5 张图有服务端房间数据
// (Packets.DungeonRooms), 普通版 100000377/379/380/381/490 无房间数据,
// 进去是空图且永远触发不了 Boss 结算. 见 exile-s100-behavior-20261207.md.
//   subtype 0: 491 荒废之地 / 492 流放者山脉 / 493 混沌之夜
//     (创建时角色 Main/Passive/Active 随机打乱)
//   subtype 1: 494 复仇要塞 (初始 Sealed, 清掉 role=Main 的 subtype-0 图解锁)
//   subtype 2: 495 毁灭的安息处 (初始 Sealed, 清掉 494 解锁; 清掉即 Completed)
// 十字架 buff (+35% active / +25% passive) 不在服务端实现: S100 的判定函数
// 无调用者、比率字段无消费者, buff 几乎肯定由客户端经 passive object 生效.
// 服务端只记录哪张十字架图被清了.
// 次数/疲劳 (gap 报告 + 任务简报; 分模式数值未查到, 对 0/2/6 一律套用):
//   日 1 次 / 周 3 次 / 周 Boss 奖励 2 次 / 每次 30 疲劳 / 限时 60 分钟.
// 抗魔 5938 无法校验 (服务端没有任何名望/抗魔值, 全树 grep 0 命中).
// 倒计时 (S100 StartsAt = now + 倒计时 ms, 取自客户端 start_count_down.ani
// 帧延迟) 未查到, 暂用 5 秒, 明确标为 placeholder.
public sealed class ExileRun
{
    public const ushort ModeNormal = 0;
    public const ushort ModeGuide = 2;
    public const ushort ModeSolo = 6;
    public const int DailyCap = 1;
    public const int WeeklyCap = 3;
    public const int WeeklyBossRewardCap = 2;
    public const int FatigueCost = 30;
    public const int PlaySeconds = 3600; // 60 分钟限时
    public const int CountdownSeconds = 0; // 直接进入 Active 态, 选图界面立即可见且全部亮起

    // Normal (mode 0, 2-4人)
    public const uint MapWilderness = 100000377u; // subtype 0
    public const uint MapMountain = 100000490u;   // subtype 0
    public const uint MapChaosNight = 100000379u; // subtype 0
    public const uint MapNemesis = 100000380u;    // subtype 1
    public const uint MapExtinction = 100000381u; // subtype 2

    // Guide (mode 2, 1人)
    public const uint GuideWilderness = 100000382u;
    public const uint GuideMountain = 100000383u;
    public const uint GuideChaosNight = 100000384u;
    public const uint GuideNemesis = 100000385u;
    public const uint GuideExtinction = 100000386u;

    // Normal_1p / Solo (mode 6, 1人)
    public const uint SoloWilderness = 100002664u;
    public const uint SoloMountain = 100002665u;
    public const uint SoloChaosNight = 100002666u;
    public const uint SoloNemesis = 100002667u;
    public const uint SoloExtinction = 100002668u;

    public static bool IsExileDungeon(uint id) =>
        id is MapWilderness or MapMountain or MapChaosNight or MapNemesis or MapExtinction
           or (>= 100000382u and <= 100000386u)
           or (>= 100002664u and <= 100002668u)
           or (>= 100000491u and <= 100000495u);

    public static bool IsFinalDungeon(uint id) =>
        id is MapExtinction or GuideExtinction or SoloExtinction or 100000495u;

    // noti 1948 Phase: 0 Recruiting / 1 Countdown / 2 Active / 3 Completed / 4 NativeState4 / 5 Failed
    public const byte PhaseRecruiting = 0;
    public const byte PhaseCountdown = 1;
    public const byte PhaseActive = 2;
    public const byte PhaseCompleted = 3;
    public const byte PhaseNative4 = 4;
    public const byte PhaseFailed = 5;

    // Map Status: 0 Available / 1 Sealed / 2 Cleared
    public const byte StatusAvailable = 0;
    public const byte StatusSealed = 1;
    public const byte StatusCleared = 2;

    // Map Role: 0 Main / 1 PassiveBuff / 2 ActiveBuff
    public const byte RoleMain = 0;
    public const byte RolePassive = 1;
    public const byte RoleActive = 2;

    public sealed record ExileMap(uint DungeonId, byte Subtype, byte Role, byte Status);

    public ushort Mode { get; }
    public byte Phase { get; private set; }
    public byte LastPublishedPhase { get; set; }
    public int Revision { get; private set; }
    public DateTimeOffset StartsAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public ExileMap[] Maps { get; private set; }
    public uint ActiveDungeon { get; set; }
    public Guid ActiveBattle { get; set; }
    public uint NemesisDungeonId { get; }
    public uint ExtinctionDungeonId { get; }

    public ExileRun(ushort mode, DateTimeOffset now)
    {
        Mode = mode;
        Phase = PhaseActive;
        LastPublishedPhase = PhaseActive;
        Revision = 1;
        StartsAt = now;
        ExpiresAt = StartsAt.AddSeconds(PlaySeconds);
        // 3 张 subtype-0 图的角色随机打乱, 恰好一个 Main / 一个 Passive / 一个 Active.
        var roles = new[] { RoleMain, RolePassive, RoleActive };
        for (int i = roles.Length - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (roles[i], roles[j]) = (roles[j], roles[i]);
        }
        var (w, m, c, n, e) = mode switch
        {
            ModeGuide => (GuideWilderness, GuideMountain, GuideChaosNight, GuideNemesis, GuideExtinction),
            ModeSolo => (SoloWilderness, SoloMountain, SoloChaosNight, SoloNemesis, SoloExtinction),
            _ => (MapWilderness, MapMountain, MapChaosNight, MapNemesis, MapExtinction),
        };
        NemesisDungeonId = n;
        ExtinctionDungeonId = e;
        Maps = new[]
        {
            new ExileMap(w, 0, roles[0], StatusAvailable),
            new ExileMap(m, 0, roles[1], StatusAvailable),
            new ExileMap(c, 0, roles[2], StatusAvailable),
            new ExileMap(n, 1, RoleMain, StatusSealed),
            new ExileMap(e, 2, RoleMain, StatusSealed),
        };
    }

    public bool IsTerminal => Phase is PhaseCompleted or PhaseNative4 or PhaseFailed;

    // 状态推进: Countdown + 到达 StartsAt -> Active; 到达 ExpiresAt -> Failed.
    public void Advance(DateTimeOffset now)
    {
        if (IsTerminal) return;
        if (now >= ExpiresAt) { Phase = PhaseFailed; return; }
        if (Phase == PhaseCountdown && now >= StartsAt) Phase = PhaseActive;
    }

    public uint RemainingSeconds(DateTimeOffset now)
    {
        if (IsTerminal) return 0;
        var from = now > StartsAt ? now : StartsAt;
        var left = ExpiresAt - from;
        return left <= TimeSpan.Zero ? 0u : (uint)Math.Ceiling(left.TotalSeconds);
    }

    public ExileMap FindMap(uint dungeonId) => Maps.FirstOrDefault(m => m.DungeonId == dungeonId);

    public bool IsCleared(uint dungeonId) => FindMap(dungeonId)?.Status == StatusCleared;

    // 入场校验 (op16 fan-out 用): 与 CanEnter 相同, 但允许 ActiveDungeon
    // 已经是本图 (队长 op16 先设了 ActiveDungeon, 队员 op16 随后到达时
    // 不应因 ActiveDungeon != 0 被拒). 严格版 CanEnter 供 op1816 后的
    // RouteSpecialPartyAsync 预检用 (那时 ActiveDungeon 必为 0).
    public bool CanEnterMap(uint dungeonId, DateTimeOffset now)
    {
        Advance(now);
        if (Phase == PhaseCountdown) Phase = PhaseActive;
        if (Phase != PhaseActive) return false;
        if (now >= ExpiresAt) return false;
        if (ActiveDungeon != 0 && ActiveDungeon != dungeonId) return false;
        var map = FindMap(dungeonId);
        return map != null && map.Status == StatusAvailable;
    }

    public bool CanEnter(uint dungeonId, DateTimeOffset now)
    {
        Advance(now);
        if (Phase == PhaseCountdown) Phase = PhaseActive;
        if (Phase != PhaseActive) return false;
        if (now >= ExpiresAt) return false;
        if (ActiveDungeon != 0) return false;
        var map = FindMap(dungeonId);
        return map != null && map.Status == StatusAvailable;
    }

    // 标记一张图已清, 按解锁链推进. 返回 true 表示战役已完成 (清掉最终图).
    public bool MarkCleared(uint dungeonId)
    {
        var map = FindMap(dungeonId);
        if (map == null || map.Status == StatusCleared) return Phase == PhaseCompleted;
        Maps = Maps.Select(m => m.DungeonId == dungeonId ? m with { Status = StatusCleared } : m).ToArray();
        if (map.Subtype == 0 && map.Role == RoleMain)
            Maps = Maps.Select(m => m.DungeonId == NemesisDungeonId ? m with { Status = StatusAvailable } : m).ToArray();
        else if (map.Subtype == 1)
            Maps = Maps.Select(m => m.DungeonId == ExtinctionDungeonId ? m with { Status = StatusAvailable } : m).ToArray();
        else if (map.Subtype == 2)
        {
            Phase = PhaseCompleted;
            return true;
        }
        return false;
    }

    public void Fail() { if (!IsTerminal) Phase = PhaseFailed; }

    // noti 1948 (49 字节, 有战役; 无战役时发 14 个 0 字节):
    // [0] Phase [1] Result (Completed/NativeState4->1, Failed->2, else 0)
    // [2-5] U32 剩余秒 [6-9] U32 ResetActor (服务端恒 0) [10-13] U32 图数 (5)
    // [14+] 每图 7 字节: U32 dungeonId + U8 subtype + U8 role + U8 status.
    public byte[] ProgressPacket(DateTimeOffset now)
    {
        Advance(now);
        var b = new byte[49];
        b[0] = Phase;
        b[1] = Phase is PhaseCompleted or PhaseNative4 ? (byte)1 : Phase == PhaseFailed ? (byte)2 : (byte)0;
        BitConverter.GetBytes(RemainingSeconds(now)).CopyTo(b, 2);
        BitConverter.GetBytes((uint)Maps.Length).CopyTo(b, 10);
        for (int i = 0; i < Maps.Length; i++)
        {
            int off = 14 + i * 7;
            BitConverter.GetBytes(Maps[i].DungeonId).CopyTo(b, off);
            b[off + 4] = Maps[i].Subtype;
            b[off + 5] = Maps[i].Role;
            b[off + 6] = Maps[i].Status;
        }
        return b;
    }

    public static byte[] EmptyProgressPacket() => new byte[14];
}
