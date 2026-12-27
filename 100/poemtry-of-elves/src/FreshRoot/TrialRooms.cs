using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;

public static partial class Packets
{
    private sealed record TrialRoom(uint Id,byte X,byte Y,long[][] Monsters,int[] Enemies,Dictionary<int,uint> Indexes=null);
    private static readonly Lazy<Dictionary<uint,TrialRoom>> Trials=new(()=>{
        var map=new Dictionary<uint,TrialRoom>();
        LoadGatheringRooms(map);
        LoadGriefRooms(map);
        LoadAbaddonRooms(map);
        return map;
    });
    internal static (ushort,uint,byte,byte,byte,byte)[] TrialActors(uint id)=>
        Trials.Value.TryGetValue(id,out var room)?room.Monsters.Select(m=>
            ((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],(byte)m[4],(byte)m[5])).ToArray():[];
    internal static int TrialCount(uint id)=>TrialActors(id).Length;
}

public sealed partial class GameServer
{
    internal static bool TrialCleared(GameSession s,uint id)=>Packets.TrialActors(id).Where(a=>a.Item2!=1).All(a=>
        s.KilledByMap.TryGetValue(id,out var killed) && killed.Contains(a.Item1));
}
