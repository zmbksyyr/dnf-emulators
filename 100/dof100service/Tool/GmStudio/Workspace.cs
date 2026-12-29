using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace S9A1.GmStudio;

// The copy service survives a live server shutdown. Only the data source changes;
// the two listeners use the same web root, navigation and operation forms.
internal sealed class Workspace(string dist)
{
    internal static readonly Uri Address=new("http://127.0.0.1:5701/");
    readonly object sync=new();
    Session? session;
    string phase="idle",message="",id="";
    int requests;
    TaskCompletionSource? drained;
    string WebRoot=>Path.Combine(dist,"Server","GmWeb");
    static void Show(string url)=>Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
    internal static void Open()=>Show(Address.ToString());

    internal static async Task RunAsync(string dist,bool open)
    {
        var workspace=new Workspace(dist);
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{
            Args=[],ContentRootPath=dist,WebRootPath=workspace.WebRoot});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server=>{
            server.AddServerHeader=false;
            server.Listen(IPAddress.Loopback,Address.Port);
        });
        await using var app=builder.Build();
        app.Use(async (ctx,next)=>{
            var r=ctx.Request;
            if(r.Host.Value!=Address.Authority||!IPAddress.Loopback.Equals(ctx.Connection.RemoteIpAddress)
               ||(r.Headers.ContainsKey("Origin")&&r.Headers.Origin!=Address.GetLeftPart(UriPartial.Authority))
               ||(!HttpMethods.IsGet(r.Method)&&!HttpMethods.IsHead(r.Method)&&
                   (!HttpMethods.IsPost(r.Method)||r.Headers.Origin!=Address.GetLeftPart(UriPartial.Authority)
                    ||r.Headers["X-GM-Request"]!="1")))
            {
                ctx.Response.StatusCode=403;
                return;
            }
            ctx.Response.Headers.XFrameOptions="DENY";
            ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
            ctx.Response.Headers["Referrer-Policy"]="no-referrer";
            ctx.Response.Headers.CacheControl="no-cache";
            if(r.Path=="/"||r.Path=="/index.html"||r.Path.StartsWithSegments("/gm-copy"))
            {
                ctx.Response.Headers.CacheControl="no-store";
                await workspace.ControlAsync(ctx);
            }
            else await next();
        });
        app.UseStaticFiles();
        app.Run(workspace.ForwardAsync);
        await app.StartAsync();
        if(open)Open();
        try{await app.WaitForShutdownAsync();}
        finally{if(workspace.session!=null)await workspace.session.DisposeAsync();}
    }

    // Only the bound copy can be mutated. A stale page must never edit a later snapshot.
    async Task ForwardAsync(HttpContext ctx)
    {
        Session? target;
        lock(sync)
        {
            target=phase=="editing"?session:null;
            if(target!=null&&HttpMethods.IsPost(ctx.Request.Method)&&ctx.Request.Headers["X-GM-Copy"]!=id)
                target=null;
            if(target!=null)requests++;
        }
        if(target==null){await Error(ctx,409,"副本会话已结束或已切换，请刷新网页。");return;}
        try{await target.ForwardAsync(ctx);}
        finally{lock(sync){if(--requests==0)drained?.TrySetResult();}}
    }

    static Task Error(HttpContext ctx,int status,string error)
    {
        ctx.Response.StatusCode=status;
        return ctx.Response.WriteAsJsonAsync(new{error});
    }

    string LiveAddress()
    {
        var file=Path.Combine(dist,"Server","runtime","gm-web.json");
        if(File.Exists(file))
        {
            using var json=JsonDocument.Parse(File.ReadAllText(file));
            if(json.RootElement.TryGetProperty("url",out var value)&&
               Uri.TryCreate(value.GetString(),UriKind.Absolute,out var url)&&url.Host=="127.0.0.1"&&
               url.Scheme=="http"&&url.Port!=Address.Port)return url.GetLeftPart(UriPartial.Authority)+"/";
        }
        return "http://127.0.0.1:5700/";
    }
    bool CanWriteBack()
    {
        string guard=Path.Combine(dist,"Server","runtime","data","players.s9a1.lock");
        if(!File.Exists(guard))return true;
        try{using var stream=File.Open(guard,FileMode.Open,FileAccess.Read,FileShare.None);return true;}
        catch(IOException){return false;}
    }
    object State()
    {
        lock(sync)return new {phase,id,message,live=LiveAddress(),canApply=CanWriteBack(),
            archive=session==null?null:Path.GetFileName(session.Archive)};
    }

    async Task ControlAsync(HttpContext ctx)
    {
        var r=ctx.Request;
        if(HttpMethods.IsGet(r.Method)||HttpMethods.IsHead(r.Method))
        {
            if(r.Path=="/gm-copy/state"){await ctx.Response.WriteAsJsonAsync(State());return;}
            string current;
            lock(sync)current=phase=="editing"?id:"";
            ctx.Response.ContentType="text/html; charset=utf-8";
            if(r.Path=="/gm-copy"||current.Length==0)
            {
                await ctx.Response.WriteAsync("""
                    <!doctype html><html lang="zh-CN"><head><meta charset="utf-8">
                    <meta name="viewport" content="width=device-width,initial-scale=1">
                    <meta name="gm-copy" content="manage"><title>存档副本 · 网页 GM</title>
                    <link rel="stylesheet" href="/css/vben-admin.css">
                    <link rel="stylesheet" href="/css/copy-workspace.css">
                    <script defer src="/js/gm-components.js"></script>
                    <script defer src="/js/vben-admin.js"></script>
                    <script defer src="/js/copy-workspace.js"></script></head><body></body></html>
                    """);
                return;
            }
            var html=await File.ReadAllTextAsync(Path.Combine(WebRoot,"index.html"));
            await ctx.Response.WriteAsync(html.Replace("<head>",$"<head><meta name=\"gm-copy\" content=\"{current}\">"));
            return;
        }
        if(!r.HasJsonContentType()){await Error(ctx,415,"需要 JSON 请求。");return;}
        var action=r.Path.Value;
        if(action is not ("/gm-copy/start" or "/gm-copy/save" or "/gm-copy/apply" or "/gm-copy/files"))
        {await Error(ctx,404,"没有此操作。");return;}
        bool apply=action=="/gm-copy/apply";
        if(apply&&r.Headers["X-GM-Confirm"]!="replace-entire-database")
        {await Error(ctx,400,"写回需确认替换本服全部账号和角色。");return;}
        string? error=null;
        string? folder=null;
        Task? operation=null;
        lock(sync)
        {
            if(r.Headers["X-GM-Copy"].ToString()!=id)error="副本已更换，请刷新后核对。";
            else if(action=="/gm-copy/files")folder=session?.Archive??Path.Combine(dist,"GM工作区","存档");
            else if(phase is "starting" or "saving" or "applying")error="当前操作正在进行。";
            else if(action=="/gm-copy/start")
            {
                if(phase=="editing")error="已有副本正在编辑。";
                else
                {
                    id=Guid.NewGuid().ToString("N");
                    phase="starting";
                    message="正在准备独立存档…";
                    session=new Session(dist,log=>{lock(sync)message=log;});
                    operation=Task.Run(StartAsync);
                }
            }
            else if(session==null||!(phase=="editing"||phase=="saved"&&apply||phase=="save-error"&&!apply))
                error="没有可保存的副本。";
            else if(apply&&!CanWriteBack())error="本服仍在运行。请先正常停服，再确认写回。";
            else
            {
                phase=apply?"applying":"saving";
                message="正在保存副本…";
                drained=requests>0?new(TaskCreationOptions.RunContinuationsAsynchronously):null;
                operation=Task.Run(()=>FinishAsync(apply));
            }
        }
        if(error!=null){await Error(ctx,409,error);return;}
        if(folder!=null)
        {
            if(!Directory.Exists(folder)){await Error(ctx,404,"还未生成存档记录。");return;}
            Show(folder);
        }
        // Once started the operation belongs to the workspace, not the tab that requested it.
        if(operation!=null)await operation;
        await ctx.Response.WriteAsJsonAsync(State());
    }
    async Task StartAsync()
    {
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(6));
            await session!.StartAsync(timeout.Token,Address);
            lock(sync)phase="editing";
        }
        catch(Exception e)
        {
            string reason=e.Message;
            try{await session!.DisposeAsync();}
            catch(Exception stop){reason+=" "+stop.Message;}
            lock(sync){phase="failed";message=reason;}
        }
    }
    async Task FinishAsync(bool apply)
    {
        try
        {
            if(drained!=null)await drained.Task;
            await session!.FinishAsync(apply);
            lock(sync)phase=apply?"applied":"saved";
        }
        catch(Exception e)
        {
            lock(sync){phase=session!.Saved?"saved":"save-error";message="操作未完成。"+e.Message;}
        }
    }
}
