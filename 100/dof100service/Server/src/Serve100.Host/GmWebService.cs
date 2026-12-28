using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

/// <summary>
/// Local web GM console. It serves the extracted GM web assets and maps the
/// console's core read/write views to the existing local account, asset and
/// operator paths instead of creating a second player database owner.
/// </summary>
public sealed partial class GmWebService(string root,string pvfPath,string? profilePath,string database,
    LocalGmOperatorService operators,LocalPvfItemTemplates items,ILocalQuestCatalog quests,ILocalCommerceCatalog commerce,
    ILogger<GmWebService> log,SqliteStateStore? store=null,LocalSkillCatalog? skillCatalog=null,
    ILocalProgressionCatalog? growthCatalog=null,string? clientRoot=null,ILocalFateCatalog? fates=null) : IHostedService
{
    // Stable loopback endpoint: the console and an already-open browser tab keep
    // the same address across server restarts. SERVE100_GM_WEB_URL remains an
    // explicit local override for tests or conflict recovery.
    public const int DefaultPort=5700;
    public const string DefaultUrl="http://127.0.0.1:5700/";
    private bool NativeEditing=>store!=null&&Path.GetFileName(database).Equals("players.sqlite3",StringComparison.OrdinalIgnoreCase);
    private bool CanChangeAdvancement=>NativeEditing&&skillCatalog!=null&&growthCatalog!=null;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    internal static readonly string[] JobNames=
    [
        "鬼剑士（男）","格斗家（女）","神枪手（男）","魔法师（女）","圣职者（男）","神枪手（女）","暗夜使者",
        "格斗家（男）","魔法师（男）","黑暗武士","缔造者","鬼剑士（女）","守护者","魔枪士","圣职者（女）","枪剑士"
    ];
    private static readonly string[] JobLabels=
    [
        "swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage",
        "demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"
    ];
    private static readonly string[] RarityNames=["普通","高级","稀有","神器","史诗","勇者","传说","神话"];
    private static readonly (string Key,bool Implemented)[] CapabilityRows=
    [
        ("account.premium",false),("adventure.exp",false),("adventure.mercenary",false),("adventure.view",false),
        ("character.creatures",false),("character.equipment-options",false),("character.talismans",false),
        ("character.set-sp",true),("character.set-tp",true),("character.reset-skills",true),("character.fatigue",true),
        ("drop.catalog",false),("dungeon.difficulty-catalog",false),("dungeon.unlock",false),
        ("give.amplify",true),("give.browse",true),("give.package",true),("give.search",true),
        ("give.skin-card",false),("give.weiyang",false),("guild.hall",false),("mail.delete",true),
        ("quest.accept",true),("quest.ready",true),("raid.ozma-guide",true),("raid.ozma-guide-start",true),
        ("raid.quotas-reset",false),("storage.capacity",true),
        ("storage.gold",true),("storage.move",true),("storage.sort",true)
    ];
    private readonly object catalogSync=new();
    private readonly SemaphoreSlim prepareGate=new(1,1);
    private readonly ItemIconService icons=new(clientRoot??"",Path.Combine(root,"runtime","cache","gm-icons"));
    private Task<GmCatalogItem[]>? catalogTask;
    private (GmCatalogItem[] Items,Dictionary<long,GmCatalogItem> ById,ILookup<long,string> Sets)? catalogIndex;
    private (GmCatalogItem[] Items,Dictionary<long,string> Names)? catalogNames;
    private WebApplication? app;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            string webRoot=Path.Combine(root,"GmWeb");
            if(!Directory.Exists(webRoot))
            {
                log.LogWarning("GmWebAssetsMissing {Path}",webRoot);
                return;
            }
            var builder=WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args=[],ContentRootPath=root,WebRootPath=webRoot,ApplicationName=typeof(GmWebService).Assembly.GetName().Name
            });
            builder.Logging.ClearProviders();
            // Loopback-only by default. A fixed port lets the console and an open
            // GM tab reconnect after a server restart instead of showing
            // "等待连接" forever on the previous random port.
            string gmUrl=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_URL")??$"http://127.0.0.1:{DefaultPort}";
            bool publicDebug=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC")=="1";
            builder.WebHost.UseUrls(gmUrl);
            var web=builder.Build();
            var access=new GmWebAccess(Path.Combine(root,"runtime","gm-access.json"));
            web.Use(async (context,next)=>
            {
                string host=context.Request.Host.Value??"";
                int port=context.Connection.LocalPort;
                bool loopback=context.Connection.RemoteIpAddress is { } remote&&IPAddress.IsLoopback(remote);
                bool expectedHost=host==$"127.0.0.1:{port}"||host==$"localhost:{port}";
                if(!publicDebug&&(!loopback||!expectedHost))
                {
                    context.Response.StatusCode=403;
                    return;
                }
                if(publicDebug&&!expectedHost&&host.Length==0)
                {
                    context.Response.StatusCode=403;
                    return;
                }
                if(!HttpMethods.IsGet(context.Request.Method)&&!HttpMethods.IsHead(context.Request.Method)
                    &&(context.Request.Headers.Origin!=$"http://{host}"||context.Request.Headers["X-GM-Request"]!="1"))
                {
                    context.Response.StatusCode=403;
                    return;
                }
                // API responses are live state; static pages/scripts/icons revalidate
                // with ETag instead of being downloaded again on every refresh.
                // PVF 目录类接口在一次服务运行内不变，短缓存即可避免翻页反复读取。
                var at=context.Request.Path;
                context.Response.Headers.CacheControl=!at.StartsWithSegments("/api")?"no-cache"
                    :HttpMethods.IsGet(context.Request.Method)&&(at.StartsWithSegments("/api/resources")||at=="/api/stackable-types")
                        ?"private,max-age=600":"no-store";
                context.Response.Headers["X-Content-Type-Options"]="nosniff";
                context.Response.Headers["Referrer-Policy"]="no-referrer";
                if(!await access.AuthorizeAsync(context,loopback&&expectedHost))return;
                await next();
            });
            web.UseDefaultFiles();
            web.UseStaticFiles();
            if(NativeEditing)
            {
                GmNativeCatalog.Load(root,WardrobeResources);
                GmPvfEquipmentOptions.Bind(WardrobeResources);
            }
            Map(web);
            await web.StartAsync(cancellationToken);
            app=web;
            StartPickupPump();
            string? address=web.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();
            if(address is not null)
            {
                File.WriteAllText(Path.Combine(root,"runtime","gm-web.json"),
                    JsonSerializer.Serialize(new {url=address.TrimEnd('/')+"/",port=new Uri(address).Port},Json));
                log.LogInformation("GmWebReady {Address} ClientUI=NOT_OBSERVED",address);
                // 物品目录和图标索引先在后台备好，第一次打开页面不用等。
                if(clientRoot is not null)_=Task.Run(async()=>{try{icons.Warm();await CatalogItemAsync(0);DungeonRows();}catch(Exception error){log.LogWarning(error,"GmWebWarmupFailed");}},CancellationToken.None);
            }
        }
        catch(Exception error)
        {
            log.LogWarning(error,"GmWebStartupFailed");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await StopPickupPumpAsync();
        if(app is { } web)
        {
            app=null;
            try { await web.StopAsync(cancellationToken); }
            catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) { }
            await web.DisposeAsync();
        }
        try { File.Delete(Path.Combine(root,"runtime","gm-web.json")); }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
    }

    internal static IResult WebStatus(bool databaseAvailable,bool nativeEditing=false)
    {
        return JsonResult(new
        {
            name="DNF100CN GM",version="1.0",configured=true,launcherManaged=true,gmApi="ready",
            message=databaseAvailable?"":"玩家数据库尚未就绪。",
            serverRunning=true,databaseAvailable,onlineMailReady=databaseAvailable,onlineAdminReady=databaseAvailable,nativeEditing,
            offlineProgression=nativeEditing&&databaseAvailable
        });
    }

    private void Map(WebApplication web)
    {
        web.MapGet("/client-inventory.css",()=>Results.Text(icons.InventorySkin,"text/css"));
        web.MapGet("/api/local-assets/skin",()=>JsonResult(GmInventorySkin.Frames));
        web.MapGet("/api/local-assets",(HttpContext context,CancellationToken _)=>LocalAssetIcons(context));
        web.MapGet("/api/status",()=>WebStatus(File.Exists(database),NativeEditing));
        web.MapGet("/api/setup",()=>JsonResult(new {configured=true,launcherManaged=true}));
        web.MapPost("/api/setup",()=>Error("GM 连接由 S9A1 启动器管理。",409));
        web.MapGet("/api/capabilities",()=>JsonResult(Capabilities()));
        web.MapGet("/api/accounts",()=>JsonResult(LoadAccounts()));
        web.MapGet("/api/characters",()=>JsonResult(LoadCharacters()));
        web.MapGet("/api/roster",()=>
        {
            using var db=Open();
            using var tx=db.BeginTransaction(deferred:true);
            var branches=new Dictionary<byte,Dictionary<int,string>>();
            string Profession(byte job,int branch)
            {
                if(branch<=0||skillCatalog==null)return "";
                if(!branches.TryGetValue(job,out var names))
                    branches[job]=names=skillCatalog.AdvancementBranches(job).ToDictionary(b=>(int)b.Id,b=>b.Name);
                return names.GetValueOrDefault(branch,"");
            }
            return JsonResult(new {accounts=ReadAccounts(db,tx),characters=ReadCharacters(db,operators.IsCharacterOnline,Profession,tx)});
        });
        MapTransfers(web);
        MapCdks(web);
        MapWardrobe(web);
        web.MapGet("/api/characters/{id:long}/progress",(long id)=>BuildProgress(id) is { } value?JsonResult(value):NotFound());
        web.MapGet("/api/characters/{id:long}/inventory",(long id)=>BuildInventory(id) is { } value?JsonResult(value):NotFound());
        web.MapGet("/api/characters/{id:long}/mail",(long id)=>BuildSafeMail(id) is { } value?JsonResult(value):NotFound());
        web.MapPost("/api/characters/{id:long}/delete-mail",(long id,HttpContext context,CancellationToken token)=>DeleteMail(id,context,token));
        web.MapGet("/api/characters/{id:long}/quests",(long id)=>BuildQuests(id) is { } value?JsonResult(value):NotFound());
        web.MapPost("/api/characters/{id:long}/quests",(long id,HttpContext context,CancellationToken token)=>EditQuests(id,context,token));
        web.MapPost("/api/characters/{id:long}/complete-quests",(long id,HttpContext context,CancellationToken token)=>CompleteMainQuests(id,context,token));
        web.MapPost("/api/characters/{id:long}/equipment-mail",(long id,HttpContext context,CancellationToken token)=>GrantMail(id,context,token));
        web.MapPost("/api/characters/{id:long}/stackable-mail",(long id,HttpContext context,CancellationToken token)=>GrantMail(id,context,token));
        web.MapPost("/api/characters/{id:long}/gold",(long id,HttpContext context,CancellationToken token)=>AdjustWallet(id,"gold",context,token));
        web.MapPost("/api/characters/{id:long}/cera",(long id,HttpContext context,CancellationToken token)=>AdjustWallet(id,"cera",context,token));
        web.MapPost("/api/characters/{id:long}/level",(long id,HttpContext context,CancellationToken token)=>AdjustProgression(id,"level",context,token));
        web.MapPost("/api/characters/{id:long}/exp",(long id,HttpContext context,CancellationToken token)=>AdjustProgression(id,"exp",context,token));
        web.MapPost("/api/characters/{id:long}/set-sp",(long id,HttpContext context,CancellationToken token)=>AdjustSp(id,context,token));
        web.MapPost("/api/characters/{id:long}/set-tp",(long id,HttpContext context,CancellationToken token)=>AdjustTp(id,context,token));
        web.MapPost("/api/characters/{id:long}/reset-fatigue",(long id,HttpContext context,CancellationToken token)=>ResetFatigue(id,context,token));
        web.MapPost("/api/characters/{id:long}/reset-skills",(long id,HttpContext context,CancellationToken token)=>ResetSkills(id,context,token));
        web.MapPost("/api/characters/{id:long}/ozma-guide",(long id,HttpContext context,CancellationToken token)=>OzmaGuide(id,context,token,start:false));
        web.MapPost("/api/characters/{id:long}/ozma-guide/start",(long id,HttpContext context,CancellationToken token)=>OzmaGuide(id,context,token,start:true));
        web.MapPost("/api/characters/{id:long}/weiyang-lobby",(long id,HttpContext context,CancellationToken token)=>WeiyangLobby(id,context,token));
        web.MapPost("/api/characters/{id:long}/solo-room",(long id,HttpContext context,CancellationToken token)=>SoloRoom(id,context,token));
        web.MapGet("/api/characters/{id:long}/cargo",(long id)=>BuildCargoAsync(id));
        MapCargo(web);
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
        web.MapGet("/api/characters/{id:long}/save-values",(long id)=>SaveGuard(id,_=>Task.FromResult(JsonResult(ReadSaveValues(id)))));
        web.MapPost("/api/characters/{id:long}/save-values",(long id,HttpContext context,CancellationToken token)=>SaveValues(id,context,token));
        web.MapGet("/api/characters/{id:long}/save-table",(long id,string name)=>SaveGuard(id,_=>Task.FromResult(ReadSaveTable(id,name))));
        web.MapPost("/api/characters/{id:long}/save-table",(long id,HttpContext context,CancellationToken token)=>EditSaveTable(id,context,token));
        web.MapGet("/api/resources",(HttpContext context,CancellationToken _)=>ItemResources(context));
        web.MapGet("/api/resources/{id:long}",(long id)=>ItemResource(id));
        web.MapGet("/api/equipment/{id:long}/icon",(long id,HttpContext context)=>ItemIcon(id,context));
        web.MapGet("/api/items/{id:long}/icon",(long id,HttpContext context)=>ItemIcon(id,context));
        web.MapGet("/api/stackables/{id:long}/icon",(long id,HttpContext context)=>ItemIcon(id,context));
        web.MapGet("/api/sets/{id:long}",(long id,HttpContext context)=>SetItems(id,context));
        web.MapGet("/api/resource-progress",()=>JsonResult(icons.Status));
        web.MapPost("/api/resource-progress/retry",async()=>JsonResult(await icons.RefreshAsync()));
        MapOperations(web);
        MapHotUpdate(web);
        MapAuctionBot(web);
        MapPickupAnnounce(web);
        MapGuildSettings(web);
        MapItemQuery(web);
        web.MapMethods("/api/{**rest}",["GET","POST"],(HttpContext context,CancellationToken token)=>DispatchNative(context,token));
    }

    private static IResult JsonResult(object value,int status=200)=>Results.Json(value,Json,statusCode:status);
    private static IResult Error(string message,int status=400,bool notImplemented=false)=>JsonResult(new {error=message,notImplemented},status);
    private static IResult NotFound()=>Error("未找到请求的资源。",404);

    /// <summary>按编号查物品。目录有近 30 万条，图标和悬停不能每次从头找。</summary>
    private async Task<GmCatalogItem?> CatalogItemAsync(long id)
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
            return index.ById.GetValueOrDefault(id);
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

    private async Task<IResult> BuildCargoAsync(long id)
    {
        try
        {
            var row=ReadCharacter(id);
            if(row is null)return NotFound();
            long personalCapacity=0,accountCapacity=0,accountGold=0,accountRevision=0;
            using(var connection=Open())
            {
                string prefix=LocalTablePrefix(connection);
                using(var command=connection.CreateCommand())
                {
                    command.CommandText=$"SELECT personal_capacity_100 FROM {prefix}local_entry_characters WHERE id=$id";
                    command.Parameters.AddWithValue("$id",id);
                    personalCapacity=Convert.ToInt64(command.ExecuteScalar()??0,CultureInfo.InvariantCulture);
                }
                using(var command=connection.CreateCommand())
                {
                    command.CommandText=$"SELECT cargo_capacity,cargo_gold,asset_revision FROM {prefix}local_entry_accounts WHERE account=$account";
                    command.Parameters.AddWithValue("$account",row.Account);
                    using var reader=command.ExecuteReader();
                    if(reader.Read())
                    {
                        accountCapacity=reader.GetInt64(0);
                        accountGold=reader.GetInt64(1);
                        accountRevision=reader.GetInt64(2);
                    }
                }
            }
            var names=await NamesAsync();
            var items=new List<object>();
            using(var connection=Open())
            {
                string prefix=LocalTablePrefix(connection);
                using(var command=connection.CreateCommand())
                {
                    command.CommandText=$"""
                        SELECT template_json,count,location,slot,attributes_json FROM {prefix}local_item_assets
                        WHERE (location=2 AND character_id=$id) OR (location=12 AND account=$account)
                        ORDER BY location,slot,rowid
                        """;
                    command.Parameters.AddWithValue("$id",id);
                    command.Parameters.AddWithValue("$account",row.Account);
                    using var reader=command.ExecuteReader();
                    while(reader.Read())
                    {
                        long templateId=0;
                        try
                        {
                            using var document=JsonDocument.Parse(reader.GetString(0));
                            templateId=Number(document.RootElement,"TemplateId");
                        }
                        catch(JsonException) { continue; }
                        if(templateId<=0)continue;
                        int space=reader.GetInt32(2);
                        items.Add(new
                        {
                            itemId=templateId,name=names.GetValueOrDefault(templateId,""),space,slot=reader.GetInt32(3),
                            count=reader.GetInt64(1),growth=ItemGrowth(reader.GetString(4))
                        });
                    }
                }
                using(var command=connection.CreateCommand())
                {
                    command.CommandText=$"""
                        SELECT template_id,location,slot,attributes_json FROM {prefix}local_weapon_assets
                        WHERE (location=2 AND character_id=$id) OR (location=12 AND account=$account)
                        ORDER BY location,slot,rowid
                        """;
                    command.Parameters.AddWithValue("$id",id);
                    command.Parameters.AddWithValue("$account",row.Account);
                    using var reader=command.ExecuteReader();
                    while(reader.Read())
                    {
                        long templateId=reader.GetInt64(0);
                        if(templateId<=0)continue;
                        items.Add(new
                        {
                            itemId=templateId,name=names.GetValueOrDefault(templateId,""),space=reader.GetInt32(1),
                            slot=reader.GetInt32(2),count=1L,growth=ItemGrowth(reader.GetString(3))
                        });
                    }
                }
            }
            return JsonResult(new
            {
                created=accountCapacity>0,editable=true,items,
                firstCapacity=personalCapacity,accountCapacity,maximumCapacity=CargoMaximum(),accountGold,
                characterGold=row.Gold,revision=accountRevision.ToString(CultureInfo.InvariantCulture),
                characterRevision=row.Revision.ToString(CultureInfo.InvariantCulture)
            });
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException or OverflowException)
        {
            log.LogWarning(error,"GmWebCargoReadFailed {Character}",id);
            return Error("仓库信息暂不可用："+error.Message,503);
        }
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

    private static async Task<JsonElement?> ReadJsonAsync(HttpContext context,CancellationToken token)
    {
        try
        {
            using var document=await JsonDocument.ParseAsync(context.Request.Body,cancellationToken:token);
            return document.RootElement.Clone();
        }
        catch(JsonException) { return null; }
    }

    private static bool TryGet(JsonElement value,string name,out JsonElement result)
    {
        if(value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(name,out result))return true;
        result=default;
        return false;
    }
    private static string? Text(JsonElement value,string name)
        =>TryGet(value,name,out var item)&&item.ValueKind==JsonValueKind.String?item.GetString():null;
    private static long Number(JsonElement value,string name,long fallback=0)
        =>TryGet(value,name,out var item)&&item.ValueKind==JsonValueKind.Number&&item.TryGetInt64(out long result)?result:fallback;

    private SqliteConnection Open()
    {
        var connection=new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource=database,Mode=SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=5
        }.ToString());
        connection.Open();
        return connection;
    }

    // A shared players.sqlite3 keeps native_* unchanged. Resolve the local namespace
    // from this connection, including when a standalone legacy file was renamed.
    internal static string LocalTablePrefix(SqliteConnection connection,SqliteTransaction? tx=null)
    {
        using var command=connection.CreateCommand();
        command.Transaction=tx;
        command.CommandText="SELECT 1 FROM sqlite_schema WHERE type='table' AND name='s9a1_local_entry_characters'";
        return command.ExecuteScalar() is 1L?"s9a1_":"";
    }

    // Keep the legacy grouping number only in standalone saves. Native identities
    // cross the JSON boundary as decimal strings, including values above 2^53.
    private static (string Sql,bool HasRoster) AccountSource(SqliteConnection connection,string prefix,SqliteTransaction? tx=null)
    {
        if(prefix.Length==0)return ("""
            SELECT account,cera,asset_revision,row_number() OVER (ORDER BY account) AS account_id,NULL AS uid
            FROM local_entry_accounts
            """,false);
        using var command=connection.CreateCommand();
        command.Transaction=tx;
        command.CommandText="""
            SELECT name FROM sqlite_schema WHERE type='table' AND name IN ('s9a1_accounts','s9a1_roster','character')
            """;
        using var reader=command.ExecuteReader();
        var tables=new HashSet<string>(StringComparer.Ordinal);
        while(reader.Read())tables.Add(reader.GetString(0));
        bool mapped=tables.Contains("s9a1_accounts");
        string uid=mapped?"CAST(m.native_id AS TEXT)":"NULL";
        string mapping=mapped?"LEFT JOIN s9a1_accounts m ON m.local_key=a.account":"";
        return ($"""
            SELECT a.account,a.cera,a.asset_revision,COALESCE({uid},'local:'||a.account) AS account_id,{uid} AS uid
            FROM s9a1_local_entry_accounts a {mapping}
            WHERE a.account<>'{SqliteStateStore.AuctionBotAccount}'
            """,mapped&&tables.Contains("s9a1_roster")&&tables.Contains("character"));
    }

    private object[] LoadAccounts()
    {
        using var connection=Open();
        return ReadAccounts(connection);
    }

    internal static object[] ReadAccounts(SqliteConnection connection,SqliteTransaction? tx=null)
    {
        var source=AccountSource(connection,LocalTablePrefix(connection,tx),tx);
        using var command=connection.CreateCommand();
        command.Transaction=tx;
        command.CommandText=$"SELECT account,cera,asset_revision,account_id,uid FROM ({source.Sql}) ORDER BY account";
        using var reader=command.ExecuteReader();
        var result=new List<object>();
        while(reader.Read())
            result.Add(new {accountId=reader.GetValue(3),uid=reader.IsDBNull(4)?null:reader.GetString(4),
                accountName=reader.GetString(0),cera=reader.GetInt64(1),assetRevision=reader.GetInt64(2),adventure=(object?)null});
        return result.ToArray();
    }

    private object[] LoadCharacters()
    {
        using var connection=Open();
        return ReadCharacters(connection,operators.IsCharacterOnline);
    }

    internal static object[] ReadCharacters(SqliteConnection connection,Func<string,ushort,bool> isCharacterOnline,
        Func<byte,int,string>? profession=null,SqliteTransaction? tx=null)
    {
        string prefix=LocalTablePrefix(connection,tx);
        var source=AccountSource(connection,prefix,tx);
        // A stale roster entry must not attribute another owner's CID to this character.
        string cid=source.HasRoster?"CAST(n.id AS TEXT)":"NULL";
        string roster=source.HasRoster?"""
            LEFT JOIN s9a1_roster r ON r.local_id=c.id
            LEFT JOIN character n ON n.id=r.native_id AND n.creation_id=r.creation_id AND n.account_id=a.uid
            """:"";
        using var command=connection.CreateCommand();
        command.Transaction=tx;
        command.CommandText=$"""
            SELECT c.id,c.account,c.name,c.job,c.level,c.gold,c.coin,c.revision,
                   CASE WHEN json_valid(c.gameplay_json) THEN IFNULL(json_extract(c.gameplay_json,'$.Progression.Experience'),0) ELSE 0 END,a.cera,
                   a.account_id,a.uid,{cid},
                   CASE WHEN json_valid(c.gameplay_json) THEN IFNULL(json_extract(c.gameplay_json,'$.Progression.GrowType'),0)&15 ELSE 0 END
            FROM {prefix}local_entry_characters c JOIN ({source.Sql}) a ON a.account=c.account
            {roster}
            ORDER BY c.id
            """;
        using var reader=command.ExecuteReader();
        var result=new List<object>();
        while(reader.Read())
        {
            long id=reader.GetInt64(0);
            string account=reader.GetString(1);
            bool online=isCharacterOnline(account,checked((ushort)id));
            result.Add(new
            {
                id,name=reader.GetString(2),classId=reader.GetInt32(3),level=reader.GetInt32(4),gold=reader.GetInt64(5),
                coin=reader.GetInt64(6),experience=reader.GetInt64(8),
                professionName=profession?.Invoke(reader.GetByte(3),reader.GetInt32(13))??"",
                accountId=reader.GetValue(10),accountName=account,uid=reader.IsDBNull(11)?null:reader.GetString(11),
                cid=reader.IsDBNull(12)?null:reader.GetString(12),
                online,revision=reader.GetInt64(7).ToString(CultureInfo.InvariantCulture),cera=reader.GetInt64(9)
            });
        }
        return result.ToArray();
    }

    private static long Experience(string gameplay)
    {
        try
        {
            using var document=JsonDocument.Parse(gameplay);
            return TryGet(document.RootElement,"Progression",out var progression)
                ?Number(progression,"Experience"):0;
        }
        catch(JsonException) { return 0; }
    }

    private sealed record CharacterRow(long Id,string Account,string Name,int Job,int Level,long Gold,uint Coin,long Revision,
        string Gameplay,long Experience,long Cera);
    private CharacterRow? ReadCharacter(long id)
    {
        using var connection=Open();
        string prefix=LocalTablePrefix(connection);
        using var command=connection.CreateCommand();
        command.CommandText=$"""
            SELECT c.id,c.account,c.name,c.job,c.level,c.gold,c.coin,c.revision,c.gameplay_json,a.cera
            FROM {prefix}local_entry_characters c JOIN {prefix}local_entry_accounts a ON a.account=c.account WHERE c.id=$id
            """;
        command.Parameters.AddWithValue("$id",id);
        using var reader=command.ExecuteReader();
        if(!reader.Read())return null;
        string gameplay=reader.GetString(8);
        return new(reader.GetInt64(0),reader.GetString(1),reader.GetString(2),reader.GetInt32(3),reader.GetInt32(4),
            reader.GetInt64(5),(uint)reader.GetInt64(6),reader.GetInt64(7),gameplay,Experience(gameplay),reader.GetInt64(9));
    }

    private object? BuildProgress(long id)
    {
        var row=ReadCharacter(id);
        if(row is null)return null;
        int fatigue=0,limit=156,growType=0,sp=0,tp=0,activeSkillPage=0;
        try
        {
            using var document=JsonDocument.Parse(row.Gameplay);
            if(TryGet(document.RootElement,"SkillStyles",out var styles)&&Number(styles,"Active")==1)
                activeSkillPage=1;
            if(TryGet(document.RootElement,"Progression",out var progression))
            {
                fatigue=checked((int)Number(progression,"Fatigue"));
                limit=Math.Max(1,checked((int)Number(progression,"FatigueLimit",156)));
                growType=checked((int)Number(progression,"GrowType"));
                sp=checked((int)Number(progression,"Sp"));
                tp=checked((int)Number(progression,"Tp"));
            }
        }
        catch(JsonException) { }
        string jobName=row.Job>=0&&row.Job<JobNames.Length?JobNames[row.Job]:$"职业 {row.Job}";
        var (questIds,mainQuestIssue)=MainQuestPreview(row);
        int used=Math.Max(0,limit-fatigue);
        string revision=row.Revision.ToString(CultureInfo.InvariantCulture);
        var result=new
        {
            id=row.Id,level=row.Level,levelLimit=100,experience=row.Experience,gold=row.Gold,cera=row.Cera,job=row.Job,
            growType,branches=new[] {new {id=growType,name=jobName}},
            jobs=new[] {new {id=row.Job,name=jobName,maximumLevel=100}},
            fatigue,fatigueLimit=limit,fatigueUsed=used,sp,remainingSp=sp,maximumRemainingSp=65535,minimumRemainingSp=0,
            activeSkillPage,tp,remainingTp=tp,maximumRemainingTp=65535,minimumRemainingTp=0,
            totalTp=tp,bonusTp=tp,maximumBonusTp=65535,minimumBonusTp=0,
            customizationUnlocked=true,revision,questCount=questIds.Length,questIds,mainQuestIssue
        };
        return NativeEditing?NativeProgress(row,result):result;
    }

    private object? BuildInventory(long id)
    {
        var row=ReadCharacter(id);
        if(row is null)return null;
        if(NativeEditing)return NativeInventory(row);
        string revision=row.Revision.ToString(CultureInfo.InvariantCulture);
        var result=new List<object>
        {
            new {itemId=0L,name="金币",listType=0,slot=0L,count=row.Gold,category="金币",quality=0,durability=0,
                instance="",revision,equipment=false,deletable=false}
        };
        using var connection=Open();
        string prefix=LocalTablePrefix(connection);
        using(var command=connection.CreateCommand())
        {
            command.CommandText=$"""
                SELECT instance_id,template_json,count,location,slot,attributes_json FROM {prefix}local_item_assets
                WHERE character_id=$id OR (account=$account AND character_id IS NULL)
                ORDER BY location,slot,rowid
                """;
            command.Parameters.AddWithValue("$id",id);
            command.Parameters.AddWithValue("$account",row.Account);
            using var reader=command.ExecuteReader();
            while(reader.Read())
            {
                string template=reader.GetString(1);
                int kind=1;
                long firstBagSlot=0;
                long templateId=0;
                try
                {
                    using var document=JsonDocument.Parse(template);
                    templateId=Number(document.RootElement,"TemplateId");
                    kind=checked((int)Number(document.RootElement,"Kind",1));
                    firstBagSlot=Number(document.RootElement,"FirstBagSlot");
                }
                catch(JsonException) { continue; }
                if(templateId<=0)continue;
                int location=reader.GetInt32(3);
                bool worn=location==3;
                result.Add(new
                {
                    itemId=templateId,name="",listType=location,slot=reader.GetInt32(4),count=reader.GetInt64(2),
                    category=Category(location,kind,firstBagSlot),firstBagSlot,quality=0,durability=Durability(reader.GetString(5)),instance=reader.GetString(0),
                    revision,equipment=worn&&kind!=2,deletable=false
                });
            }
        }
        using(var command=connection.CreateCommand())
        {
            command.CommandText=$"""
                SELECT instance_id,template_id,durability,location,slot FROM {prefix}local_weapon_assets
                WHERE character_id=$id OR (account=$account AND character_id IS NULL)
                ORDER BY location,slot,rowid
                """;
            command.Parameters.AddWithValue("$id",id);
            command.Parameters.AddWithValue("$account",row.Account);
            using var reader=command.ExecuteReader();
            while(reader.Read())
            {
                int location=reader.GetInt32(3);
                bool worn=location==3;
                result.Add(new
                {
                    itemId=reader.GetInt64(1),name="",listType=location,slot=reader.GetInt32(4),count=1L,
                    category=Category(location,0),quality=0,durability=reader.GetInt32(2),instance=reader.GetString(0),
                    revision,equipment=worn,deletable=false
                });
            }
        }
        using(var command=connection.CreateCommand())
        {
            command.CommandText=$"""
                SELECT instance_id,template_json,count,slot FROM {prefix}local_shared_material_assets WHERE account=$account ORDER BY slot
                """;
            command.Parameters.AddWithValue("$account",row.Account);
            using var reader=command.ExecuteReader();
            while(reader.Read())
            {
                long templateId=0;
                try
                {
                    using var document=JsonDocument.Parse(reader.GetString(1));
                    templateId=Number(document.RootElement,"TemplateId");
                }
                catch(JsonException) { continue; }
                if(templateId<=0)continue;
                result.Add(new
                {
                    itemId=templateId,name="",listType=0,slot=reader.GetInt32(3),count=reader.GetInt64(2),category="材料",quality=0,
                    durability=0,instance=reader.GetString(0),revision,equipment=false,deletable=false
                });
            }
        }
        return result.ToArray();
    }

    // Kind=Stackable 只说明可堆叠。使用与游戏背包整理相同的模板起始格，
    // 不能用快捷栏、个人仓库或金库内的格号推断物品类型。
    internal static string Category(int location,int kind,long firstBagSlot=0)
        =>location switch
        {
            1=>"时装",3=>"穿戴",7=>"宠物",38=>"勋章栏",44=>"活动收藏",45=>"账号共用",46=>"护石",
            _ when kind is (int)LocalItemKind.Weapon or (int)LocalItemKind.Equipment=>"装备",
            _=>firstBagSlot switch
            {
                65=>"消耗品",121=>"材料",177=>"任务",233=>"副职业材料",289=>"徽章",_=>"其他"
            }
        };
    private static int Durability(string attributes)
    {
        try
        {
            using var document=JsonDocument.Parse(attributes);
            return checked((int)Number(document.RootElement,"Durability"));
        }
        catch(JsonException) { return 0; }
    }

    private object? BuildQuests(long id)
    {
        var row=ReadCharacter(id);
        if(row is null)return null;
        var result=new List<(int Id,object Row)>();
        try
        {
            using var document=JsonDocument.Parse(row.Gameplay);
            if(TryGet(document.RootElement,"Quests",out var state))
            {
                AddQuests(state,"Active","active",result);
                AddQuests(state,"Cleared","completed",result);
            }
        }
        catch(JsonException) { }
        if(NativeEditing&&GmNativeCatalog.Get("quests") is {} listing)
            return QuestCatalog(row,result,listing);
        // 没有独立 GM 导出时，存档只包含已接和已完成任务。用启动时已解析的 PVF
        // 补上可搜索的未接取目录；这里只展示，接取资格仍由在线角色的任务规则判断。
        var recorded=result.Select(x=>x.Id).ToHashSet();
        foreach(var q in quests.All)
            if(q is {UnsupportedReason:null,Parent:0,Kind:not LocalQuestKind.Unsupported,Name.Length:>0}&&!recorded.Contains(q.Id))
                result.Add((q.Id,QuestRow(q.Id,q,"available")));
        return new {revision=row.Revision.ToString(CultureInfo.InvariantCulture),
            canEdit=operators.CanEditQuests(row.Account,(ushort)id),total=result.Count,
            quests=result.OrderBy(value=>value.Id).Select(value=>value.Row).ToArray()};
    }
    private static object QuestRow(ushort questId,LocalQuestDefinition? definition,string status)=>new
    {
        questId,name=definition?.Name??"",level=definition?.MinimumLevel??0,grade=definition?.Grade??"normal",status,
        account=false,accountRecorded=false,gmReady=status=="ready",trigger=status=="ready"?(object)0:"",description="",
        prerequisites=definition?.Required.SelectMany(row=>row).Distinct().ToArray()??Array.Empty<ushort>()
    };
    private void AddQuests(JsonElement state,string name,string status,List<(int Id,object Row)> result)
    {
        if(!TryGet(state,name,out var values)||values.ValueKind!=JsonValueKind.Object)return;
        foreach(var property in values.EnumerateObject())
        {
            if(!ushort.TryParse(property.Name,NumberStyles.None,CultureInfo.InvariantCulture,out ushort questId))continue;
            bool ready=status=="active"&&TryGet(property.Value,"GmReady",out var flag)&&flag.ValueKind==JsonValueKind.True;
            result.Add((questId,QuestRow(questId,quests.Get(questId),ready?"ready":status)));
        }
    }

    private object Capabilities()=>new
    {
        items=CapabilitiesFor(NativeEditing,CanChangeAdvancement,CanCompleteMainQuests),
        maximumLevel=100,maximumGold=2147483647,maximumCera=2147483647,maximumMailItems=1000
    };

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
            return JsonResult(new
            {
                id,name=item is null?$"物品 #{id}":DisplayName(item),kind,
                type=item is null?"":item.Kind=="equipment"?EquipmentType(item.Path):item.Group,
                level=stone?.Level??template?.MinimumLevel??special?.Template.MinimumLevel??0,rarity=item?.Rarity??0,grantable,setId=item?.SetId??-1,
                refusal=grantable?null:grant=="avatar"?"该时装没有可用属性。":"该物品暂不支持网页 GM 邮件发放。",grant,maximumCount=maximum,
                abilities,lifetimeSeconds=special?.Template.RelativeLifetimeSeconds,
                reinforceMaximum=upgradesAllowed?31:0,forgeMaximum=upgradesAllowed&&weapon?8:0,remodel=false,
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

    private async Task<IResult> GrantMail(long id,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        long itemId=Number(body.Value,"itemId");
        long count=Number(body.Value,"count",1);
        if(itemId<=0||itemId>uint.MaxValue||count<=0||count>1_000_000)return Error("物品编号或数量无效。");
        long reinforcement=0,forging=0,amplification=0;
        if(TryGet(body.Value,"equipment",out var equipment)&&equipment.ValueKind==JsonValueKind.Object)
        {
            reinforcement=Number(equipment,"upgradeLevel");
            forging=Number(equipment,"forgingLevel");
            if(TryGet(equipment,"amplifyType",out _))amplification=Number(equipment,"amplifyType",-1);
            if(amplification is <0 or >4)return Error("增幅属性须为 0–4 的整数。");
            if(reinforcement is <0 or >31||forging is <0 or >8)return Error("强化或增幅等级须为 0–31，锻造须为 0–8。");
        }
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        if(id is <1 or >ushort.MaxValue||!Guid.TryParse(Text(body.Value,"requestId"),out var operation)||operation==Guid.Empty)
            return Error("角色或邮件请求编号无效，请刷新重试。");
        try
        {
            var reply=await operators.GrantWebMailAsync(new LocalGmMailGrantCommand(row.Account,(ushort)id,(uint)itemId,(uint)count,
                operation,"网页 GM 发放",(byte)reinforcement,(byte)forging,(byte)amplification),token);
            if(reply.Status is "Granted" or "Replay")
            {
                if(!reply.ReadBack||reply.MailGrant is not {} grant)
                    return Error("邮件已提交，暂未确认回执。请用原请求重试或刷新邮箱核对。",503);
                return JsonResult(new {status=reply.Status,queued=false,mailId=grant.MailId,
                    message=reply.Status=="Replay"?"该请求已投递过，未重复发放。":"邮件已送达，请在游戏邮箱中领取。"});
            }
            if(reply.Status=="Queued"&&reply.ReadBack)
                return JsonResult(new {status=reply.Status,queued=true,message=reply.Reason??"邮件已排队，角色回城后自动送达。"});
            return Error(reply.Reason??"邮件发放失败。",reply.Status=="Forbidden"?403:409);
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebMailGrantFailed {Character} {Item} {Count}",id,itemId,count);
            return Error("邮件发放失败："+error.Message,503);
        }
    }

    internal static LocalGmWalletGrantCommand? CeraIncrement(JsonElement body,string account,ushort character)
    {
        long amount=Number(body,"amount");
        if(TryGet(body,"value",out _)||amount is <1 or >int.MaxValue
            ||!Guid.TryParse(Text(body,"requestId"),out var request)||request==Guid.Empty)return null;
        // The original amount must reach the owner unchanged, even after purchases or a previous successful attempt.
        return new(account,character,amount,0,WalletOperation(request,character),"网页 GM 增加点券");
    }

    private async Task<IResult> AdjustWallet(long id,string kind,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        bool increment=TryGet(body.Value,"amount",out _);
        long desired=Number(body.Value,"value",-1);
        if(increment&&kind!="cera")return Error("仅点券支持增量发放。");
        if(!increment&&desired is <0 or >int.MaxValue)return Error("目标数值无效。");
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        if(NativeEditing&&!increment&&!operators.IsCharacterOnline(row.Account,(ushort)id))
            return await DispatchNative(context,token,body);
        if(NativeEditing&&!increment&&kind=="cera"&&desired<row.Cera)return Error("点券余额不允许下调。",409);
        try
        {
            if(increment)
            {
                var intent=CeraIncrement(body.Value,row.Account,(ushort)id);
                if(intent is null)return Error("新增点券须为 1–2147483647 的整数，需提供非空请求 UUID，且不能同时指定目标余额。");
                return WalletResult(kind,await operators.GrantWebCeraAsync(intent,token));
            }
            long current=kind=="gold"?row.Gold:row.Cera;
            long delta=desired-current;
            if(delta==0)return JsonResult(new {message="数值未变化。"});
            Guid request=Guid.TryParse(Text(body.Value,"requestId"),out var parsed)?parsed:Guid.NewGuid();
            Guid operation=WalletOperation(request,(ushort)id);
            string reason=kind=="gold"?"网页 GM 调整金币":"网页 GM 调整点券";
            var reply=delta>0
                ?await operators.GrantWebWalletAsync(new LocalGmWalletGrantCommand(row.Account,(ushort)id,
                    kind=="cera"?delta:0,kind=="gold"?delta:0,operation,reason),token)
                :await operators.DecreaseWalletAsync(new LocalGmWalletDecreaseCommand(row.Account,(ushort)id,
                    kind=="cera"?-delta:0,kind=="gold"?-delta:0,operation,reason),token);
            return WalletResult(kind,reply);
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebWalletGrantFailed {Character} {Kind}",id,kind);
            return Error("金币/点券调整失败："+error.Message,503);
        }
    }

    internal static IResult WalletResult(string kind,LocalGmOperatorReply reply)
    {
        if(reply.Status is not ("Granted" or "Replay"))
            return AdjustmentError(reply.Status,reply.Reason,"金币/点券调整失败。");
        if(!reply.ReadBack)return Error("未能确认钱包余额，请刷新核对，重试时请使用原请求。",503);
        return JsonResult(new {message=kind=="gold"?$"金币已调整为 {reply.CurrentGold}。":$"点券已调整为 {reply.CurrentCera}。"});
    }

    internal static IResult LevelResult(LocalGmProgressionReply reply)
        =>ProgressionResult(reply,"角色等级",$"角色等级已调整为 {reply.Level}。");

    internal static IResult ProgressionResult(LocalGmProgressionReply reply,string field,string message)
    {
        if(reply.Status is not ("Granted" or "Replay" or "Unchanged"))
            return AdjustmentError(reply.Status,reply.Reason,$"{field}调整失败。");
        if(reply.Status!="Unchanged"&&!reply.ReadBack)return Error($"未能确认{field}，请刷新核对，重试时请使用原请求。",503);
        return JsonResult(new {message});
    }

    private static IResult AdjustmentError(string status,string? reason,string fallback)
    {
        if(status=="Forbidden")return Error(reason??fallback,403);
        if(status=="LeaseLost")return Error("角色正在登录、切换或重新连接，请刷新页面后重试。",409);
        return Error(reason switch
        {
            "Exactly one selected online owner is required for the target" or
            "Operator target is not the currently selected local account and character"
                =>"请在游戏中选中目标角色，进入城镇后刷新页面再操作。",
            "Operator wallet grants require a ready town owner" or "Operator wallet changes require a ready town owner" or
            "GM progression changes require a ready town owner"
                =>"角色尚未在城镇就绪，请离开副本并等待回城加载完成后重试。",
            "Wallet grant exceeds the native signed limit"=>"调整后的余额不能超过 2147483647。",
            _=>reason??fallback
        },409);
    }

    private async Task<IResult> AdjustProgression(long id,string kind,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        if(!TryGet(body.Value,"value",out var value)||value.ValueKind!=JsonValueKind.Number||!value.TryGetInt64(out long desired)
            ||desired<0)return Error("目标数值无效。");
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        Guid request=Guid.TryParse(Text(body.Value,"requestId"),out var parsed)?parsed:Guid.NewGuid();
        try
        {
            if(kind=="level")
            {
                if(desired is <1 or >LocalProgressionRules.MaximumLevel)return Error("目标等级超出当前版本范围。");
                var reply=await operators.GrantWebLevelAsync(new LocalGmLevelGrantCommand(row.Account,(ushort)id,(byte)desired,
                    ProgressionOperation(request,"level"),"网页 GM 调整等级"),token);
                return LevelResult(reply);
            }
            if(desired>9_007_199_254_740_991L)return Error("目标经验超过网页可精确表示的整数范围。");
            var experience=new LocalGmExperienceGrantCommand(row.Account,checked((ushort)id),(ulong)desired,
                ProgressionOperation(request,"exp"),"网页 GM 调整经验");
            var experienceReply=NativeEditing&&!operators.IsCharacterOnline(row.Account,experience.Character)
                ?await operators.GrantOfflineExperienceAsync(experience,token)
                :await operators.GrantExperienceAsync(row.Account,experience.Character,experience.Experience,
                    experience.OperationId,experience.Reason,token);
            if(experienceReply.Reason=="Experience target is below the current level minimum")
                return Error("目标经验低于当前等级所需的最低累计经验。若要降级，请使用调整等级。",409);
            return ProgressionResult(experienceReply,"角色经验",$"角色经验已调整为 {experienceReply.Experience}（Lv.{experienceReply.Level}）。");
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebProgressionFailed {Character} {Kind}",id,kind);
            return Error("等级/经验调整失败："+error.Message,503);
        }
    }

    private static Guid ProgressionOperation(Guid requestId,string kind)
    {
        Span<byte> input=stackalloc byte[20];
        requestId.TryWriteBytes(input);
        BinaryPrimitives.WriteUInt32LittleEndian(input[16..],kind switch {"level"=>0u,"exp"=>1u,"tp"=>3u,"fatigue"=>4u,_=>2u});
        Span<byte> hash=stackalloc byte[32];
        SHA256.HashData(input,hash);
        Span<byte> result=stackalloc byte[16];
        hash[..16].CopyTo(result);
        return new Guid(result);
    }

    private async Task<IResult> AdjustSp(long id,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        if(!TryGet(body.Value,"value",out var value)||value.ValueKind!=JsonValueKind.Number||!value.TryGetInt32(out int desired)
            ||desired is <0 or >ushort.MaxValue)return Error("目标 SP 无效。");
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        if(NativeEditing&&!operators.IsCharacterOnline(row.Account,(ushort)id))return await DispatchNative(context,token,body);
        Guid request=Guid.TryParse(Text(body.Value,"requestId"),out var parsed)?parsed:Guid.NewGuid();
        try
        {
            var reply=await operators.GrantSpAsync(row.Account,(ushort)id,(ushort)desired,
                ProgressionOperation(request,"sp"),"网页 GM 调整 SP",token);
            return ProgressionResult(reply,"可用 SP",$"可用 SP 已调整为 {reply.Sp}。");
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebSpAdjustFailed {Character}",id);
            return Error("SP 调整失败："+error.Message,503);
        }
    }

    private async Task<IResult> AdjustTp(long id,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        if(!TryGet(body.Value,"value",out var value)||value.ValueKind!=JsonValueKind.Number||!value.TryGetInt32(out int desired)
            ||desired is <0 or >ushort.MaxValue)return Error("目标 TP 无效。");
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        if(NativeEditing&&TryGet(body.Value,"bonus",out var bonus)&&bonus.ValueKind==JsonValueKind.True)
            return await DispatchNative(context,token,body);
        Guid request=Guid.TryParse(Text(body.Value,"requestId"),out var parsed)?parsed:Guid.NewGuid();
        try
        {
            var reply=await operators.GrantTpAsync(row.Account,(ushort)id,(ushort)desired,
                ProgressionOperation(request,"tp"),"网页 GM 调整 TP",token);
            return ProgressionResult(reply,"可用 TP",$"可用 TP 已调整为 {reply.Tp}。");
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebTpAdjustFailed {Character}",id);
            return Error("TP 调整失败："+error.Message,503);
        }
    }

    private async Task<IResult> ResetFatigue(long id,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        if(NativeEditing&&!operators.IsCharacterOnline(row.Account,(ushort)id))return await DispatchNative(context,token,body);
        Guid request=Guid.TryParse(Text(body.Value,"requestId"),out var parsed)?parsed:Guid.NewGuid();
        try
        {
            var reply=await operators.ResetFatigueAsync(row.Account,(ushort)id,ProgressionOperation(request,"fatigue"),
                "网页 GM 重置疲劳",token);
            return ProgressionResult(reply,"疲劳值",$"今日疲劳已重置为 {reply.CurrentFatigue}。");
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebFatigueResetFailed {Character}",id);
            return Error("疲劳重置失败："+error.Message,503);
        }
    }

    private async Task<IResult> ResetSkills(long id,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        try
        {
            if(Text(body.Value,"revision")!=row.Revision.ToString(CultureInfo.InvariantCulture))
                return Error("角色数据已变化，请关闭弹窗并重新查看当前技能页。",409);
            ushort character=checked((ushort)id);
            var reply=NativeEditing&&!operators.IsCharacterOnline(row.Account,character)
                ?await operators.ResetOfflineSkillsAsync(new(row.Account,character,row.Revision),token)
                :await operators.ResetSkillsAsync(row.Account,character,row.Revision,token);
            if(reply.Status=="Unchanged")return JsonResult(new {message="当前技能页没有可返还的点数，技能未变化。"});
            if(reply.Status=="SkillsReset")
                return JsonResult(new {message="当前启用技能页已重置，返还对应 SP/TP；另一技能页保留。"});
            return AdjustmentError(reply.Status,reply.Reason,"技能重置失败。");
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebSkillResetFailed {Character}",id);
            return Error("技能重置失败："+error.Message,503);
        }
    }

    private async Task<IResult> OzmaGuide(long id,HttpContext context,CancellationToken token,bool start)
    {
        if(id is <=0 or >ushort.MaxValue)return Error("角色编号无效。");
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object})return Error("请求正文无效。");
        try
        {
            var row=ReadCharacter(id);
            if(row is null)return Error("角色不存在，请刷新角色列表。",404);
            if(row.Account!=LocalAccountSnapshot.LocalAccount)return Error("仅限单机 local 账号操作奥兹玛引导队。",403);
            if(start)
            {
                var started=await operators.StartOzmaGuideAsync((ushort)id,token);
                if(started.Status!="Starting")
                    return Error(started.Reason??"请先使用目标角色在 CH.78 创建奥兹玛单人引导队。",started.Status=="Forbidden"?403:409);
                return JsonResult(new {message="奥兹玛引导已进入倒计时，请等待 3 秒后查看游戏画面。",replay=false,status=started.Status});
            }
            var reply=await operators.CreateOzmaGuideAsync((ushort)id,token);
            if(reply.Status is not ("Created" or "Replayed"))
                return Error(reply.Reason??"建团失败，请先使用目标角色切换到 CH.78。",reply.Status=="Forbidden"?403:409);
            bool replay=reply.Status=="Replayed";
            string message=(replay?"已在奥兹玛单人引导队中。":"已创建奥兹玛单人引导队。")+"请留在 CH.78，准备好后点击网页上的“开始奥兹玛引导”。";
            return JsonResult(new {message,replay,status=reply.Status});
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebOzmaGuideFailed {Character} {Start}",id,start);
            return Error("未能确认操作结果，请在 CH.78 查看攻坚队状态。",503);
        }
    }

    private async Task<IResult> EditQuests(long id,HttpContext context,CancellationToken token)
    {
        if(id is <=0 or >ushort.MaxValue)return Error("角色编号无效。");
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        string? action=Text(body.Value,"action");
        LocalGmWebQuestAction? operation=action switch
        {
            "accept"=>LocalGmWebQuestAction.Accept,
            "ready"=>LocalGmWebQuestAction.Ready,
            "complete" or "complete-chain"=>LocalGmWebQuestAction.Complete,
            "give-up"=>LocalGmWebQuestAction.Abandon,
            "uncomplete" or "uncomplete-chain"=>LocalGmWebQuestAction.Uncomplete,
            _=>null
        };
        if(operation is null)
            return Error("请选择接受、标记可交、放弃、无奖励完成、取消完成或连锁操作。",501,true);
        if(!TryGet(body.Value,"questIds",out var ids)||ids.ValueKind!=JsonValueKind.Array)
            return Error("请选择任务。");
        var questIds=new List<ushort>();
        foreach(var element in ids.EnumerateArray())
        {
            if(element.ValueKind!=JsonValueKind.Number||!element.TryGetInt32(out int value)||value is <=0 or >29999)
                return Error("任务编号无效。");
            questIds.Add((ushort)value);
        }
        if(questIds.Count==0)return Error("请选择任务。");
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        Guid request=Guid.TryParse(Text(body.Value,"requestId"),out var parsed)?parsed:Guid.NewGuid();
        ushort[] targets=action=="complete-chain"?PrerequisiteClosure(quests,questIds)
            :action=="uncomplete-chain"?DependentClosure(quests,questIds):questIds.Distinct().ToArray();
        var (success,firstError,notified)=operators.IsCharacterOnline(row.Account,(ushort)id)
            ?await operators.EditWebQuestsAsync(row.Account,(ushort)id,operation.Value,
                targets.Select(questId=>(questId,QuestOperation(request,questId))),quests,token)
            :await operators.EditOfflineQuestsAsync(row.Account,(ushort)id,operation.Value,targets,request,token);
        if(success==0)return Error(firstError??"任务修改失败。",409);
        string message=$"已处理 {success}/{targets.Length} 个任务。";
        if(success<targets.Length)message+="部分任务未处理："+(firstError??"");
        if(!notified)message+="已处理的任务已保存，客户端未能同步，请重选角色查看，无需重复操作。";
        return JsonResult(new {message,replay=false,detail=new { }});
    }

    internal static ushort[] PrerequisiteClosure(ILocalQuestCatalog catalog,IEnumerable<ushort> roots)
    {
        var seen=new HashSet<ushort>();
        var stack=new Stack<ushort>(roots);
        while(stack.Count>0)
        {
            ushort id=stack.Pop();
            if(!seen.Add(id))continue;
            var definition=catalog.Get(id);
            if(definition is null)continue;
            if(definition.Parent!=0)stack.Push(definition.Parent);
            foreach(var group in definition.Required)
                foreach(ushort required in group)
                    if(required!=0)stack.Push(required);
        }
        return [..seen];
    }

    internal static ushort[] DependentClosure(ILocalQuestCatalog catalog,IEnumerable<ushort> roots)
    {
        var edges=new Dictionary<ushort,List<ushort>>();
        void Edge(ushort from,ushort to)
        {
            if(from==0||to==0)return;
            if(!edges.TryGetValue(from,out var list))edges[from]=list=[];
            list.Add(to);
        }
        foreach(var definition in catalog.All)
        {
            foreach(var group in definition.Required)
                foreach(ushort required in group)Edge(required,definition.Id);
            foreach(ushort child in definition.Children)Edge(definition.Id,child);
        }
        var seen=new HashSet<ushort>();
        var queue=new Queue<ushort>(roots);
        while(queue.Count>0)
        {
            ushort id=queue.Dequeue();
            if(!seen.Add(id))continue;
            if(edges.TryGetValue(id,out var dependents))
                foreach(ushort dependent in dependents)queue.Enqueue(dependent);
        }
        return [..seen];
    }

    private static Guid QuestOperation(Guid requestId,ushort questId)
    {
        Span<byte> input=stackalloc byte[18];
        requestId.TryWriteBytes(input);
        BinaryPrimitives.WriteUInt16LittleEndian(input[16..],questId);
        Span<byte> hash=stackalloc byte[32];
        SHA256.HashData(input,hash);
        Span<byte> result=stackalloc byte[16];
        hash[..16].CopyTo(result);
        return new Guid(result);
    }

    private static Guid WalletOperation(Guid requestId,ushort character)
    {
        Span<byte> input=stackalloc byte[16];
        requestId.TryWriteBytes(input);
        Span<byte> hash=stackalloc byte[32];
        SHA256.HashData(input,hash);
        Span<byte> result=stackalloc byte[16];
        hash[..16].CopyTo(result);
        BinaryPrimitives.WriteUInt16LittleEndian(result,character);
        result[2]=0x57;
        result[3]=0x31;
        return new Guid(result);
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
