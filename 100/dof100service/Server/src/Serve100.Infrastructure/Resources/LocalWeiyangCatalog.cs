using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalWeiyangCatalog
{
    public static LocalWeiyangRules? Load(PvfResourceProvider resources)
    {
        const int budget=1048576;
        try
        {
            var worlds=resources.ReadIndex("worldmap",budget);
            var dungeons=resources.ReadIndex("dungeon",budget);
            var maps=resources.ReadIndex("map",budget);
            var monsters=resources.ReadIndex("monster",budget);
            string text=resources.ReadText(dungeons.Entries[LocalWeiyangRules.Entrance],budget);
            string selector=resources.ReadText(worlds.Entries[LocalWeiyangRules.Gate],budget);
            // The digest pins the maze weights, monster pools, 21 common spawns,
            // entry-only fatigue and solo floor. This is separate from 8720.
            if(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))!=
                "E8D5087743F0C8BBC25F9B2D34F35DE8FD2296339363B9A5E638243B111E2D82"
                ||!selector.Contains("400000187 -1",StringComparison.Ordinal)
                ||new long[]{407001205,407001206,407001208}.Any(code=>!monsters.Entries.ContainsKey(code)))return null;
            string Map(uint id)=>resources.ReadDungeonMapText(maps.Entries[id],budget);
            var mazes=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(5);
            for(int index=0;index<5;index++)
            {
                var definition=LocalDungeonCatalog.ParseDefinition(LocalWeiyangRules.Entrance,text,Map,
                    code=>monsters.Entries.ContainsKey(code),index,mainline:true);
                if(definition is not {MinimumLevel:100,BasisLevel:100,Difficulty:1,Rooms.Length:6,
                        Start:{X:0,Y:1,MapId:400000865,Monsters.Length:0},BossX:3,BossY:1,
                        EntryFatigueCost:4,RoomFatigueCost:0,DisableClearReward:true}
                    ||!definition.Rooms.Any(r=>r is {X:3,Y:1,MapId:400000850,Monsters:[{Code:407000680,Type:3,BlocksRoom:true}]})
                    ||!definition.Rooms.Any(r=>r is {X:1,Y:1,MapId:400000731}))return null;
                foreach(var room in definition.Rooms.Where(r=>r!=definition.Start&&r.MapId!=400000850))
                {
                    var positions=LocalGameplayResourceText.Blocks(Map(room.MapId),"event monster position");
                    if(positions.Length!=1||LocalGameplayResourceText.Integers(positions[0]).Length<18)return null;
                }
                LocalMainlineDungeonCatalog.RequireReachable(definition);
                // Never use an ordinary dungeon's drop/experience pools for a compass.
                mazes.Add(definition with {DisableDrops=true,DisableExperience=true,UsesOrdinaryRewards=false,
                    UsesOrdinaryMonsterDrops=false});
            }
            return new(mazes.MoveToImmutable());
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
        {return null;}
    }
}
