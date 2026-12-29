#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;
using static DNF115CN.Game.Protocol.PvfAzureMainCatalog;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] Single entrant, extended fifteen-floor table. Floor 8's authored hunt is in
// the penultimate map, not its empty cinematic. No invented second copy or reward-UI dungeon.
public sealed class PvfFeatExpedition : IStagedSoloCatalog
{
    public const ushort Unlock=22600;
    public const string BasePath="contents/2025/memoryoffeat/etc/main.cos";
    public const string RulesPath="contents/2026/memoryoffeat2/etc/main.cos";
    public string StorageKey=>"memory-of-feat";
    public uint StartContent=>30;
    public int ChannelType=>100;
    public byte PartyMode=>32;
    public int Dungeon=>100004196;
    public int CounterDungeon=>Dungeon;
    public int MinimumLevel=>115;
    public int Fatigue=>0;
    public int TimeLimitSeconds=>durations.Sum();
    public int StartSeconds=>3;
    // [SERVER_POLICY] No PVF entry cap. Practice remains available, but the same week's
    // first full completion is the only one allowed to consume the milestone award.
    public int WeeklyEntries=>0;
    public int WeeklyRewards=>1;
    public int SoloCoins=>0;
    public int Boss=>checked((int)objectives[^1][^1]);
    public int DisconnectSeconds=>300;
    public uint MinimumFame {get;}
    public PvfLegionCatalog.Area Recruiting {get;}=new(208,1,600,250);
    public PvfLegionCatalog.Area Waiting=>Recruiting;
    public Maze[] Mazes {get;}
    public Kraken[] Krakens=>Array.Empty<Kraken>();
    public string RulesHash {get;}
    private readonly QuestAdventureProfile[] stages;
    private readonly int[] starts,ends,durations;
    private readonly uint[][] objectives;
    private readonly PvfContentRewardRecipe.Selection[] prizes;
    private readonly QuestAdventureProfile combined;
    public int StageCount=>stages.Length;
    public int ActorCount { get; }
    public Maze SelectMaze(Random random)=>Mazes[0];
    public QuestAdventureProfile Scene(int maze)=>maze==0 ? combined : throw Invalid("maze");
    public int FirstRoom(int maze,int phase)=>maze==0 && (uint)phase<StageCount ? starts[phase] : throw Invalid("phase");
    public int PhaseOf(int maze,int room)=>(uint)room<Scene(maze).Rooms.Length ? Array.FindIndex(ends,limit=>room<limit) : throw Invalid("room");
    public QuestAdventureProfile Project(int maze,int room)=>stages[PhaseOf(maze,room)] with {Rooms=combined.Rooms,Graph=true,DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true};
    public int Destination(int maze,int room,int x,int y)
    {
        int phase=PhaseOf(maze,room);
        return Array.FindIndex(combined.Rooms,starts[phase],ends[phase]-starts[phase],r=>r.Map.Prefix[0]==x && r.Map.Prefix[1]==y);
    }
    public int Seconds(int phase)=>durations[phase];
    public uint Hunt(int phase)=>objectives[phase][^1];
    public bool HasObjectives(int phase,IEnumerable<uint> defeated)=>objectives[phase].All(defeated.ToHashSet().Contains);
    public PvfContentRewardRecipe.Selection[] FullClear()=>prizes.ToArray();
    private static InvalidDataException Invalid(string field)=>new("Memory of Feat: "+field);
    public PvfFeatExpedition(PvfGameContent live,PvfAdventureEnvelope envelope)
    {
        var control=live.Source.Read(RulesPath);var common=live.Source.Read(BasePath);var sp=live.GetPvfSpecialChannels();
        if(!sp.Entries.TryGetValue(ChannelType,out var entry) || entry.MinimumLevel!=MinimumLevel ||
           !sp.ChannelMinimumFame.TryGetValue(ChannelType,out var fame) || fame!=33992)throw Invalid("channel");
        MinimumFame=fame;
        foreach(var part in new[]{common,control})
        {
            int Read(string key)=>PvfSpecialFields.Integer(part,key);
            if(Read("member limit for client")!=4 || Read("need fatigue")!=Fatigue || Read("need quest party join")!=Unlock ||
               Read("start time")!=StartSeconds || Read("disconnect wait time")!=DisconnectSeconds ||
               !PvfSpecialFields.Integers(part,"recruiting area").SequenceEqual(new[]{208,1,600,250}) ||
               !PvfSpecialFields.Integers(part,"party waiting area").SequenceEqual(new[]{208,1,600,250}))throw Invalid("common gates");
        }
        var keys=PvfSpecialFields.Integers(control,"dungeon list");var limits=PvfSpecialFields.Integers(control,"limit info").Chunk(2).ToArray();
        if(!keys.SequenceEqual(Enumerable.Range(Dungeon,10).Concat(Enumerable.Range(100004735,5))) ||
           !PvfSpecialFields.Integers(common,"dungeon list").SequenceEqual(keys.Take(10)) || limits.Length!=keys.Length ||
           limits.Where((q,n)=>q.Length!=2 || q[0]!=(n==14?360:240)||q[1]!=20).Any())throw Invalid("floors or limits");
        durations=limits.Select(x=>x[0]).ToArray();
        var reward=PvfSpecialFields.Blocks(control,"reward info").Single();var rows=PvfSpecialFields.Blocks(reward,"info").ToArray();
        if(rows.Length!=keys.Length)throw Invalid("floor reward table");
        var items=new Dictionary<uint,uint>();var paths=live.Documents.Index("dungeon");
        var builder=new PvfAdventureBuilder(live,new PvfAdventureTemplates(envelope,envelope,new Dictionary<string,int[]>()));
        stages=new QuestAdventureProfile[keys.Length];starts=new int[keys.Length];ends=new int[keys.Length];objectives=new uint[keys.Length][];
        var all=new List<QuestAdventureRoom>();var hashes=new List<string>();
        for(int i=0;i<keys.Length;i++)
        {
            int key=keys[i];var row=rows[i];var path=paths[key];var script=live.Source.Read(path);
            if(!path.StartsWith(i<10?"contents/2025/memoryoffeat/dungeon/":"contents/2026/memoryoffeat2/dungeon/",StringComparison.OrdinalIgnoreCase) ||
               PvfSpecialFields.Integer(script,"minimum required level")!=MinimumLevel || PvfSpecialFields.Integer(row,"level")!=i+1 ||
               PvfSpecialFields.Integer(row,"score")!=(i+1)*1000000 || PvfSpecialFields.Integer(row,"dungeon index")!=key)throw Invalid("floor identity");
            hashes.Add(live.Source.ScriptSha256(path));var targets=PvfSpecialFields.Integers(row,"boss monster index");
            if(targets.Length is <1 or >2 || !PvfSpecialFields.Integers(script,"hunt boss").SequenceEqual(new[]{targets[^1],1}))throw Invalid("hunt");
            objectives[i]=targets.Select(x=>checked((uint)x)).ToArray();
            var milestones=PvfSpecialFields.Integers(row,"rewards").Chunk(5).ToArray();if(milestones.Length!=10)throw Invalid("milestones");
            for(int n=0;n<10;n++)
            {
                var part=milestones[n];int perMonster=10/targets.Length;
                if(part.Length!=5 || part[0]!=(n+1)*10 || part[1]!=targets[n/perMonster] || part[2]!=(n%perMonster+1)*100/perMonster ||
                   part[3]!=(i<10?10401446:10417778) || part[4]<=0)throw Invalid("milestone row");
                uint id=checked((uint)part[3]);items[id]=checked(items.GetValueOrDefault(id)+(uint)part[4]);
            }
            if(milestones.Sum(x=>x[4])!=100)throw Invalid("milestone sum");
            var p=builder.BuildLegacyRaid(key,0,0,envelope).Profile;
            var main=p.Rooms.Where(r=>r.Map.Prefix[1]==0).OrderBy(r=>r.Map.Prefix[0]).ToArray();
            if(main.Length is <2 or >4 || main.Where((r,n)=>r.Map.Prefix[0]!=n || r.Layers.Length!=0 || r.NonBlockingEntities.Length!=0).Any() ||
               main[^1].Map.MapId!=p.ClearMap || main[0].Map.Records.Length!=0)throw Invalid("battle path "+key);
            if(i==7)
            {
                if(main.Length!=3 || main[^1].Map.MapId!=100013812 || main[^1].Map.Records.Length!=0 || main[1].Map.MapId!=100010122)throw Invalid("floor eight");
                main=main[..^1];
            }
            var actors=main.SelectMany(r=>r.Map.Records).Select(r=>BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))).ToArray();
            if(objectives[i].Any(target=>actors.Count(x=>x==target)!=1) ||
               !main[^1].Map.Records.Any(r=>r[13]==3 && BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))==Hunt(i)))throw Invalid("authored target "+key);
            stages[i]=p with { Rooms=main,ClearMap=main[^1].Map.MapId,HuntMonster=Hunt(i) };
            starts[i]=all.Count;all.AddRange(main);ends[i]=all.Count;
        }
        if(all.Count!=40 || all.Sum(r=>r.Map.Records.Length)!=66 || items.Count!=2 || items[10401446]!=1000 || items[10417778]!=500 ||
            items.Keys.Any(id=>live.Items.FindStackable(id)==null))throw Invalid("profile or items");
        ActorCount=all.Sum(room=>room.Map.Records.Length);
        prizes=items.OrderBy(x=>x.Key).Select(x=>new PvfContentRewardRecipe.Selection(x.Key,x.Value,null)).ToArray();
        combined=stages[0] with {Rooms=all.ToArray(),ClearMap=stages[^1].ClearMap,HuntMonster=(uint)Boss,Graph=true,DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true};
        Mazes=new[]{new Maze(0,1,new Position(0,0),new Position(stages[0].Rooms.Length-1,0),stages[0].Rooms.Select((r,x)=>new Cell(x==stages[0].Rooms.Length-1?"boss":"map",new Position(x,0),(int)r.Map.MapId)).ToArray())};
        RulesHash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {StorageKey,StartContent,ChannelType,PartyMode,MinimumFame,hashes,master=live.Source.ScriptSha256(RulesPath),common=live.Source.ScriptSha256(BasePath),policy="solo-15-full-week-first-v1"})));
    }
}
