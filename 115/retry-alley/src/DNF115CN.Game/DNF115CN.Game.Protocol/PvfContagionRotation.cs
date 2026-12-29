#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;
using static DNF115CN.Game.Protocol.PvfAzureMainCatalog;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] Use the three authored encounters twice in order, normal then challenge.
// Selector 0 = live, 1 = rehearsal locally; client callbacks do not prove the field semantics.
// A live clear grants the authored kill item once a week. No simulated ranking or raid HP.
public sealed class PvfContagionRotation : ITimedSoloCatalog
{
    public const string Path="contents/2025/worldbosscontagion/etc/main.ctp";
    private static readonly DateTimeOffset Epoch=new(2025,1,2,6,0,0,TimeSpan.FromHours(8));
    public string StorageKey=>"contagion-"+Dungeon.ToString(CultureInfo.InvariantCulture);
    public uint StartContent=>33;
    public int ChannelType=>113;
    public byte PartyMode=>39;
    public int Index {get;}
    public int Rotation=>1+Index%3;
    public bool Challenge=>Index>=3;
    public bool Exercise {get;}
    public uint Selector=>Exercise ? 1u : 0u;
    public int Dungeon {get;}
    public int CounterDungeon=>100000749;
    public int MinimumLevel=>115;
    public int Fatigue=>0;
    public int TimeLimitSeconds=>300;
    public int StartSeconds=>3;
    public int WeeklyEntries=>0;
    public int WeeklyRewards=>Exercise ? 0 : 1;
    public int SoloCoins=>0;
    public int Boss {get;}
    public int DisconnectSeconds=>600;
    public uint MinimumFame {get;}
    public PvfLegionCatalog.Area Recruiting {get;}=new(230,1,600,250);
    public PvfLegionCatalog.Area Waiting {get;}=new(230,2,600,250);
    public Maze[] Mazes {get;}
    public Kraken[] Krakens=>Array.Empty<Kraken>();
    public string RulesHash {get;}
    private readonly QuestAdventureProfile scene;
    public Maze SelectMaze(Random random)=>Mazes.Single();
    public QuestAdventureProfile Scene(int maze)=>maze==0 ? scene : throw Invalid("layout");
    public bool Matches(DateTimeOffset now,uint selector)=>selector==Selector && ActiveIndex(now)==Index;
    public static int ActiveIndex(DateTimeOffset now)
    {
        int week=checked((int)Math.Floor((now-Epoch).TotalDays/7));
        return (week%6+6)%6;
    }
    public string Period(DateTimeOffset now)
    {
        if(ActiveIndex(now)!=Index)throw Invalid("inactive admission");
        return Epoch.AddDays(7*Math.Floor((now-Epoch).TotalDays/7)).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    }
    public PvfContentRewardRecipe.Selection[] KillReward()=>Exercise ? [] : [new(10420161,1,null)];
    private static InvalidDataException Invalid(string field)=>new("World Boss Contagion: "+field);
    public PvfContagionRotation(PvfGameContent live,PvfAdventureEnvelope envelope,int index,bool exercise)
    {
        if(index is <0 or >=6)throw Invalid("rotation");
        Index=index;Exercise=exercise;
        var source=live.Source.ReadRaw(Path);var ctp=new PvfCtpTable(source);
        PvfCtpTable.Record Field(string key,int parent=-1)=>ctp.Records.Single(r=>r.Parent==parent && r.Key=="["+key+"]");
        int[] Values(string key,int parent=-1)=>Field(key,parent).Values.Select(v=>v.Integer).ToArray();
        int Number(string key,int parent=-1)=>Values(key,parent).Single();
        var channels=live.GetPvfSpecialChannels();
        if(!channels.Entries.TryGetValue(ChannelType,out var gate) || gate.MinimumLevel!=MinimumLevel || gate.UnlockQuest!=null ||
            !channels.ChannelMinimumFame.TryGetValue(ChannelType,out var fame) || fame!=44929 ||
            Number("incount dungeon index")!=CounterDungeon || Number("representative dungeon index")!=100005011 ||
            Number("need fatigue")!=0 || Number("member limit for client")!=1 || Number("start time")!=StartSeconds ||
            Number("dungeon clear limit time")!=TimeLimitSeconds || Number("disconnect wait time")!=DisconnectSeconds ||
            Number("recommand level for client")!=MinimumLevel || !Values("recruiting area").SequenceEqual(new[]{230,1,600,250}) ||
            !Values("party waiting area").SequenceEqual(new[]{230,2,600,250}))throw Invalid("channel or limits");
        MinimumFame=fame;
        if(!Values("kill reward").SequenceEqual(new[]{10420161,1}) || live.Items.FindStackable(10420161)==null)throw Invalid("kill item");
        var root=Field("dungeon info");var rows=ctp.Records.Where(z=>z.Parent==root.Index && z.Key=="[info]").ToArray();
        if(rows.Length!=3 || !rows.Select(v=>Number("rotation no",v.Index)).Order().SequenceEqual(new[]{1,2,3}))throw Invalid("schedule");
        int row=rows.Single(z=>Number("rotation no",z.Index)==Rotation).Index;
        Boss=Number("boss monster Index",row);
        Dungeon=Number((Exercise?"exercise ":"")+(Challenge?"challenge":"normal")+" dungeon Index",row);
        if(Dungeon!=100000755-4*(Rotation-1)+(Exercise?1:0)+(Challenge?2:0) || Boss!=new[]{109018624,109018623,109018690}[Rotation-1])throw Invalid("entry");
        var path=live.Documents.Index("dungeon")[Dungeon];var script=live.Source.Read(path);
        if(!path.StartsWith("contents/2025/worldbosscontagion/dungeon/",StringComparison.OrdinalIgnoreCase) ||
           PvfSpecialFields.Integer(script,"minimum required level")!=115 || !PvfSpecialFields.Integers(script,"hunt boss").SequenceEqual(new[]{Boss,1}))throw Invalid("goal");
        var builder=new PvfAdventureBuilder(live,new PvfAdventureTemplates(envelope,envelope,new Dictionary<string,int[]>()));
        var raw=builder.BuildLegacyRaid(Dungeon,0,0,envelope).Profile;
        var main=raw.Rooms.Where(r=>r.Map.Prefix[1]==0).OrderBy(r=>r.Map.Prefix[0]).ToArray();
        if(main.Length!=2 || main[0].Map.Prefix[0]!=0 || main[1].Map.Prefix[0]!=1 || main[0].Map.MapId!=100008894-(Rotation-1)*2 ||
           main[1].Map.MapId!=main[0].Map.MapId+1 || raw.ClearMap!=main[1].Map.MapId || main[0].Map.Records.Length!=0 ||
           main.Any(t=>t.Layers.Length!=0) || (main[0].Doors&1)==0 || (main[1].Doors&4)==0)throw Invalid("path");
        var target=main[1].Map.Records.Single(r=>BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))==Boss);
        if(main[1].NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(target.AsSpan(6))))throw Invalid("noncombat target");
        // Rotation 3 explicitly hunts a normal-tagged actor (109018690). Do not promote helpers
        // or rewrite its map tag. The actual hunt, not the native boss icon, ends the solo run.
        scene=raw with {Rooms=main,HuntMonster=checked((uint)Boss),Graph=true,DisableCardReward=true,NoClearGold=true,DisableDrop=true,DisableExperience=true,NoFatigue=true};
        Mazes=[new Maze(0,1,new Position(0,0),new Position(1,0),main.Select((r,x)=>new Cell(x==0?"map":"boss",new Position(x,0),(int)r.Map.MapId)).ToArray())];
        RulesHash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {StorageKey,Index,Exercise,StartContent,ChannelType,PartyMode,MinimumFame,Boss,Dungeon,Epoch,
            master=Convert.ToHexString(SHA256.HashData(source)),dgn=live.Source.ScriptSha256(path),policy="solo-six-weeks-clear-kill-once-v1"})));
    }
}
