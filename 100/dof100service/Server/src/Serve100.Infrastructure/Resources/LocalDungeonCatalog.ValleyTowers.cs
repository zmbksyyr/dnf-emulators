using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>亡者峡谷 gate100：眩惑随机楼层及祭坛逐波出怪表均由本版 PVF 构造。</summary>
public sealed partial class LocalDungeonCatalog
{
    internal static (ImmutableArray<LocalDungeonDefinition> Enterable, ImmutableArray<LocalValleyTowerEntry> Directory) BuildValleyTowers(
        string world, string dazzlementEtc, ResourceIndex maps, Func<uint, string> readDungeon, Func<uint, string> readMap,
        Func<uint, bool> knownMonster)
    {
        long[] rows = Numbers(Block(world, "dungeon").Split("[in progress]", StringSplitOptions.None)[0]);
        var ordinary = rows.Chunk(2).Where(row => row.Length == 2 && row[1] == -1).Select(row => row[0]).ToHashSet();
        var directory = ImmutableArray.CreateBuilder<LocalValleyTowerEntry>();
        var enterable = ImmutableArray.CreateBuilder<LocalDungeonDefinition>();

        if (ordinary.Contains(LocalValleyTowerRules.Dazzlement))
        {
            var dazzle = BuildDazzlement(dazzlementEtc, maps, readDungeon, readMap, knownMonster);
            enterable.Add(dazzle.Definition);
            directory.Add(dazzle.Entry);
        }
        foreach(uint id in new[]{LocalValleyTowerRules.EndlessAltar,LocalValleyTowerRules.UltimateAltar})
        {
            if(!ordinary.Contains(id))continue;
            var altar=BuildAltar(id,readDungeon,readMap);
            enterable.Add(altar.Definition);
            directory.Add(altar.Entry);
        }

        return (enterable.ToImmutable(), directory.ToImmutable());
    }

    private static (LocalDungeonDefinition Definition, LocalValleyTowerEntry Entry) BuildDazzlement(string etc, ResourceIndex maps,
        Func<uint, string> readDungeon, Func<uint, string> readMap, Func<uint, bool> knownMonster)
    {
        if (Scalar(etc, "max layer", -1) != 7 || Scalar(etc, "base layer dungeon index", -1) != LocalValleyTowerRules.Dazzlement)
            throw new InvalidDataException("Dazzlement parameter lost its seven-layer base tower");
        var listed = Numbers(Block(etc, "dungeon list")).Chunk(3).ToArray();
        if (listed.Any(row => row.Length != 3 || row[0] <= 0 || row[2] <= 0))
            throw new InvalidDataException("Dazzlement variant table has an invalid row");
        if (listed.Count(row => row[0] == LocalValleyTowerRules.Dazzlement && row[1] == 0) != 1
            || listed.Any(row => row[1] is < 0 or > 2))
            throw new InvalidDataException("Dazzlement base variant is not a normal-weight tower entry");
        var allowed = listed.Select(row => row[0]).ToHashSet();

        // 所有 TowerOfDazzlement map 都通过 [dungeon] 声明它服务的变体,[greed] 决定房间格。
        // 与参考实现相同,登记 map 必须反向绑定到 dungeon list 中的某个变体。
        var bound = new Dictionary<long, List<(uint Map, string Greed)>>();
        foreach (var pair in maps.Entries.OrderBy(pair => pair.Key))
        {
            if (!pair.Value.Replace('\\', '/').Contains("towerofdazzlement/", StringComparison.OrdinalIgnoreCase)) continue;
            string mapText = readMap(checked((uint)pair.Key));
            long[] ids = Numbers(Section(mapText, "dungeon", optional: true));
            if (ids.Length != 1 || !allowed.Contains(ids[0]))
                throw new InvalidDataException("Dazzlement map is not bound to one listed variant");
            string greed = Regex.Replace(Section(mapText, "greed", optional: true), @"[\s`,]", "");
            if (!bound.TryGetValue(ids[0], out var list)) bound[ids[0]] = list = [];
            list.Add((checked((uint)pair.Key), greed));
        }

        if(Scalar(etc,"basic reward item index",-1)!=LocalDazzlement.Material
            ||Scalar(etc,"open slot key item index",-1)!=LocalDazzlement.Key
            ||!Numbers(Block(etc,"open reward slot")).SequenceEqual(new long[]{3,1,5,2,7,3}))
            throw new InvalidDataException("眩惑之塔奖励槽位表不匹配");
        var basic=Numbers(Block(etc,"basic reward drop count")).Chunk(2)
            .Select(r=>new LocalDazzlementDrop(LocalDazzlement.Material,checked((int)r[1]),checked((uint)r[0]))).ToImmutableArray();
        var pools=Regex.Matches(etc,@"(?is)\[drop list\](.*?)\[/drop list\]")
            .Select(m=>Numbers(m.Groups[1].Value)).ToDictionary(r=>r[0],r=>(Draws:checked((int)r[1]),
                Items:r.Skip(2).Chunk(3).Select(v=>new LocalDazzlementDrop(checked((uint)v[0]),checked((int)v[1]),checked((uint)v[2]))).ToImmutableArray()));
        var floors=ImmutableArray.CreateBuilder<LocalDazzlementFloor>();
        foreach(var row in listed)
        {
            uint variant=checked((uint)row[0]);
            var rooms=bound[variant];
            var start=rooms.Single(m=>m.Greed=="BBBB").Map;
            string text=readDungeon(variant);
            // 中等变体只有一个格子，既是起点又是领主房。困难 7703 的领主是地图 APC。
            string spec=rooms.Count==1?$"`boss` 0 0 {start}":$"`map` 0 0 {start} `boss` 1 0 {rooms.Single(m=>m.Greed=="EEEE").Map}";
            var composed=text.Replace("[start map]","[map specification]\n"+spec+"\n[/map specification]\n[start map]",StringComparison.Ordinal);
            var parsed=ParseDefinition(variant,composed,readMap,knownMonster,knownAic:code=>code==1250)
                ??throw new InvalidDataException($"眩惑之塔无法构建变体 {variant}");
            if(parsed.MinimumLevel!=95||Scalar(text,"limit party count",-1)!=1||parsed.Rooms.Length!=rooms.Count||
                !parsed.Rooms.Single(parsed.IsBossRoom).Monsters.Any(m=>m.Type==3))
                throw new InvalidDataException($"眩惑之塔变体 {variant} 缺少领主或准入不符");
            var ready=parsed.Rooms.Select(room=>parsed.IsBossRoom(room)
                ?room with {Monsters=room.Monsters.Select(m=>m with {BlocksRoom=m.Type==3}).ToImmutableArray()}:room).ToImmutableArray();
            var floor=parsed with {Start=ready.Single(r=>r.MapId==start),Rooms=ready,PartyLimit=1,
                EntryFatigueCost=0,RoomFatigueCost=0,DisableDrops=true,DisableClearReward=true,DisableExperience=true,
                UsesOrdinaryMonsterDrops=false,UsesOrdinaryRewards=false};
            LocalMainlineDungeonCatalog.RequireReachable(floor);
            var pool=pools[row[1]];
            floors.Add(new(floor,checked((int)row[2]),pool.Draws,pool.Items));
        }
        var lobby=floors.Single(f=>f.Dungeon.Id==LocalValleyTowerRules.Dazzlement).Dungeon with {Dazzlement=new(basic,floors.ToImmutable())};
        return (lobby,new(lobby.Id,LocalValleyTowerKind.Dazzlement,DazzlementName(readDungeon(lobby.Id)),lobby.MinimumLevel,lobby.BasisLevel,
            lobby.Rooms.OrderBy(r=>r.X).Select(r=>r.MapId).ToImmutableArray(),LocalValleyTowerRules.DazzlementIssue));
    }

    private static string DazzlementName(string text)
    {
        string name = Section(text, "name").Trim().Trim('`').Trim();
        if (name.Length == 0) throw new InvalidDataException("Dazzlement has no native display name");
        return name;
    }

    private static (LocalDungeonDefinition Definition,LocalValleyTowerEntry Entry) BuildAltar(
        uint id,Func<uint,string> readDungeon,Func<uint,string> readMap)
    {
        string d=readDungeon(id);
        bool ultimate=id==LocalValleyTowerRules.UltimateAltar;
        byte minimum=checked((byte)Scalar(d,"minimum required level",-1)),basis=checked((byte)Scalar(d,"basis level",-1));
        if(Scalar(d,"blood max round",-1)!=(ultimate?7:15)||Scalar(d,"blood dungeon",-1)!=(ultimate?2:1)
            ||!d.Contains("[no fatigue]",StringComparison.Ordinal))throw new InvalidDataException($"Invalid altar {id}");
        // 无尽首末房由地图绑定，中间房才在 dgn 的 map specification 里列出。
        uint[] ids=ultimate?[17030u]:[16348u,16349,16350,16351,16352,16353,16354];
        var maps=ImmutableArray.CreateBuilder<LocalDungeonRoom>();
        using var source=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        source.AppendData(System.Text.Encoding.UTF8.GetBytes(d));
        for(int i=0;i<ids.Length;i++)
        {
            var text=readMap(ids[i]);
            source.AppendData(System.Text.Encoding.UTF8.GetBytes(text));
            maps.Add(AltarRoom(ids[i],(byte)(i/3),basis,text,ultimate));
        }
        var definition=new LocalDungeonDefinition(id,minimum,0,ultimate?(byte)0:(byte)2,0,maps[0])
        {
            BasisLevel=basis,AltarMaps=maps.ToImmutable(),Rooms=[maps[0]],EntryFatigueCost=0,RoomFatigueCost=0,
            DisableClearReward=true,DisableExperience=true,UsesOrdinaryRewards=false,
            ResourceHash=Convert.ToHexString(source.GetHashAndReset())
        };
        return (LocalAltarRules.Bind(definition,0),new(id,ultimate?LocalValleyTowerKind.UltimateAltar:LocalValleyTowerKind.EndlessAltar,
            DazzlementName(d),minimum,basis,[..ids],""));
    }

    private static LocalDungeonRoom AltarRoom(uint map,byte x,byte level,string text,bool ultimate)
    {
        string prefix=ultimate?"ultimate":"blood";
        var actors=Numbers(Block(text,prefix+" monster")).Chunk(10).ToArray();
        var phases=Block(text,prefix+" phase time").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        var monsters=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
        var spawns=ImmutableArray.CreateBuilder<LocalAltarSpawn>();
        int lastRound=-1,lastTime=0;
        var times=new Dictionary<int,int>();
        foreach(var row in phases.Chunk(ultimate?7:6))
        {
            int round=int.Parse(row[0],CultureInfo.InvariantCulture),group=int.Parse(row[4],CultureInfo.InvariantCulture);
            byte index=byte.Parse(row[1],CultureInfo.InvariantCulture);
            var actor=actors[index];
            if(round!=lastRound){lastRound=round;lastTime=0;times.Clear();}
            if(!times.TryGetValue(group,out int time))
                times[group]=time=lastTime=checked(lastTime+int.Parse(row[2],CultureInfo.InvariantCulture));
            byte choice=ultimate&&round is >=1 and <=5?row[6]=="`A`"?(byte)1:(byte)2:(byte)0;
            for(int n=0;n<actor[9];n++)
            {
                checked
                {
                    monsters.Add(new((uint)actor[0],level,(byte)actor[1]));
                    spawns.Add(new((byte)(x*5+round),choice,index,(ushort)(time+n*actor[6]),
                        (ushort)actor[2],(ushort)actor[3],(ushort)actor[4]));
                }
            }
        }
        if(!spawns.Select(s=>(int)s.Round).Distinct().SequenceEqual(Enumerable.Range(x*5,ultimate?7:5)))
            throw new InvalidDataException($"Incomplete altar waves: {map}");
        return new(x,0,map,monsters.ToImmutable()){AltarSpawns=spawns.ToImmutable()};
    }

    internal static LocalDungeonCatalog ParseValleyTowerResources(string world, string etc, ResourceIndex maps,
        Func<uint, string> readDungeon, Func<uint, string> readMap, Func<uint, bool> knownMonster)
    {
        var built = BuildValleyTowers(world, etc, maps, readDungeon, readMap, knownMonster);
        return new(null!)
        {
            _snapshot = new(ImmutableDictionary<uint, ImmutableArray<LocalDungeonDefinition>>.Empty, ImmutableDictionary<ushort, SkyBranch>.Empty)
            { ValleyTower = built.Enterable, ValleyDirectory = built.Directory },
        };
    }
}
