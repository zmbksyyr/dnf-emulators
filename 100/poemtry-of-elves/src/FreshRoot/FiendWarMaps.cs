using System;
using System.Linq;

namespace FreshRoot;

// V34 multiplayer Fiend War only. The numbered variants in each .dgn are
// contiguous triples (0,0), (1,0), (2,0). N28 uses a zero-based maze number.
// Never rewrite the shared layout when a squad enters a particular variant.
internal static class FiendWarMaps
{
    internal static readonly uint[] Road = [107013149,107013147,107013157,107013152,107013183,107013145];
    internal static readonly uint[] Outpost = [107013151,107013154,107013177];
    internal static readonly uint[] Center = [107013178,107013148,107013162];

    internal static uint[] Bosses(int area) => area switch
    {
        19 or 21 or 23 => Outpost,
        27 or 28 or 29 => Center,
        >=6 and <=26 and not (15 or 17) => Road,
        _ => []
    };

    internal static uint Offset(byte maze) => 3u * maze;
}

public sealed partial class GameSession
{
    // Bound at C16, not re-rolled by C45 or a later clock tick.
    internal byte FiendMaze;
    internal byte ActiveFiendMaze => SpecialRunKind==12 && CosmoFiend?.Field!=null
        && CosmoFiendWarRun.IsRaidMap(DungeonId) ? FiendMaze : (byte)0;

    internal (ushort,uint,byte,byte,byte,byte)[]? FiendSharedRoom(uint map)
    {
        if(map!=292105625 || DungeonId!=291100340 || ActiveFiendMaze!=5)return null;
        return Packets.BaseRoomMonsters(map)
            .Select(m=>(m.Item1,m.Item2,(byte)130,m.Item4,m.Item5,m.Item6)).ToArray();
    }

    internal (uint MapId,int Index) RoomForSession(byte x,byte y)
    {
        var target=Packets.RoomAt(DungeonId,x,y);
        if(target.Index<0 || ActiveFiendMaze==0)return target;
        return (target.MapId+FiendWarMaps.Offset(ActiveFiendMaze),target.Index);
    }
}

public static partial class Packets
{
    // Register the extra map IDs once. Actor numbers are local to a room,
    // and the same client-side monster slots are used for every lane.
    private static void LoadFiendWarVariants()
    {
        foreach(var layout in SpecialDungeons.PreyFiendWarLayouts.Value)
        {
            if(!CosmoFiendWarRun.IsRaidMap(layout.Id))continue;
            int area=CosmoFiendWarRun.RaidArea(layout.Id);
            var bosses=FiendWarMaps.Bosses(area);
            if(bosses.Length==0)continue;
            if(layout.Rooms.Length!=3 || layout.First+2!=layout.Boss ||
               !StartMapRooms.TryGetValue(layout.Boss,out var boss) ||
               boss.Monsters.Length!=1 || boss.Monsters[0].Code!=bosses[0])
                throw new InvalidOperationException($"Unexpected Fiend War layout {layout.Id}");
            for(byte maze=1;maze<bosses.Length;maze++)
            {
                foreach(var slot in layout.Rooms)
                {
                    var room=StartMapRooms[slot.Id];
                    if(slot.Id==layout.Boss)
                    {
                        room.Monsters=room.Monsters.ToArray();
                        room.Monsters[0].Code=bosses[maze];
                    }
                    else if(maze>=4)
                    {
                        // Both orc routes have different actor counts from the fiend route.
                        uint[] codes=slot.X==0
                            ? [107013184,107013184,107013187,107013187,107013187]
                            : [107013184,107013184,107013185,107013185,107013186,107013186,107013187,107013187,107013187];
                        room.Monsters=codes.Select((code,i)=>((ushort)(402+i),code,(byte)130,(byte)0,(byte)0,(byte)255)).ToArray();
                    }
                    uint id=slot.Id+FiendWarMaps.Offset(maze);
                    // 5350 shares its first map with the sixth maze of 291100340.
                    // Preserve the guide's Lv135 entry and override it only for this raid.
                    if(id==292105625 && StartMapRooms.ContainsKey(id))continue;
                    StartMapRooms.Add(id,room);
                }
            }
        }
    }
}
