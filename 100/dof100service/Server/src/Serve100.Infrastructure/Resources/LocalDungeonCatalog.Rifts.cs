using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private static bool IsTimeRift(uint id)=>id is 7542 or 7527 or 7530 or 7533 or 7539;
    private static bool IsTayberrs(uint id)=>id is 291100320 or 291100322 or 5349;

    // One row is one complete alternative. The last payment (ordinary materials)
    // stays on the dungeon. In particular a normal hell pass replaces invitations
    // but does not waive the additional detection stones in Harlem.
    private sealed class RiftTickets(string freePasses,string detectionStones)
    {
        private readonly long[][] _normal=Numbers(Section(freePasses,"freepass item")).Chunk(4).ToArray();
        private readonly long[][] _hell=Numbers(Section(freePasses,"hell freepass item")).Chunk(2).ToArray();
        private readonly long[][] _cosmo=Numbers(Section(freePasses,"hell cosmo freepass item")).Chunk(4).ToArray();
        private readonly long[][] _legend=Numbers(Section(freePasses,"hell legend freepass item")).Chunk(2).ToArray();
        private readonly long[][] _exceptions=Numbers(Section(freePasses,"hell freepass exception item")).Chunk(2).ToArray();
        private readonly ImmutableArray<uint> _stones=Numbers(Section(detectionStones,"detection stone list"))
            .Select(n=>checked((uint)n)).Distinct().ToImmutableArray();

        public LocalDungeonEntryOptions ForGate(int gate,params long[] groups)
        {
            var passes=_normal.Where(row=>row is [_,_,>0,1]&&row[0]==gate&&(row[1]==-1||groups.Contains(row[1])))
                .Select(row=>new LocalDungeonEntryPass((uint)row[2],1)).ToImmutableArray();
            return new(passes,[]);
        }

        public LocalDungeonEntryOptions Hell(int gate,uint stones)
        {
            var passes=ImmutableArray.CreateBuilder<LocalDungeonEntryPass>();
            if(stones==4)
                foreach(var row in _cosmo.Where(row=>row is [>0,1,-1,0 or 2]).OrderBy(row=>row[3]))
                    passes.Add(new((uint)row[0],1,(uint)row[3]));
            if(stones==2)
                foreach(var row in _legend.Where(row=>row is [>0,1]))passes.Add(new((uint)row[0],1));
            if(IsTimeRiftGate(gate))passes.Add(new(490701702,1));
            foreach(var row in _hell.Where(row=>row is [>0,1]))
                if(!_exceptions.Any(ex=>ex is [_,_]&&ex[0]==gate&&ex[1]==row[0]))
                    passes.Add(new((uint)row[0],1,stones));
            return new(passes.Distinct().ToImmutableArray(),_stones,stones);
        }
        private static bool IsTimeRiftGate(int gate)=>gate is 15 or 17 or 19 or 32 or 39;
    }

    private static ImmutableArray<(LocalDungeonDefinition Dungeon,int Weight)> ParseRift(
        int gate,uint id,string text,RiftTickets tickets,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,Func<uint,bool> knownAic,Func<uint,string?> objectTypes)
    {
        bool tayberrs=IsTayberrs(id),time=IsTimeRift(id),cosmo=id==7191,assault=gate==49&&id is >=7320 and <=7336;
        var material=Numbers(Block(text,"required item",optional:true));
        var extra=Numbers(Section(text,"hell party required item count add",optional:true));
        long invitations=Scalar(text,"hell party required item count",0);
        long slot=Scalar(text,"designate dungeon difficulty",-1);
        if(!(tayberrs&&gate==45&&slot==2&&Block(text,"warriors dungeon").Contains("Tayberrs",StringComparison.OrdinalIgnoreCase)
                &&(id==5349?material is [10158700,6,1]:material is [10158964,1,1])
            ||id==316&&gate==39&&slot==3&&material is [10158964,2,1]
            ||assault&&slot==0&&material is [10161610,10,1]&&text.Contains("Harlem_Assault",StringComparison.OrdinalIgnoreCase)
            ||time&&slot==2&&invitations is >=22 and <=30&&material.Length==0&&Match(text,@"^\[inferno dungeon\]").Success
            ||cosmo&&gate==49&&slot==4&&invitations==40&&extra is [-1,4]&&material.Length==0&&Match(text,@"^\[cosmo dungeon\]").Success))
            throw new InvalidDataException("Mismatched rift admission declaration");
        var options=time||cosmo?tickets.Hell(gate,cosmo?4U:0U):tickets.ForGate(gate,tayberrs?-1:assault?73:46);
        int mazeCount=Matches(text,@"^\[maze info\]").Count();
        var result=ImmutableArray.CreateBuilder<(LocalDungeonDefinition Dungeon,int Weight)>();
        // All six layouts use this same native weighted boss table.
        const string table=@"`boss_selection_probability`\s+2\s+0\s+92689\s+45\s+92690\s+45\s+92697\s+10\b";
        if(cosmo&&(mazeCount!=6||Matches(text,table).Count()!=mazeCount))
            throw new InvalidDataException("Incomplete cosmo boss probability table");
        var choices=cosmo?new[]{(92689,45),(92690,45),(92697,10)}:[(0,1)];
        foreach(var (boss,chance) in choices)
        {
            string source=cosmo?Regex.Replace(text,table,$"`boss` 2 0 {boss}"):text;
            var mazes=Regex.Split(source,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
            for(int index=0;index<mazes.Length;index++)
            {
                var d=ParseDefinition(id,source,readMap,knownMonster,index,true,knownAic,objectTypes)
                    ??throw new InvalidDataException("Missing rift layout");
                LocalMainlineDungeonCatalog.RequireReachable(d);
                if(!d.QuestConnections.IsEmpty||d.MinimumLevel is 0 or >100||!d.Rooms.Any(room=>room.X==d.BossX&&room.Y==d.BossY
                        &&room.Monsters.Any(m=>m.Type==3&&m.BlocksRoom&&!m.Dummy))
                    ||d.Rooms.SelectMany(room=>room.Monsters).Any(m=>m.Level<3||m.Level>100&&!(tayberrs&&m.Level==130)))
                    throw new InvalidDataException("Invalid rift level, quest branch or boss");
                int weight=time?DiscoveredInteger(mazes[index],"maze chance rate")??0:chance;
                if(weight is <=0 or >100000)throw new InvalidDataException("Invalid rift maze probability");
                result.Add((d with
                {
                    DiscoveredOrdinary=true,SelectableDifficulties=[d.Difficulty],ResourceVariant=cosmo?(uint)(result.Count/mazeCount):0,
                    PartyLimit=checked((byte)(DiscoveredInteger(text,"limit party count")??0)),
                    EntryMaterialId=material.Length==0?3330U:(uint)material[0],
                    EntryMaterialCount=material.Length==0?(uint)invitations:(uint)material[1],
                    EntryOptions=options,UsesOrdinaryRewards=d.Difficulty==0,UsesOrdinaryMonsterDrops=!d.DisableDrops
                },weight));
            }
        }
        if(result.Count==0)throw new InvalidDataException("Empty rift layout pool");
        return result.ToImmutable();
    }
}
