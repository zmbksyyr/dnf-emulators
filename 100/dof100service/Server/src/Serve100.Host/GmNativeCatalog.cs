using System.IO.Compression;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

// Only the non-player catalog is cached. No arbitrary HTTP paths become local file names.
internal static class GmNativeCatalog
{
    static IReadOnlyDictionary<string,JsonElement> data=new Dictionary<string,JsonElement>();
    static IReadOnlyDictionary<int,JsonElement> dungeons=new Dictionary<int,JsonElement>();
    static Lazy<JsonElement?>? creatureEffects;
    internal static void Load(string root,PvfResourceProvider? resources=null)
    {
        var rows=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
        foreach(var name in new[]{"dungeon-difficulty/catalog","dungeon-difficulty/details","drop-catalog","weiyang/catalog",
            "creature-effects","skin-cards","equipment-options","quests","drop-preview"})
        {
            string path=Path.Combine(root,"GmCatalog",name.Replace('/','-')+".json.gz");
            if(!File.Exists(path))continue;
            try
            {
                using var file=File.OpenRead(path);
                using var stream=new GZipStream(file,CompressionMode.Decompress);
                using var doc=JsonDocument.Parse(stream);
                rows[name]=doc.RootElement.Clone();
            }
            catch(Exception e) when(e is IOException or JsonException or InvalidDataException){Console.Error.WriteLine("GM 目录不可用 "+name);}
        }
        if(rows.TryGetValue("dungeon-difficulty/catalog",out var all)&&all.TryGetProperty("dungeons",out var list))
            dungeons=list.EnumerateArray().DistinctBy(x=>x.GetProperty("id").GetInt32()).ToDictionary(x=>x.GetProperty("id").GetInt32());
        // Native grant supports only these templates with verified option bytes.
        // A clean deployment need not carry the optional full-GM catalog to use them.
        if(!rows.ContainsKey("weiyang/catalog"))
        {
            uint[] supported=[490015175,490015195,490015355,490015755];
            var tickets=supported.Select(LocalWeiyangTicket.Find).OfType<LocalWeiyangTicket>().ToArray();
            rows["weiyang/catalog"]=JsonSerializer.SerializeToElement(new {
                directOnly=true,maximumCount=9,odds=Array.Empty<object>(),oddOptions=Array.Empty<object>(),
                compasses=tickets.Select(t=>new {item=t.Item,floor=t.Floor,party=t.Party,broken=t.Broken,
                    name=$"{t.Floor} 阶司南",dungeonName=$"地下城 {t.Dungeon}"}),
                floors=tickets.DistinctBy(t=>t.Floor).Select(t=>new {floor=t.Floor,oddPowerRequire=t.RequiredPower,optionCount=t.OptionCount})
            });
        }
        // Share the running server's PVF. A missing optional GM export must not slow down login.
        creatureEffects=resources==null||rows.ContainsKey("creature-effects")?null:
            new Lazy<JsonElement?>(()=>
            {
                try{return GmPvfCreatureEffects.Read(resources);}
                catch(Exception ex) when(ex is IOException or InvalidDataException or FormatException or JsonException)
                {
                    Console.Error.WriteLine("GM 宠物特效目录读取失败："+ex.Message);
                    return null;
                }
            });
        data=rows;
    }
    internal static JsonElement? Get(string name)=>data.TryGetValue(name,out var value)?value:
        name=="creature-effects"?creatureEffects?.Value:null;
    internal static JsonElement? Dungeon(int id)=>dungeons.TryGetValue(id,out var value)?value:null;
}
