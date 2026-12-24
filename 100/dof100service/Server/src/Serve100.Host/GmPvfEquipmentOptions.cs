using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

// Read a definition only for an EQU requested by the GM. Never infer IDs from names,
// examples, saved rolls, or the grade range of another piece of equipment.
internal sealed class GmPvfEquipmentOptions(PvfResourceProvider resources)
{
    private static volatile GmPvfEquipmentOptions? current;
    internal static void Bind(PvfResourceProvider? resources)
        =>current=resources==null?null:new(resources);
    internal static JsonElement? Lookup(long id)=>current?.Find(id);

    private readonly ConcurrentDictionary<long,Lazy<JsonElement?>> cache=new();
    private readonly Lazy<IReadOnlyDictionary<long,string>> equipment=new(
        ()=>resources.ReadCommerceIndex("equipment").Entries);
    private readonly Lazy<Dictionary<int,string>> changes=new(
        ()=>Index(resources,"etc/changeability/changeability.lst"));
    private readonly Lazy<JsonElement> scent=new(()=>Scent(resources));

    private JsonElement? Find(long id)
    {
        try
        {
            if(!equipment.Value.TryGetValue(id,out string? path))return null;
            return cache.GetOrAdd(id,_=>new(()=>Build(id,path))).Value;
        }
        catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or OverflowException or KeyNotFoundException)
        {
            return null; // Partial tables never authorize an edit.
        }
    }
    private static string Read(PvfResourceProvider source,string path)
        =>source.ReadText(path,1024*1024).Replace("\r","");
    private static void Require(bool valid)
    {
        if(!valid)throw new InvalidDataException("当前 PVF 词条目录与装备声明不匹配。");
    }
    private static string First(string text,string tag)
    {
        var match=Regex.Match(text,@"(?m)^\["+Regex.Escape(tag)+@"\]\s*(?:`([^`]*)`|([^\n\[]+))");
        return (match.Groups[1].Success?match.Groups[1]:match.Groups[2]).Value.Trim();
    }
    private static string[] Blocks(string text,string tag)
        =>Regex.Matches(text,@"(?ms)^\["+Regex.Escape(tag)+@"\]\s*(.*?)^\[/"+Regex.Escape(tag)+@"\]")
            .Select(m=>m.Groups[1].Value.Trim()).ToArray();
    private static int[] Numbers(string text)
    {
        var words=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        return words.Select(s=>int.TryParse(s,out var n)&&n>=0?n:throw new InvalidDataException("词条参数错误")).ToArray();
    }
    private static Dictionary<int,string> Index(PvfResourceProvider source,string path)
    {
        string text=Read(source,path).Trim();
        string folder=path[..(path.LastIndexOf('/')+1)];
        var result=new Dictionary<int,string>();
        int end=0;
        foreach(Match m in Regex.Matches(text,@"\G\s*([0-9]+)\s+`([^`]+)`"))
        {
            string relative=m.Groups[2].Value.Replace('\\','/').ToLowerInvariant();
            Require(!relative.Contains("..")&&!relative.StartsWith('/')&&int.TryParse(m.Groups[1].Value,out _));
            result.Add(int.Parse(m.Groups[1].Value),folder+relative);
            end=m.Index+m.Length;
        }
        Require(result.Count>0&&end==text.Length);
        return result;
    }
    private static string Label(string script)
    {
        var text=First(script,"parameter basic explain");
        if(text.Length==0)text=First(script,"parameter detail explain");
        Require(text.Length>0);
        return Regex.Replace(text.Replace("%%","%").Replace("#",""),@"\s+"," ");
    }
    private JsonElement? Build(long itemId,string path)
    {
        var equ=Read(resources,path);
        if(First(equ,"change ability type")!="change epic")return null;
        var part=First(equ,"equipment type");
        bool weapon=part=="[weapon]";
        if(!weapon&&part is not ("[pants]" or "[ring]" or "[support]"))return null;
        var info=Blocks(equ,"change ability info");
        Require(info.Length==1&&Regex.Matches(info[0],@"(?m)^\[key\]").Count==1);
        var key=Numbers(First(info[0],"key"));
        Require(key.Length==2&&key[1] is >0 and <=255);
        string source=changes.Value[key[0]];
        var choices=Index(resources,source);
        Require(choices.ContainsKey(key[1]));
        var modes=Blocks(Read(resources,"etc/changeability/changeability.etc"),"info")
            .Where(s=>First(s,"change ability type")=="change epic").ToArray();
        Require(modes.Length==1&&Blocks(modes[0],"material item")
            .Any(block=>block.Contains("`"+part+"`",StringComparison.Ordinal)));
        var kind=weapon?"`weapon`":"`armor`";
        var options=Blocks(modes[0],"option").Where(s=>s.StartsWith(kind,StringComparison.Ordinal)).ToArray();
        Require(options.Length==1);
        var table=Numbers(options[0][kind.Length..]);
        Require(table.Length%4==0);
        var variants=table.Chunk(4).ToDictionary(row=>row[2]);
        Require(variants[key[1]][3]==0);
        var values=new List<object>();
        foreach(var (id,optionPath) in choices.OrderBy(x=>x.Key))
        {
            var spec=variants[id];
            Require(id is >0 and <=255);
            if(spec[3]==0){Require(id==key[1]);continue;}
            var label=Label(Read(resources,optionPath));
            values.Add(new{id,group=spec[0],tier=spec[1],label=$"#{id} · {spec[1]}档 · {label}"});
        }
        Require(values.Count>0&&variants.Values.Where(v=>v[3]>0).All(v=>choices.ContainsKey(v[2])));
        var categories=new List<string>{"圣者遴选"};
        JsonElement? residualScent=null;
        if(weapon&&First(equ,"custom ability type")=="amalgamation enchant"
            &&First(equ,"rarity")=="4"&&First(equ,"minimum level")=="100"
            &&First(equ,"custom ability count")=="2"&&Numbers(First(equ,"custom ability info list")).SequenceEqual([1,2])
            &&Numbers(First(equ,"synergy ability info list")).SequenceEqual([3,4]))
        {
            residualScent=scent.Value;
            categories.Add("残香词条");
        }
        var name=resources.LocalizedText(First(equ,"name"));
        return JsonSerializer.SerializeToElement(new {
            itemId,name,rarity=Numbers(First(equ,"rarity"))[0],categories,source,
            changeAbility=new {type="change epic",slots=new[]{new {requiredRemodel=0,choices=values}}},residualScent
        });
    }
    private static JsonElement Scent(PvfResourceProvider source)
    {
        string upgrades=Read(source,"etc/equipmentupgradesystem.etc");
        var groups=Blocks(upgrades,"amalgamation group");
        var materials=Numbers(First(upgrades,"amalgamation item list"));
        Require(materials.Length%2==0);
        var available=new List<object>();
        var stack=source.ReadCommerceIndex("stackable").Entries;
        foreach(int group in new[]{1,3})
        {
            var specs=groups.Where(s=>First(s,"index")==group.ToString()).ToArray();
            Require(specs.Length==1&&First(specs[0],"designate item equip type")=="[weapon]"
                &&First(specs[0],"designate item rarity")=="4"&&Numbers(First(specs[0],"designate item level")).SequenceEqual([100,100]));
            var targets=materials.Chunk(2).Where(m=>m[1]==group).ToArray();
            Require(targets.Length>0);
            foreach(var pair in targets)
            {
                int template=pair[0];
                var name=source.LocalizedText(First(Read(source,stack[template]),"name"));
                Require(name.Length>0);
                available.Add(new {template,group,name});
            }
        }
        var lists=Index(source,"etc/customability/amalgamationenchant.lst");
        object Slot(int index)
        {
            var choices=new List<object>();
            int group=0,previous=-1;
            foreach(var (id,path) in Index(source,lists[index]).OrderBy(x=>x.Key))
            {
                var text=Read(source,path);
                var tier=Numbers(First(text,"grade"));
                Require(id is >0 and <=255&&tier.Length==1&&tier[0] is >=0 and <=2);
                // 无形残香按属性分组，每种属性有三个等级；协同残香为一组连续数值，同档可有多项。
                if(index<=2)
                {
                    Require(tier[0]==(previous+1)%3);
                    if(tier[0]==0)group++;
                }
                else
                {
                    Require(tier[0]>=previous&&tier[0]<=previous+1);
                    group=1;
                }
                previous=tier[0];
                choices.Add(new {id,tier=previous,group,label=$"#{id} · {Label(text)}"});
            }
            Require(previous==2);
            return new {choices};
        }
        return JsonSerializer.SerializeToElement(new {
            availableMaterials=available,normalSlots=new[]{Slot(1),Slot(2)},synergySlots=new[]{Slot(3),Slot(4)}
        });
    }
}
