#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 9608 TheEvildomgathering.dgn. Quest maps 9609/9610, the easy map and
// TheEvildomWar are separate. No ordinary drops, fatigue, XP or random gear.
internal sealed class GatheringRun
{
    internal const uint Dungeon=9608, Boss=109008152;
    private static readonly uint[][] Maps=[
        [312479,312464,312465,312466,312477],
        [312480,312465,312466,312467,312478],
        [312481,312466,312467,312468,312474],
        [312482,312467,312468,312464,312475],
        [312483,312468,312464,312465,312476]
    ];

    internal readonly Guid Entry=Guid.NewGuid();
    internal readonly int Day, Captain;
    internal readonly string Account;
    internal readonly SirocoQuestChain.Layout Route;
    internal GatheringRun(CharRow row,int day)
    {
        Day=day;
        Captain=row.Id;
        Account=row.AccountId;
        byte maze=(byte)Random.Shared.Next(Maps.Length);
        var path=Maps[maze];
        Route=new(0,Dungeon,path[0],path[^1],path[^1],
            path.Select((id,i)=>new SirocoQuestChain.Room(id,(byte)i,0,false)).ToArray(),maze);
    }

    internal bool Active(GameSession s) =>
        s.Gathering==this && s.Selected?.Id==Captain && s.Selected.AccountId==Account &&
        s.Account==Account && s.PartyId==0 && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
        s.ActiveDungeonRoute==Route && s.DungeonId==Dungeon && s.DungeonDifficulty==0 &&
        s.Phase=="Dungeon" && s.DungeonEnteredAt!=default && !s.PlayerDead &&
        s.Room>=0 && s.Room<Route.Rooms.Length && Route.Rooms[s.Room].Id==s.MapId;

    internal bool CanMove(GameSession s,SirocoQuestChain.Room to) =>
        Active(s) && !s.SettlementStarted && !s.SettlementPublished &&
        to.Y==0 && !to.Layer && Math.Abs(s.Room-to.X)==1 && GameServer.TrialCleared(s,s.MapId);

    internal bool Won(GameSession s) =>
        Active(s) && s.MapId==Route.Boss &&
        Route.Rooms.Skip(1).Take(3).All(r=>Packets.TrialCount(r.Id)>0 &&
            GameServer.TrialCleared(s,r.Id)) &&
        s.KilledByMap.TryGetValue(Route.Boss,out var dead) &&
        Packets.TrialActors(Route.Boss).Any(m=>m.Item2==Boss && dead.Contains(m.Item1));

    // tagevildomgathering.etc [clear reward], in table order. The PVF
    // booster generators yield two materials and sometimes a named bead.
    internal CharRow? Before;
    internal string? Receipt;
    internal bool Queued, Explained;
    private Dictionary<int,int>? prize;
    internal Dictionary<int,int> Prize()
    {
        if (prize!=null) return prize;
        int roll=Random.Shared.Next(10000);
        int n=roll is >=9000 and <9400 ? 135 : 81;
        prize=new() { [10309367]=n, [10309368]=n };
        if (roll>=9400) prize[490012783+2*((roll-9400)/100)]=1;
        return prize;
    }
}

public static partial class Packets
{
    private static void LoadGatheringRooms(Dictionary<uint,TrialRoom> rooms)
    {
        int actor=402;
        void Register(uint map,params uint[] codes)
        {
            var spawn=new List<long[]>();
            var hostile=new List<int>();
            foreach (uint code in codes)
            {
                hostile.Add(actor);
                spawn.Add([actor++,code,135,code==GatheringRun.Boss ? 3 : 0,0,255]);
            }
            rooms[map]=new(map,0,0,spawn.ToArray(),hostile.ToArray());
        }
        for (uint map=312479;map<=312483;map++) Register(map);
        Register(312464,109008155);
        Register(312465,109008158);
        Register(312466,109008157);
        Register(312467,109008159);
        Register(312468,109008156);
        Register(312474,109008155,109008153,109008152);
        Register(312475,109008158,109008152,109008154);
        Register(312476,109008157,109008153,109008152);
        Register(312477,109008159,109008152,109008154);
        Register(312478,109008156,109008153,109008152);
    }
}
