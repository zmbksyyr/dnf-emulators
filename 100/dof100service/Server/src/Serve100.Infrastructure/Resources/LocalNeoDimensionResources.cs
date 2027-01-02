using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalNeoDimensionResources
{
    // 典藏 1.7 的四份 LST 没有带齐船舱和六个异界地形。不能仅凭 STK 或同号普通地图启用。
    public static bool Available(PvfResourceProvider resources)
    {
        const int budget=1048576;
        try
        {
            bool Loaded(string category,IEnumerable<uint> ids)
            {
                var index=resources.ReadIndex(category,budget).Entries;
                return ids.All(id=>index.TryGetValue(id,out var path)&&resources.Probe(path).Bytes>0);
            }
            if(!resources.ReadIndex("town",budget).Entries.TryGetValue(LocalNeoDimensionRules.Town,out var town))return false;
            string text=resources.ReadText(town,budget);
            foreach(int area in new[]{1,2,4})
            {
                var match=Regex.Match(text,@"\[area\]\s+"+area+@"\s+`([^`]+\.map)`",RegexOptions.IgnoreCase);
                if(!match.Success)return false;
                var file=match.Groups[1].Value.Replace('\\','/');
                if(resources.Probe(file.StartsWith("map/",StringComparison.OrdinalIgnoreCase)||file.StartsWith("live/",StringComparison.OrdinalIgnoreCase)
                    ?file:"map/"+file).Bytes<=0)return false;
            }
            return Loaded("npc",[400001345,400001346])&&Loaded("quest",[8891,8892,8893])
                &&Loaded("worldmap",[LocalNeoDimensionRules.Zone])
                &&Loaded("dungeon",Enumerable.Range(100000734,6).Select(n=>(uint)n))
                &&Loaded("map",LocalNeoDimensionRules.Maps)&&Loaded("monster",LocalNeoDimensionRules.Monsters);
        }
        catch(Exception ex) when(ex is InvalidDataException or FileNotFoundException or KeyNotFoundException){return false;}
    }
}
