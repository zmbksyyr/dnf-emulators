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

// [SERVER_POLICY] One paid solo run. The phase gate, not a clear of an arbitrary named
// room or the cross-phase warp, admits the second half. No synthetic death for a vanished actor.
public sealed class PvfCastleExpedition : IRoutedSoloCatalog
{
    public const string Path="contents/2026/castleoftheapostate/etc/castleoftheapostate.ctp";
    public const string TerminalPath="contents/2026/castleoftheapostate/dungeon/castleoftheapostate.dgn";
    public const ushort Guide=23111;
    public string StorageKey=>"castle-of-apostate";
    public uint StartContent=>36;
    public byte PartyMode=>42;
    public int ChannelType=>117;
    public int Dungeon=>100003630;
    public int CounterDungeon=>Dungeon;
    public int MinimumLevel=>115;
    public uint MinimumFame {get;}
    public int Fatigue=>30;
    public int TimeLimitSeconds=>3600;
    public int StartSeconds=>3;
    public int WeeklyEntries=>1;
    public int WeeklyRewards=>2;
    public int SoloCoins=>5;
    public int Boss=>109019237;
    public int DisconnectSeconds=>300;
    public PvfLegionCatalog.Area Recruiting {get;}=new(237,1,1264,325);
    public PvfLegionCatalog.Area Waiting {get;}=new(237,2,217,212);
    public Maze[] Mazes {get;}=new Maze[3];
    public Kraken[] Krakens=>Array.Empty<Kraken>();
    public string RulesHash {get;}
    private readonly Lazy<PvfAzureMainRewards> rewards;
    public PvfAzureMainRewards Rewards()=>rewards.Value;
    private readonly QuestAdventureProfile[] scenes=new QuestAdventureProfile[3];
    private readonly uint[] gates=new uint[3];
    private static InvalidDataException Invalid(string part)=>new("Castle of the Apostate: "+part);
    public Maze SelectMaze(Random rng)=>Mazes[rng.Next(Mazes.Length)];
    public QuestAdventureProfile Scene(int maze)=>(uint)maze<scenes.Length ? scenes[maze] : throw Invalid("layout");
    public int PhaseCount(int maze)=>2;
    public int PhaseOf(int maze,int room)=>Scene(maze).Rooms[room].Map.Prefix[0]<5?0:1;
    public int FirstRoom(int maze,int phase)=>phase switch {0=>0,1=>Find(maze,5,2),_=>throw Invalid("phase")};
    private int Find(int maze,int x,int y)=>Array.FindIndex(Scene(maze).Rooms,r=>r.Map.Prefix[0]==x && r.Map.Prefix[1]==y);
    public int HiddenRoom(int maze)=>Find(maze,6,2);
    public int GateRoom(int maze)=>Find(maze,4,2);
    public static bool Vanished(IEnumerable<AzureMainRun.Death> deaths)
    {
        var named=deaths.Select(x=>x.Monster).ToHashSet();
        return named.Contains(109019239) && named.Contains(109019240) && named.Contains(109019241);
    }
    public int Destination(int maze,int room,int x,int y)
    {
        int dest=Find(maze,x,y);
        return dest>=0 && PhaseOf(maze,room)==PhaseOf(maze,dest)?dest:-1;
    }
    public QuestAdventureProfile Project(int maze,int room)=>Scene(maze);
    public bool PhaseCleared(int maze,int phase,IEnumerable<uint> defeated)=>phase switch {
        0=>defeated.Contains(gates[maze]),1=>defeated.Contains((uint)Boss),_=>false};
    public void CheckProgress(int maze,int room,IReadOnlyList<AzureMainRun.Death> deaths)
    {
        bool pastGate=PhaseOf(maze,room)==1;
        var first=deaths.TakeWhile(d=>PhaseOf(maze,d.Room)==0).ToArray();
        if(deaths.Skip(first.Length).Any(d=>PhaseOf(maze,d.Room)!=1) ||
           pastGate!=first.Any(d=>d.Room==GateRoom(maze)) || pastGate && first[^1].Room!=GateRoom(maze))throw Invalid("gate checkpoint");
        bool hidden=deaths.Any(d=>d.Monster==109019238),vanished=Vanished(deaths);
        if(hidden && vanished || (room==Find(maze,7,2) || deaths.Any(d=>d.Monster==Boss)) && !hidden && !vanished ||
            deaths.Any(d=>d.Monster==Boss) && (room!=Find(maze,7,2) || deaths[^1].Monster!=Boss))throw Invalid("hidden checkpoint");
    }
    public PvfCastleExpedition(PvfGameContent live,PvfAdventureEnvelope envelope)
    {
        var source=live.Source.ReadRaw(Path);var table=new PvfCtpTable(source);
        PvfCtpTable.Record Field(string key,int parent=-1)=>table.Records.Single(x=>x.Key=="["+key+"]" && x.Parent==parent);
        int[] Values(string key,int parent=-1)=>Field(key,parent).Values.Select(x=>x.Integer).ToArray();
        int N(string key,int parent=-1)=>Values(key,parent).Single();
        var channels=live.GetPvfSpecialChannels();
        if(!channels.ChannelMinimumFame.TryGetValue(ChannelType,out uint fame) || fame!=101853 ||
            !Values("recruiting area").SequenceEqual(new[]{237,1,1264,325}) || !Values("party waiting area").SequenceEqual(new[]{237,2,217,212}) ||
            N("recommand level for client")!=MinimumLevel || N("incount dungeon index")!=Dungeon || N("need fatigue")!=Fatigue ||
            N("start time")!=StartSeconds || N("dungeon clear limit time")!=TimeLimitSeconds || N("disconnect wait time")!=DisconnectSeconds ||
            N("member limit for client")!=4 || N("weekly max dungeon incount")!=WeeklyEntries || N("weekly max reward count")!=WeeklyRewards)throw Invalid("admission");
        MinimumFame=fame;
        var path=live.Documents.Index("dungeon")[Dungeon];var doc=live.Source.Read(path);
        if(!string.Equals(path,TerminalPath,StringComparison.OrdinalIgnoreCase) || PvfSpecialFields.Integer(doc,"coin limit")!=SoloCoins ||
            PvfSpecialFields.Integer(doc,"minimum required level")!=MinimumLevel)throw Invalid("dungeon");
        var builder=new PvfAdventureBuilder(live,new PvfAdventureTemplates(envelope,envelope,new Dictionary<string,int[]>()));
        int root=Field("dungeon phase").Index,hidden=Field("hidden named disappear condition").Index;
        var phases=table.Records.Where(z=>z.Parent==root && z.Key=="[phase]").OrderBy(z=>N("order",z.Index)).Select(z=>z.Index).ToArray();
        if(phases.Length!=2 || N("order",phases[0])!=0 || N("order",phases[1])!=1 ||
            !Values("start pos",phases[0]).SequenceEqual(new[]{0,2}) || !Values("start pos",phases[1]).SequenceEqual(new[]{5,2}) ||
            !Values("gate pos",phases[0]).SequenceEqual(new[]{4,2}) || N("monster index",hidden)!=109019238 ||
            !Values("named pos",hidden).SequenceEqual(new[]{6,2}) || !Values("condition pos",hidden).SequenceEqual(new[]{2,0,2,4,4,2}))throw Invalid("layout rules");
        for(int i=0;i<scenes.Length;i++)
        {
            var raw=builder.BuildLegacyRaid(Dungeon,i,0,envelope,floorEntrance:0).Profile;
            var rooms=raw.Rooms;
            if(raw.Id!=Dungeon || Convert.FromHexString(raw.InfoHex)[7]!=i || rooms.Length!=16 || rooms.Sum(r=>r.Map.Records.Length)!=95 ||
                rooms.Any(r=>r.Layers.Length!=0 || r.NonBlockingEntities.Length!=0) || raw.ClearMap!=100014732)throw Invalid("layout "+i);
            scenes[i]=raw with {Graph=true,DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true,HuntMonster=(uint)Boss};
            for(int stage=0;stage<2;stage++)
            {
                int[] map=Values("map list",phases[stage]);
                if(map.Length!=(stage==0?26:6) || map.Chunk(2).Select(a=>Find(i,a[0],a[1])).Distinct().Count()!=map.Length/2 ||
                    map.Chunk(2).Any(a=>Find(i,a[0],a[1])<0 || PhaseOf(i,Find(i,a[0],a[1]))!=stage))throw Invalid("phase rooms");
            }
            uint At(int x,int y)=>BinaryPrimitives.ReadUInt32LittleEndian(rooms[Find(i,x,y)].Map.Records.Single().AsSpan(8));
            gates[i]=At(4,2);
            if(Find(i,0,2)!=0 || rooms[0].Map.Records.Length!=0 || rooms[FirstRoom(i,1)].Map.Records.Length!=0 ||
                !new[]{At(2,0),At(2,4),gates[i]}.OrderBy(k=>k).SequenceEqual(new uint[]{109019239,109019240,109019241}) ||
                At(6,2)!=109019238 || At(7,2)!=Boss || rooms[Find(i,7,2)].Map.Records.Single()[13]!=3 ||
                rooms.SelectMany(r=>r.Map.Records).Count(a=>BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) is >=109019237 and <=109019241)!=5)throw Invalid("actors");
            Mazes[i]=new Maze(i,1,new Position(0,2),new Position(7,2),rooms.Select(r=>new Cell(r.Map.MapId==raw.ClearMap?"boss":"map",new Position(r.Map.Prefix[0],r.Map.Prefix[1]),(int)r.Map.MapId)).ToArray());
        }
        if(gates.Distinct().Count()!=3)throw Invalid("gate coverage");
        rewards=new Lazy<PvfAzureMainRewards>(()=>new PvfAzureMainRewards(live.Source.Read,id=>live.Items.FindEquipment(checked((int)id)),TerminalPath));
        RulesHash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{StorageKey,StartContent,PartyMode,ChannelType,MinimumFame,
            main=live.Source.ScriptSha256(path),master=Convert.ToHexString(SHA256.HashData(source)),policy="castle-two-stage-vanish-v1"})));
    }
}
