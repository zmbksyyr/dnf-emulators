using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private readonly object dropTableGate=new();
    private JsonElement? pvfDropTables;

    private object ReadDropCatalog(SqliteConnection db,SqliteTransaction tx)
    {
        // 在线服优先使用启动时选定的 PVF，不拿旧版静态目录覆盖运行版本。
        if(WardrobeResources is null)return GmDropPreview.Catalog(db,tx);
        JsonElement tables;
        lock(dropTableGate)
        {
            if(pvfDropTables is null)
            {
                var data=LocalDungeonDropCatalog.ReadTables(WardrobeResources,Drops,WorldDrops);
                // 名字仅用于展示。沿用当前索引，不为查看概率另扫几十万份装备脚本。
                Dictionary<long,GmCatalogItem>? labels;
                lock(catalogSync)labels=catalogIndex?.ById;
                string? Label(uint id)=>labels?.GetValueOrDefault(id)?.Name;
                string? Monster(uint id)=>Dungeons?.MonsterName(id);
                pvfDropTables=GmPvfDropCatalog.Build(data,RarityNames,Label,Monster);
            }
            tables=pvfDropTables.Value;
        }
        // 只有档案是静态的，倍率须在本次请求中读取。
        return GmDropPreview.Catalog(db,tx,tables);
    }
}

internal static class GmPvfDropCatalog
{
    internal static JsonElement Build(LocalDropTables data,string[] rarities,Func<uint,string?> itemName,Func<uint,string?> monsterName)
    {
        var names=data.Independent.SelectMany(row=>row.Main.Concat(row.Replacement).Select(x=>x.Item).Append(row.Item))
            .Where(id=>id!=0).Distinct().Select(id=>(id,name:itemName(id))).Where(row=>!string.IsNullOrWhiteSpace(row.name))
            .ToDictionary(row=>row.id,row=>row.name);
        return JsonSerializer.SerializeToElement(new
        {
            origin="pvf",
            difficulties=new[]{"普通","冒险","勇士","王者","地狱"},
            monsterKinds=new[]{"普通","精英","冠军","首领"},
            equipment=new
            {
                source="etc/itemdropinfo_monseter.etc",scale=10000,bands=data.Bands,
                candidates=data.CandidateCounts?.Select((count,index)=>new {name=rarities[index],count})
            },
            world=new
            {
                source="etc/worlddrop.etc",scale=100000,
                levels=data.Levels.Select(row=>new {minimumLevel=row.Level,maximumLevel=row.Level,row.Probability,row.Rows})
            },
            independent=new
            {
                source="etc/independent_drop.etc",scale=LocalIndependentDropCatalog.InlineProbabilityDenominator,names,
                rows=data.Independent.Select(row=>new
                {
                    row.Apc,row.Monster,monsterName=row.Apc?null:monsterName(row.Monster),
                    row.Item,itemName=names.GetValueOrDefault(row.Item),row.Mode,pool=row.Main.Length,
                    row.Probabilities,row.Scale,row.Counts,row.ResultLimit,row.MinimumLevel,row.MaximumLevel,row.Difficulty,
                    row.Main,row.Replacement,row.DungeonConditions
                })
            },
            notes=new[]{
                "装备表为单人普通掉落通道，不含额外掉落、怪物专属掉落或玩家加成。世界表按该等级全部物品权重求和。",
                "独立表为原始门槛和队伍人数对应的尝试次数。超过分母时单次判定必过，并不增加次数。",
                "列表按权重抽取；地狱难度且副本匹配时使用替换列表。实际产出还受掉落资格、可用模板和结算条件限制。"
            }
        },JsonSerializerOptions.Web);
    }
}
