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

// The paid run owns one immutable profile; stage-local map coordinates need a stage-scoped lookup.
public interface IRoutedSoloCatalog : ITimedSoloCatalog
{
    int PhaseCount(int maze);
    bool PhaseCleared(int maze,int phase,IEnumerable<uint> defeated);
    int PhaseOf(int maze, int room);
    int FirstRoom(int maze, int phase);
    QuestAdventureProfile Project(int maze, int room);
    int Destination(int maze, int room, int x, int y);
}

// Fixed-stage catalogs keep their original objective/phase API. Variable routes must use the saved maze.
public interface IStagedSoloCatalog : IRoutedSoloCatalog
{
    int StageCount { get; }
    bool HasObjectives(int phase, IEnumerable<uint> defeated);
    int IRoutedSoloCatalog.PhaseCount(int maze)=>StageCount;
    bool IRoutedSoloCatalog.PhaseCleared(int maze,int phase,IEnumerable<uint> defeated)=>HasObjectives(phase,defeated);
}

// [SERVER_POLICY] Both client actions request (24,0). A single server route serves the two callers;
// the source UI slot cannot be inferred from the request. No proprietary side-panel state is fabricated.
public sealed class PvfMoonLakeExpedition : IStagedSoloCatalog
{
    public const ushort Unlock=21221;
    public const string Path="contents/2025/moonlake/etc/moonlake.cos";
    public const string FloorPath="contents/2025/moonlake/dungeon/1f/1f_100004136.dgn";
    public const string TerminalPath="contents/2025/moonlake/dungeon/2f/2f_100004137.dgn";
    public string StorageKey=>"moon-lake";
    public uint StartContent=>24;
    public int ChannelType=>101;
    public byte PartyMode=>27;
    public int Dungeon=>100004136;
    public int CounterDungeon {get;}
    public int MinimumLevel {get;}
    public int Fatigue {get;}
    public int TimeLimitSeconds {get;}
    public int StartSeconds {get;}
    public int WeeklyEntries {get;}
    public int WeeklyRewards {get;}
    public int SoloCoins {get;}
    public int Boss {get;}
    public int DisconnectSeconds {get;}
    public uint MinimumFame {get;}
    public PvfLegionCatalog.Area Recruiting {get;}
    public PvfLegionCatalog.Area Waiting {get;}
    public Maze[] Mazes {get;}
    public Kraken[] Krakens=>Array.Empty<Kraken>();
    public string RulesHash {get;}
    private readonly QuestAdventureProfile[] profiles;
    private readonly QuestAdventureProfile terminal;
    private readonly uint[] objectives;
    private readonly Lazy<PvfAzureMainRewards> rewards;
    public PvfAzureMainRewards Rewards()=>rewards.Value;
    public Maze SelectMaze(Random random)=>Mazes[random.Next(Mazes.Length)];
    public QuestAdventureProfile Scene(int maze)=>profiles[maze];
    public int StageCount=>2;
    public int PhaseOf(int maze,int room)=>(uint)room<profiles[maze].Rooms.Length ? room<6?0:1 : throw Invalid("room");
    public int FirstRoom(int maze,int phase)=>phase switch {0=>0,1=>6,_=>throw Invalid("floor")};
    public QuestAdventureProfile Project(int maze,int room)=>PhaseOf(maze,room)==0 ? profiles[maze] : terminal with {
        Rooms=profiles[maze].Rooms,Graph=true,DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true };
    public int Destination(int maze,int room,int x,int y)
    {
        int phase=PhaseOf(maze,room);
        return Array.FindIndex(profiles[maze].Rooms,FirstRoom(maze,phase),phase==0?6:10,r=>r.Map.Prefix[0]==x && r.Map.Prefix[1]==y);
    }
    public bool HasObjectives(int phase,IEnumerable<uint> defeated)=>phase==0 ? objectives.All(defeated.ToHashSet().Contains) : phase==1 && defeated.Contains((uint)Boss);
    private static InvalidDataException Invalid(string what)=>new("Moon Lake: "+what);
    public PvfMoonLakeExpedition(PvfGameContent live,PvfAdventureEnvelope envelope)
    {
        var ctl=live.Source.Read(Path);
        int Get(string key)=>PvfSpecialFields.Integer(ctl,key);
        int[] Values(string key)=>PvfSpecialFields.Integers(ctl,key);
        PvfLegionCatalog.Area Place(string key)=>Values(key) is [int town,int area,int x,int y]?new(town,area,x,y):throw Invalid(key);
        var channels=live.GetPvfSpecialChannels();var dgn=live.Documents.Index("dungeon");
        CounterDungeon=Get("incount dungeon index");Boss=Get("floor 2 boss index");
        Fatigue=Get("need fatigue");WeeklyEntries=Get("weekly max dungeon incount");WeeklyRewards=Get("weekly max reward count");
        TimeLimitSeconds=Get("dungeon clear limit time");StartSeconds=Get("start time");DisconnectSeconds=Get("disconnect wait time");
        SoloCoins=Values("start coin") is [8,16]?8:throw Invalid("start coin");Recruiting=Place("recruiting area");Waiting=Place("party waiting area");
        MinimumLevel=PvfSpecialFields.Integer(live.Source.Read(FloorPath),"minimum required level");
        if(!string.Equals(dgn[Dungeon],FloorPath,StringComparison.OrdinalIgnoreCase) || !string.Equals(dgn[CounterDungeon],TerminalPath,StringComparison.OrdinalIgnoreCase) ||
            Get("floor 1 dungeon index")!=Dungeon || Get("floor 2 dungeon index")!=CounterDungeon || CounterDungeon!=100004137 || Get("member limit for client")!=4 ||
            Get("need quest party join")!=Unlock || Get("recommand level for client")!=110 || Boss!=109017558 || MinimumLevel!=115 ||
            PvfSpecialFields.Integer(live.Source.Read(TerminalPath),"minimum required level")!=MinimumLevel ||
            !channels.Entries.TryGetValue(ChannelType,out var entry) || entry.MinimumLevel!=MinimumLevel ||
            !channels.ChannelMinimumFame.TryGetValue(ChannelType,out uint fame) || fame!=34749 ||
            Recruiting!=new PvfLegionCatalog.Area(215,1,1264,325) || Waiting!=new PvfLegionCatalog.Area(215,2,217,212) ||
            (TimeLimitSeconds,StartSeconds,DisconnectSeconds,Fatigue,WeeklyEntries,WeeklyRewards)!=(3600,3,300,30,1,2))throw Invalid("admission");
        MinimumFame=fame;
        objectives=new[]{"forest","lake","camp","door keeper"}.Select(k=>checked((uint)Values(k)[0])).ToArray();
        var required=PvfSpecialFields.Integers(live.Source.Read(FloorPath),"kill monster");
        if(!objectives.SequenceEqual(new uint[]{109017487,109017515,109017561,109017560})||required.Length!=5||required[0]!=4 ||
            !required.Skip(1).Select(i=>(uint)i).Order().SequenceEqual(objectives.Order()))throw Invalid("named targets");
        var builder=new PvfAdventureBuilder(live,new PvfAdventureTemplates(envelope,envelope,new Dictionary<string,int[]>()));
        terminal=builder.BuildLegacyRaid(CounterDungeon,0,0,envelope).Profile;
        var path=Values("floor 2 map sequence").Chunk(2).Select(c=>new Position(c[0],c[1])).ToArray();
        var lookup=terminal.Rooms.ToDictionary(r=>new Position(r.Map.Prefix[0],r.Map.Prefix[1]));
        if(path.Length!=10 || path.Distinct().Count()!=10 || lookup.Count!=10 || terminal.ClearMap!=100012852 || lookup[path[^1]].Map.MapId!=terminal.ClearMap ||
            lookup[path[0]].Map.MapId!=100012843 || !lookup[path[^1]].Map.Records.Any(r=>r[13]==3 && BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))==Boss))throw Invalid("terminal route");
        terminal=terminal with {Rooms=path.Select(x=>lookup[x]).ToArray()};
        profiles=Enumerable.Range(0,3).Select(maze=>{
            var first=builder.MoonLakeFirst(Dungeon,maze,objectives,envelope);
            return first with { Rooms=first.Rooms.Concat(terminal.Rooms).ToArray(), ClearMap=terminal.ClearMap,HuntMonster=(uint)Boss,Graph=true,
                DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true };
        }).ToArray();
        Mazes=profiles.Select((p,n)=>new Maze(n,1,new Position(0,0),new Position(0,5),p.Rooms.Take(6).Select((r,y)=>new Cell(y==5?"boss":"map",new Position(0,y),(int)r.Map.MapId)).ToArray())).ToArray();
        RulesHash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {StorageKey,StartContent,ChannelType,PartyMode,MinimumFame,objectives,
            control=live.Source.ScriptSha256(Path),first=live.Source.ScriptSha256(FloorPath),last=live.Source.ScriptSha256(TerminalPath),policy="floor-1-contract-4-targets-v1"})));
        rewards=new Lazy<PvfAzureMainRewards>(()=>new PvfAzureMainRewards(live.Source.Read,id=>live.Items.FindEquipment(checked((int)id)),TerminalPath));
    }
}

internal sealed partial class PvfAdventureBuilder
{
    internal QuestAdventureProfile MoonLakeFirst(int dungeon,int mazeIndex,uint[] targets,PvfAdventureEnvelope envelope)
    {
        if(dungeon!=100004136 || mazeIndex is <0 or >2 || targets.Length!=4)throw Bad("Moon Lake layout index");
        var (head,block)=LegacyBlock(Read(PathFor("dungeon",dungeon)),mazeIndex);
        int basis=PvfSpecialFields.Integer(head,"basis level"),minimum=PvfSpecialFields.Integer(head,"minimum required level");
        var mask=string.Concat(PvfSpecialFields.Text(block,"greed").Where(c=>!char.IsWhiteSpace(c)));
        if(basis!=145 || minimum!=115 || mask!="IIKKKKKKCC" || !PvfSpecialFields.Integers(block,"size").SequenceEqual(new[]{1,6}) ||
            !PvfSpecialFields.Integers(block,"start map").SequenceEqual(new[]{0,0}) || !PvfSpecialFields.Integers(block,"boss map").SequenceEqual(new[]{0,5}))throw Bad("Moon Lake grid");
        // [SERVER_POLICY] The 1x6 first floor has five door rows. Only the two final cells receive
        // the missing reciprocal link. Preserve the authored map order and all ordinary actors.
        var specs=PvfSpecialFields.Field(block,"map specification").Chunk(4).ToArray();
        if(specs.Length!=6 || specs.Any(z=>z.Length!=4 || !z.Skip(1).All(t=>t.IsInteger)) ||
            !specs.Select(z=>z[3].Bits).Order().SequenceEqual(new[]{100012763,100012766,100012770,100012775,100012780,100012828}))throw Bad("Moon Lake authored map set");
        var cells=new List<Cell>();var rooms=new List<QuestAdventureRoom>();int seq=1;
        for(int y=0;y<6;y++)
        {
            var spec=specs[y];int id=spec[3].Bits;
            if(spec[0].Text!=(y==5?"boss":"map") || spec[1].Bits!=0 || spec[2].Bits!=y ||
                !PathFor("map",id).StartsWith("contents/2025/moonlake/dungeon/1f/map/",StringComparison.OrdinalIgnoreCase) ||
                (y==0 && id!=100012763)||(y==4 && id!=100012766)||(y==5 && id!=100012828))throw Bad("Moon Lake room placement");
            int doors=y==5?2:mask[y*2]-'A';if(y==4)doors|=8;
            var cell=new Cell(0,y,id,doors);cells.Add(cell);
            var room=Room(cell,id,basis,ref seq,true,envelope);var body=room.Map;
            if(room.Layers.Length!=0 || room.NonBlockingEntities.Length!=0 || body.Records.Length!=(y==0?0:8))throw Bad("Moon Lake first floor mobs");
            // [SERVER_POLICY] Three named targets follow the PVF map variants. The door keeper is
            // placed at the final combat room; the entry and penultimate room have no additional actor.
            int target=id switch {100012770=>0,100012775=>1,100012780=>2,100012828=>3,_=>-1};
            if(target>=0)
            {
                var actor=new byte[22];BinaryPrimitives.WriteUInt32LittleEndian(actor.AsSpan(2),checked((uint)(10000+body.Records.Length)));
                BinaryPrimitives.WriteUInt16LittleEndian(actor.AsSpan(6),checked((ushort)seq++));BinaryPrimitives.WriteUInt32LittleEndian(actor.AsSpan(8),targets[target]);
                actor[12]=checked((byte)basis);actor[13]=2;BinaryPrimitives.WriteUInt32LittleEndian(actor.AsSpan(17),100u);
                var extended=body with { Records=body.Records.Append(actor).ToArray() };
                room=room with { BodyHex=Convert.ToHexString(StartMapCn115.Build(extended,room.Compressed)) };
            }
            rooms.Add(room);
        }
        return Profile(dungeon,mazeIndex,new Maze((0,0),(0,5),cells.ToArray()),basis,minimum,0,rooms.ToArray(),envelope);
    }
}
