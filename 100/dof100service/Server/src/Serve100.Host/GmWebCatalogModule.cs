using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private void MapCatalogRoutes(WebApplication web)
    {
        web.MapGet("/api/server-items",(HttpContext context,CancellationToken token)=>SearchServerItems(context,token));
        web.MapGet("/api/server-items/browse",(HttpContext context,CancellationToken token)=>BrowseServerItems(context,token));
        web.MapGet("/api/server-items/categories",()=>ServerItemCategories());
        web.MapGet("/api/item-labels",()=>ItemLabelsAsync());
        web.MapGet("/api/equipment",(HttpContext context,CancellationToken token)=>SearchEquipment(context, token));
        web.MapGet("/api/stackables",(HttpContext context,CancellationToken token)=>SearchStackables(context, token));
        web.MapGet("/api/stackable-types",()=>SearchStackableTypes());
        web.MapGet("/api/equipment/{id:long}/detail",(long id)=>ItemDetail(id));
        web.MapGet("/api/items/{id:long}",(long id)=>ItemDetail(id));
        web.MapGet("/api/items/{id:long}/package",(long id)=>BuildPackageAsync(id));
        web.MapGet("/api/stackables/{id:long}/detail",(long id)=>ItemDetail(id));
        web.MapGet("/api/resources",(HttpContext context,CancellationToken _)=>ItemResources(context));
        web.MapGet("/api/resources/{id:long}",(long id)=>ItemResource(id));
        web.MapGet("/api/equipment/{id:long}/icon",(long id,HttpContext context)=>ItemIcon(id,context));
        web.MapGet("/api/items/{id:long}/icon",(long id,HttpContext context)=>ItemIcon(id,context));
        web.MapGet("/api/stackables/{id:long}/icon",(long id,HttpContext context)=>ItemIcon(id,context));
        web.MapGet("/api/sets/{id:long}",(long id,HttpContext context)=>SetItems(id,context));
        web.MapGet("/api/resource-progress",()=>JsonResult(icons.Status));
        web.MapPost("/api/resource-progress/retry",async()=>JsonResult(await icons.RefreshAsync()));
    }

    /// <summary>按编号查物品。目录有近 30 万条，图标和悬停不能每次从头找。</summary>
    private async Task<GmCatalogItem?> CatalogItemAsync(long id)
        =>(await CatalogByIdAsync()).GetValueOrDefault(id);

    private async Task<Dictionary<long,GmCatalogItem>> CatalogByIdAsync()
    {
        var catalog=await CatalogAsync();
        lock(catalogSync)
        {
            if(catalogIndex is not {} index||!ReferenceEquals(index.Items,catalog))
            {
                var rows=new Dictionary<long,GmCatalogItem>(catalog.Length);
                // 同编号有多条时，和原来的查找顺序一样取第一条；第一条没有图标才换成有图标的。
                foreach(var item in catalog)
                    if(!rows.TryAdd(item.Id,item)&&rows[item.Id] is {IconPath.Length:0} first&&item.IconPath.Length!=0)
                        rows[item.Id]=first with {IconPath=item.IconPath,IconIndex=item.IconIndex};
                catalogIndex=index=(catalog,rows,catalog.Where(item=>item.SetId>0&&item.Name.Length!=0&&!item.Name.StartsWith("name_",StringComparison.Ordinal)).ToLookup(item=>item.SetId,item=>item.Name));
            }
            return index.ById;
        }
    }

    private async Task<Dictionary<long,string>> NamesAsync()
    {
        var catalog=await CatalogAsync();
        lock(catalogSync)
        {
            if(catalogNames is {} known&&ReferenceEquals(known.Items,catalog))return known.Names;
            var result=new Dictionary<long,string>(catalog.Length);
            foreach(var item in catalog)
                if(!string.IsNullOrEmpty(item.Name))result[item.Id]=item.Name;
            catalogNames=(catalog,result);
            return result;
        }
    }

    private static object? ItemGrowth(string attributes)
    {
        try
        {
            using var document=JsonDocument.Parse(attributes);
            var value=document.RootElement;
            long upgrade=Number(value,"Reinforcement"),forge=Number(value,"Forge");
            long amplifyType=Number(value,"AmplificationType"),amplifyValue=Number(value,"AmplificationValue");
            if(upgrade==0&&forge==0&&amplifyType==0)return null;
            return new {upgrade,amplifyType,amplifyValue,forge};
        }
        catch(JsonException) { return null; }
    }

    internal static string[] PackageJobs(ushort mask)
        =>mask==0||mask==ushort.MaxValue?["[all]"]:[..JobNames.Where((_,index)=>index<16&&(mask&(1<<index))!=0)];

    private async Task<IResult> BuildPackageAsync(long id)
    {
        try
        {
            var definition=commerce.EnsureGiftBox(checked((uint)id));
            if(definition is null)return Error("该物品没有可读取的礼盒定义。",404,true);
            var catalog=await CatalogAsync();
            var names=await NamesAsync();
            var catalogItem=await CatalogItemAsync(id);
            bool openable=true;
            // 专栏实例不使用普通背包模板；预览沿用实际开盒路径的目录判定。
            bool compass=LocalWeiyangCompass.IsGiftBox(definition)&&definition.Usage is null&&definition.Materials.IsEmpty;
            string? Refusal(LocalGiftBoxReward reward,string? category)
                =>reward.UnavailableReason??category??(reward.Template is null&&!compass?"开箱目录没有可发放模板":null);
            object Member(LocalGiftBoxReward reward,LocalGiftBoxCategory category)
            {
                bool stigma=id==LocalTalismanRules.StigmaSelectionBox&&items.Talismans.Rules.SelectionEntry(definition,category,reward.TemplateId)!=null;
                string? refusal=stigma?null:Refusal(reward,category.UnavailableReason);
                if(refusal is not null)openable=false;
                return new
                {
                    itemId=reward.TemplateId,name=names.GetValueOrDefault(reward.TemplateId,""),
                    count=reward.Count,refusal
                };
            }
            var groups=new List<object>();
            foreach(var pool in definition.RandomPools)
            {
                decimal total=pool.Entries.Sum(entry=>(decimal)entry.Weight);
                var members=new List<object>();
                foreach(var entry in pool.Entries)
                {
                    string? refusal=Refusal(entry.Reward,pool.UnavailableReason);
                    if(refusal is not null)openable=false;
                    members.Add(new
                    {
                        itemId=entry.Reward.TemplateId,name=names.GetValueOrDefault(entry.Reward.TemplateId,""),
                        count=entry.Reward.Count,weight=entry.Weight,
                        chance=total>0?(double)(entry.Weight/total):0,refusal
                    });
                }
                groups.Add(new
                {
                    source="random",index=groups.Count,draws=pool.DrawCount,category=Array.Empty<int>(),selectCount=0,members
                });
            }
            bool fixedBox=definition.SelectionCount<0;
            foreach(var category in definition.Categories)
            {
                var members=category.Rewards.Select(reward=>Member(reward,category)).ToArray();
                groups.Add(new
                {
                    source=fixedBox?"fixed":"selection",index=category.Index,
                    category=new[]{(int)category.Index,(int)category.SubIndex},
                    selectCount=definition.SelectionCount<=0?members.Length:definition.SelectionCount,members
                });
            }
            var template=definition.Template;
            return JsonResult(new
            {
                itemId=id,name=names.GetValueOrDefault(id,""),type=catalogItem?.Group??"",
                minimumLevel=template?.MinimumLevel??0,
                jobs=PackageJobs(template?.UsableJobs??ushort.MaxValue),openable,groups
            });
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebPackageReadFailed {Item}",id);
            return Error("礼盒内容暂不可用："+error.Message,503);
        }
    }

    internal static IEnumerable<GmCatalogItem> SearchCatalog(IEnumerable<GmCatalogItem> catalog,string? query)
    {
        if(string.IsNullOrWhiteSpace(query))return catalog;
        string term=query.Trim();
        bool numeric=term.Length<=10&&term.All(char.IsAsciiDigit);
        // Only Chinese names support gaps. IDs, paths and mixed queries keep their literal meaning.
        bool allowGaps=term.Length>=2&&term.All(c=>c is >= '\u3400' and <= '\u4DBF' or >= '\u4E00' and <= '\u9FFF');
        string? initials=term.Length is >=2 and <=60&&term.All(char.IsAsciiLetter)?term.ToUpperInvariant():null;
        List<GmCatalogItem> exact=[],continuous=[],ordered=[],abbreviated=[];
        foreach(var item in catalog)
        {
            string? id=numeric?item.Id.ToString(CultureInfo.InvariantCulture):null;
            if(id==term||item.Name.Equals(term,StringComparison.OrdinalIgnoreCase)||item.Path.Equals(term,StringComparison.OrdinalIgnoreCase))
                exact.Add(item);
            else if(item.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||id?.Contains(term,StringComparison.Ordinal)==true
                ||item.Path.Contains(term,StringComparison.OrdinalIgnoreCase))
                continuous.Add(item);
            else if(allowGaps&&InOrder(item.Name,term))ordered.Add(item);
            else if(initials is not null&&GmCatalogInitials.Matches(item.Name,initials))abbreviated.Add(item);
        }
        // Keep the original catalog order within each tier, including duplicate names across pages.
        return exact.Concat(continuous).Concat(ordered).Concat(abbreviated);

        static bool InOrder(string name,string term)
        {
            if(name.Length<term.Length)return false;
            int next=0;
            foreach(char c in name)
                if(c==term[next]&&++next==term.Length)return true;
            return false;
        }
    }

    internal static string CatalogJobLabel(string? jobs)
    {
        ushort mask=JobMask(jobs);
        return mask switch
        {
            0=>"职业未识别",
            ushort.MaxValue=>"全职业",
            _=>string.Join("、",PackageJobs(mask))
        };
    }

    private async Task<IResult> SearchEquipment(HttpContext context,CancellationToken token)
    {
        try
        {
            var catalog=await CatalogAsync();
            string? query=context.Request.Query["q"].FirstOrDefault()?.Trim();
            string? type=context.Request.Query["type"].FirstOrDefault()?.Trim();
            int offset=ParseInt(context.Request.Query["offset"],0);
            int limit=Math.Clamp(ParseInt(context.Request.Query["limit"],35),1,200);
            int minimumLevel=ParseInt(context.Request.Query["minLevel"],0);
            int maximumLevel=ParseInt(context.Request.Query["maxLevel"],150);
            int rarity=ParseInt(context.Request.Query["rarity"],-1);
            int job=ParseInt(context.Request.Query["job"],-1);
            string? label=TypeLabel(type);
            var filtered=SearchCatalog(catalog.Where(item=>item.Kind=="equipment"),query);
            if(label is not null)
                filtered=filtered.Where(item=>EquipmentType(item.Path)==label);
            // 时装也是 equipment 目录中的记录。先按同一套部位分类，再计算页数。
            string? group=context.Request.Query["group"].FirstOrDefault();
            if(group is "avatar" or "equipment")
                filtered=filtered.Where(item=>EquipmentType(item.Path).EndsWith("avatar",StringComparison.Ordinal)==(group=="avatar"));
            if(minimumLevel>0)filtered=filtered.Where(item=>item.Level>=minimumLevel);
            if(maximumLevel>0)filtered=filtered.Where(item=>item.Level<=maximumLevel);
            if(rarity>=0)filtered=filtered.Where(item=>item.Rarity==rarity);
            if(job>=0&&job<JobLabels.Length)filtered=filtered.Where(item=>(JobMask(item.Jobs)&(1<<job))!=0);
            var rows=filtered.ToArray();
            object[] page=rows.Skip(offset).Take(limit).Select(item=>new
            {
                id=item.Id,name=DisplayName(item),level=item.Level,rarity=item.Rarity,type=EquipmentType(item.Path),jobs=item.Jobs,
                jobLabel=CatalogJobLabel(item.Jobs),path=item.Path,durability="—",server=false,setId=item.SetId
            }).ToArray();
            return JsonResult(new {total=rows.Length,items=page});
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException)
        {
            log.LogWarning(error,"GmWebEquipmentSearchFailed");
            return Error("物品目录暂不可用："+error.Message,503);
        }
    }

    private async Task<IResult> SearchStackables(HttpContext context,CancellationToken token)
    {
        try
        {
            var catalog=await CatalogAsync();
            string? query=context.Request.Query["q"].FirstOrDefault()?.Trim();
            string? type=context.Request.Query["type"].FirstOrDefault()?.Trim();
            int offset=ParseInt(context.Request.Query["offset"],0);
            int limit=Math.Clamp(ParseInt(context.Request.Query["limit"],30),1,200);
            var filtered=SearchCatalog(catalog.Where(item=>item.Kind=="stackable"),query);
            if(!string.IsNullOrEmpty(type))
                filtered=filtered.Where(item=>string.Equals(item.Group,type,StringComparison.OrdinalIgnoreCase));
            var rows=filtered.ToArray();
            object[] page=rows.Skip(offset).Take(limit).Select(item=>new
            {
                id=item.Id,name=DisplayName(item),type=item.Group,level=item.Level,rarity=item.Rarity
            }).ToArray();
            return JsonResult(new {total=rows.Length,items=page});
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException)
        {
            log.LogWarning(error,"GmWebStackableSearchFailed");
            return Error("物品目录暂不可用："+error.Message,503);
        }
    }

    private async Task<IResult> SearchStackableTypes()
    {
        try
        {
            var catalog=await CatalogAsync();
            var types=catalog.Where(item=>item.Kind=="stackable").GroupBy(item=>item.Group,StringComparer.Ordinal)
                .Select(group=>new {type=group.Key,label=group.Key,count=group.Count()}).ToArray();
            return JsonResult(types);
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException)
        {
            log.LogWarning(error,"GmWebStackableTypesFailed");
            return Error("物品目录暂不可用："+error.Message,503);
        }
    }

    private async Task<IResult> SearchServerItems(HttpContext context,CancellationToken token)
    {
        try
        {
            var catalog=await CatalogAsync();
            string? query=context.Request.Query["q"].FirstOrDefault()?.Trim();
            int limit=Math.Clamp(ParseInt(context.Request.Query["limit"],60),1,200);
            var filtered=SearchCatalog(catalog,query);
            return JsonResult(filtered.Take(limit).Select(item=>new
            {
                id=item.Id,name=DisplayName(item),kind=item.Kind,
                type=item.Kind=="equipment"?EquipmentType(item.Path):item.Group,
                minimumLevel=item.Level,rarity=item.Rarity,jobs=item.Jobs,jobLabel=CatalogJobLabel(item.Jobs),path=item.Path,setId=item.SetId
            }).ToArray());
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException)
        {
            log.LogWarning(error,"GmWebServerItemSearchFailed");
            return Error("物品目录暂不可用："+error.Message,503);
        }
    }

    private async Task<IResult> BrowseServerItems(HttpContext context,CancellationToken token)
    {
        try
        {
            var catalog=await CatalogAsync();
            string? kind=context.Request.Query["kind"].FirstOrDefault()?.Trim();
            string? type=Unwrap(context.Request.Query["type"].FirstOrDefault());
            string? query=context.Request.Query["q"].FirstOrDefault()?.Trim();
            int offset=ParseInt(context.Request.Query["offset"],0);
            int limit=Math.Clamp(ParseInt(context.Request.Query["limit"],35),1,200);
            int minimumLevel=ParseInt(context.Request.Query["minLevel"],0);
            int maximumLevel=ParseInt(context.Request.Query["maxLevel"],150);
            int rarity=ParseInt(context.Request.Query["rarity"],-1);
            int job=JobIndex(Unwrap(context.Request.Query["job"].FirstOrDefault()));
            IEnumerable<GmCatalogItem> filtered=catalog;
            if(!string.IsNullOrEmpty(kind))filtered=filtered.Where(item=>item.Kind==kind);
            if(!string.IsNullOrEmpty(type))
                filtered=filtered.Where(item=>string.Equals(
                    item.Kind=="equipment"?EquipmentType(item.Path):item.Group,type,StringComparison.OrdinalIgnoreCase));
            filtered=SearchCatalog(filtered,query);
            if(minimumLevel>0)filtered=filtered.Where(item=>item.Level>=minimumLevel);
            if(maximumLevel>0)filtered=filtered.Where(item=>item.Level<=maximumLevel);
            if(rarity>=0)filtered=filtered.Where(item=>item.Rarity==rarity);
            if(job>=0)filtered=filtered.Where(item=>(JobMask(item.Jobs)&(1<<job))!=0);
            var rows=filtered.ToArray();
            object[] page=rows.Skip(offset).Take(limit).Select(item=>new
            {
                id=item.Id,name=DisplayName(item),level=item.Level,rarity=item.Rarity,
                type=item.Kind=="equipment"?EquipmentType(item.Path):item.Group,jobs=item.Jobs,
                jobLabel=CatalogJobLabel(item.Jobs),path=item.Path,setId=item.SetId
            }).ToArray();
            return JsonResult(new {total=rows.Length,rows=page});
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException)
        {
            log.LogWarning(error,"GmWebServerItemBrowseFailed");
            return Error("物品目录暂不可用："+error.Message,503);
        }
    }

    private async Task<IResult> ServerItemCategories()
    {
        try
        {
            var catalog=await CatalogAsync();
            var rows=catalog.Select(item=>new
            {
                kind=item.Kind,type=item.Kind=="equipment"?EquipmentType(item.Path):item.Group
            }).GroupBy(item=>(item.kind,item.type))
                .Select(group=>new {kind=group.Key.kind,type=group.Key.type,label=group.Key.type,count=group.Count()})
                .OrderBy(item=>item.kind,StringComparer.Ordinal).ThenBy(item=>item.type,StringComparer.Ordinal).ToArray();
            return JsonResult(rows);
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException)
        {
            log.LogWarning(error,"GmWebServerItemCategoriesFailed");
            return Error("物品目录暂不可用："+error.Message,503);
        }
    }

    private async Task<IResult> ItemLabelsAsync()
    {
        try
        {
            var catalog=await CatalogAsync();
            int[] present=catalog.Select(item=>item.Rarity).Distinct().Order().ToArray();
            var rarities=new Dictionary<string,string>(StringComparer.Ordinal);
            for(int rarity=0;rarity<RarityNames.Length;rarity++)rarities[rarity.ToString(CultureInfo.InvariantCulture)]=RarityNames[rarity];
            foreach(int rarity in present)
                if(!rarities.ContainsKey(rarity.ToString(CultureInfo.InvariantCulture)))
                    rarities[rarity.ToString(CultureInfo.InvariantCulture)]=$"品质 {rarity}";
            return JsonResult(new {rarities,presentRarities=present});
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException)
        {
            log.LogWarning(error,"GmWebItemLabelsFailed");
            return Error("物品目录暂不可用："+error.Message,503);
        }
    }

    private async Task<IResult> ItemDetail(long id)
    {
        try
        {
            var item=await CatalogItemAsync(id);
            var template=PrepareTemplate(checked((uint)id));
            string kind=item?.Kind??(template switch
            {
                {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment}=>"equipment",
                {Kind:LocalItemKind.Stackable}=>"stackable",_=>"unknown"
            });
            uint maximum=template is null?1:LocalMailboxRules.GmMailMaximumCount(template);
            // 符文和护石只能进专用栏，走存档直发；奖池表较大，只在路径相符时读取。
            var stone=item?.Path is {} path&&(path.Contains("rune/",StringComparison.OrdinalIgnoreCase)||path.Contains("talisman/",StringComparison.OrdinalIgnoreCase))
                ?items.Talismans.Rules.Find(checked((uint)id)):null;
            if(stone is not null)maximum=stone.Rune?240u:80u;
            // 普通邮件不创建宠物、宠物装备或时装的明细。这里与 manage-items 共用同一完整模板。
            LocalGiftSpecialProduct? special=null;
            if(NativeEditing&&template is null&&stone is null&&item is {Kind:"equipment"}&&commerce is LocalCommerceCatalog products)
            {
                try
                {
                    products.PrepareGmSpecialItem(item.Id);
                    special=products.FindGmSpecialItem(item.Id);
                }
                catch(Exception ex) when(ex is InvalidDataException or IOException or KeyNotFoundException or OverflowException)
                {
                    return JsonResult(new {id,kind,grantable=false,refusal="无法读取该物品的完整发放模板。"});
                }
            }
            int[] abilities=special is {Template.Kind:LocalSpecialItemKind.Avatar}
                ?special.Abilities.Where(x=>x.Key!=255&&(x.Value&special.Template.UsableJobs)!=0).Select(x=>(int)x.Key).Order().ToArray():[];
            string grant=stone is not null?"talisman":special?.Template.Kind switch
            {
                LocalSpecialItemKind.Avatar=>"avatar",LocalSpecialItemKind.Pet or LocalSpecialItemKind.PetArtifact=>"creature",_=>"mail"
            };
            if(special is not null)
            {
                var bag=LocalSpecialAssetsRules.Bag(special.Template.Kind);
                maximum=special.Template.Kind==LocalSpecialItemKind.Avatar?255u:(uint)(bag.Last-bag.First+1);
            }
            bool grantable=template is not null||stone is not null||special is not null&&(grant!="avatar"||abilities.Length!=0);
            bool equipment=template is not null&&template.Kind is (LocalItemKind.Weapon or LocalItemKind.Equipment);
            bool upgradesAllowed=equipment&&template is not null&&!template.PvfGiftItem&&!template.CashPackage&&!template.CashPackageReward;
            bool weapon=template?.Kind==LocalItemKind.Weapon;
            // 有等级的附魔宝珠：等级集合来自 PVF 其对应附魔卡的 [enchant index]。
            int[] enchantLevels=template is {Kind:LocalItemKind.Stackable} && equipmentCraft is not null
                &&(item is null||item.Group is "enchant waste" or "auto enchant")
                &&equipmentCraft.FindEnchant(template.TemplateId) is {UpgradeLevels.Length:>0} enchant
                ?enchant.UpgradeLevels.Select(x=>(int)x).ToArray():[];
            return JsonResult(new
            {
                id,name=item is null?$"物品 #{id}":DisplayName(item),kind,
                type=item is null?"":item.Kind=="equipment"?EquipmentType(item.Path):item.Group,
                level=stone?.Level??template?.MinimumLevel??special?.Template.MinimumLevel??0,rarity=item?.Rarity??0,grantable,setId=item?.SetId??-1,
                refusal=grantable?null:grant=="avatar"?"该时装没有可用属性。":"该物品暂不支持网页 GM 邮件发放。",grant,maximumCount=maximum,
                abilities,lifetimeSeconds=special?.Template.RelativeLifetimeSeconds,
                reinforceMaximum=upgradesAllowed?31:0,forgeMaximum=upgradesAllowed&&weapon?8:0,remodel=false,
                enchantLevels,
                amplifyRefusal=operators.AmplificationRefusal(template,1,out _),
                reinforceRefusal=upgradesAllowed?null:"当前物品不支持网页自定义强化。",
                forgeRefusal=upgradesAllowed&&weapon?null:"仅武器支持网页自定义锻造。"
            });
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException or OverflowException)
        {
            log.LogWarning(error,"GmWebItemDetailFailed {Id}",id);
            return Error("物品信息暂不可用："+error.Message,503);
        }
    }

    /// <summary>一次取多件物品的显示信息。背包、邮件列表不必每件发一次请求。</summary>
    private async Task<IResult> ItemResources(HttpContext context)
    {
        context.Response.Headers.CacheControl="private, max-age=600";
        var rows=new Dictionary<string,object>();
        // Lists only need the catalog. Preserve descriptions for existing callers;
        // hovering an item fetches the full description through ItemResource.
        bool summary=context.Request.Query["summary"].FirstOrDefault()=="1";
        foreach(string text in (context.Request.Query["ids"].FirstOrDefault()??"").Split(',').Take(200))
        {
            if(!uint.TryParse(text,out uint id)||rows.ContainsKey(text))continue;
            var item=await CatalogItemAsync(id);
            string description="";
            if(!summary && item is not null)
                try{description=items.GmItemDescription(item.Path);}
                catch(Exception ex) when(ex is IOException or InvalidDataException or OverflowException)
                {log.LogDebug(ex,"GmWebDescriptionUnavailable {Item}",id);}
            rows[text]=item is null?new {kind="unknown",detail=(object?)null}:new
            {
                kind=item.Kind,
                detail=new {item=new {id,name=DisplayName(item),rarity=item.Rarity},
                    equipment_type=item.Kind=="equipment"?EquipmentType(item.Path):item.Group,minimum_level=item.Level,description,
                    jobLabel=item.Kind=="equipment"?CatalogJobLabel(item.Jobs):null}
            };
        }
        return JsonResult(rows);
    }

    private async Task<IResult> ItemResource(long id)
    {
        try
        {
            var item=await CatalogItemAsync(id);
            if(item is null)return JsonResult(new {kind="unknown",detail=(object?)null});
            string type=item.Kind=="equipment"?EquipmentType(item.Path):item.Group;
            string description="";
            Dictionary<string,string[]>? fields=null;
            try { description=items.GmItemDescription(item.Path);fields=items.GmItemFields(item.Path); }
            catch(Exception ex) when(ex is IOException or InvalidDataException or OverflowException)
            {
                // Retired/unreadable entries still have usable catalog information.
                log.LogDebug(ex,"GmWebDescriptionUnavailable {Item}",item.Id);
            }
            var template=PrepareTemplate(item.Id);
            uint? stackLimit=item.Kind=="stackable"?template?.StackLimit:null;
            ushort? durability=template?.MaximumDurability is >0 and var maximum?maximum:null;
            // CatalogItemAsync 已经建好索引。
            string[]? set=item.SetId<=0?null:catalogIndex!.Value.Sets[item.SetId].Distinct().Take(12).ToArray();
            object? contents=item.Kind=="stackable"?await BoxContentsAsync(item.Id):null;
            return JsonResult(new
            {
                kind=item.Kind,
                detail=new {item=new {id,name=DisplayName(item),rarity=item.Rarity,stackLimit,durability},
                    equipment_type=type,minimum_level=item.Level,description,fields,set,contents,
                    jobLabel=item.Kind=="equipment"?CatalogJobLabel(item.Jobs):null}
            });
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException)
        {
            log.LogWarning(error,"GmWebItemResourceFailed {Id}",id);
            return Error("物品资源暂不可用："+error.Message,503);
        }
    }

    /// <summary>礼盒里有什么。不是礼盒，或礼盒定义读不出来时为空。</summary>
    private async Task<object?> BoxContentsAsync(uint id)
    {
        try
        {
            if(commerce.EnsureGiftBox(id) is not {} box)return null;
            var rows=box.RandomPools.SelectMany(pool=>
                {
                    double total=pool.Entries.Sum(entry=>(double)entry.Weight);
                    return pool.Entries.Select(entry=>(entry.Reward,Chance:total>0?(double?)(entry.Weight/total):null));
                }).Concat(box.Categories.SelectMany(category=>category.Rewards.Select(reward=>(Reward:reward,Chance:(double?)null)))).ToArray();
            if(rows.Length==0)return null;
            var shown=new List<object>();
            foreach(var (reward,chance) in rows.Take(20))
                shown.Add(new {id=reward.TemplateId,name=await CatalogItemAsync(reward.TemplateId) is {} item?DisplayName(item):$"物品 #{reward.TemplateId}",
                    count=reward.Count,chance});
            return new {total=rows.Length,choose=box.SelectionCount>0?box.SelectionCount:0,items=shown};
        }
        catch(Exception error) when(error is IOException or InvalidDataException or OverflowException or InvalidOperationException or KeyNotFoundException)
        {
            log.LogDebug(error,"GmWebBoxContentsUnavailable {Item}",id);
            return null;
        }
    }

    private async Task<IResult> ItemIcon(long id,HttpContext context)
    {
        try
        {
            var item=await CatalogItemAsync(id);
            if(item is not {IconPath.Length:>0}||!icons.TryGetPng(item.IconPath,item.IconIndex,out byte[] png))return Results.NotFound();
            // The same immutable client image can be reused across pages; icons
            // dominate the visible character/equipment sheets.
            context.Response.Headers.CacheControl="private,max-age=86400";
            return Results.File(png,"image/png");
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            log.LogWarning(error,"GmWebItemIconFailed {Id}",id);
            return Error("物品图标暂不可用，请检查客户端 ImagePacks2。",503);
        }
    }

    private async Task<IResult> SetItems(long id,HttpContext context)
    {
        try
        {
            int job=ParseInt(context.Request.Query["job"],-1);
            var candidates=(await CatalogAsync()).Where(item=>item.Kind=="equipment"&&item.SetId==id)
                .Where(item=>job<0||job>=JobLabels.Length||(JobMask(item.Jobs)&(1<<job))!=0)
                .ToArray();
            // A set index can contain permanent, timed, level-97/100 and event
            // duplicates of the same slot. Grant one canonical piece per slot/
            // name: highest level, then lowest template ID (the stable base row).
            var members=candidates
                .GroupBy(item=>(Type:EquipmentType(item.Path),Name:Regex.Replace(Regex.Replace(DisplayName(item),@"^\[[^\]]+\]\s*",""),@"\s*[（(]\d+\s*[天日][)）]\s*$","")))
                .Select(group=>group.OrderByDescending(item=>item.Level).ThenBy(item=>item.Id).First())
                .OrderBy(item=>item.Id).ToArray();
            if(members.Length==0)return Error("该装备没有可发放的套装成员。",404);
            return JsonResult(new
            {
                id,count=members.Length,
                items=members.Select(item=>new
                {
                    id=item.Id,name=DisplayName(item),type=EquipmentType(item.Path),jobs=item.Jobs,jobLabel=CatalogJobLabel(item.Jobs),
                    level=item.Level,rarity=item.Rarity,iconPath=item.IconPath,iconIndex=item.IconIndex
                })
            });
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException)
        {
            log.LogWarning(error,"GmWebSetReadFailed {SetId}",id);
            return Error("套装目录暂不可用："+error.Message,503);
        }
    }

    private async Task<GmCatalogItem[]> CatalogAsync()
    {
        // Share a single cache writer between the first item-label, equipment and search requests.
        Task<GmCatalogItem[]> task;
        lock(catalogSync)task=catalogTask??=LoadCatalogAsync();
        try { return await task; }
        catch
        {
            lock(catalogSync)if(ReferenceEquals(catalogTask,task))catalogTask=null;
            throw;
        }
    }
    private async Task<GmCatalogItem[]> LoadCatalogAsync()
    {
        var result=await GmItemCatalog.LoadAsync(pvfPath,profilePath,Path.Combine(root,"runtime","cache","gm-web-item-index.json"));
        return result.Items;
    }

    private LocalItemTemplate? PrepareTemplate(uint id)
    {
        prepareGate.Wait();
        try
        {
            items.PrepareGm(id);
            return items.GetGm(id);
        }
        catch(Exception error) when(error is InvalidDataException or KeyNotFoundException or FileNotFoundException or OverflowException or IOException)
        {
            return null;
        }
        finally { prepareGate.Release(); }
    }

    private static int ParseInt(string? text,int fallback)=>int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out int value)?value:fallback;
    private static string DisplayName(GmCatalogItem item)=>string.IsNullOrWhiteSpace(item.Name)?$"物品 #{item.Id}":item.Name;

    private static string? TypeLabel(string? code)=>string.IsNullOrWhiteSpace(code)?null:code;

    private static string? Unwrap(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        value=value.Trim();
        if(value.Length>=2&&value[0]=='['&&value[^1]==']')value=value[1..^1];
        return value.Trim();
    }

    private static int JobIndex(string? label)
    {
        label=Unwrap(label);
        if(string.IsNullOrEmpty(label)||label.Equals("all",StringComparison.OrdinalIgnoreCase))return -1;
        return Array.FindIndex(JobLabels,item=>item.Equals(label,StringComparison.OrdinalIgnoreCase));
    }

    internal static ushort JobMask(string? jobs)
    {
        if(string.IsNullOrWhiteSpace(jobs)||jobs.Trim().Equals("all",StringComparison.OrdinalIgnoreCase))return ushort.MaxValue;
        ushort mask=0;
        foreach(string part in jobs.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
        {
            int index=JobIndex(part);
            if(index>=0)mask|=(ushort)(1<<index);
        }
        return mask;
    }

    internal static string EquipmentType(string path)
    {
        string[] segments=path.Replace('\\','/').Split('/',StringSplitOptions.RemoveEmptyEntries);
        string segment=segments.Length>3&&segments[0]=="equipment"&&segments[1]=="character"?segments[3]
            :segments.Length>1?segments[1]:"";
        if(segment=="creature"&&segments.Length>2&&segments[2] is "artifact_red" or "artifact_green" or "artifact_blue")
            return segments[2].Replace('_',' ');
        if(segment is "avatar" or "at_avatar")
        {
            string sub=segments.Length>4?segments[4]:"";
            return sub switch
            {
                "cap"=>"hat avatar","hair"=>"hair avatar","face"=>"face avatar","neck"=>"breast avatar",
                "coat"=>"coat avatar","belt"=>"waist avatar","pants"=>"pants avatar","shoes"=>"shoes avatar",
                "skin"=>"skin avatar","weapon"=>"weapon avatar","aura"=>"aurora avatar",_=>"avatar"
            };
        }
        return segment switch
        {
            "weapon"=>"weapon","jacket"=>"coat","pants"=>"pants","shoes"=>"shoes","shoulder"=>"shoulder","belt"=>"waist",
            "wrist"=>"wrist","ring"=>"ring","amulet"=>"amulet","support"=>"support","magicstone"=>"magic stone",
            "earring"=>"earring","title"=>"title name","talisman"=>"talisman","creature"=>"creature",_=>"equipment"
        };
    }
}
