using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    /// <summary>100cn dungeon 337 (Spirit Heaven) battle-rush resource.
    /// The 100 map files carry no monster rows; the 5x5 board, monster list,
    /// category counts and timeout come from the boss-rush dungeon/PVF rules.
    /// The seed-dependent cell shuffle is bound per admission in Game.</summary>
    internal static ImmutableArray<LocalDungeonDefinition> BuildSpiritHeaven(string world,string parameters,string dungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster)
    {
        if(!Match(dungeon,@"^\[boss rush dungeon\]").Success
            ||!Section(dungeon,"dungeon type").Contains("boss rush dungeon",StringComparison.Ordinal)
            ||Scalar(dungeon,"limit party count",-1)!=1
            ||!Match(dungeon,@"^\[disable drop item\]").Success
            ||!Match(dungeon,@"^\[no fatigue\]").Success
            ||Scalar(dungeon,"basis level",-1) is <1 or >byte.MaxValue
            ||Scalar(dungeon,"minimum required level",-1) is <1 or >byte.MaxValue)
            throw new InvalidDataException("Spirit Heaven dungeon policy changed");
        var selector=ParseSkySelector(world);
        if(selector.Count(row=>row.Dungeon==LocalSpiritHeavenRules.Dungeon&&row.Quest==-1&&!row.InProgress)!=1)
            throw new InvalidDataException("Spirit Heaven selector is not an ordinary gate row");
        long[] timeout=Numbers(Section(dungeon,"dungeon timeout"));
        if(timeout.Length!=2||timeout[0]<=0||timeout[0]>2_147_483||timeout[1]!=1)
            throw new InvalidDataException("Spirit Heaven timeout policy changed");
        long[] size=Numbers(Section(dungeon,"size"));
        if(!size.SequenceEqual(new long[]{LocalSpiritHeavenRules.GridWidth,LocalSpiritHeavenRules.GridHeight}))
            throw new InvalidDataException("Spirit Heaven board must be 5x5");
        long[] start=Numbers(Block(dungeon,"start map"));
        long[] boss=Numbers(Block(dungeon,"boss map"));
        if(start.Length!=2||boss.Length!=2)throw new InvalidDataException("Spirit Heaven start/boss coordinates are incomplete");
        var flags=Numbers(Section(dungeon,"difficulty level",optional:true));
        if(flags.Length!=5||flags.Any(value=>value is not (0 or 1)))
            throw new InvalidDataException("Spirit Heaven difficulty flags require five native entries");
        var difficulties=Enumerable.Range(0,5).Where(index=>flags[index]==1).Select(index=>(byte)index).ToImmutableArray();
        if(difficulties.IsEmpty)throw new InvalidDataException("Spirit Heaven has no selectable difficulty");

        string greedText=Section(dungeon,"greed");
        var greedToken=Regex.Match(greedText,@"`([^`]*)`",RegexOptions.Singleline|RegexOptions.CultureInvariant);
        string grid=Regex.Replace(greedToken.Success?greedToken.Groups[1].Value:greedText,@"\s","");
        if(grid.Length!=LocalSpiritHeavenRules.CellCount*2||grid.Any(gate=>gate is <'A' or >'P')
            ||grid.Where((gate,index)=>index%2==0).Where((gate,index)=>gate!=grid[index*2+1]).Any())
            throw new InvalidDataException("Spirit Heaven greed gates changed");

        var maps=new Dictionary<(byte X,byte Y),uint>();
        foreach(Match row in Matches(Block(dungeon,"map specification"),@"`map`\s+(\d+)\s+(\d+)\s+(\d+)"))
        {
            int x=checked((int)Number(row.Groups[1].Value)),y=checked((int)Number(row.Groups[2].Value));
            uint map=checked((uint)Number(row.Groups[3].Value));
            if(x>=LocalSpiritHeavenRules.GridWidth||y>=LocalSpiritHeavenRules.GridHeight||!maps.TryAdd((checked((byte)x),checked((byte)y)),map))
                throw new InvalidDataException("Spirit Heaven board map coordinate is invalid");
        }
        if(maps.Count!=LocalSpiritHeavenRules.CellCount)throw new InvalidDataException("Spirit Heaven board requires 25 maps");

        uint[] monsters=Numbers(Block(parameters,"boss list")).Select(value=>checked((uint)value)).ToArray();
        if(monsters.Length!=LocalSpiritHeavenRules.CellCount-1||monsters.Distinct().Count()!=monsters.Length||!monsters.All(knownMonster))
            throw new InvalidDataException("Spirit Heaven boss list is incomplete");
        int bossCount=checked((int)Scalar(parameters,"boss type count",-1)),namedCount=checked((int)Scalar(parameters,"named type count",-1));
        if(bossCount!=4||namedCount!=8||bossCount+namedCount>monsters.Length)
            throw new InvalidDataException("Spirit Heaven category counts changed");
        uint[] passiveNormal=Numbers(Block(parameters,"passive list")).Select(value=>checked((uint)value)).ToArray();
        uint[] passiveHard=Numbers(Block(parameters,"passive list hard")).Select(value=>checked((uint)value)).ToArray();
        if(passiveNormal.Length!=2||passiveHard.Length!=2||passiveNormal.Any(value=>value<=1)||passiveHard.Any(value=>value<=1))
            throw new InvalidDataException("Spirit Heaven passive list changed");
        int[] soulPoints=Numbers(Block(parameters,"soul point")).Select(value=>checked((int)value)).ToArray();
        int[] thresholds=Numbers(Block(parameters,"rank info")).Select(value=>checked((int)value)).ToArray();
        if(soulPoints.Length!=3||soulPoints.Any(value=>value<=0)||thresholds.Length!=4||thresholds.Any(value=>value<=0)
            ||!thresholds.SequenceEqual(thresholds.Distinct().Order()))
            throw new InvalidDataException("Spirit Heaven score or rank resource changed");

        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(world)));
        hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(parameters)));
        hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(dungeon)));
        var rooms=ImmutableArray.CreateBuilder<LocalDungeonRoom>(LocalSpiritHeavenRules.CellCount);
        for(int y=0;y<LocalSpiritHeavenRules.GridHeight;y++)
            for(int x=0;x<LocalSpiritHeavenRules.GridWidth;x++)
            {
                uint map=maps[(checked((byte)x),checked((byte)y))];
                string mapText=readMap(map);
                hash.AppendData(BitConverter.GetBytes(map));
                hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(mapText)));
                rooms.Add(new(checked((byte)x),checked((byte)y),map,ImmutableArray<LocalDungeonMonster>.Empty,
                    checked((byte)(grid[(y*LocalSpiritHeavenRules.GridWidth+x)*2]-'A'))));
            }
        var board=rooms.MoveToImmutable();
        var startRoom=board.SingleOrDefault(room=>room.X==start[0]&&room.Y==start[1])
            ??throw new InvalidDataException("Spirit Heaven start map is outside the board");
        if(board.Any(room=>room.X==boss[0]&&room.Y==boss[1]))
            throw new InvalidDataException("Spirit Heaven boss map must remain outside the board");
        var rules=new LocalSpiritHeaven(checked((uint)timeout[0]),monsters.ToImmutableArray(),bossCount,namedCount,
            passiveNormal.ToImmutableArray(),passiveHard.ToImmutableArray(),soulPoints.ToImmutableArray(),thresholds.ToImmutableArray());
        int minimum=checked((int)Scalar(dungeon,"minimum required level",-1)),basis=checked((int)Scalar(dungeon,"basis level",-1));
        var definition=new LocalDungeonDefinition(LocalSpiritHeavenRules.Dungeon,checked((byte)minimum),0,checked((byte)boss[0]),checked((byte)boss[1]),startRoom)
        {
            Rooms=board,BasisLevel=checked((byte)basis),SpiritHeaven=rules,
            SelectableDifficulties=difficulties,DisableDrops=true,DisableClearReward=true,DisableExperience=true,
            UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,ExperienceMultiplier=0,
            EntryFatigueCost=0,RoomFatigueCost=0,EntryTicketCount=0,
            ResourceHash=Convert.ToHexString(hash.GetHashAndReset())
        };
        LocalMainlineDungeonCatalog.RequireReachable(definition);
        return [definition];
    }

    internal static LocalDungeonCatalog ParseSpiritHeavenResources(string world,string parameters,string dungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster)=>new(null!)
    {
        _snapshot=new(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,ImmutableDictionary<ushort,SkyBranch>.Empty)
            {SpiritHeaven=BuildSpiritHeaven(world,parameters,dungeon,readMap,knownMonster)}
    };
}
