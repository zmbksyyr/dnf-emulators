using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Gran selector permissions remain ordinary worldmap rows. A supported
/// quest maze requires an accepted server-qualified quest in the same dungeon.</summary>
public sealed class LocalDungeonCatalog(PvfResourceProvider resources,ILocalQuestCatalog? quests=null) : ILocalDungeonCatalog
{
    private const int Budget=1024*1024;
    private readonly object _gate=new();
    private sealed record SkyBranch(LocalQuestDefinition Quest,LocalDungeonDefinition Dungeon);
    private sealed record Snapshot(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> Gran,
        ImmutableDictionary<ushort,SkyBranch> Sky)
    {
        public LocalDungeonDefinition? PuppetOrdinary {get;init;}
    }
    private Snapshot? _snapshot;
    internal sealed record SelectorRow(uint Dungeon,int Quest,bool InProgress);
    private static readonly ImmutableHashSet<ushort> UnsupportedAdventureQuests=[7939,7940];
    public ImmutableArray<LocalDungeonDefinition> PreparedDefinitions()
    {
        var snapshot=Current();
        return snapshot.Gran.Values.SelectMany(rows=>rows).Concat(snapshot.Sky.Values.Select(row=>row.Dungeon))
            .Concat(snapshot.PuppetOrdinary is {} puppet?new[]{puppet}:[]).ToImmutableArray();
    }
    public ImmutableArray<uint> Available(int gate,byte level)=>gate==2
        ?Current().Gran.Values.Select(rows=>rows.Single(d=>d.QuestConnections.IsEmpty)).Where(d=>level>=d.MinimumLevel)
            .OrderBy(d=>d.Id).Select(d=>d.Id).ToImmutableArray():[];
    public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==2
        &&Current().Gran.TryGetValue(id,out var rows)&&rows.Single(d=>d.QuestConnections.IsEmpty) is {} value&&level>=value.MinimumLevel?value:null;
    public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter character)
    {
        if(gate!=185)return Available(gate,character.Level);
        var snapshot=Current();
        var ids=ImmutableArray.CreateBuilder<uint>();
        if(snapshot.Sky.Any(row=>row.Value.Dungeon.Id==11&&QualifiedSky(snapshot,row.Key,character)))ids.Add(11);
        if(PuppetAllowed(snapshot,character))ids.Add(12);
        return ids.ToImmutable();
    }
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests)
    {
        if(gate==185)
        {
            if(id is not (11 or 12))return null;
            var snapshot=Current();
            if(id==12&&!PuppetAllowed(snapshot,character))return null;
            if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
                throw new InvalidDataException("Sky quest hint is not in the current server-qualified selection");
            var skyCandidates=questHint==0?eligibleQuests.Distinct().Order():Enumerable.Repeat((ushort)questHint,1);
            foreach(ushort quest in skyCandidates)
                if(snapshot.Sky.TryGetValue(quest,out var branch)&&branch.Dungeon.Id==id&&QualifiedSky(snapshot,quest,character))return branch.Dungeon;
            return id==12?snapshot.PuppetOrdinary:null;
        }
        if(gate!=2||!Current().Gran.TryGetValue(id,out var rows))return null;
        if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
            throw new InvalidDataException("Quest maze selection has no current server-qualified quest");
        if(questHint!=0&&UnsupportedAdventureQuests.Contains((ushort)questHint))
            throw new InvalidDataException("The optional adventure quest maze is not supported");
        var candidates=(questHint==0?eligibleQuests:eligibleQuests.Prepend((ushort)questHint)).Distinct().Where(q=>!UnsupportedAdventureQuests.Contains(q));
        foreach(ushort quest in candidates)
        {var branch=rows.FirstOrDefault(d=>d.QuestConnections.Contains(quest));if(branch is not null)return character.Level>=branch.MinimumLevel?branch:null;}
        return Get(gate,id,character.Level);
    }
    private static bool PuppetAllowed(Snapshot snapshot,LocalCharacter character)=>snapshot.PuppetOrdinary is {} ordinary
        &&character.Gameplay.Initialized&&character.Level>=ordinary.MinimumLevel&&character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3167)!=0;
    private bool QualifiedSky(Snapshot snapshot,ushort id,LocalCharacter character)
    {
        if(quests is null||!snapshot.Sky.TryGetValue(id,out var branch)||quests.Get(id)!=branch.Quest
            ||character.Gameplay.Quests.Active.Count>20||character.Level<branch.Dungeon.MinimumLevel
            ||!character.Gameplay.Quests.Active.TryGetValue(id,out var active)||active.ObjectiveHash!=branch.Quest.Hash
            ||active.Remaining.IsDefault||active.Remaining.Length!=1||active.Remaining[0]>1||active.Receipts is null)
            return false;
        return LocalQuestsRules.AcceptanceIssue(character,branch.Quest,quests) is null;
    }
    private Snapshot Current()
    {
        lock(_gate)
        {
            if(_snapshot is not null)return _snapshot;
            var worlds=resources.ReadIndex("worldmap",Budget);
            if(!worlds.Entries.TryGetValue(2,out var worldPath))throw new InvalidDataException("Gran worldmap2 is missing");
            string world=resources.ReadText(worldPath,Budget);
            long[] values=Numbers(Block(world,"dungeon").Split("[in progress]",StringSplitOptions.None)[0]);
            var ids=values.Chunk(2).Where(r=>r.Length==2&&r[0]>0&&r[0]<=int.MaxValue&&r[1]==-1)
                .Select(r=>(uint)r[0]).Distinct().ToArray();
            if(ids.Length==0)throw new InvalidDataException("Gran worldmap has no ordinary dungeon entries");
            var dungeons=resources.ReadIndex("dungeon",Budget);var maps=resources.ReadIndex("map",Budget);
            var monsters=resources.ReadIndex("monster",Budget);
            var result=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<LocalDungeonDefinition>>();
            foreach(uint id in ids)
            {
                if(!dungeons.Entries.TryGetValue(id,out var path))throw new InvalidDataException("Gran dungeon definition is missing");
                string text=resources.ReadText(path,Budget);
                var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
                var branches=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
                bool ordinaryAdded=false;
                for(int maze=0;maze<mazes.Length;maze++)
                {
                    var connections=QuestConnections(mazes[maze]);
                    if(connections.IsEmpty&&ordinaryAdded||!connections.IsEmpty&&connections.All(UnsupportedAdventureQuests.Contains))continue;
                    var parsed=ParseDefinition(id,text,map=>maps.Entries.TryGetValue(map,out var mapPath)
                        ?resources.ReadText(mapPath,Budget):throw new InvalidDataException("Dungeon room resource is missing"),
                        code=>monsters.Entries.ContainsKey(code),maze)!;
                    branches.Add(parsed);if(connections.IsEmpty)ordinaryAdded=true;
                }
                if(ordinaryAdded)result.Add(id,branches.ToImmutable());
            }
            var sky=ImmutableDictionary<ushort,SkyBranch>.Empty;
            LocalDungeonDefinition? puppet=null;
            if(quests is not null)
            {
                if(!worlds.Entries.TryGetValue(185,out var skyWorld)||!dungeons.Entries.TryGetValue(11,out var skyDungeon))
                    throw new InvalidDataException("Sky gate185 worldmap or dungeon11 is missing");
                sky=BuildSky(resources.ReadText(skyWorld,Budget),resources.ReadText(skyDungeon,Budget),
                    map=>maps.Entries.TryGetValue(map,out var mapPath)?resources.ReadText(mapPath,Budget)
                        :throw new InvalidDataException("Sky quest room resource is missing"),code=>monsters.Entries.ContainsKey(code),quests);
                if(!dungeons.Entries.TryGetValue(12,out var puppetPath))throw new InvalidDataException("Puppet dungeon12 is missing");
                var prepared=BuildPuppet(resources.ReadText(skyWorld,Budget),resources.ReadText(puppetPath,Budget),
                    map=>maps.Entries.TryGetValue(map,out var mapPath)?resources.ReadText(mapPath,Budget)
                        :throw new InvalidDataException("Puppet room resource is missing"),code=>monsters.Entries.ContainsKey(code),quests);
                puppet=prepared.Ordinary;sky=sky.AddRange(prepared.Quests);
            }
            _snapshot=new(result.ToImmutable(),sky){PuppetOrdinary=puppet};return _snapshot;
        }
    }
    internal static ImmutableArray<SelectorRow> ParseSkySelector(string text)
    {
        if(text.Length>Budget)throw new InvalidDataException("Sky worldmap exceeds its parser budget");
        // Extra maps have a separate selector owner; only the main world185 block qualifies this gate.
        var extra=Match(text,@"^\[extra map\]");string main=extra.Success?text[..extra.Index]:text;
        var blocks=Matches(main,@"^\[dungeon\]\s*(.*?)^\[/dungeon\]").ToArray();
        if(blocks.Length!=1||Matches(main,@"^\[dungeon\]").Count()!=1||Matches(main,@"^\[/dungeon\]").Count()!=1)
            throw new InvalidDataException("Sky worldmap requires one complete main dungeon block");
        string body=blocks[0].Groups[1].Value;
        var tokens=Regex.Matches(body,@"\G\s*(?<token>\[in progress\]|-?\d+)\s*",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(tokens.Count==0||tokens[^1].Index+tokens[^1].Length!=body.Length)
            throw new InvalidDataException("Sky worldmap contains unsupported selector syntax");
        var rows=ImmutableArray.CreateBuilder<SelectorRow>();int at=0;
        long Integer()=>at<tokens.Count&&long.TryParse(tokens[at++].Groups["token"].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value)
            ?value:throw new InvalidDataException("Sky selector requires complete integer qualification rows");
        while(at<tokens.Count)
        {
            long dungeon=Integer();bool inProgress=at<tokens.Count&&tokens[at].Groups["token"].Value.Equals("[in progress]",StringComparison.OrdinalIgnoreCase);
            if(inProgress)at++;
            long quest=Integer();
            if(dungeon is <=0 or >int.MaxValue||quest is < -1 or 0 or >=30000||inProgress&&quest==-1)
                throw new InvalidDataException("Sky selector dungeon or quest qualification is out of range");
            rows.Add(new((uint)dungeon,(int)quest,inProgress));
        }
        return rows.ToImmutable();
    }
    private static ImmutableDictionary<ushort,SkyBranch> BuildSky(string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
    {
        var selectors=ParseSkySelector(world);
        var result=ImmutableDictionary.CreateBuilder<ushort,SkyBranch>();
        foreach(var (id,maze,start,boss,count,prerequisite) in new (ushort,int,uint,uint,int,ushort)[]
            {(3163,2,57879,57887,9,3162),(3164,3,57888,57894,7,3163)})
        {
            if(selectors.Count(row=>row.Dungeon==11&&row.InProgress&&row.Quest==id)!=1)
                throw new InvalidDataException("Sky world185 requires one exact in-progress qualification for quest"+id);
            var quest=quests.Get(id)??throw new InvalidDataException("Sky task has no prepared quest definition");
            if(quest.UnsupportedReason is not null||quest.Kind!=LocalQuestKind.ClearMap||quest.Subtype!=-1||quest.Grade!="epic"
                ||quest.MinimumLevel!=17||quest.Data.IsDefault||!quest.Data.SequenceEqual(new[]{checked((int)boss)})
                ||quest.DestinationDungeons.IsDefault||!quest.DestinationDungeons.SequenceEqual(new[]{11})
                ||quest.Required.IsDefault||quest.Required.Length!=1||quest.Required[0].IsDefault||!quest.Required[0].SequenceEqual(new[]{prerequisite})
                ||quest.Hash is not {Length:64}||!quest.Hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Sky task metadata differs from the confirmed quest maze");
            var definition=ParseDefinition(11,dungeon,readMap,knownMonster,maze)
                ??throw new InvalidDataException("Sky task maze is missing");
            if(definition.MinimumLevel!=17||definition.Start.MapId!=start||definition.Rooms.Length!=count
                ||!definition.QuestConnections.SetEquals(new[]{id})
                ||definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY).MapId!=boss
                ||!definition.Rooms.Select(room=>room.MapId).Order().SequenceEqual(Enumerable.Range((int)start,count).Select(map=>(uint)map)))
                throw new InvalidDataException("Sky task maze does not contain the complete confirmed start and objective rooms");
            result.Add(id,new(quest,definition));
        }
        return result.ToImmutable();
    }
    internal static LocalDungeonCatalog ParseSkyResources(string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests,IEnumerable<LocalDungeonDefinition>? gran=null)
    {
        var catalog=new LocalDungeonCatalog(null!,quests);
        catalog._snapshot=new((gran??[]).GroupBy(row=>row.Id).ToImmutableDictionary(group=>group.Key,group=>group.ToImmutableArray()),
            BuildSky(world,dungeon,readMap,knownMonster,quests));
        return catalog;
    }
    private static (LocalDungeonDefinition Ordinary,ImmutableDictionary<ushort,SkyBranch> Quests) BuildPuppet(
        string world,string dungeon,Func<uint,string> readMap,Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
    {
        if(ParseSkySelector(world).Count(row=>row.Dungeon==12&&!row.InProgress&&row.Quest==3167)!=1)
            throw new InvalidDataException("Puppet entrance requires the completed quest3167 selector row");
        var branches=ImmutableDictionary.CreateBuilder<ushort,SkyBranch>();
        LocalDungeonDefinition? ordinary=null;
        foreach(var (id,maze,start,boss,count) in new (ushort,int,uint,uint,int)[]
            {(0,0,58606,58613,8),(3168,3,57895,57901,7),(3169,4,57903,57911,9)})
        {
            var definition=ParseDefinition(12,dungeon,readMap,knownMonster,maze)
                ??throw new InvalidDataException("Puppet maze is missing");
            if(definition.MinimumLevel!=19||definition.Start.MapId!=start||definition.Rooms.Length!=count
                ||!definition.QuestConnections.SetEquals(id==0?Array.Empty<ushort>():new[]{id})
                ||definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY).MapId!=boss
                ||!definition.Rooms.Select(room=>room.MapId).Order().SequenceEqual(Enumerable.Range((int)start,count).Select(map=>(uint)map)))
                throw new InvalidDataException("Puppet maze differs from its complete confirmed room graph");
            if(id==0){ordinary=definition;continue;}
            var quest=quests.Get(id)??throw new InvalidDataException("Puppet task has no prepared definition");
            if(quest.UnsupportedReason is not null||quest.Kind!=LocalQuestKind.ClearMap||quest.Subtype!=-1||quest.Grade!="epic"
                ||quest.MinimumLevel!=19||quest.Data.IsDefault||!quest.Data.SequenceEqual(new[]{checked((int)boss)})
                ||quest.DestinationDungeons.IsDefault||!quest.DestinationDungeons.SequenceEqual(new[]{12})
                ||quest.Required.IsDefault||quest.Required.Length!=1||quest.Required[0].IsDefault||!quest.Required[0].SequenceEqual(new[]{(ushort)(id-1)})
                ||quest.Hash is not {Length:64}||!quest.Hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Puppet task metadata differs from its confirmed maze");
            branches.Add(id,new(quest,definition));
        }
        return (ordinary!,branches.ToImmutable());
    }
    internal static LocalDungeonCatalog ParsePuppetResources(string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
    {
        var prepared=BuildPuppet(world,dungeon,readMap,knownMonster,quests);
        return new(null!,quests){_snapshot=new(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,prepared.Quests)
            {PuppetOrdinary=prepared.Ordinary}};
    }
    // Pure parser shares the production grammar with independent synthetic tests.
    public static LocalDungeonDefinition? ParseDefinition(uint id,string text,Func<uint,string> readMap,Func<uint,bool> knownMonster,int? mazeIndex=null)
    {
        var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
        int maze=mazeIndex??Array.FindIndex(mazes,m=>!m.Contains("[quest connection]",StringComparison.OrdinalIgnoreCase));
        if(maze<0)return null;
        if(maze>=mazes.Length)throw new InvalidDataException("Requested maze is absent from the server resource");
        string selected=mazes[maze];
        long[] start=Numbers(Block(selected,"start map")),boss=Numbers(Block(selected,"boss map"));
        if(start.Length!=2||boss.Length!=2||id is 0 or >int.MaxValue)throw new InvalidDataException("Invalid ordinary maze identity");
        var specs=Matches(Block(selected,"map specification"),"`(map|boss|layered)`\\s+(\\d+)\\s+(\\d+)\\s+(\\d+)")
            .Select(m=>(Kind:m.Groups[1].Value,X:Number(m.Groups[2].Value),Y:Number(m.Groups[3].Value),Map:checked((uint)Number(m.Groups[4].Value)))).ToArray();
        var groups=specs.Where(row=>row.Kind!="layered").GroupBy(row=>(row.X,row.Y)).ToArray();
        if(groups.Length is 0 or >256)throw new InvalidDataException("Dungeon room count exceeds capacity");
        if(specs.Any(row=>row.Kind=="layered"&&!groups.Any(g=>g.Key==(row.X,row.Y))))
            throw new InvalidDataException("Layered map has no materialized room");
        long[] size=Numbers(Section(selected,"size"));string grid=Regex.Replace(Section(selected,"greed"),@"[\s`,]","");
        if(size.Length<2||size[0]<=0||size[1]<=0||size[0]*size[1]>65536)throw new InvalidDataException("Invalid ordinary maze size");
        int width=checked((int)size[0]),height=checked((int)size[1]);int stride=grid.Length==width*height*2?2:1;
        if(grid.Length!=width*height*stride)throw new InvalidDataException("Invalid ordinary maze gates");
        int basis=checked((int)Scalar(text,"basis level",1));decimal multiplier=DecimalScalar(text,"experience increasing point",1);
        if(multiplier<0)throw new InvalidDataException("Negative dungeon experience multiplier");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var rooms=ImmutableArray.CreateBuilder<LocalDungeonRoom>();
        foreach(var group in groups)
        {
            var firstSpec=group.First();var specification=firstSpec;
            if(group.Key.X==boss[0]&&group.Key.Y==boss[1])
            {var bosses=group.Where(row=>row.Kind=="boss").ToArray();if(bosses.Length>0)specification=bosses[^1];}
            uint map=specification.Map;string mapText=readMap(map);
            hash.AppendData(BitConverter.GetBytes(map));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(mapText)));
            var actors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();long[] teams=Numbers(Section(mapText,"monster team",optional:true));
            foreach(Match row in Matches(Block(mapText,"monster",optional:true),
                "(\\d+)\\s+(\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(\\d+)\\s+(\\d+)\\s+`([^`]+)`\\s+`([^`]+)`"))
            {
                uint code=checked((uint)Number(row.Groups[1].Value));
                if(!knownMonster(code))throw new InvalidDataException("Dungeon actor code is not in the server monster index");
                long level=Number(row.Groups[3].Value)+(Number(row.Groups[2].Value)==0?0:basis);
                byte type=row.Groups[10].Value.Trim('[',']') switch {"boss"=>3,"champion"=>1,"super champion"=>2,_=>0};
                bool blocks=actors.Count>=teams.Length||teams[actors.Count]!=0;
                actors.Add(new(code,Width(level<=0?basis:level),type,blocks));
            }
            if(actors.Count>byte.MaxValue||maze>byte.MaxValue)throw new InvalidDataException("Dungeon projection exceeds native width");
            int x=checked((int)group.Key.X),y=checked((int)group.Key.Y);
            if(x>=width||y>=height)throw new InvalidDataException("Room leaves the ordinary maze grid");
            int at=(y*width+x)*stride;char gate=grid[at];
            if(gate is <'A' or >'P'||stride==2&&grid[at+1]!=gate)throw new InvalidDataException("Unsupported ordinary maze gate shape");
            var aliases=specs.Where(row=>row.Kind=="layered"&&row.X==x&&row.Y==y).Select(row=>row.Map).ToImmutableHashSet();
            if(specification.Kind=="boss"&&firstSpec.Map!=map)aliases=aliases.Add(firstSpec.Map);
            rooms.Add(new(Width(x),Width(y),map,actors.ToImmutable(),(byte)(gate-'A'))
                {MapAliases=aliases.Remove(map),PassiveObjectCodes=PassiveObjects(mapText),NpcTemplates=UnconditionalNpcs(mapText),
                    Companions=SkyCompanions(id,maze,map,mapText,basis)});
        }
        var first=rooms.SingleOrDefault(r=>r.X==start[0]&&r.Y==start[1])??throw new InvalidDataException("Ordinary dungeon start map is missing");
        if(!rooms.Any(r=>r.X==boss[0]&&r.Y==boss[1]))throw new InvalidDataException("Ordinary dungeon boss room is missing");
        var definition=new LocalDungeonDefinition(id,Width(Scalar(text,"minimum required level",1)),(byte)maze,Width(boss[0]),Width(boss[1]),first)
            {Rooms=rooms.ToImmutable(),ExperienceMultiplier=multiplier,ResourceHash=Convert.ToHexString(hash.GetHashAndReset()),QuestConnections=QuestConnections(selected)};
        LocalDungeonNavigation.OrderedRooms(definition);return definition;
    }
    private static byte Width(long value)=>value is >=0 and <=byte.MaxValue?(byte)value:throw new InvalidDataException("Dungeon value exceeds native U8");
    private static long Number(string value)=>long.Parse(value,CultureInfo.InvariantCulture);
    private static long[] Numbers(string value)=>Matches(value,@"-?\d+").Select(m=>Number(m.Value)).ToArray();
    private static long Scalar(string value,string tag,long fallback)
    {var m=Match(value,@"^\["+Regex.Escape(tag)+@"\]\s*(-?\d+)");return m.Success?Number(m.Groups[1].Value):fallback;}
    private static decimal DecimalScalar(string value,string tag,decimal fallback)
    {var m=Match(value,@"^\["+Regex.Escape(tag)+@"\]\s*(-?\d+(?:\.\d+)?)");return m.Success?decimal.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture):fallback;}
    private static ImmutableArray<LocalDungeonCompanion> SkyCompanions(uint dungeon,int maze,uint map,string text,int basis)
    {
        uint code=(dungeon,maze,map) switch {(11,2,57879) or (11,3,57894)=>65006,(12,4,57911)=>55417,_=>0};
        if(code==0)return [];
        RequireSkyCompanion(text,code);
        if(basis is <1 or >byte.MaxValue)throw new InvalidDataException("Sky companion basis level exceeds its positive native width");
        // LocalDungeonBasisLevel/v1: this server generates the appearance level
        // from the frozen dungeon basis. This is not the native APC level algorithm.
        return [new(code,(byte)basis,5,0)];
    }
    private static void RequireSkyCompanion(string map,uint code)
    {
        var blocks=Matches(map,@"^\[ai character\]\s*(.*?)^\[/ai character\]").ToArray();
        if(blocks.Length!=1||Matches(map,@"^\[ai character\]").Count()!=1||Matches(map,@"^\[/ai character\]").Count()!=1)
            throw new InvalidDataException("Sky companion requires one complete explicit AIC placement block");
        var row=Match(blocks[0].Groups[1].Value,@"\A\s*"+code+@"\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+`\[character\]`\s+`\[normal\]`\s+0\s+0\s*\z");
        if(!row.Success||Enumerable.Range(1,3).Any(index=>!int.TryParse(row.Groups[index].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("Only the confirmed unique unconditional normal Sky AIC row0 is supported");
    }
    private static ImmutableHashSet<ushort> QuestConnections(string maze)
    {
        string section=Section(maze,"quest connection",optional:true);
        if(string.IsNullOrWhiteSpace(section))return ImmutableHashSet<ushort>.Empty;
        long[] values=Numbers(section);
        if(values.Length<3||values[0]!=0||(values.Length-1)%2!=0
            ||values.Skip(1).Chunk(2).Any(row=>row[0] is <=0 or >=30000||row[1]!=-1))
            throw new InvalidDataException("Unsupported quest-maze connection qualification");
        return values.Skip(1).Chunk(2).Select(row=>(ushort)row[0]).ToImmutableHashSet();
    }
    private static ImmutableArray<uint> PassiveObjects(string map)
    {
        bool declared=Match(map,@"^\[passive object\]").Success;
        string[] tokens=Block(map,"passive object",optional:!declared).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length%4!=0||tokens.Length>4*1024)
            throw new InvalidDataException("Passive objects require complete bounded code/x/y/z rows");
        var codes=ImmutableArray.CreateBuilder<uint>(tokens.Length/4);
        for(int at=0;at<tokens.Length;at+=4)
        {
            if(!uint.TryParse(tokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint code)||code==0
                ||!int.TryParse(tokens[at+1],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _)
                ||!int.TryParse(tokens[at+2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _)
                ||!int.TryParse(tokens[at+3],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))
                throw new InvalidDataException("Passive object identity or coordinate exceeds its integer range");
            // Multiple decorations can share a template code. Retain each
            // declaration in order so event owners can reject ambiguous targets.
            codes.Add(code);
        }
        return codes.MoveToImmutable();
    }
    private static ImmutableHashSet<uint> UnconditionalNpcs(string map)
    {
        var blocks=Regex.Matches(map,@"^\[NPC\]\s*(.*?)^\[/NPC\]",RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(blocks.Count!=1)return ImmutableHashSet<uint>.Empty;
        string block=blocks[0].Groups[1].Value;
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+`\[(?:left|right)\]`\s+-?\d+\s+-?\d+\s+-?\d+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        // A conditional/unknown placement is not permission to interact with a shop.
        if(!string.IsNullOrWhiteSpace(block[consumed..]))return ImmutableHashSet<uint>.Empty;
        return rows.Cast<Match>().Select(row=>uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture)).ToImmutableHashSet();
    }
    private static string Section(string text,string tag,bool optional=false)
    {var m=Match(text,@"^\["+Regex.Escape(tag)+@"\]\s*(.*?)(?=^\[|\z)");return m.Success?m.Groups[1].Value:optional?"":throw new InvalidDataException("Maze section missing: "+tag);}
    private static string Block(string text,string tag,bool optional=false)
    {var m=Match(text,@"^\["+Regex.Escape(tag)+@"\]\s*(.*?)^\[/"+Regex.Escape(tag)+@"\]");return m.Success?m.Groups[1].Value:optional?"":throw new InvalidDataException("Dungeon resource block is missing: "+tag);}
    private static Match Match(string text,string expression)=>Regex.Match(text,expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static IEnumerable<Match> Matches(string text,string expression)=>Regex.Matches(text,expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)).Cast<Match>();
}
