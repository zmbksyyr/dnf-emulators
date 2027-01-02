using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private const ushort WatcherQuest=LocalWisdomRules.WatcherQuest;
    private static bool WatcherAllowed(LocalCharacter character)=>character.Gameplay.Initialized&&character.Level>=100
        &&LocalWisdomRules.WatcherUnlocked(character);
    // 在当前副本的迷宫内按 PVF [maze chance rate] 权重抽一条，由本局种子决定。
    internal static LocalDungeonDefinition SelectWatcher(ImmutableArray<(uint Weight,LocalDungeonDefinition Dungeon)> mazes,uint seed)
    {
        ulong draw=BitConverter.ToUInt64(SHA256.HashData(Encoding.UTF8.GetBytes("Watcher/maze/"+seed)))%(ulong)mazes.Sum(row=>(long)row.Weight);
        foreach(var row in mazes){if(draw<row.Weight)return row.Dungeon;draw-=row.Weight;}
        throw new InvalidDataException("Watcher maze weights are inconsistent");
    }
    internal static ImmutableArray<(uint Weight,LocalDungeonDefinition Dungeon)> BuildWatcher(uint id,string world,string dungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,string equipmentHash,string freePasses,GuidanceMaterials materials,string gauge)
    {
        var cap=checked((int)Scalar(gauge,"watcher gauge max",0));
        var values=Numbers(Section(gauge,"watcher gauge earning value"));
        if(cap<=0||values.Length==0||values.Length%2!=0||values.Any(v=>v<=0))
            throw new InvalidDataException("Invalid Watcher gauge rewards");
        var points=values.Chunk(2).ToImmutableDictionary(row=>checked((uint)row[0]),row=>checked((int)row[1]));
        bool end=id==LocalWisdomRules.EndGuide;
        int charge=end?checked((int)Scalar(gauge,"watcher gauge required",0)):0;
        var epicMaps=Numbers(Section(gauge,"certain epic drop boss map index"));
        uint marker=end?LocalWisdomRules.EndGuideMarker:LocalWisdomRules.WatcherMarker;
        var selector=ParseSkySelector(world).Where(row=>row.Dungeon==id).ToArray();
        long[] cost=Numbers(Section(dungeon,"hell party required item count add"));
        if(selector.Length!=1||selector[0].InProgress||selector[0].Quest!=WatcherQuest||cost is not [-2,>0]
            ||end&&(charge<=0||charge>cap)
            ||!Numbers(Section(dungeon,"difficulty level")).SequenceEqual(new long[]{1,0,0,0,0})
            ||Scalar(dungeon,"minimum required level",0)!=100||!Match(dungeon,@"^\[disable clear reward\]").Success)
            throw new InvalidDataException("Watcher qualification, entry cost or result policy differs from its PVF source");
        // 每行为 副本、通行证、是否进图不消失；无限通行证排在前面，先用它。
        var passes=Numbers(Section(freePasses,"watcher of crack freepass item")).Chunk(3).Where(row=>row[0]==id)
            .OrderByDescending(row=>row[2]).Select(row=>new LocalWisdomPass(checked((uint)row[1]),row[2]==1?0U:1U)).ToImmutableArray();
        var stones=end?materials.EndGuide:materials.Watcher;
        if(passes.Any(p=>stones.Contains(p.Item)))throw new InvalidDataException("Watcher stone is also listed as a pass");
        var mazes=Regex.Split(dungeon,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
        var result=ImmutableArray.CreateBuilder<(uint,LocalDungeonDefinition)>();
        for(int maze=0;maze<mazes.Length;maze++)
        {
            var definition=ParseDefinition(id,dungeon,readMap,knownMonster,maze,mainline:true)
                ??throw new InvalidDataException("Watcher maze is absent");
            // 保留原始下标：后续波次由客户端按 [monster create trigger] 的行号放出来。
            var rooms=definition.Rooms.Select(room=>room with {Monsters=room.Monsters.Select(monster=>
                monster.Code==marker?monster with {Dummy=true,BlocksRoom=false}:monster).ToImmutableArray()}).ToImmutableArray();
            var boss=rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
            if(boss.Monsters.Count(monster=>LocalWisdomRules.IsWatcherBoss(definition,monster))!=1||end!=epicMaps.Contains((long)boss.MapId))
                throw new InvalidDataException("Watcher maze lacks its single boss");
            string source=definition.ResourceHash+"\n"+equipmentHash+"\n"+materials.Hash+"\n"+gauge;
            result.Add((checked((uint)Scalar(mazes[maze],"maze chance rate",0)),definition with {Rooms=rooms,
                WatcherPoints=end?ImmutableDictionary<uint,int>.Empty:points,WatcherCap=cap,WatcherGaugeCost=charge,
                Start=rooms.Single(room=>room.X==definition.Start.X&&room.Y==definition.Start.Y),
                EntryTicketCount=checked((uint)cost[1]),WisdomPasses=passes,WisdomStones=stones,
                ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))}));
        }
        return result.ToImmutable();
    }
}
