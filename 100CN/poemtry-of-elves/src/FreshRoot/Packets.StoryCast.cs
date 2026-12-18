using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static partial class Packets
{
    // Only new placements. Existing custom layouts keep their original actors.
    private static readonly HashSet<uint> StoryCastRooms = new();
    private static readonly HashSet<(uint Map,uint Actor)> StoryExtras = new();
    public static bool IsStoryExtra(uint map,uint actor) => StoryExtras.Contains((map,actor));

    // PVF [ai character] in native order: actor, AIC code, level, kind, hostile.
    // APC index is local to this vector. APC INDEX resolves a code across rooms.
    private static void LoadStoryCast(Dictionary<uint,ExtendedRoom> rooms)
    {
        using var input=typeof(Packets).Assembly.GetManifestResourceStream("FreshRoot.story-cast.json")
            ?? throw new InvalidDataException("Missing story cast");
        var ids=new HashSet<int>();
        foreach(var (id,cast) in JsonSerializer.Deserialize<Dictionary<uint,int[][]>>(input)!)
        {
            var room=rooms[id];
            if(room.Monsters.Any(m=>m[3] is 5 or 8) || room.Monsters.Length+cast.Length>255)
                throw new InvalidDataException($"Conflicting cast for map {id}");
            var placements=room.Monsters.ToList();
            var enemies=room.Enemies.ToList();
            var teams=room.Teams ?? new Dictionary<int,uint>();
            foreach(var p in cast)
            {
                if(p.Length!=5 || p[0] is <=0 or >65535 || !ids.Add(p[0]) || placements.Any(m=>m[0]==p[0])
                    || p[1]<=0 || p[2] is <1 or >100 || p[3] is not (5 or 8) || p[4] is not (0 or 1))
                    throw new InvalidDataException($"Invalid story actor for map {id}");
                int actor=p[0];
                placements.Add(new long[]{actor,p[1],p[2],p[3],0,255});
                bool hostile=p[4]==1;
                teams[actor]=hostile ? 100u : 0u;
                // 2234 waits for one surviving 11502. 2235 moves and destroys
                // the off-screen double at APC index 2 after the real fight.
                bool doubleActor=id==92452 && p[1]==11502 && placements.Count-room.Monsters.Length==3;
                if(hostile && !doubleActor) enemies.Add(actor);
                else StoryExtras.Add((id,(uint)actor));
            }
            rooms[id]=room with { Monsters=placements.ToArray(),Enemies=enemies.ToArray(),Teams=teams };
            StoryCastRooms.Add(id);
        }
    }
}
