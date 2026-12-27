using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private ImmutableArray<LocalDungeonDefinition> ReadSirocoChallenge(string world,string config,string sequences,
        Func<uint,string> readDungeon,Func<uint,string> readMap,Func<uint,bool> monster,Func<uint,bool> aic,Func<uint,string?> objectType)
    {
        var ids=ParseSkySelector(world).Where(r=>r.Quest==-1&&!r.InProgress).Select(r=>r.Dungeon).Distinct().ToArray();
        var sequence=Match(sequences,@"^\[sequential dungeon\]\s+194\s+(.*?)^\[/sequential dungeon\]");
        if(!sequence.Success||!ids.SequenceEqual(LocalSirocoChallenge.Ids)
            ||Scalar(config,"limit daily enter count",0)!=1||Scalar(config,"limit weekly enter count",0)!=LocalSirocoChallenge.Weekly
            ||Scalar(config,"limit level",0)!=100||Scalar(config,"need fatigue",0)!=LocalSirocoChallenge.Fatigue
            ||Scalar(config,"limit anti evil",0)!=LocalSirocoChallenge.Fame
            ||Scalar(config,"account character limit",0)!=LocalSirocoChallenge.Characters
            ||Numbers(Section(config,"waiting area")) is not [40,8,78,225]
            ||Numbers(Section(config,"returning area")) is not [40,3,925,158])
            throw new InvalidDataException("Siroco challenge admission differs from the world selector");
        var branches=Numbers(Block(sequence.Value,"branched dungeon index check"));
        long[] expected=[9,1,..ids.Select(id=>(long)id),2,..ids.Select(id=>(long)id)];
        if(!branches.SequenceEqual(expected)||Numbers(Block(sequence.Value,"rewardable dungeon index")) is not [LocalSirocoChallenge.Last])
            throw new InvalidDataException("Siroco challenge progression differs from the nine-stage route");
        var targets=Numbers(Block(sequence.Value,"monster index check")).ToHashSet();
        string table=Block(sequence.Value,"clear reward item");
        var rows=Numbers(table).Chunk(3).ToArray();
        if(rows.Length!=5||rows.Any(row=>row is not [>0,>=10319568 and <=10319572,0 or 1])
            ||rows.Select(row=>row[1]).Distinct().Count()!=5||rows.Sum(row=>row[0])!=10000)
            throw new InvalidDataException("Incomplete Siroco challenge rewards");
        var pool=ReadRaidBoosters(table,rows.Select(row=>((int)row[1],(int)row[0])),challenge:true);
        var reward=new LocalRaidRewards(LocalSirocoChallenge.Last,pool.Hash,pool.Boxes);
        var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(ids.Length);
        foreach(uint id in ids)
        {
            string text=readDungeon(id);
            // These nine DGN files declare one inline grid, with no [maze info] wrapper.
            var grid=Match(text,@"^\[size\]");
            if(!grid.Success||Match(text,@"^\[maze info\]").Success||!Match(text,@"^\[challenge siroco dungeon\]").Success
                ||!Match(text,@"^\[no fatigue\]").Success||Scalar(text,"limit party count",0)!=1
                ||Scalar(text,"limit time",0)!=LocalSirocoChallenge.LimitSeconds||Scalar(text,"coin limit",0)!=LocalSirocoChallenge.Coins)
                throw new InvalidDataException($"Invalid challenge stage {id}");
            var parsed=ParseDefinition(id,text.Insert(grid.Index,"[maze info]\n"),readMap,monster,0,true,aic,objectType);
            if(parsed is not {MinimumLevel:100,BasisLevel:135,Difficulty:2,DisableClearReward:true,QuestConnections.IsEmpty:true}
                ||parsed.Rooms.Single(r=>r.X==parsed.BossX&&r.Y==parsed.BossY).Monsters
                    is not [{Type:3,Dummy:false,BlocksRoom:true,Code:var boss}]||!targets.Contains(boss))
                throw new InvalidDataException($"Missing Siroco challenge boss for {id}");
            LocalMainlineDungeonCatalog.RequireReachable(parsed);
            result.Add(parsed with {EntryFatigueCost=0,RoomFatigueCost=0,PartyLimit=1,SelectableDifficulties=[2],
                SirocoRewards=id==LocalSirocoChallenge.Last?reward:null,
                DisableExperience=true,DisableDrops=true,UsesOrdinaryRewards=false,ExperienceMultiplier=0});
        }
        return result.MoveToImmutable();
    }
}
