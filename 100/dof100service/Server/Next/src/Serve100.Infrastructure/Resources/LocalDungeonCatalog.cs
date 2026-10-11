using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Ordinary Gran worldmap entries only. Conditional quest entries never grant permission.</summary>
public sealed class LocalDungeonCatalog(PvfResourceProvider resources) : ILocalDungeonCatalog
{
    private const int Budget=1024*1024;
    private readonly object _gate=new();
    private ImmutableDictionary<uint,LocalDungeonDefinition>? _definitions;
    public ImmutableArray<uint> Available(int gate,byte level) => gate==2
        ? Current().Values.Where(d=>level>=d.MinimumLevel).OrderBy(d=>d.Id).Select(d=>d.Id).ToImmutableArray() : [];
    public LocalDungeonDefinition? Get(int gate,uint id,byte level) => gate==2
        && Current().TryGetValue(id,out var value) && level>=value.MinimumLevel ? value : null;
    private ImmutableDictionary<uint,LocalDungeonDefinition> Current()
    {
        lock(_gate)
        {
            if(_definitions is not null)return _definitions;
            var worlds=resources.ReadIndex("worldmap",Budget);
            if(!worlds.Entries.TryGetValue(2,out var worldPath))throw new InvalidDataException("Gran worldmap2 is missing");
            string world=resources.ReadText(worldPath,Budget);
            string rows=Block(world,"dungeon").Split("[in progress]",StringSplitOptions.None)[0];
            long[] values=Numbers(rows);
            var ids=values.Chunk(2).Where(r=>r.Length==2 && r[0]>0 && r[0]<=int.MaxValue && r[1]==-1)
                .Select(r=>(uint)r[0]).Distinct().ToArray();
            if(ids.Length==0)throw new InvalidDataException("Gran worldmap has no ordinary dungeon entries");
            var dungeons=resources.ReadIndex("dungeon",Budget);
            var maps=resources.ReadIndex("map",Budget);
            var monsters=resources.ReadIndex("monster",Budget);
            var result=ImmutableDictionary.CreateBuilder<uint,LocalDungeonDefinition>();
            foreach(uint id in ids)
            {
                if(!dungeons.Entries.TryGetValue(id,out var path))throw new InvalidDataException("Gran dungeon definition is missing");
                string text=resources.ReadText(path,Budget);
                var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
                int maze=Array.FindIndex(mazes,m=>!m.Contains("[quest connection]",StringComparison.OrdinalIgnoreCase));
                if(maze<0)continue;
                string selected=mazes[maze];
                long[] start=Numbers(Block(selected,"start map")), boss=Numbers(Block(selected,"boss map"));
                if(start.Length!=2 || boss.Length!=2)throw new InvalidDataException("Invalid ordinary maze coordinates");
                var specifications=Matches(Block(selected,"map specification"),"`(map|boss|layered)`\\s+(\\d+)\\s+(\\d+)\\s+(\\d+)")
                    .Where(m=>m.Groups[1].Value!="layered" && Number(m.Groups[2].Value)==start[0] && Number(m.Groups[3].Value)==start[1]).ToArray();
                var specification=specifications.LastOrDefault(m=>m.Groups[1].Value=="boss") ?? specifications.FirstOrDefault()
                    ?? throw new InvalidDataException("Ordinary dungeon start map is missing");
                uint map=checked((uint)Number(specification.Groups[4].Value));
                if(!maps.Entries.TryGetValue(map,out var mapPath))throw new InvalidDataException("Dungeon start resource is missing");
                string mapText=resources.ReadText(mapPath,Budget);
                int basis=checked((int)Scalar(text,"basis level",1));
                var actors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
                foreach(Match row in Matches(Block(mapText,"monster",optional:true),
                    "(\\d+)\\s+(\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(\\d+)\\s+(\\d+)\\s+`([^`]+)`\\s+`([^`]+)`"))
                {
                    uint code=checked((uint)Number(row.Groups[1].Value));
                    if(!monsters.Entries.ContainsKey(code))throw new InvalidDataException("Dungeon actor code is not in the server monster index");
                    long level=Number(row.Groups[3].Value)+(Number(row.Groups[2].Value)==0?0:basis);
                    byte type=row.Groups[10].Value.Trim('[',']') switch {"boss"=>3,"champion"=>1,"super champion"=>2,_=>0};
                    actors.Add(new(code,Width(level<=0?basis:level),type));
                }
                if(actors.Count>byte.MaxValue || maze>byte.MaxValue)throw new InvalidDataException("Dungeon projection exceeds native width");
                result.Add(id,new(id,Width(Scalar(text,"minimum required level",1)),(byte)maze,Width(boss[0]),Width(boss[1]),
                    new(Width(start[0]),Width(start[1]),map,actors.ToImmutable())));
            }
            _definitions=result.ToImmutable();
            return _definitions;
        }
    }
    private static byte Width(long value)=>value is >=0 and <=byte.MaxValue ? (byte)value : throw new InvalidDataException("Dungeon value exceeds native U8");
    private static long Number(string value)=>long.Parse(value,CultureInfo.InvariantCulture);
    private static long[] Numbers(string value)=>Matches(value,@"-?\d+").Select(m=>Number(m.Value)).ToArray();
    private static long Scalar(string value,string tag,long fallback)
    {var m=Match(value,@"^\["+Regex.Escape(tag)+@"\]\s*(-?\d+)");return m.Success?Number(m.Groups[1].Value):fallback;}
    private static string Block(string text,string tag,bool optional=false)
    {
        var m=Match(text,@"^\["+Regex.Escape(tag)+@"\]\s*(.*?)^\[/"+Regex.Escape(tag)+@"\]");
        return m.Success?m.Groups[1].Value:optional?"":throw new InvalidDataException("Dungeon resource block is missing: "+tag);
    }
    private static Match Match(string text,string expression)=>Regex.Match(text,expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static IEnumerable<Match> Matches(string text,string expression)=>Regex.Matches(text,expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)).Cast<Match>();
}
