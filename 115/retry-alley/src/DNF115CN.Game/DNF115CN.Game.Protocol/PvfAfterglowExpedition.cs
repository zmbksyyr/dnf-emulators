#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;
using DNF115CN.Protocol.Game;
using static DNF115CN.Game.Protocol.PvfAzureMainCatalog;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] One weekly entry per paid start; one unopened booster per completed route.
// The CS multiplier consumable is not a fee. Do not infer a card multiplier or a bonus dungeon.
public sealed class PvfAfterglowExpedition : IRoutedSoloCatalog
{
    public const string Path="contents/2026/defianceofafterglow/etc/main.ctp";
    public string StorageKey=>"afterglow";
    public uint StartContent=>40;
    public byte PartyMode=>47;
    public int ChannelType=>130;
    public int Dungeon=>100005302;
    public int CounterDungeon=>Dungeon;
    public int MinimumLevel=>115;
    public uint MinimumFame {get;}
    public int Fatigue=>0;
    public int TimeLimitSeconds=>1800;
    public int StartSeconds=>3;
    public int WeeklyEntries=>3;
    public int WeeklyRewards=>-1;
    public int SoloCoins=>0;
    public int Boss=>0; // No global boss: a route ends in either 311 or 312, both normal hunt actors.
    public int DisconnectSeconds=>300;
    public PvfLegionCatalog.Area Recruiting {get;}=new(255,1,700,280);
    public PvfLegionCatalog.Area Waiting {get;}=new(255,2,600,200);
    public Maze[] Mazes {get;}
    public Kraken[] Krakens=>Array.Empty<Kraken>();
    public string RulesHash {get;}
    private readonly QuestAdventureProfile[][] routes=new QuestAdventureProfile[16][];
    private readonly QuestAdventureProfile[] runs=new QuestAdventureProfile[16];
    private static InvalidDataException Invalid(string part)=>new("Afterglow: "+part);
    public Maze SelectMaze(Random random)
    {
        int ticket=random.Next(1000000);
        foreach(var route in Mazes)if((ticket-=route.Weight)<0)return route;
        throw Invalid("route weight");
    }
    public QuestAdventureProfile Scene(int maze)=>(uint)maze<runs.Length ? runs[maze] : throw Invalid("route");
    public int PhaseCount(int maze)=>Scene(maze).Rooms.Length;
    public int PhaseOf(int maze,int room)=>(uint)room<PhaseCount(maze) ? room : throw Invalid("phase");
    public int FirstRoom(int maze,int phase)=>PhaseOf(maze,phase);
    public int Destination(int maze,int room,int x,int y)=>-1;
    public QuestAdventureProfile Project(int maze,int room)=>routes[maze][PhaseOf(maze,room)] with {
        Rooms=Scene(maze).Rooms,Graph=true,DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true };
    public bool PhaseCleared(int maze,int phase,IEnumerable<uint> defeated)=>
        defeated.SequenceEqual(new[]{checked((uint)routes[maze][PhaseOf(maze,phase)].HuntMonster)});
    public PvfContentRewardRecipe.Selection[] FullClear()=>[new(10424520,1,null)];
    public PvfAfterglowExpedition(PvfGameContent live,PvfAdventureEnvelope envelope)
    {
        var source=live.Source.ReadRaw(Path);var table=new PvfCtpTable(source);
        PvfCtpTable.Record Field(string key,int parent=-1)=>table.Records.Single(x=>x.Key=="["+key+"]" && x.Parent==parent);
        int[] Values(string key,int parent=-1)=>Field(key,parent).Values.Select(x=>x.Integer).ToArray();
        int N(string key,int parent=-1)=>Values(key,parent).Single();
        var channels=live.GetPvfSpecialChannels();
        if(!channels.Entries.TryGetValue(ChannelType,out var gate) || gate.MinimumLevel!=MinimumLevel || gate.UnlockQuest!=null ||
            !channels.ChannelMinimumFame.TryGetValue(ChannelType,out var fame) || fame!=98455 ||
            !Values("recruiting area").SequenceEqual(new[]{255,1,700,280}) || !Values("party waiting area").SequenceEqual(new[]{255,2,600,200}) ||
            N("recommand level for client")!=MinimumLevel || N("incount dungeon index")!=CounterDungeon || N("need fatigue")!=Fatigue ||
            N("start time")!=StartSeconds || N("dungeon clear limit time")!=TimeLimitSeconds || N("disconnect wait time")!=DisconnectSeconds ||
            N("member limit for client")!=1 || N("daily max dungeon incount")!=-1 || N("weekly max dungeon incount")!=WeeklyEntries ||
            N("weekly max reward count")!=WeeklyRewards || N("coin limit")!=SoloCoins)throw Invalid("admission");
        MinimumFame=fame;
        if(N("booster reward item index")!=10424520 || N("cs item index")!=10424634 || live.Items.FindStackable(10424520)==null ||
            live.Items.FindStackable(10424634)==null || !Values("reward multiplier").SequenceEqual(new[]{1,5}))throw Invalid("items");
        var builder=new PvfAdventureBuilder(live,new PvfAdventureTemplates(envelope,envelope,new Dictionary<string,int[]>()));
        var dgn=live.Documents.Index("dungeon");var stages=new Dictionary<int,QuestAdventureProfile>();var hashes=new List<string>();
        for(int i=0;i<12;i++)
        {
            int key=Dungeon+i,goal=i is 0 or 11 ? 109020215 : 109020250+i;
            var path=dgn[key];var doc=live.Source.Read(path);
            if(!path.StartsWith("contents/2026/defianceofafterglow/dungeon/",StringComparison.OrdinalIgnoreCase) ||
               PvfSpecialFields.Integer(doc,"minimum required level")!=MinimumLevel || !PvfSpecialFields.Integers(doc,"hunt monster").SequenceEqual(new[]{goal,1}))throw Invalid("hunt "+key);
            var p=builder.BuildLegacyRaid(key,0,0,envelope).Profile;var r=p.Rooms.Single();var actor=r.Map.Records.Single();
            if(r.Map.MapId!=100017979+i || r.Map.Prefix[0]!=0 || r.Map.Prefix[1]!=0 || r.Layers.Length!=0 || r.NonBlockingEntities.Length!=0 ||
               BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(8))!=goal || actor[13]==3 || p.Id!=key || Convert.FromHexString(p.InfoHex)[7]!=0)throw Invalid("single room "+key);
            stages.Add(key,p with {ClearMap=r.Map.MapId,HuntMonster=checked((uint)goal)});hashes.Add(live.Source.ScriptSha256(path));
        }
        int root=Field("dungeon group").Index;var groups=table.Records.Where(z=>z.Parent==root && z.Key=="[group]").OrderBy(z=>z.Values.Single().Integer).ToArray();
        if(groups.Length!=16)throw Invalid("group count");Mazes=new Maze[groups.Length];var used=new HashSet<int>();var unique=new HashSet<string>();
        for(int i=0;i<groups.Length;i++)
        {
            int row=groups[i].Index;int weight=N("ratio",row);int[] keys=Values("dungeon",row);
            if(groups[i].Values.Single().Integer!=i+1 || weight!=(i<8?118750:6250) || keys.Length!=(i<8?4:5) || keys.Distinct().Count()!=keys.Length ||
               keys[0]!=Dungeon || keys[^1] is not (100005311 or 100005312) || !unique.Add(string.Join(",",keys)) ||
               (i>=8 && (keys[2]!=100005313 || !keys.Where((_,k)=>k!=2).SequenceEqual(routes[i-8].Select(s=>checked((int)s.Id))))))throw Invalid("group "+i);
            used.UnionWith(keys);var route=routes[i]=keys.Select(k=>stages[k]).ToArray();var rooms=route.Select(p=>p.Rooms.Single()).ToArray();
            // Persistent route index only. Project() always transmits each original stage's InfoHex (maze 0).
            var info=Convert.FromHexString(route[0].InfoHex);info[7]=checked((byte)i);
            runs[i]=route[0] with {InfoHex=Convert.ToHexString(info),Rooms=rooms,ClearMap=route[^1].ClearMap,HuntMonster=route[^1].HuntMonster,
                Graph=true,DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true};
            Mazes[i]=new Maze(i,weight,new Position(0,0),new Position(0,0),[new Cell("map",new Position(0,0),(int)rooms[0].Map.MapId)]);
        }
        if(!used.SetEquals(stages.Keys) || Mazes.Sum(x=>x.Weight)!=1000000)throw Invalid("schedule");
        RulesHash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{StorageKey,StartContent,PartyMode,ChannelType,MinimumFame,hashes,
            master=Convert.ToHexString(SHA256.HashData(source)),policy="afterglow-1-booster-per-full-clear-3-starts-v1"})));
    }
}
