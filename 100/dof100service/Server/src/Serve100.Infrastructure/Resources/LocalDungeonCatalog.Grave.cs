using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    /// <summary>亡者峡谷冥灵之塔(100002473)。100cn 的 etc/dungeonetc/towerofgravedungeoninfo.etc
    /// 给出 100 层共用的 12 房塔图(0,11 入口 + 0..10 十层循环 + 0,0 起点)与每层轮换的怪物/品质。
    /// 每层模板仅有占位怪(代码 1)。绑定 100 个阶段，进房时从资源池确定实际怪物。</summary>
    internal static ImmutableArray<LocalDungeonDefinition> BuildGrave(string world,string parameters,
        Func<uint,string> readDungeon,Func<uint,string> readMap,IReadOnlyDictionary<long,string> mapIndex,
        Func<uint,bool> knownMonster,Func<uint,bool> knownAic,LocalGraveRewardTable? rewards=null)
    {
        var selector=ParseSkySelector(world);
        if(selector.Count(row=>row.Dungeon==LocalGraveRules.Dungeon&&row.Quest==-1&&!row.InProgress)!=1)
            throw new InvalidDataException("Grave selector lost its world100 tower entry");
        if(Scalar(parameters,"dungeon index",-1)!=LocalGraveRules.Dungeon
            ||Scalar(parameters,"max stage",-1)!=LocalGraveRules.MaxStage
            ||Scalar(parameters,"stage time",-1)!=LocalGraveRules.Seconds
            ||Scalar(parameters,"start stage balance value",-1)<=0
            ||Scalar(parameters,"start stage balance value",-1)>LocalGraveRules.MaxStage
            ||Scalar(parameters,"reward coin limit",-1)<=0
            ||Scalar(parameters,"bonus stage probability",-1)<0
            ||Scalar(parameters,"bonus stage chance",-1)is <0 or >100
            ||Scalar(parameters,"bonus monster index",0)<=1)
            throw new InvalidDataException("Grave tower parameters changed");
        var monsters=Numbers(Block(parameters,"monster list"));
        if(monsters.Length==0||monsters.Any(monster=>monster<=1)||monsters.Distinct().Count()!=monsters.Length
            ||monsters.Any(monster=>!knownMonster((uint)monster)))
            throw new InvalidDataException("Grave tower monster list is invalid");
        var rankTokens=Matches(Block(parameters,"monster type by stage"),@"(\d+)\s+`([^`]+)`").ToArray();
        if(rankTokens.Length==0)
            throw new InvalidDataException("Grave tower rank cycle is invalid");
        var ranks=rankTokens.Select((row,index)=>
        {
            if(!int.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int number)||number!=index+1)
                throw new InvalidDataException("Grave tower rank cycle is not contiguous");
            return row.Groups[2].Value switch
            {
                "normal"=>(byte)0,
                "named"=>(byte)2,
                "boss"=>(byte)3,
                _=>throw new InvalidDataException("Grave tower rank is unsupported"),
            };
        }).ToArray();
        var upgrades=Numbers(Block(parameters,"floor monster upgrade rate"));
        if(upgrades.Length!=LocalGraveRules.MaxStage*6)
            throw new InvalidDataException("Grave tower upgrade table is incomplete");
        for(int floor=0;floor<LocalGraveRules.MaxStage;floor++)
            if(upgrades[floor*6]!=floor||upgrades[floor*6+1]<0||upgrades[floor*6+2]<0||upgrades[floor*6+3]<0
                ||upgrades[floor*6+4]<0||upgrades[floor*6+5]<0)
                throw new InvalidDataException("Grave tower upgrade row is invalid");
        var stages=Numbers(Block(parameters,"stage reward")).Chunk(2).ToArray();
        if(stages.Length!=LocalGraveRules.MaxStage||stages.Any(row=>row.Length!=2||row[0]<=0||row[1]<=0)
            ||!stages.Select(row=>row[0]).SequenceEqual(Enumerable.Range(1,LocalGraveRules.MaxStage).Select(value=>(long)value)))
            throw new InvalidDataException("Grave tower stage reward table is incomplete");
        var rankRewards=Numbers(Block(parameters,"rank reward")).Chunk(2).ToArray();
        if(rankRewards.Length==0||rankRewards.Any(row=>row.Length!=2||row[0] is <1 or >LocalGraveRules.MaxStage||row[1]<=0)
            ||rankRewards.Select(row=>row[0]).Distinct().Count()!=rankRewards.Length
            ||rankRewards.Zip(rankRewards.Skip(1)).Any(pair=>pair.First[0]>=pair.Second[0]))
            throw new InvalidDataException("Grave tower rank reward table is invalid");
        string bonus=Block(parameters,"bonus reward");
        var bonusProbability=Numbers(Block(bonus,"probability"));
        if(bonusProbability.Length<2||bonusProbability[0]<=0||bonusProbability.Skip(1).Any(item=>item<=0)
            ||bonusProbability.Skip(1).Distinct().Count()!=bonusProbability.Length-1)
            throw new InvalidDataException("Grave tower bonus reward table is invalid");

        string dungeon=readDungeon(LocalGraveRules.Dungeon);
        if(Scalar(dungeon,"minimum required level",-1)!=LocalGraveRules.MinimumLevel
            ||Scalar(dungeon,"basis level",-1)!=135||Scalar(dungeon,"limit party count",-1)!=1
            ||Scalar(dungeon,"designate dungeon difficulty",-1)!=LocalGraveRules.Difficulty
            ||Scalar(dungeon,"coin limit",-1)!=0
            ||!Match(dungeon,@"(?im)^\[dungeon type\]\s*`tower of grave`").Success
            ||!Match(dungeon,@"(?im)^\[no fatigue\]\s*$").Success
            ||!Match(dungeon,@"(?im)^\[disable drop item\]\s*$").Success
            ||Match(dungeon,@"(?im)^\[required item\]").Success)
            throw new InvalidDataException("Grave tower dungeon policy changed");
        var specifications=Matches(Block(dungeon,"map specification"),@"`(map|boss)`\s+(\d+)\s+(\d+)\s+(\d+)").ToArray();
        if(specifications.Length!=12)
            throw new InvalidDataException("Grave tower maze must declare twelve rooms");
        var declaredMaps=new Dictionary<int,long>();
        foreach(var row in specifications)
        {
            string kind=row.Groups[1].Value;int x=int.Parse(row.Groups[2].Value,CultureInfo.InvariantCulture);
            int y=int.Parse(row.Groups[3].Value,CultureInfo.InvariantCulture);long map=long.Parse(row.Groups[4].Value,CultureInfo.InvariantCulture);
            if(x!=0||y is <0 or >11||declaredMaps.ContainsKey(y)||map<=0||map>uint.MaxValue
                ||kind!=(y==0?"boss":"map"))
                throw new InvalidDataException("Grave tower maze coordinate is invalid");
            if(!mapIndex.TryGetValue(map,out var path)||!path.Replace('\\','/').Contains("Tower_Of_Grave",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Grave tower map is not registered under its resource directory");
            declaredMaps.Add(y,map);
        }
        if(specifications.Select(row=>row.Groups[4].Value).Distinct().Count()!=12)
            throw new InvalidDataException("Grave tower maze repeats a map");

        // 模板解析：0..10 层地图的 [monster] 只有一行代码 1 的占位怪，使用首层怪物
        // 替换后交给通用解析器；后续每层在 Bind 阶段按参数表重新绑定怪物与品质。
        string Patched(uint map)
        {
            string text=readMap(map);
            string body=Block(text,"monster",optional:true);
            if(string.IsNullOrWhiteSpace(body))return text;
            var rows=Matches(text,@"(?im)^\[monster\]\s*$").Count();
            if(rows!=1)throw new InvalidDataException("Grave tower map has more than one monster block");
            string row=body.Trim();
            if(!Regex.IsMatch(row,@"^1\s+1\s+0\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+1\s+`\[fixed\]`\s+`\[normal\]`$"))
                throw new InvalidDataException("Grave tower placeholder monster row changed");
            return text.Replace(row,checked((uint)monsters[0]).ToString(CultureInfo.InvariantCulture)+row[1..]);
        }
        var template=ParseDefinition(LocalGraveRules.Dungeon,dungeon,map=>Patched(map),
                knownMonster,mainline:true,knownAic:knownAic)
            ??throw new InvalidDataException("Grave tower maze is absent");
        if(template.Rooms.Length!=12||template.Start.X!=0||template.Start.Y!=11||template.Start.MapId!=(uint)declaredMaps[11]
            ||template.MinimumLevel!=LocalGraveRules.MinimumLevel||template.BasisLevel!=135
            ||template.Difficulty!=LocalGraveRules.Difficulty||template.Rooms.Any(room=>room.CinematicLayer is not null)
            ||template.Start.Monsters.Length!=0
            ||template.Rooms.Where(room=>room.Y!=11).Any(room=>room.Monsters.Length!=1||room.Monsters[0].Code!=monsters[0]
                ||room.Monsters[0].Level!=135||room.Monsters[0].Type!=0||room.Monsters[0].Dummy||!room.Monsters[0].BlocksRoom))
            throw new InvalidDataException("Grave tower template differs from its twelve-room resource");
        var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(LocalGraveRules.MaxStage);
        for(int floor=1;floor<=LocalGraveRules.MaxStage;floor++)
        {
            byte y=floor==LocalGraveRules.MaxStage?(byte)0:checked((byte)(10-(floor-1)%10));
            uint monster=checked((uint)monsters[(floor-1)%monsters.Length]);
            byte rank=ranks[(floor-1)%ranks.Length];
            var rooms=template.Rooms.Select(room=>room.Y==11?room
                :room with {Monsters=ImmutableArray.Create(new LocalDungeonMonster(monster,135,rank))}).ToImmutableArray();
            var start=rooms.Single(room=>room.X==0&&room.Y==y);
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{template.ResourceHash}|grave|{floor}|{monster}|{rank}"))).ToLowerInvariant();
            var bound=template with {Rooms=rooms,Start=start,BossX=start.X,BossY=start.Y,GraveFloor=floor,ResourceHash=hash,
                EntryFatigueCost=0,RoomFatigueCost=0,DisableDrops=true,DisableExperience=true,DisableClearReward=true,
                UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,SelectableDifficulties=[],GraveRewards=rewards};
            LocalMainlineDungeonCatalog.RequireReachable(bound);
            result.Add(bound);
        }
        return result.MoveToImmutable();
    }
    internal static LocalDungeonCatalog ParseGraveResources(string world,string parameters,Func<uint,string> readDungeon,
        Func<uint,string> readMap,IReadOnlyDictionary<long,string> mapIndex,Func<uint,bool> knownMonster,Func<uint,bool> knownAic,LocalGraveRewardTable? rewards=null)
        =>new(null!)
        {_snapshot=new(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,ImmutableDictionary<ushort,SkyBranch>.Empty)
            {Grave=BuildGrave(world,parameters,readDungeon,readMap,mapIndex,knownMonster,knownAic,rewards)}};
}
