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
            var floorOne=LocalWeiyangDropCatalog.Load(resources);
            var dungeons=resources.ReadIndex("dungeon",budget);
            var maps=resources.ReadIndex("map",budget);
            var monsters=resources.ReadIndex("monster",budget);
            string selector=resources.ReadText(worlds.Entries[LocalWeiyangRules.Gate],budget);
            string Map(uint id)=>resources.ReadDungeonMapText(maps.Entries[id],budget);
            // Each solo ticket pins its own five mazes, 89/5/3/2/1 weights, common pool and boss.
            ImmutableArray<LocalDungeonDefinition> Read(uint id,string hash,uint start,uint bossMap,uint boss)
            {
                string text=resources.ReadText(dungeons.Entries[id],budget);
                if(!selector.Contains($"{id} -1",StringComparison.Ordinal)
                    ||!Serve100.Game.ResourcePins.Matches(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),hash,"weiyang-dungeon#"+id)
                    ||LocalWeiyangRules.CommonMonsters(id).Any(code=>!monsters.Entries.ContainsKey(code)))
                    throw new InvalidDataException($"Unexpected Weiyang resource {id}");
                var mazes=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(5);
                for(int index=0;index<5;index++)
                {
                    var definition=LocalDungeonCatalog.ParseDefinition(id,text,Map,
                        code=>monsters.Entries.ContainsKey(code),index,mainline:true);
                    if(definition is not {MinimumLevel:100,BasisLevel:100,Difficulty:1,Rooms.Length:>=6 and <=8,
                            Start:{X:0,Y:1,Monsters.Length:0},BossY:1,EntryFatigueCost:4,RoomFatigueCost:0,DisableClearReward:true}
                        ||definition.Start.MapId!=start
                        ||!definition.Rooms.Any(r=>r.X==definition.BossX&&r.Y==definition.BossY&&r.MapId==bossMap
                            &&r.Monsters is [{Type:3,BlocksRoom:true} monster]&&monster.Code==boss))
                        throw new InvalidDataException($"Unexpected Weiyang rooms {id}/{index}");
                    foreach(var room in definition.Rooms.Where(r=>r!=definition.Start&&r.MapId!=bossMap))
                    {
                        var positions=LocalGameplayResourceText.Blocks(Map(room.MapId),"event monster position");
                        if(positions.Length!=1||LocalGameplayResourceText.Integers(positions[0]).Length<18)
                            throw new InvalidDataException($"Missing Weiyang population cells {room.MapId}");
                    }
                    LocalMainlineDungeonCatalog.RequireReachable(definition);
                    mazes.Add(definition with {DisableDrops=true,DisableExperience=true,UsesOrdinaryRewards=false,
                        UsesOrdinaryMonsterDrops=false,WeiyangDrops=id<=400000204?floorOne:null});
                }
                return mazes.MoveToImmutable();
            }
            var bound=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<LocalDungeonDefinition>>();
            bound[490015177]=Read(400000189,"56350E373219D53F9D9DEE2A2AB31794C56B7AA0263C56B7F87AB0BB608F2FB3",400000865,400000850,407000680);
            bound[490015182]=Read(400000194,"132DBA84A661B184D1FD2AE3F6266FBDDD53599C5EFD36790BFE3EE22CB9B8E4",400000866,400000854,407000681);
            bound[490015187]=Read(400000199,"FF69D0BB3E81B4F2AFB57AB052EECE624D1F2D133CE42DE150A4BD76E1E97666",400000867,400000859,407000682);
            bound[490015192]=Read(400000204,"FEC825BD6676AD4038E4A9647B161617DAAB17B13BD77505DBBC4C031BF42704",400000868,400000862,407000679);
            bound[490015200]=Read(400000212,"3E0FDD9482702C21FAD526D282EA182843111B8718794B359C9E2E43A7565E9E",400000866,400000854,407000681);
            bound[490015207]=Read(400000219,"9632A326DB7A9A54160AF4B52BE316D846F2E3CAE4E2B339580851067387DF39",400000867,400000859,407000682);
            return new(Read(LocalWeiyangRules.Entrance,"E8D5087743F0C8BBC25F9B2D34F35DE8FD2296339363B9A5E638243B111E2D82",
                400000865,400000850,407000680)){BoundMazes=bound.ToImmutable()};
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
        {return null;}
    }
}
