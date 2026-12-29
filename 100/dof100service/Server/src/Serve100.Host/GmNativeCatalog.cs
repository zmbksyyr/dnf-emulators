using System.IO.Compression;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    internal Lazy<LocalWeiyangRules?>? WeiyangRules {get;init;}
}

internal sealed class GmCompassCatalog
{
    internal const int MaximumCount=9;
    private readonly LocalWeiyangData? rules;
    private static readonly Dictionary<uint,ulong[]> Verified=new()
    {
        [490015175]=[0x6B11,0xA979,0x7D77],[490015195]=[0x1128],
        [490015355]=[0x50713CA292],[490015755]=[0x29A5949D2392807A]
    };
    internal JsonElement Catalog {get;}
    internal GmCompassCatalog(LocalWeiyangData? data)
    {
        rules=data;
        static IEnumerable<uint> Range(uint first,int count)=>Enumerable.Range(0,count).Select(i=>first+(uint)i);
        IEnumerable<uint> ids=data is null?Verified.Keys:
            Range(LocalWeiyangTicket.First,checked((int)(LocalWeiyangTicket.Last-LocalWeiyangTicket.First+1)))
            .Concat(Range(LocalWeiyangTicket.FirstTrial,LocalWeiyangTicket.Floors))
            .Concat(Range(LocalWeiyangTicket.FirstPartyTrial,LocalWeiyangTicket.Floors));
        var tickets=ids.Select(LocalWeiyangTicket.Find).OfType<LocalWeiyangTicket>().ToArray();
        Catalog=JsonSerializer.SerializeToElement(new {
            directOnly=true,maximumCount=MaximumCount,odds=Array.Empty<object>(),oddOptions=Array.Empty<object>(),
            compasses=tickets.Select(t=>new {item=t.Item,floor=t.Floor,party=t.Party,broken=t.Broken,
                name=$"{t.Floor} 阶{(t.Special?"试炼":t.Bound?"绑定":t.Broken?"损坏":"")}司南",dungeonName=$"地下城 {t.Dungeon}"}),
            floors=tickets.DistinctBy(t=>t.Floor).Select(t=>new {floor=t.Floor,oddPowerRequire=t.RequiredPower,optionCount=t.OptionCount})
        });
    }
    internal LocalWeiyangCompass Create(uint template,ushort slot)
    {
        ulong options=rules?.CreateCompass(template,Random.Shared)??(Verified.TryGetValue(template,out var pool)
            ?pool[Random.Shared.Next(pool.Length)]:throw new InvalidDataException("当前服务端未加载此司南的词条表。"));
        var ticket=LocalWeiyangCompass.Create(template,slot,Guid.NewGuid(),options);
        return ticket.Usable?ticket:throw new InvalidDataException("司南词条不符合本阶规则。");
    }
}

// Only the non-player catalog is cached. No arbitrary HTTP paths become local file names.
internal static class GmNativeCatalog
{
    static IReadOnlyDictionary<string,JsonElement> data=new Dictionary<string,JsonElement>();
    static IReadOnlyDictionary<int,JsonElement> dungeons=new Dictionary<int,JsonElement>();
    static Lazy<JsonElement?>? creatureEffects;
    internal static Lazy<GmCompassCatalog> Compasses {get;private set;}=new(()=>new(null));
    internal static void Load(string root,PvfResourceProvider? resources=null,Lazy<LocalWeiyangRules?>? weiyang=null)
    {
        var rows=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
        foreach(var name in new[]{"dungeon-difficulty/catalog","dungeon-difficulty/details","drop-catalog",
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
        // 目录与发放共用游戏服已核验的票表和词条池，旧导出中的玉类和邮件入口不能据此开放。
        Compasses=new(()=>new(weiyang?.Value?.Data));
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
        name=="weiyang/catalog"?Compasses.Value.Catalog:name=="creature-effects"?creatureEffects?.Value:null;
    internal static JsonElement? Dungeon(int id)=>dungeons.TryGetValue(id,out var value)?value:null;
}
