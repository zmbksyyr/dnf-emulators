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
    ILocalProgressionCatalog? growthCatalog=null,string? clientRoot=null,ILocalFateCatalog? fates=null,
    ILocalEquipmentCraftCatalog? equipmentCraft=null) : IHostedService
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
                GmNativeCatalog.Load(root,WardrobeResources,WeiyangRules);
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
        MapRosterRoutes(web);
        MapInventoryRoutes(web);
        MapCatalogRoutes(web);
        MapMailRoutes(web);
        MapQuestsRoutes(web);
        MapWalletRoutes(web);
        MapProgressionRoutes(web);
        MapScenesRoutes(web);
        MapSavedDataRoutes(web);
        MapOperations(web);
        MapHotUpdate(web);
        MapAuctionBot(web);
        MapPickupAnnounce(web);
        MapGuildSettings(web);
        MapMailBroadcast(web);
        MapChannels(web);
        MapItemQuery(web);
        web.MapMethods("/api/{**rest}",["GET","POST"],(HttpContext context,CancellationToken token)=>DispatchNative(context,token));
    }

    private static IResult JsonResult(object value,int status=200)=>Results.Json(value,Json,statusCode:status);
    private static IResult Error(string message,int status=400,bool notImplemented=false)=>JsonResult(new {error=message,notImplemented},status);
    private static IResult NotFound()=>Error("未找到请求的资源。",404);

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

    private object Capabilities()=>new
    {
        items=CapabilitiesFor(NativeEditing,CanChangeAdvancement,CanCompleteMainQuests),
        maximumLevel=100,maximumGold=2147483647,maximumCera=2147483647,maximumMailItems=1000
    };

    private static IResult AdjustmentError(string status,string? reason,string fallback)
    {
        if(status=="Forbidden")return Error(reason??fallback,403);
        if(status=="LeaseLost")return Error("角色正在登录、切换或重新连接，请刷新页面后重试。",409);
        return Error(reason switch
        {
            "Operator target is not the currently selected local account and character"
                =>"目标角色已切换，请刷新角色列表后重试。",
            "Wallet grant exceeds the native signed limit"=>"调整后的余额不能超过 2147483647。",
            _=>reason??fallback
        },409);
    }

}
