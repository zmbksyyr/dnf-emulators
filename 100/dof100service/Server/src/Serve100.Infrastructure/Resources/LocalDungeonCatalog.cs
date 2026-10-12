using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Gran selector permissions remain ordinary worldmap rows. A supported
/// quest maze requires an accepted server-qualified quest in the same dungeon.</summary>
public sealed class LocalDungeonCatalog(PvfResourceProvider resources) : ILocalDungeonCatalog
{
    private const int Budget=1024*1024;
    private readonly object _gate=new();
    private ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>? _definitions;
    private static readonly ImmutableHashSet<ushort> UnsupportedAdventureQuests=[7939,7940];
    public ImmutableArray<LocalDungeonDefinition> PreparedDefinitions()=>Current().Values.SelectMany(rows=>rows).ToImmutableArray();
    public ImmutableArray<uint> Available(int gate,byte level)=>gate==2
        ?Current().Values.Select(rows=>rows.Single(d=>d.QuestConnections.IsEmpty)).Where(d=>level>=d.MinimumLevel)
            .OrderBy(d=>d.Id).Select(d=>d.Id).ToImmutableArray():[];
    public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==2
        &&Current().TryGetValue(id,out var rows)&&rows.Single(d=>d.QuestConnections.IsEmpty) is {} value&&level>=value.MinimumLevel?value:null;
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests)
    {
        if(gate!=2||!Current().TryGetValue(id,out var rows))return null;
        if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
            throw new InvalidDataException("Quest maze selection has no current server-qualified quest");
        if(questHint!=0&&UnsupportedAdventureQuests.Contains((ushort)questHint))
            throw new InvalidDataException("The optional adventure quest maze is not supported");
        var candidates=(questHint==0?eligibleQuests:eligibleQuests.Prepend((ushort)questHint)).Distinct().Where(q=>!UnsupportedAdventureQuests.Contains(q));
        foreach(ushort quest in candidates)
        {var branch=rows.FirstOrDefault(d=>d.QuestConnections.Contains(quest));if(branch is not null)return character.Level>=branch.MinimumLevel?branch:null;}
        return Get(gate,id,character.Level);
    }
    private ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> Current()
    {
        lock(_gate)
        {
            if(_definitions is not null)return _definitions;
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
            _definitions=result.ToImmutable();return _definitions;
        }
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
                {MapAliases=aliases.Remove(map),PassiveObjectCodes=PassiveObjects(mapText),NpcTemplates=UnconditionalNpcs(mapText)});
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
