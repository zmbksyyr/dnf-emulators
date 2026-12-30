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

// [SERVER_POLICY] Solo Temple: single paid run, three separate authored stages. Slot i binds the
// first maze and one of the two nonzero second-stage mazes. No unverified native side-panel frames.
public sealed class PvfTempleExpedition : IStagedSoloCatalog
{
    public const ushort Unlock = 22819;
    public const string TerminalPath = "contents/2025/templeofdeath/dungeon/02_silent_sanctuary/silent_sanctuary.dgn";
    public const string Path = "contents/2025/templeofdeath/etc/templeofdeath.cos";
    public string StorageKey => "temple-of-death";
    public uint StartContent => 26;
    public int ChannelType => 103;
    public byte PartyMode => 30;
    public int Dungeon => 100004132;
    public int CounterDungeon { get; }
    public int MinimumLevel { get; }
    public int Fatigue { get; }
    public int TimeLimitSeconds { get; }
    public int FirstSeconds { get; }
    public int StageCount=>3;
    public bool HasObjectives(int phase,IEnumerable<uint> defeated)=>Cleared(phase,defeated);
    public int StartSeconds { get; }
    public int WeeklyEntries { get; }
    public int WeeklyRewards { get; }
    public int SoloCoins { get; }
    public int Boss { get; }
    public int DisconnectSeconds { get; }
    public uint MinimumFame { get; }
    public PvfLegionCatalog.Area Recruiting { get; }
    public PvfLegionCatalog.Area Waiting { get; }
    public Maze[] Mazes { get; }
    public Kraken[] Krakens => Array.Empty<Kraken>();
    public string RulesHash { get; }
    private sealed record Chain(QuestAdventureProfile Combined, QuestAdventureProfile[] Stages, int[] Starts, int[] StageOfRoom);
    private readonly Chain[] variants;
    private readonly Lazy<PvfAzureMainRewards> rewards;
    public PvfAzureMainRewards Rewards() => rewards.Value;
    public Maze SelectMaze(Random rng) => Mazes[rng.Next(Mazes.Length)];
    public QuestAdventureProfile Scene(int maze) => variants[maze].Combined;
    public int PhaseOf(int maze, int room) => variants[maze].StageOfRoom[room];
    public int FirstRoom(int maze, int phase) => variants[maze].Starts[phase];
    public QuestAdventureProfile Project(int maze, int room) => variants[maze].Stages[PhaseOf(maze, room)] with { Rooms=Scene(maze).Rooms, Graph=true, DisableCardReward=true, NoClearGold=true, DisableDrop=true, DisableExperience=true, NoFatigue=true };
    public int Destination(int maze,int room,int x,int y)
    {
        int phase=PhaseOf(maze,room); var span=variants[maze];
        return Array.FindIndex(span.Combined.Rooms,span.Starts[phase],span.Stages[phase].Rooms.Length,
            r=>r.Map.Prefix[0]==x && r.Map.Prefix[1]==y);
    }
    private static readonly uint[][] Required = [[109017602,109017604,109017605],[109017603,109017606,109017607],[109017608]];
    public static bool Cleared(int phase,IEnumerable<uint> defeated) => Required[phase].All(defeated.ToHashSet().Contains);
    private static InvalidDataException Invalid(string why)=>new("Temple: "+why);
    public PvfTempleExpedition(PvfGameContent live, PvfAdventureEnvelope envelope)
    {
        var control=live.Source.Read(Path);
        int Get(string field)=>PvfSpecialFields.Integer(control,field);
        int[] Values(string field)=>PvfSpecialFields.Integers(control,field);
        PvfLegionCatalog.Area Place(string field)=>Values(field) is [int t,int a,int x,int y] ? new(t,a,x,y) : throw Invalid(field);
        var phases=Values("dungeon phase"); CounterDungeon=Get("incount dungeon index");
        FirstSeconds=Get("phase 1 limit sec"); TimeLimitSeconds=Get("dungeon clear limit time");
        StartSeconds=Get("start time"); DisconnectSeconds=Get("disconnect wait time");
        Recruiting=Place("recruiting area"); Waiting=Place("party waiting area");
        Fatigue=Get("need fatigue"); WeeklyEntries=Get("weekly max dungeon incount"); WeeklyRewards=Get("weekly max reward count");
        SoloCoins=Values("start coin") is [8,16]?8:throw Invalid("coin policy"); Boss=Get("last monster index");
        var channels=live.GetPvfSpecialChannels();var dgn=live.Documents.Index("dungeon");
        MinimumLevel=Enumerable.Range(0,3).Select(i=>PvfSpecialFields.Integer(live.Source.Read(dgn[Dungeon+i]),"minimum required level")).Max();
        if(!string.Equals(dgn[CounterDungeon],TerminalPath,StringComparison.OrdinalIgnoreCase) || !phases.SequenceEqual(new[]{1,Dungeon,2,Dungeon+1,3,Dungeon+2}) || CounterDungeon!=Dungeon+2 ||
            Get("member limit for client")!=4 || Get("need quest party join")!=Unlock || Get("need level")!=110 ||
            !channels.Entries.TryGetValue(ChannelType,out var entry) || entry.MinimumLevel!=MinimumLevel || MinimumLevel!=115 ||
            !channels.ChannelMinimumFame.TryGetValue(ChannelType,out uint fame) || fame!=55950 || Boss!=109017608 ||
            Recruiting!=new PvfLegionCatalog.Area(214,1,600,250) || Waiting!=new PvfLegionCatalog.Area(214,2,600,250) ||
            (TimeLimitSeconds,FirstSeconds,StartSeconds,DisconnectSeconds,Fatigue,WeeklyEntries,WeeklyRewards)!=(3600,100,7,300,30,1,2)) throw Invalid("admission");
        MinimumFame=fame;
        var grids=PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(control,"candidate grid").Single(),"target")
            .ToDictionary(g=>PvfSpecialFields.Text(g,"type"),g=>PvfSpecialFields.Integers(g,"grid").Chunk(2).Select(x=>new Position(x[0],x[1])).ToArray());
        // The local solo policy picks one legal vote target of each type. Never instantiate all candidate bosses in every cell.
        if(!grids["veroro"].Contains(new Position(1,1)) || !grids["cenir"].Contains(new Position(2,1)) || grids["cannot move"].Length!=3)throw Invalid("vote grid");
        var builder=new PvfAdventureBuilder(live,new PvfAdventureTemplates(envelope,envelope,new Dictionary<string,int[]>()));
        var terminal=builder.BuildLegacyRaid(CounterDungeon,0,0,envelope).Profile;
        if(terminal.Rooms[0].Map.MapId!=100012756 || terminal.ClearMap!=100012756 || !terminal.Rooms[0].Map.Records.Any(a=>a[13]==3 && BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8))==Boss))throw Invalid("sanctuary");
        var middle=Enumerable.Range(1,2).Select(i=>builder.TempleWing(Dungeon+1,i,envelope)).ToArray();
        variants=Enumerable.Range(0,6).Select(i=>{
            QuestAdventureProfile[] stages=[builder.TempleWing(Dungeon,i,envelope),middle[i%2],terminal];
            int[] starts=[0,stages[0].Rooms.Length,stages[0].Rooms.Length+stages[1].Rooms.Length];
            var rooms=stages.SelectMany(p=>p.Rooms).ToArray();int[] memberships=stages.SelectMany((p,n)=>Enumerable.Repeat(n,p.Rooms.Length)).ToArray();
            for(int n=0;n<3;n++)
            {
                var victims=stages[n].Rooms.SelectMany(r=>r.Map.Records).Select(r=>BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))).Where(id=>id>=109017602 && id<=109017608).Order().ToArray();
                if(!victims.SequenceEqual(Required[n]) || stages[n].Id!=Dungeon+n)throw Invalid("stage targets "+n);
            }
            var full=stages[0] with { Rooms=rooms,ClearMap=terminal.ClearMap,HuntMonster=(uint)Boss,Graph=true,
                DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true };
            return new Chain(full,stages,starts,memberships);
        }).ToArray();
        Mazes=variants.Select((v,i)=>new Maze(i,1,new Position(0,1),new Position(4,1),v.Stages[0].Rooms.Select(r=>new Cell(r.Map.MapId==100012750?"boss":"map",new Position(r.Map.Prefix[0],r.Map.Prefix[1]),(int)r.Map.MapId)).ToArray())).ToArray();
        RulesHash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {StorageKey,StartContent,ChannelType,PartyMode,MinimumFame,
            control=live.Source.ScriptSha256(Path),phases,stageScripts=Enumerable.Range(Dungeon,3).Select(id=>live.Source.ScriptSha256(dgn[id])),policy="all-major-3-3-1-v1"})));
        rewards=new Lazy<PvfAzureMainRewards>(()=>new PvfAzureMainRewards(live.Source.Read,id=>live.Items.FindEquipment(checked((int)id)),dgn[CounterDungeon]));
    }
}

internal sealed partial class PvfAdventureBuilder
{
    // The first two temple layouts have disconnected placeholder boss cells. They are not a room
    // or a source of rewards. Keep the ordinary MazeOf connectivity gate unchanged for every other scene.
    internal QuestAdventureProfile TempleWing(int dungeon,int index,PvfAdventureEnvelope envelope)
    {
        bool first=dungeon==100004132;
        if(first ? index is <0 or >5 : dungeon!=100004133 || index is not (1 or 2))throw Bad("Temple layout");
        var tokens=Read(PathFor("dungeon",dungeon));var (head,block)=LegacyBlock(tokens,index);
        int basis=PvfSpecialFields.Integer(head,"basis level"),minimum=PvfSpecialFields.Integer(head,"minimum required level");
        if(minimum!=115 || (!first && PvfSpecialFields.Integer(block,"maze chance rate")!=200000))throw Bad("Temple level or inactive layout");
        var dimensions=PvfSpecialFields.Integers(block,"size");var grid=PvfSpecialFields.Text(block,"greed").Where(c=>!char.IsWhiteSpace(c)).ToArray();
        var start=PvfSpecialFields.Integers(block,"start map");var end=PvfSpecialFields.Integers(block,"boss map");
        if(!dimensions.SequenceEqual(new[]{first?5:6,3}) || grid.Length!=dimensions[0]*dimensions[1]*2 || !start.SequenceEqual(new[]{0,1}) ||
            !end.SequenceEqual(new[]{first?4:0,0}))throw Bad("Temple positions");
        var warps=Warps(tokens);if(warps.Length!=(first?0:6))throw Bad("Temple warp count");
        var nodes=new Dictionary<(int,int),Cell>();int dummy=0;
        foreach(var spec in PvfSpecialFields.Field(block,"map specification").Chunk(4))
        {
            if(spec.Length!=4 || !spec.Skip(1).All(t=>t.IsInteger))throw Bad("Temple cell format");
            int x=spec[1].Bits,y=spec[2].Bits,map=spec[3].Bits;
            if((uint)x>=dimensions[0] || (uint)y>=dimensions[1])throw Bad("Temple cell bounds");
            string path=PathFor("map",map);
            if(!path.StartsWith("contents/2025/templeofdeath/dungeon/",StringComparison.OrdinalIgnoreCase))throw Bad("Temple family");
            if(spec[0].Text=="boss")
            {
                if((x,y)!=(end[0],end[1]) || map!=(first?100012718:100012736) || !path.Contains("dummy_boss",StringComparison.OrdinalIgnoreCase))throw Bad("Temple sentinel");
                dummy++;continue;
            }
            int mask=grid[2*(y*dimensions[0]+x)]-'A';
            var next=warps.Where(w=>(w.Item1,w.Item2)==(x,y)).Select(w=>new[]{w.Item3,w.Item4}).ToArray();
            if(spec[0].Text!="map" || mask is <0 or >15 || !nodes.TryAdd((x,y),new Cell(x,y,map,mask){Warps=next}))throw Bad("Temple cell");
        }
        if(dummy!=1 || nodes.Count!=(first?7:17) || nodes[(0,1)].Map!=(first?100012711:100012751) ||
            warps.Any(w=>!nodes.ContainsKey((w.Item1,w.Item2)) || !nodes.ContainsKey((w.Item3,w.Item4))))throw Bad("Temple map count");
        var visited=new HashSet<(int,int)>{(0,1)};var todo=new Queue<(int,int)>();todo.Enqueue((0,1));
        while(todo.TryDequeue(out var k))
        {
            var origin=nodes[k];
            foreach(var (dx,dy,bit,other) in new[]{(1,0,1,4),(-1,0,4,1),(0,-1,2,8),(0,1,8,2)})
            {
                var dest=(origin.X+dx,origin.Y+dy);
                if((origin.Doors&bit)!=0 && nodes.TryGetValue(dest,out var cell) && (cell.Doors&other)!=0 && visited.Add(dest))todo.Enqueue(dest);
            }
            foreach(var d in origin.Warps)if(visited.Add((d[0],d[1])))todo.Enqueue((d[0],d[1]));
        }
        if(visited.Count!=(first?7:16) || (!first && (visited.Contains((0,2)) || nodes[(0,2)].Map!=100012754)))throw Bad("Temple disconnected cells");
        var cells=nodes.Values.Where(c=>visited.Contains(c.Key)).OrderBy(c=>c.Key!=(0,1)).ThenBy(c=>c.X).ThenBy(c=>c.Y).ToArray();
        var rooms=new List<QuestAdventureRoom>();int sequence=1;
        foreach(var cell in cells)
        {
            var room=Room(cell,cell.Map,basis,ref sequence,false,envelope);var body=room.Map;
            if(body.Records.Length!=0 || room.Layers.Length!=0)throw Bad("Temple unexpected static actors");
            var rows=new List<byte[]>();var table=Read(PathFor("map",cell.Map));
            foreach(var group in PvfSpecialFields.Blocks(table,"group"))
            {
                var spawn=PvfSpecialFields.Integers(group,"monster spawn object");var vote=PvfSpecialFields.Integers(group,"monster vote object");
                if((spawn.Length,vote.Length) is not ((4,0) or (0,4)))throw Bad("Temple summon source");
                var monsters=PvfSpecialFields.Integers(group,"monsters");
                if(monsters.Length==0 || monsters.Length%4!=0)throw Bad("Temple summon row");
                foreach(var m in monsters.Chunk(4))
                {
                    int id=m[0];bool major=id is >=109017602 and <=109017607;
                    if(vote.Length!=0)
                    {
                        if(first)
                        {
                            if(id is not (109017604 or 109017605) || vote[0]!=(id==109017604?109125228:109125229))throw Bad("Temple island vote");
                            var marker=PvfSpecialFields.Integers(block,id==109017604?"taigo map":"ostry map");
                            if(marker.Length!=2 || cell.Key!=(marker[0],marker[1]))throw Bad("Temple marker");
                        }
                        else
                        {
                            if(id is not (109017606 or 109017607) || vote[0]!=(id==109017606?109125230:109125231))throw Bad("Temple corridor vote");
                            if(cell.Key!=(id==109017606?(1,1):(2,1)))continue;
                        }
                    }
                    if(!major && (id is not (>=109017612 and <=109017616) and not (>=109017961 and <=109017965)))throw Bad("Temple actor");
                    // [SERVER_POLICY] Project the authored spawn groups as one solo wave. Vote-only
                    // groups are exclusive. Their helper objects are not independently killable actors.
                    var record=new byte[22];BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(2),checked((uint)(10000+rows.Count)));
                    BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6),checked((ushort)sequence++));BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8),checked((uint)id));
                    record[12]=checked((byte)basis);record[13]=major?(byte)2:(byte)0;BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(17),100u);rows.Add(record);
                }
            }
            body=body with {Records=rows.ToArray()};rooms.Add(room with{BodyHex=Convert.ToHexString(StartMapCn115.Build(body,room.Compressed))});
        }
        var maze=new Maze((0,1),(end[0],end[1]),cells);
        return Profile(dungeon,index,maze,basis,minimum,0,rooms.ToArray(),envelope) with { Graph=true,DisableCardReward=true,
            NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true };
    }
}
