using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// 超时空漩涡 / 超时空之战 (Cosmo Fiend War, kind 12) — 对齐官网 a20180619space/ 与 Script.pvf:
//   超时空漩涡团本 (Fiendwar_KR): 291100339..291100364 (Boss 291100339 / 291100364 罗什)
//   超时空引导 (Fiendwar_G): 5350..5358 (Boss 5356 罗什)
//   超时空单人 (Fiendwar_S): 5346
//   超时空之战普通 (chn_fiendwar_normal): 400000016
//   入场门票: 微型粒子加速器 (10306760) x1, 0 疲劳, 日 1 / 周 2, 1-8 人, 限时 60 分钟, 单图 4 复活币.
public sealed class CosmoFiendWarRun
{
    internal readonly RaidLink Link = new();
    public const byte Kind = 12;
    public const long EntryCostItem = 10306760L; // 微型粒子加速器（普通攻坚）
    public const long EntryCostItemGuide = 10309054L; // 微型粒子加速器β（引导/单人）
    public const int EntryCostCount = 1;
    public const int DailyEntryCap = 1;
    public const int WeeklyClearCap = 2;
    public const int MinLevel = 95;
    public const int MemberMax = 8;
    public const int TotalSeconds = 3600;
    public const int CoinLimit = 4;

    public static bool IsRaidMap(uint id) => id is >= 291100339u and <= 291100364u;
    public static bool IsGuideMap(uint id) => id is >= 5350u and <= 5358u;
    public static bool IsSoloMap(uint id) => id == 5346u;
    public static bool IsNormalSpaceMap(uint id) => id == 400000016u;
    public static bool IsCosmoFiendDungeon(uint id) => IsRaidMap(id) || IsGuideMap(id) || IsSoloMap(id) || IsNormalSpaceMap(id);
    public static bool IsBossDungeon(uint id) => id is 291100339u or 291100364u or 5356u or 5346u or 400000016u;

    public static readonly uint[] Bases = [291100361,291100362,291100363];
    public static readonly uint[] Worlds = [291100339,291100364];
    public bool BasesOpen => Bases.All(Cleared.Contains);
    public uint Id;
    public bool Finished;
    public bool Failed;
    public DateTimeOffset StartedAt;
    public DateTimeOffset ExpiresAt;
    public readonly HashSet<uint> Cleared = new();
    public readonly Dictionary<uint, byte> Symbols = new();
    public int CoinsUsed;

    public CosmoFiendWarRun(uint leaderCharId, DateTimeOffset now)
    {
        Id = 0xCA0000u | (leaderCharId & 0xFFFFu);
        StartedAt = now;
        ExpiresAt = now.AddSeconds(TotalSeconds);
    }

    public void Tick(DateTimeOffset now)
    {
        if (Finished || Failed) return;
        if (now >= ExpiresAt) Failed = true;
    }

    public uint Remaining(DateTimeOffset now)
    {
        if (Finished || Failed) return 0;
        return (uint)Math.Clamp(Math.Ceiling((ExpiresAt - now).TotalSeconds), 0, TotalSeconds);
    }

    public bool CanEnter(uint id, DateTimeOffset now)
    {
        Tick(now);
        if (Finished || Failed || !IsCosmoFiendDungeon(id) || Cleared.Contains(id)) return false;
        if(Link.Team && !IsRaidMap(id))return false;
        if(Worlds.Contains(id) && !BasesOpen)return false;
        return Remaining(now) > 0;
    }

    public bool MarkCleared(uint id, DateTimeOffset now)
    {
        Tick(now);
        if (!CanEnter(id, now)) return false;
        if (!Cleared.Add(id)) return false;
        CoinsUsed = 0;
        if (IsBossDungeon(id) && (!IsRaidMap(id) || Worlds.All(Cleared.Contains))) Finished = true;
        return true;
    }

    public byte[] TimerPacket(DateTimeOffset now)
    {
        Tick(now);
        var p = new List<byte> { 0 };
        Wire.PutU32(p, 0);
        Wire.PutU32(p, (uint)Math.Max(0, ExpiresAt.ToUnixTimeSeconds()));
        Wire.PutU32(p, Remaining(now));
        return p.ToArray();
    }

    public static byte[] CostPacket(ushort charId, bool ready, long itemCount)
    {
        var p = new List<byte>();
        Wire.PutU32(p, 1);
        Wire.PutU16(p, charId);
        p.Add(ready ? (byte)1 : (byte)0);
        Wire.PutU16(p, (ushort)Math.Clamp(itemCount, 0, 65535));
        return p.ToArray();
    }

    public byte[] ResultPacket(bool cleared)
    {
        var p = new List<byte> { 0 };
        Wire.PutU32(p, Id);
        p.Add(cleared ? (byte)1 : (byte)2);
        return p.ToArray();
    }
}
