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

// [SERVER_POLICY] Select one authored permutation for the paid run. The empty lobby is
// a real loaded scene, never a kill. Each combat stage receives one authored quest target.
public sealed class PvfFinalTrialExpedition : IRoutedSoloCatalog
{
    public const string Path="contents/2026/thefinaltrial/etc/thefinaltrial.ctp";
    public const string TerminalPath="contents/2026/thefinaltrial/dungeon/100005214_4f_soladium.dgn";
    public const ushort Guide=23133;
    public string StorageKey=>"the-final-trial";
    public uint StartContent=>37;
    public byte PartyMode=>43;
    public int ChannelType=>122;
    public int Dungeon=>100005210;
    public int CounterDungeon=>100005214;
    public int MinimumLevel=>115;
    public uint MinimumFame {get;}
    public int Fatigue=>30;
    public int TimeLimitSeconds=>3600;
    public int StartSeconds=>3;
    public int WeeklyEntries=>1;
    public int WeeklyRewards=>2;
    public int SoloCoins=>5;
    public int Boss=>109019436;
    public int DisconnectSeconds=>300;
    public int NormalSeconds {get;}
    public PvfLegionCatalog.Area Recruiting {get;}=new(246,1,784,197);
    public PvfLegionCatalog.Area Waiting {get;}=new(246,2,672,345);
    public Maze[] Mazes {get;}=new Maze[6];
    public Kraken[] Krakens=>Array.Empty<Kraken>();
    public string RulesHash {get;}
    private readonly Lazy<PvfAzureMainRewards> rewards;
    public PvfAzureMainRewards Rewards()=>rewards.Value;
    private readonly QuestAdventureProfile[] scenes=new QuestAdventureProfile[6];
    private readonly QuestAdventureProfile[][] stages=new QuestAdventureProfile[6][];
    private static InvalidDataException Invalid(string part)=>new("The Final Trial: "+part);
    public Maze SelectMaze(Random rng)=>Mazes[rng.Next(Mazes.Length)];
    public QuestAdventureProfile Scene(int maze)=>(uint)maze<scenes.Length ? scenes[maze] : throw Invalid("layout");
    public int PhaseCount(int maze)=>5;
    public int PhaseOf(int maze,int room)=>(uint)room<Scene(maze).Rooms.Length ? room : throw Invalid("floor");
    public int FirstRoom(int maze,int phase)=>PhaseOf(maze,phase);
    public int Destination(int maze,int room,int x,int y)=>-1;
    public QuestAdventureProfile Project(int maze,int room)=>stages[maze][PhaseOf(maze,room)] with {
        Rooms=Scene(maze).Rooms,Graph=true,DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true };
    public bool PhaseCleared(int maze,int phase,IEnumerable<uint> defeated)=>phase==0 ? !defeated.Any() :
        defeated.SequenceEqual(new[]{stages[maze][PhaseOf(maze,phase)].HuntMonster});
    public void CheckProgress(AzureMainRun.Checkpoint state)
    {
        bool won=state.State==AzureMainRun.Phase.Succeeded;
        if(state.Room==0 && (state.Loaded || state.FloorDeadline!=null || won) || won && state.Room!=4 ||
            state.Deaths.Length!=Math.Max(0,state.Room-1)+(won?1:0) ||
            state.Deaths.Where((d,k)=>d.Room!=k+1 || d.Slot!=0 || d.Monster!=stages[state.Maze][k+1].HuntMonster).Any())throw Invalid("progress");
        if(state.Room>0 && (state.FloorDeadline is not {} end || end<state.ReadyAt.AddSeconds(NormalSeconds) || end>state.Deadline))throw Invalid("floor deadline");
    }
    public PvfFinalTrialExpedition(PvfGameContent live,PvfAdventureEnvelope envelope)
    {
        var source=live.Source.ReadRaw(Path);var table=new PvfCtpTable(source);
        IEnumerable<PvfCtpTable.Record> Fields(string key,int parent=-1)=>table.Records.Where(x=>x.Key=="["+key+"]" && x.Parent==parent);
        PvfCtpTable.Record Field(string key,int parent=-1)=>Fields(key,parent).Single();
        int[] Values(string key,int parent=-1)=>Field(key,parent).Values.Select(x=>x.Integer).ToArray();
        int N(string key,int parent=-1)=>Values(key,parent).Single();
        string Text(string key,int parent)=>Field(key,parent).Values.Single().Text??throw Invalid(key);
        var channels=live.GetPvfSpecialChannels();
        if(!channels.ChannelMinimumFame.TryGetValue(ChannelType,out uint fame) || fame!=108921 ||
            !Values("recruiting area").SequenceEqual(new[]{246,1,784,197}) || !Values("party waiting area").SequenceEqual(new[]{246,2,672,345}) ||
            N("recommand level for client")!=110 || N("incount dungeon index")!=CounterDungeon || N("need fatigue")!=Fatigue ||
            N("start time")!=StartSeconds || N("dungeon clear limit time")!=TimeLimitSeconds || N("disconnect wait time")!=DisconnectSeconds ||
            N("member limit for client")!=4 || N("weekly max dungeon incount")!=WeeklyEntries || N("weekly max reward count")!=WeeklyRewards || N("coin limit")!=SoloCoins)throw Invalid("admission");
        MinimumFame=fame;
        int normal=Fields("GROUP INFO",Field("TRIAL GROUP INFO").Index).Single(x=>Text("GROUP TYPE",x.Index)=="normal").Index;
        int setting=Field("INFO",normal).Index;NormalSeconds=N("DUNGEON TIME OUT SECOND",setting);
        if(NormalSeconds!=420 || N("RATE",setting)!=10000 || N("INDEX",setting)!=0 || Text("BUFF TYPE",setting)!="Normal")throw Invalid("normal floor");
        var builder=new PvfAdventureBuilder(live,new PvfAdventureTemplates(envelope,envelope,new Dictionary<string,int[]>()));
        var index=live.Documents.Index("dungeon");var hashes=new List<string>();
        QuestAdventureProfile Read(int key,int map,int[] targets,bool auxiliary)
        {
            var path=index[key];var doc=live.Source.Read(path);var kill=PvfSpecialFields.Integers(doc,"kill monster");
            // The four auxiliary scripts share the terminal kill list; hunt boss and the map define their own actors.
            if(!path.StartsWith("contents/2026/thefinaltrial/dungeon/",StringComparison.OrdinalIgnoreCase) ||
               key==CounterDungeon && !string.Equals(path,TerminalPath,StringComparison.OrdinalIgnoreCase) ||
               PvfSpecialFields.Integer(doc,"minimum required level")!=MinimumLevel || !kill.SequenceEqual(auxiliary ? new[]{1,Boss} : new[]{targets.Length}.Concat(targets)) ||
               auxiliary && !PvfSpecialFields.Integers(doc,"hunt boss").SequenceEqual(new[]{targets.Single(),1}))throw Invalid("dungeon "+key);
            var p=builder.BuildLegacyRaid(key,0,0,envelope).Profile;var room=p.Rooms.Single();
            if(room.Map.MapId!=map || room.Map.Prefix[0]!=0 || room.Map.Prefix[1]!=0 || room.Layers.Length!=0 || room.NonBlockingEntities.Length!=0 ||
                room.Map.Records.Length!=(auxiliary?1:0) || Convert.FromHexString(p.InfoHex)[7]!=0 || p.Id!=key)throw Invalid("map "+key);
            hashes.Add(live.Source.ScriptSha256(path));return p;
        }
        var master=Field("DUNGEONS").Values;
        if(master.Length!=10 || Enumerable.Range(0,5).Any(i=>master[i*2].Text!=i+"f" || master[i*2+1].Integer!=Dungeon+i))throw Invalid("floor sequence");
        var floors=Enumerable.Range(0,5).Select(i=>Read(Dungeon+i,100017180+i,i==0?[109017562]:i==4?[Boss]:[109019437,109019438,109019439],false)).ToArray();
        var actors=new Dictionary<int,byte[]>();int[] expected=[Boss,109019439,109019438,109019437];
        for(int k=0;k<expected.Length;k++)
        {
            var rec=Read(100005221+k,100017185+k,[expected[k]],true).Rooms.Single().Map.Records.Single();
            if(BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8))!=expected[k] || (rec[13]==3)!=(k==1))throw Invalid("actor");
            actors.Add(expected[k],rec);
        }
        var names=Fields("INFO",Field("BOSS INFO").Index).ToDictionary(r=>Text("TYPE",r.Index),r=>{
            var pair=Values("MONSTERS",r.Index);if(pair.Length!=2 || pair[1]!=3 || !actors.ContainsKey(pair[0]))throw Invalid("boss reference");return pair[0];});
        var orders=Fields("ROTATION",Field("BOSS ROTATION").Index).Select(r=>r.Values.Select(v=>names[v.Text??throw Invalid("type")]).ToArray()).ToArray();
        if(orders.Length!=6 || orders.Select(r=>string.Join(",",r)).Distinct().Count()!=6)throw Invalid("permutation count");
        for(int i=0;i<6;i++)
        {
            var order=orders[i];if(order.Length!=4 || order[^1]!=Boss || !order.ToHashSet().SetEquals(expected))throw Invalid("rotation");
            var route=stages[i]=floors.ToArray();
            for(int n=1;n<=4;n++)
            {
                int mob=order[n-1];var row=actors[mob].ToArray();BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(6),(ushort)n);
                var origin=floors[n].Rooms.Single();var body=origin.Map with {Records=[row]};var room=origin with {BodyHex=Convert.ToHexString(StartMapCn115.Build(body,origin.Compressed))};
                route[n]=floors[n] with {Rooms=[room],HuntMonster=(uint)mob,ClearMap=room.Map.MapId};
            }
            var info=Convert.FromHexString(route[0].InfoHex);info[7]=(byte)i;
            var rooms=route.Select(x=>x.Rooms.Single()).ToArray();
            scenes[i]=route[0] with {InfoHex=Convert.ToHexString(info),Rooms=rooms,ClearMap=rooms[^1].Map.MapId,HuntMonster=(uint)Boss,
                Graph=true,DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true};
            Mazes[i]=new Maze(i,1,new Position(0,0),new Position(0,0),[new Cell("map",new Position(0,0),100017180)]);
        }
        rewards=new Lazy<PvfAzureMainRewards>(()=>new PvfAzureMainRewards(live.Source.Read,id=>live.Items.FindEquipment(checked((int)id)),TerminalPath));
        RulesHash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{StorageKey,StartContent,PartyMode,ChannelType,MinimumFame,hashes,
            master=Convert.ToHexString(SHA256.HashData(source)),policy="final-trial-load-then-four-normal-v1"})));
    }
}
