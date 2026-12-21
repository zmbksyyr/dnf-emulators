using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// One object per attack group, shared across all participating squads.
public sealed class SiroccoRun
{
    internal readonly RaidLink Link = new();
    public const uint NormalGate = 100000231, HardGate = 100000343;
    public uint FirstGate {get; private set;}
    // PVF FLOOR is a navigation layer within the pursuit phase.
    public uint CoffinStart=>FirstGate==HardGate?100000359u:100000261u;
    public int Floor=>Phase==2 ?
        !Enumerable.Range(0,4).All(i=>Cleared.Contains(CoffinStart+(uint)i))?4:
        Cleared.Contains(CoffinStart+6)&&Cleared.Contains(CoffinStart+7)?6:5 :
        !GatesOpen?0:!Cleared.Contains(FirstGate+7)?1:
        Cleared.Contains(FirstGate+8) && Cleared.Contains(FirstGate+9)?3:2;
    public bool GatesOpen => GateProgress==4;
    public int GateProgress { get; private set; }
    public int ResetCount { get; private set; }
    private readonly byte[] order = [1,2,3,4];
    public int GateRank(uint id)=>IsGate(id) ? order[id-GateBase(id)] : 0;
    public static uint GateBase(uint id)=>id is >=100000343 and <=100000346 ? HardGate : NormalGate;
    public static bool IsGate(uint id)=>id is >=100000231 and <=100000234 or >=100000343 and <=100000346;
    public static bool IsTeamMap(uint id)=>id is >=100000231 and <=100000246 or >=100000261 and <=100000274
        or >=100000343 and <=100000372 or 100000550;
    public bool CorrectSet(uint id) => FirstGate==0 || (FirstGate==HardGate)==(id is >=100000343 and <=100000372 or 100000550);
    public uint NextGate => FirstGate==0 || GatesOpen ? 0 : FirstGate+(uint)Array.IndexOf(order,(byte)(GateProgress+1));
    internal void ChooseGate(uint id){
        if(FirstGate==0 && IsGate(id)) FirstGate=GateBase(id);
    }
    internal void ResetGates(){
        if(GatesOpen)return;
        GateProgress=0;
        ResetCount++;
        for(uint i=0;i<4;i++)Symbols[203+i]=0;
    }
    internal bool Signal(uint id,DateTimeOffset now){
        Tick(now);
        if(Finished || Failed || Phase!=1 || InBreak || GatesOpen || !IsGate(id) || !CorrectSet(id))return false;
        ChooseGate(id);
        if(GateRank(id)<=GateProgress)return false;
        if(id!=NextGate){ResetGates();return false;}
        Symbols[203+id-FirstGate]=1;
        GateProgress++;
        if(GatesOpen){
            for(uint i=0;i<4;i++)Cleared.Add(FirstGate+i);
            CoinsUsed=0;
        }
        return true;
    }
    public bool TrialMode;
    public uint Id;
    public byte Phase;
    public bool InBreak;
    public bool Finished;
    public bool Failed;
    public DateTimeOffset PhaseStartedAt;
    public DateTimeOffset ExpiresAt;
    public DateTimeOffset BreakEndsAt;
    public readonly HashSet<uint> Cleared = new();
    public readonly Dictionary<uint, byte> Symbols = new();
    public int CoinsUsed;

    public SiroccoRun(uint leaderCharId, DateTimeOffset now)
    {
        Random.Shared.Shuffle(order.AsSpan());
        for(uint i=0;i<4;i++){Symbols[232+i]=order[i];Symbols[203+i]=0;}
        Id = 0xC90000u | (leaderCharId & 0xFFFFu);
        Phase = 1;
        PhaseStartedAt = now;
        ExpiresAt = now.AddSeconds(SiroccoDungeons.Phase1Seconds);
    }

    internal bool Resume(DateTimeOffset now)
    {
        if(!InBreak || Failed || Finished || Phase!=1)return false;
        InBreak=false;
        Phase=2;
        PhaseStartedAt=now;
        ExpiresAt=now.AddSeconds(SiroccoDungeons.Phase2Seconds);
        return true;
    }

    public void Tick(DateTimeOffset now)
    {
        if (Finished || Failed) return;
        if (InBreak && now >= BreakEndsAt) Resume(now);
        else if (!InBreak && now >= ExpiresAt) Failed = true;
    }

    public uint Remaining(DateTimeOffset now)
    {
        if (Finished || Failed) return 0;
        var end = InBreak ? BreakEndsAt : ExpiresAt;
        return (uint)Math.Clamp(Math.Ceiling((end - now).TotalSeconds), 0, 3000);
    }

    // Flip reward eligibility: >= 2 dungeon clears (official).
    private readonly Dictionary<int,HashSet<uint>> personal = new();
    internal void Credit(int character,uint dungeon){
        if(!personal.TryGetValue(character,out var maps))personal[character]=maps=new();
        maps.Add(dungeon);
    }
    internal bool FlipEligible(int character)=>personal.TryGetValue(character,out var maps) && maps.Count>=2;
    public const uint SkyCastle=100000550;
    public int TrueCoffins=>Enumerable.Range(8,3).Count(i=>Cleared.Contains(CoffinStart+(uint)i));

    public bool CanEnter(uint id, DateTimeOffset now)
    {
        Tick(now);
        if (Finished || Failed) return false;
        if (!SiroccoDungeons.IsRaidDungeon(id) || Cleared.Contains(id)) return false;
        if(Link.Team && !IsTeamMap(id))return false;
        if(IsTeamMap(id) && (!CorrectSet(id) || (!GatesOpen && !IsGate(id))))return false;
        if(id==SkyCastle && (FirstGate!=HardGate || Floor!=3))return false;
        if(IsTeamMap(id) && GatesOpen && id!=SkyCastle){
            if(Phase==1 && SiroccoDungeons.IsPhase1(id) && (id-FirstGate)/4!=Floor)return false;
            if(Phase==2 && SiroccoDungeons.IsPhase2(id) && Math.Min((id-CoffinStart)/4,2u)+4!=Floor)return false;
        }
        if (InBreak) return false;
        if (Phase == 1 && !SiroccoDungeons.IsPhase1(id)) return false;
        if (Phase == 2 && !SiroccoDungeons.IsPhase2(id)) return false;
        return Remaining(now) > 0;
    }

    public bool MarkCleared(uint id, DateTimeOffset now)
    {
        Tick(now);
        if(IsGate(id) || !CanEnter(id,now))return false;
        if (!Cleared.Add(id)) return false;
        CoinsUsed = 0;
        bool endPursuit=IsTeamMap(id)
            ? Cleared.Contains(FirstGate+14) && Cleared.Contains(FirstGate+15) && (FirstGate!=HardGate || Cleared.Contains(SkyCastle))
            : SiroccoDungeons.IsPhase1Final(id);
        if (Phase == 1 && endPursuit)
        {
            InBreak = true;
            BreakEndsAt = now.AddSeconds(SiroccoDungeons.BreakSeconds);
            return true;
        }
        if (Phase == 2 && SiroccoDungeons.IsPhase2Final(id) && (!IsTeamMap(id) || TrueCoffins==3))
        {
            Finished = true;
            return true;
        }
        return true;
    }

    // RAID_SET_TIMER (noti 597): U8 kind / U32 dungeon / U32 due(unix) / U32 remaining.
    public byte[] TimerPacket(DateTimeOffset now)
    {
        Tick(now);
        var p = new List<byte> { 0 };
        Wire.PutU32(p, 0);
        long due = (InBreak ? BreakEndsAt : ExpiresAt).ToUnixTimeSeconds();
        Wire.PutU32(p, (uint)Math.Max(0, due));
        Wire.PutU32(p, Remaining(now));
        return p.ToArray();
    }

    // RAID_ENTRY_COST_INFO (noti 599): U32 1 / U16 charId / U8 ready / U16 itemCount.
    public static byte[] CostPacket(ushort charId, bool ready, long itemCount)
    {
        var p = new List<byte>();
        Wire.PutU32(p, 1);
        Wire.PutU16(p, charId);
        p.Add(ready ? (byte)1 : (byte)0);
        Wire.PutU16(p, (ushort)Math.Clamp(itemCount, 0, 65535));
        return p.ToArray();
    }

    // RAID_RESULT (noti 602): U8 kind / U32 raidId / U8 result (1=clear, 2=fail).
    public byte[] ResultPacket(bool cleared)
    {
        var p = new List<byte> { 0 };
        Wire.PutU32(p, Id);
        p.Add(cleared ? (byte)1 : (byte)2);
        return p.ToArray();
    }
}
