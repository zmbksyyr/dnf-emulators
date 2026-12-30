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
    internal FiendWarField? Field;
    public uint Id;
    public bool Finished;
    public bool Failed;
    public DateTimeOffset StartedAt;
    public DateTimeOffset ExpiresAt;
    public readonly HashSet<uint> Cleared = new();
    public readonly Dictionary<uint, byte> Symbols = new();
    public int CoinsUsed;

    // V34 numbers the dark and light worlds in this order in the HUD.
    internal static int WorldSide(uint dungeon)=>dungeon switch {291100364=>0,291100339=>1,_=>-1};
    internal static byte RaidArea(uint dungeon)=>dungeon switch {
        291100339=>31, >=291100340 and <=291100364=>(byte)(dungeon-291100334), _=>2
    };
    // V34 fiendwar_kr: area index -> a walkable point in TownNN.map and the
    // [MOVE AVAILABLE MAP] list. 57/1 is outside the battle, 57/2 is the base.
    internal static readonly (int X,int Y,uint[] Neighbors)[] Sectors = [
        default, default,
        (369, 255, [3, 4, 5]), // 2
        (311, 390, [2, 6]), // 3
        (1108, 315, [2, 7]), // 4
        (380, 258, [2, 8]), // 5
        (357, 386, [3, 10]), // 6
        (410, 408, [4, 11]), // 7
        (263, 285, [5, 12]), // 8
        (339, 319, [10, 14]), // 9
        (210, 261, [6, 9, 11]), // 10
        (297, 327, [7, 10, 12, 16]), // 11
        (361, 930, [8, 11, 13]), // 12
        (316, 234, [12, 18]), // 13
        (336, 421, [9, 19, 15]), // 14
        (310, 344, [14]), // 15
        (354, 345, [11, 21]), // 16
        (1697, 386, [18]), // 17
        (340, 340, [13, 23, 17]), // 18
        (164, 352, [14, 20]), // 19
        (406, 303, [19, 24, 21]), // 20
        (364, 393, [16, 25, 20, 22]), // 21
        (294, 293, [21, 23, 26]), // 22
        (375, 339, [18, 22]), // 23
        (108, 395, [20, 27, 25]), // 24
        (364, 342, [21, 28, 24, 26]), // 25
        (2126, 185, [22, 29, 25]), // 26
        (299, 410, [24, 30, 31]), // 27
        (338, 375, [25, 30, 31]), // 28
        (303, 396, [26, 30, 31]), // 29
        (307, 293, [27, 28, 29]), // 30
        (307, 293, [27, 28, 29]), // 31
    ];
    internal readonly Dictionary<int,byte> ClearCounts = new();
    internal bool CanStep(uint from,uint to) =>
        from is >=2 and <=31 && to is >=2 and <=31 &&
        (from==to || (Sectors[from].Neighbors.Contains(to) &&
            (to<30 || BasesOpen) && Field?.HasFight((int)from)!=true));

    internal bool BossExposed(uint id){
        int side=WorldSide(id);
        return side>=0 && PatternsStarted && Planets==0 && WorldAction[side]==9;
    }
    internal readonly int[] WorldHp=[100,100];
    internal readonly int[] WorldViewHp=[100,100];
    private readonly int[] RecoveryHp=[-1,-1];
    internal readonly int[] WorldAction=[4,4];
    internal bool PatternsStarted;
    // Symbol 94 is a decimal digit for each of the four planets, not a bitmask.
    internal int Planets;
    private readonly int[] PlanetOrder=[5,6,7,8];
    private static int Digit(int action)=>action switch {5=>1000,6=>100,7=>10,8=>1,_=>0};
    internal void StartPatterns(){
        if(PatternsStarted || Finished || Failed || !BasesOpen || Worlds.Any(Cleared.Contains))return;
        PatternsStarted=true;
        BeginPlanetRound();
    }
    private void BeginPlanetRound(){
        RecoveryHp[0]=RecoveryHp[1]=-1;
        Planets=1111;
        Random.Shared.Shuffle(PlanetOrder);
        WorldAction[0]=PlanetOrder[0];
        WorldAction[1]=PlanetOrder[1];
    }
    internal void ResetPatterns(){
        PatternsStarted=false;
        Planets=0;
        WorldAction[0]=WorldAction[1]=4;
        WorldHp[0]=WorldHp[1]=100;
        WorldViewHp[0]=WorldViewHp[1]=100;
        RecoveryHp[0]=RecoveryHp[1]=-1;
    }
    internal bool ApplyWorldReport(int side,int kind,int value){
        if(side is <0 or >1 || Finished || Failed || !PatternsStarted ||
            Cleared.Contains(side==0?291100364u:291100339u))return false;
        if(kind==0){
            // C1546/0 is the periodic, truncated HUD percentage. Even a living
            // boss can report 0. Never feed this directly into recovery HP.
            if(value is <0 or >100 || value==WorldViewHp[side] || RecoveryHp[side]>=0)return false;
            WorldViewHp[side]=value;
            return true;
        }
        if(kind==2){
            // Both hosts report at the end of the client's damage window.
            // Keep the first report stable until the other world catches up.
            if(value is <0 or >100 || Planets!=0 || WorldAction[side]!=9 ||
               RecoveryHp[side]>=0 || Worlds.Any(Cleared.Contains))return false;
            RecoveryHp[side]=WorldViewHp[side]=value;
            if(RecoveryHp[1-side]<0)return true;
            int total=RecoveryHp[0]+RecoveryHp[1];
            // Fiend War balances the integer percentages down (0 + 1 -> 0).
            int hp=total/2;
            WorldHp[0]=WorldHp[1]=WorldViewHp[0]=WorldViewHp[1]=hp;
            if(hp>0)BeginPlanetRound();
            // A double zero enables the native death animation. The two
            // actual boss deaths still have to go through normal settlement.
            return true;
        }
        if(kind!=1 || value!=WorldAction[side] || value is <5 or >8)return false;
        int digit=Digit(value);
        if(Planets/digit%10==0)return false;
        Planets-=digit;
        WorldAction[side]=4;
        if(Planets==0)WorldAction[0]=WorldAction[1]=9;
        else foreach(int next in PlanetOrder){
            if(next==WorldAction[1-side] || Planets/Digit(next)%10==0)continue;
            WorldAction[side]=next;
            break;
        }
        return true;
    }

    public CosmoFiendWarRun(uint leaderCharId, DateTimeOffset now)
    {
        Id = 0xCA0000u | (leaderCharId & 0xFFFFu);
        StartedAt = now;
        ExpiresAt = now.AddSeconds(TotalSeconds);
    }

    public void Tick(DateTimeOffset now)
    {
        if (Finished || Failed) return;
        if (now >= ExpiresAt) { Failed = true; return; }
        Field?.Advance(now);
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
        int side=WorldSide(id);
        if (Link.Team && side>=0 && !BossExposed(id)) return false;
        if (!Cleared.Add(id)) return false;
        if (side>=0) WorldAction[side]=10;
        if(IsRaidMap(id))Field?.Won(RaidArea(id));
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
