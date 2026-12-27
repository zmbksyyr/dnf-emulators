using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace S9A1.GmStudio;

internal sealed class JournalProxy : IAsyncDisposable
{
    private readonly WebApplication? app;
    private readonly string origin;
    private readonly string connection;
    private readonly string journal;
    private readonly SemaphoreSlim writes=new(1,1);
    private readonly HttpClient client=new(new SocketsHttpHandler
    {
        AllowAutoRedirect=false,UseProxy=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(8)
    }){Timeout=TimeSpan.FromMinutes(3)};
    public Uri Address {get;private set;}=null!;

    private JournalProxy(WebApplication? app,Uri upstream,string database,string journalFile)
    {
        this.app=app;
        origin=upstream.GetLeftPart(UriPartial.Authority);
        connection=new SqliteConnectionStringBuilder
        {
            DataSource=database,Mode=SqliteOpenMode.ReadOnly,Pooling=false,Cache=SqliteCacheMode.Private,DefaultTimeout=10
        }.ToString();
        journal=journalFile;
    }

    public static async Task<JournalProxy> StartAsync(Uri upstream,string database,string journalFile,CancellationToken token,Uri? address=null)
    {
        if(!upstream.IsAbsoluteUri||upstream.Scheme!="http"||upstream.Host!="127.0.0.1"||upstream.Port<1
            ||upstream.UserInfo.Length!=0||upstream.AbsolutePath!="/"||upstream.Query.Length!=0||upstream.Fragment.Length!=0)
            throw new ArgumentException("上游必须是本机 IPv4 回环 HTTP 服务的根地址。",nameof(upstream));
        database=Path.GetFullPath(database);
        journalFile=Path.GetFullPath(journalFile);
        if(!File.Exists(database)||string.Equals(database,journalFile,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请提供独立的数据库副本和日志路径。");
        Directory.CreateDirectory(Path.GetDirectoryName(journalFile)!);
        // 正常使用时共享网页 GM 的资源和监听器。只有 --check-copy 需要单独的临时监听器。
        var app=address is null?CreateTestServer():null;
        var instance=new JournalProxy(app,upstream,database,journalFile);
        try
        {
            instance.Snapshot();
            await File.AppendAllTextAsync(journalFile,"\n# GM 隔离副本变更日志\n\n仅记录表、列与允许展示的业务数值。前后快照可能包含副本内的后台变化。\n",new UTF8Encoding(false),token);
            if(app!=null)
            {
                app.Run(instance.HandleAsync);
                await app.StartAsync(token);
                address=new Uri(app.Urls.Single());
            }
            instance.Address=address!;
            return instance;
        }
        catch
        {
            await instance.DisposeAsync();
            throw;
        }
    }

    private static WebApplication CreateTestServer()
    {
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server=>
        {
            server.AddServerHeader=false;
            server.Listen(IPAddress.Loopback,0);
        });
        return builder.Build();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if(app!=null)await app.StopAsync();
            await writes.WaitAsync();
            writes.Release();
        }
        finally
        {
            if(app!=null)await app.DisposeAsync();
            client.Dispose();
            writes.Dispose();
        }
    }

    private static Task Error(HttpContext ctx,int status,string message)
    {
        ctx.Response.StatusCode=status;
        return ctx.Response.WriteAsJsonAsync(new {error=message});
    }

    internal async Task HandleAsync(HttpContext ctx)
    {
        var r=ctx.Request;
        bool post=HttpMethods.IsPost(r.Method);
        if(!post&&!HttpMethods.IsGet(r.Method)&&!HttpMethods.IsHead(r.Method))
        {
            await Error(ctx,405,"不支持此请求方法。");
            return;
        }
        if(Address==null||r.Host.Value!=Address.Authority||!IPAddress.Loopback.Equals(ctx.Connection.RemoteIpAddress)
            ||((post||r.Headers.ContainsKey("Origin"))&&r.Headers.Origin.ToString()!=Address.GetLeftPart(UriPartial.Authority))
            ||(r.Headers.ContainsKey("Sec-Fetch-Site")&&r.Headers["Sec-Fetch-Site"].ToString() is not ("same-origin" or "none")))
        {
            await Error(ctx,403,"只能通过本地 GM 页操作。");
            return;
        }
        string path=r.Path.ToUriComponent();
        if(!path.StartsWith('/')||path.Contains("//",StringComparison.Ordinal)||path.Contains('\\')
            ||path.Contains("%2f",StringComparison.OrdinalIgnoreCase)||path.Contains("%5c",StringComparison.OrdinalIgnoreCase)
            ||path.Split('/').Any(part=>part is "." or "..")
            ||!Uri.TryCreate(origin+path+r.QueryString.ToUriComponent(),UriKind.Absolute,out var url)
            ||url.GetLeftPart(UriPartial.Authority)!=origin)
        {
            await Error(ctx,400,"请求路径无效。");
            return;
        }
        bool retryEmpty=post&&url.AbsolutePath=="/api/resource-progress/retry"&&r.ContentLength is null or 0&&!r.Headers.ContainsKey("Transfer-Encoding");
        if(post&&(!url.AbsolutePath.StartsWith("/api/",StringComparison.Ordinal)||r.Headers["X-GM-Request"].ToString()!="1"
            ||(!r.HasJsonContentType()&&!retryEmpty)))
        {
            await Error(ctx,403,"仅接受 GM 页发出的 JSON 操作。");
            return;
        }
        using var outbound=new HttpRequestMessage(post?HttpMethod.Post:HttpMethods.IsHead(r.Method)?HttpMethod.Head:HttpMethod.Get,url);
        outbound.Headers.Add("Origin",origin);
        if(post)
        {
            outbound.Headers.Add("X-GM-Request","1");
            outbound.Content=retryEmpty?new ByteArrayContent("{}"u8.ToArray()):new StreamContent(r.Body);
            outbound.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json"){CharSet="utf-8"};
            outbound.Content.Headers.ContentLength=retryEmpty?2:r.ContentLength;
        }
        try
        {
            using var response=post?await PostAsync(outbound,ctx.RequestAborted):
                await client.SendAsync(outbound,HttpCompletionOption.ResponseHeadersRead,ctx.RequestAborted);
            ctx.Response.StatusCode=(int)response.StatusCode;
            ctx.Response.Headers.CacheControl="no-store";
            ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
            ctx.Response.Headers["X-Frame-Options"]="DENY";
            if(response.Content.Headers.ContentType is { } type)ctx.Response.ContentType=type.ToString();
            if(response.Content.Headers.ContentEncoding.Count>0)
                ctx.Response.Headers.ContentEncoding=response.Content.Headers.ContentEncoding.ToArray();
            ctx.Response.ContentLength=response.Content.Headers.ContentLength;
            if(!HttpMethods.IsHead(r.Method))await response.Content.CopyToAsync(ctx.Response.Body,ctx.RequestAborted);
        }
        catch(Exception e) when(e is HttpRequestException or IOException or OperationCanceledException or SqliteException or UnauthorizedAccessException)
        {
            if(ctx.Response.HasStarted||ctx.RequestAborted.IsCancellationRequested){ctx.Abort();return;}
            await Error(ctx,502,e is SqliteException or IOException or UnauthorizedAccessException?
                "副本快照或日志读写失败。请先核实副本状态，避免重复操作。":"本机 GM 服务响应失败，请核实副本状态。");
        }
    }

    private async Task<HttpResponseMessage> PostAsync(HttpRequestMessage request,CancellationToken token)
    {
        await writes.WaitAsync(token);
        HttpResponseMessage? response=null;
        try
        {
            var before=Snapshot();
            string action=ActionName(request.RequestUri!.AbsolutePath);
            // 请求发出后，浏览器关闭也要先完成记录，才能放行下一个写操作。
            try
            {
                response=await client.SendAsync(request,CancellationToken.None);
                return response;
            }
            finally
            {
                var log=new StringBuilder().AppendLine()
                    .AppendLine($"## {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} · POST {action} · HTTP {(response==null?"未收到响应":((int)response.StatusCode).ToString(CultureInfo.InvariantCulture))}")
                    .AppendLine();
                try{Compare(log,before,Snapshot());}
                catch
                {
                    log.AppendLine("请求后快照读取失败，结果待核对。");
                    throw;
                }
                finally{await File.AppendAllTextAsync(journal,log.ToString(),new UTF8Encoding(false));}
            }
        }
        catch
        {
            response?.Dispose();
            throw;
        }
        finally{writes.Release();}
    }

    // 只显示原版路由结构，不显示查询串、账号、角色编号或任意请求路径。
    private static readonly HashSet<string> RouteWords=new(StringComparer.Ordinal)
    {
        "accounts","activities","adventure-exp","black-diamond","capacity","cargo","cera","characters",
        "complete-quests","creature","creature-effect","delete-item","delete-mail","drop-rates","dungeon-difficulty",
        "dungeon-quotas","equipment-mail","equipment-options","event-center","exp","expertjob","finish-upgrade",
        "gold","grant","grow","guild-hall","level","market","move","pc-room","premium","pvp-exp","pvp-rank",
        "quests","reset","reset-fatigue","reset-skills","resource-progress","retry","set-sp","set-tp","setup",
        "skin-card","sort","stackable-mail","talisman","unlock-special-slots","wedding","weekly-bindings",
        "weiyang","weiyang-mail"
    };

    private static string ActionName(string path)
    {
        if(path.Length>220)return "/api/…";
        var parts=path[5..].Split('/');
        return "/api/"+string.Join('/',parts.Select(word=>RouteWords.Contains(word)?word:
            word.Length>0&&word.All(char.IsAsciiDigit)?"{id}":"…"));
    }

    private sealed record Cell(byte[] Hash,string? Number,Dictionary<string,string>? Fields);
    private sealed record Table(string[] Columns,Dictionary<string,Cell[]> Rows);
    private static readonly HashSet<string> Numbers=new(StringComparer.OrdinalIgnoreCase)
    {
        "level","experience","grade","endurance","job","grade_level","grow_type","sub_grow_type",
        "gold","money","amount","points","balance","cera","cash","coin","mileage","paid","bonus","token_count",
        "count","quantity","capacity","max_count","type","stage","slot","position","item_id","itemId","durability",
        "upgrade","amplification","reinforce","forge","enhance","refine","quality","rank","used","rankPoints",
        "love_points","ring_level","capsule_gage","capsule_owned","capsule_taken","daily","weekly","until_utc",
        "group_id","week","mode","dungeon_id","difficulty","closed","cleared_floor","progress","sp","tp",
        "revision","version","configVersion","fatigueMultiplier","equipmentDropPercent","worldDropPercent",
        "guild_crystal","public_funds","capacity_level","fatigue_used","reforge","item_count","fatigue_limit",
        "wisdomEpicDropPercent","wisdomMythicDropPercent","pcRoomFatigueBonus","pcRoomTier","max_level","price"
    };

    private static string? Numeric(string key,object value)=>Numbers.Contains(key)&&value is long or double?
        Convert.ToString(value,CultureInfo.InvariantCulture):null;

    private static Cell ReadCell(string key,object value)
    {
        Dictionary<string,string>? fields=null;
        if(key is "payload" or "state_json" or "document"&&value is string json&&json.Length is >1 and <524288&&json[0]=='{')
        {
            try
            {
                using var document=JsonDocument.Parse(json);
                foreach(var property in document.RootElement.EnumerateObject())
                {
                    if(property.Value.ValueKind!=JsonValueKind.Number||!Numbers.Contains(property.Name)
                        ||!property.Value.TryGetInt64(out long n))continue;
                    (fields??=new())[property.Name]=n.ToString(CultureInfo.InvariantCulture);
                }
            }
            catch(JsonException){ /* 非 JSON 单元仍可比较是否变化。 */ }
        }
        byte[] bytes=value switch
        {
            byte[] data=>data,
            DBNull=>[0],
            _=>Encoding.UTF8.GetBytes(value.GetType().Name+":"+Convert.ToString(value,CultureInfo.InvariantCulture))
        };
        return new(SHA256.HashData(bytes),Numeric(key,value),fields);
    }

    private Dictionary<string,Table> Snapshot()
    {
        using var db=new SqliteConnection(connection);
        db.Open();
        using var tx=db.BeginTransaction(deferred:true);
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="""
            SELECT name FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%'
            AND name NOT LIKE 's9a1_%' ORDER BY name
            """;
        var names=new List<string>();
        using(var reader=cmd.ExecuteReader())
            while(reader.Read())
            {
                string name=reader.GetString(0);
                if(Regex.IsMatch(name,"^[a-zA-Z_][a-zA-Z0-9_]*$"))names.Add(name);
            }
        var tables=new Dictionary<string,Table>();
        foreach(string name in names)
        {
            cmd.CommandText=$"PRAGMA table_info(\"{name}\")";
            var identity=new List<int>();
            using(var reader=cmd.ExecuteReader())
                while(reader.Read())if(reader.GetInt32(5)>0)identity.Add(reader.GetInt32(0));
            bool rowId=identity.Count==0;
            cmd.CommandText=$"SELECT {(rowId?"rowid,":"")}* FROM \"{name}\"";
            using var rows=cmd.ExecuteReader();
            string[] columns=Enumerable.Range(0,rows.FieldCount).Select(rows.GetName).ToArray();
            if(rowId)identity.Add(0);
            var values=new Dictionary<string,Cell[]>();
            while(rows.Read())
            {
                var cells=new Cell[columns.Length];
                for(int i=0;i<columns.Length;i++)cells[i]=ReadCell(columns[i],rows.GetValue(i));
                string key=string.Concat(identity.Select(i=>Convert.ToHexString(cells[i].Hash)));
                values.Add(key,cells);
            }
            tables.Add(name,new(columns,values));
        }
        return tables;
    }

    private static void Compare(StringBuilder log,Dictionary<string,Table> before,Dictionary<string,Table> after)
    {
        bool changed=false;
        foreach(string name in before.Keys.Union(after.Keys))
        {
            if(!before.TryGetValue(name,out var old)||!after.TryGetValue(name,out var current)
                ||!old.Columns.SequenceEqual(current.Columns))
            {
                log.AppendLine($"- {name} 的表结构已变化。");
                changed=true;
                continue;
            }
            int inserted=0,removed=0,updated=0;
            var columns=new SortedSet<string>(StringComparer.Ordinal);
            var examples=new List<string>();
            foreach(string key in old.Rows.Keys.Union(current.Rows.Keys))
            {
                old.Rows.TryGetValue(key,out var left);
                current.Rows.TryGetValue(key,out var right);
                bool different=false;
                for(int i=0;i<old.Columns.Length;i++)
                {
                    Cell? a=left?[i],b=right?[i];
                    if(a!=null&&b!=null&&a.Hash.AsSpan().SequenceEqual(b.Hash))continue;
                    different=true;
                    string column=old.Columns[i];
                    if(!Regex.IsMatch(column,"^[a-zA-Z_][a-zA-Z0-9_]*$"))continue;
                    columns.Add(column);
                    Example(column,a?.Number,b?.Number);
                    if(a?.Fields==null&&b?.Fields==null)continue;
                    foreach(var field in (a?.Fields?.Keys.AsEnumerable()??[]).Union(b?.Fields?.Keys.AsEnumerable()??[]))
                        Example(column+"."+field,a?.Fields?.GetValueOrDefault(field),b?.Fields?.GetValueOrDefault(field));
                }
                if(left==null)inserted++;
                else if(right==null)removed++;
                else if(different)updated++;
            }
            if(inserted+removed+updated==0)continue;
            changed=true;
            log.AppendLine($"- {name} 新增 {inserted} 行，修改 {updated} 行，删除 {removed} 行。涉及 {string.Join("、",columns)}。");
            if(examples.Count>0)log.AppendLine("  - "+string.Join("，",examples));
            void Example(string field,string? a,string? b)
            {
                if(a!=b&&examples.Count<24)examples.Add($"{field} {a??"∅"} → {b??"∅"}");
            }
        }
        log.AppendLine(changed?"\n副本有变化。":"副本无变化。");
    }
}
