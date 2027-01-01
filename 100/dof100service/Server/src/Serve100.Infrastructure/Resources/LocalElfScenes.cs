using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// STK/EVT 仅能证明道具和活动表存在。场景入口另查本服 TWN、NPC、DGN 及可加载的 MAP。
public sealed record LocalElfScenes(bool Town,bool Forest,bool Sanctuary,bool JewelCards=false)
{
    public static LocalElfScenes Detect(PvfResourceProvider resources)
    {
        const int budget=1048576;
        var towns=resources.ReadIndex("town",budget).Entries;
        bool Map(int id,string? name)
        {
            if(!towns.TryGetValue(id,out var path))return false;
            try
            {
                var match=Regex.Match(resources.ReadText(path,budget),@"\[area\]\s+0\s+`([^`]+\.map)`",RegexOptions.IgnoreCase);
                if(!match.Success)return false;
                var map=match.Groups[1].Value.Replace('\\','/');
                if(name!=null&&!map.EndsWith(name,StringComparison.OrdinalIgnoreCase))return false;
                return resources.Probe(map.StartsWith("map/",StringComparison.OrdinalIgnoreCase)||map.StartsWith("live/",StringComparison.OrdinalIgnoreCase)
                    ?map:"map/"+map).Bytes>0;
            }
            catch(FileNotFoundException){return false;}
        }
        bool All(string category,IEnumerable<uint> ids)
        {
            var index=resources.ReadIndex(category,budget).Entries;
            try{return ids.All(i=>index.TryGetValue(i,out var path)&&resources.Probe(path).Bytes>0);}
            catch(FileNotFoundException){return false;}
        }
        bool town=Map(156,"7th_elventown.map")&&All("npc",[500000173,500000175,500000176,500000177]);
        bool forest=town&&All("dungeon",LocalElfFestival.ForestMaps.Select(x=>x.Dungeon))
            &&All("map",LocalElfFestival.ForestMaps.SelectMany(x=>x.Maps));
        bool sanctuary=Map(155,null)&&All("npc",[400001420])&&All("dungeon",Enumerable.Range(400002112,6).Select(i=>(uint)i))
            &&All("map",Enumerable.Range(400006466,54).Select(i=>(uint)i));
        bool cards=false;
        if(town)
        {
            var stack=resources.ReadCommerceIndex("stackable").Entries;
            try{cards=Enumerable.Range(490851475,2700).All(id=>stack.TryGetValue(id,out var path)&&resources.Probe(path).Bytes>0);}
            catch(FileNotFoundException){cards=false;}
        }
        return new(town,forest,sanctuary,cards);
    }
}
