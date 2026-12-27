using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Serve100.Host;

/// <summary>密码只防别人随手打开，明文存放。放在静态文件和路由之前。每次读取控制台原子替换的小配置，改密立即使旧会话失效。</summary>
internal sealed class GmWebAccess(string file)
{
    internal static readonly object VerifiedConsole=new();
    private sealed record Profile(string Password,bool Pending=false);
    private sealed record Session(string Host,string Password,DateTimeOffset Until);
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private readonly RemoteLoginLimiter limiter=new(TimeProvider.System);
    private readonly Dictionary<string,Session> sessions=new(StringComparer.Ordinal);

    public async Task<bool> AuthorizeAsync(HttpContext context,bool local)
    {
        var request=context.Request;
        var response=context.Response;
        bool home=request.Path=="/"||request.Path=="/index.html";
        bool login=HttpMethods.IsPost(request.Method)&&request.Path=="/api/gm/login";
        bool logout=HttpMethods.IsPost(request.Method)&&request.Path=="/api/gm/logout";
        if(home||login||logout)response.Headers.CacheControl="no-store";
        async Task<bool> Deny(int code,string error,bool prompt=false)
        {
            response.Headers.CacheControl="no-store";
            if(home&&HttpMethods.IsGet(request.Method))
            {
                response.ContentType="text/html; charset=utf-8";
                response.Headers["Content-Security-Policy"]="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; form-action 'self'; base-uri 'none'";
                await response.WriteAsync(GmLoginPage.Render(prompt,error),context.RequestAborted);
            }
            else
            {
                response.StatusCode=code;
                await response.WriteAsJsonAsync(new {error},context.RequestAborted);
            }
            return false;
        }

        Profile? profile;
        try
        {
            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            profile=stream.Length<=4096?JsonSerializer.Deserialize<Profile>(stream,Json):null;
        }
        catch(FileNotFoundException){profile=new("");}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){profile=null;}
        if(profile is not {Password.Length:<=64})
            return await Deny(503,"网页 GM 访问配置无效，请在控制台重新保存。");

        string cookie="DNF100_GM_"+context.Connection.LocalPort;
        var options=new CookieOptions {HttpOnly=true,SameSite=SameSiteMode.Strict,Secure=request.IsHttps,Path="/"};
        var id=request.Cookies[cookie];
        if(logout)
        {
            if(id!=null)lock(sessions)sessions.Remove(id);
            response.Cookies.Delete(cookie,options);
            response.StatusCode=204;
            return false;
        }
        string host=request.Host.Value??"";
        var now=DateTimeOffset.UtcNow;
        bool supplied=request.Headers.TryGetValue("X-GM-Password",out var value);
        // pending 保存的是控制台自动生成的管理凭据，不是用户设置的网页密码。
        if(profile.Pending||profile.Password.Length==0)
        {
            if(!local)return await Deny(403,"免密访问仅限本机。");
            if(login)return await Deny(401,"未设置网页密码，请直接打开本机网页 GM。");
            if(!supplied)return true;
            if(profile.Password.Length==0)return await Deny(401,"控制台管理凭据尚未初始化。");
        }
        if(!login&&!supplied&&!profile.Pending&&id is {Length:64})
        {
            lock(sessions)
                if(sessions.TryGetValue(id,out var session)&&session.Host==host&&session.Until>now
                    &&session.Password==profile.Password)return true;
        }
        if(!supplied)return await Deny(401,"请先登录网页 GM。",true);
        var ip=context.Connection.RemoteIpAddress;
        if(ip==null||!IPAddress.IsLoopback(ip))return await Deny(403,"仅支持本机验证。");
        string key=profile.Password;
        if(!limiter.Allows(ip,key))return await Deny(429,"尝试次数过多，请 10 分钟后重试。");
        bool accepted=value.Count==1&&Verify(profile,value[0]);
        limiter.Record(ip,key,accepted);
        if(!accepted)return await Deny(401,"访问密码错误。",true);
        if(!login)
        {
            context.Items[VerifiedConsole]=true;
            return true;
        }

        string token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        lock(sessions)
        {
            if(id!=null)sessions.Remove(id);
            foreach(var stale in sessions.Where(s=>s.Value.Until<=now).Select(s=>s.Key).ToArray())sessions.Remove(stale);
            if(sessions.Count>=32)sessions.Remove(sessions.MinBy(s=>s.Value.Until).Key);
            sessions[token]=new(host,profile.Password,now.AddHours(2));
        }
        response.Cookies.Append(cookie,token,options);
        response.StatusCode=204;
        return false;
    }

    private static bool Verify(Profile profile,string? encoded)
    {
        try{return encoded is {Length:>0 and <=1024}&&Encoding.UTF8.GetString(Convert.FromBase64String(encoded))==profile.Password;}
        catch(FormatException){return false;}
    }
}
