using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Projection of FreshRoot's layout and actor tables. Actor IDs are allocated by the live run.
internal sealed record StoryRoute(ushort Quest,uint Dungeon,int? Maze,uint First,uint Boss,uint Target,uint[][] Maps,uint BattleBoss)
{
    internal bool HasLayer(uint map,uint layer)=>Maps.Any(group=>group[0]==map&&group.Skip(1).Contains(layer));
    internal bool Contains(uint map)=>Maps.Any(group=>group.Contains(map));
}

internal static class StoryRouteTable
{
    private sealed record Data(StoryRoute[] Routes,Dictionary<uint,uint[][]> Casts,Dictionary<uint,uint[]> Companions);
    internal static string Fingerprint {get;private set;} = "";
    private static readonly Data Table=Load();
    private static Data Load()
    {
        using var input=typeof(StoryRouteTable).Assembly.GetManifestResourceStream("StoryRoutes.json")!;
        Fingerprint=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
        input.Position=0;
        return JsonSerializer.Deserialize<Data>(input)!;
    }
    private static readonly ILookup<uint,StoryRoute> ByDungeon=Table.Routes.ToLookup(r=>r.Dungeon);

    internal static StoryRoute? Find(uint id,int maze,ImmutableHashSet<ushort> quests,uint first)
        =>ByDungeon[id].FirstOrDefault(row=>quests.Contains(row.Quest)&&row.First==first
            &&(row.Maze is null||row.Maze==maze));

    // 同一任务可能有两份路线，较短的一份只记到第二层。换层顺序取最完整的那份。
    internal static uint[] Layers(StoryRoute route,uint map)
        =>ByDungeon[route.Dungeon].Where(row=>row.Quest==route.Quest&&row.First==route.First&&row.Maze==route.Maze)
            .SelectMany(row=>row.Maps).Where(group=>group[0]==map).MaxBy(group=>group.Length)?[1..]??[];

    internal static bool BattleTarget(StoryRoute route,uint map)
        =>route.BattleBoss!=0&&Table.Casts.TryGetValue(map,out var cast)
            &&cast.Any(m=>m[0]==route.BattleBoss&&m[1]==3&&m[2]==1);

    internal static bool Friendly(uint map,uint code)
        =>Table.Casts.TryGetValue(map,out var actors)&&actors.Any(m=>m[0]==code&&m[2]==0);

    internal static bool StageActors(uint map)=>Table.Casts.TryGetValue(map,out var rows)&&rows.Length!=0;
    internal static uint[] Companions(uint map)=>Table.Companions.GetValueOrDefault(map)??[];

    internal static uint[]? Presentation(StoryRoute? route,uint dungeon,int maze,uint first,bool unlinked,uint map,uint layer)
    {
        if(route is null&&unlinked&&map==first)
            route=ByDungeon[dungeon].SingleOrDefault(r=>r.First==map&&r.Maze==maze&&r.HasLayer(map,layer));
        if(route is null||route.Target==layer||!route.HasLayer(map,layer)||map!=route.First&&map!=route.Boss
            ||!Table.Casts.TryGetValue(layer,out var cast)||cast.Any(m=>m[1]!=0))return null;
        return cast.Select(m=>m[0]).ToArray();
    }

    internal static bool Matches(uint map,ImmutableArray<LocalDungeonMonster> monsters,out uint[][] cast)
    {
        if(!Table.Casts.TryGetValue(map,out cast!))return false;
        int slot=0;
        foreach(var actor in monsters)
        {
            if(actor.AiScriptIndex.HasValue)continue;
            if(slot>=cast.Length||cast[slot][0]!=actor.Code||cast[slot][1]!=actor.Type)return false;
            slot++;
        }
        return slot==cast.Length;
    }

    internal static LocalDungeonRoom ProjectFriends(StoryRoute route,LocalDungeonRoom room)
    {
        if(!route.Contains(room.MapId)||!Matches(room.MapId,room.Monsters,out var cast))return room;
        var actors=room.Monsters;
        for(int i=0;i<cast.Length;i++)
            if(cast[i][2]==0&&actors[i] is {Type:0,BlocksRoom:false,Dummy:false,AiScriptIndex:null,RidableTeam:null} actor)
                actors=actors.SetItem(i,actor with {StoryFriend=true});
        return actors==room.Monsters?room:room with {Monsters=actors};
    }
}
