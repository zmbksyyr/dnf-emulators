using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class GmWebAccessTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM web optional local password protects pages, static files and APIs when configured",Access);
    }

    private static async Task Access()
    {
        string root=Path.Combine(Program.Work,"gm-access-"+Guid.NewGuid().ToString("N"));
        var assets=Directory.CreateDirectory(Path.Combine(root,"GmWeb")).FullName;
        var runtime=Directory.CreateDirectory(Path.Combine(root,"runtime")).FullName;
        string file=Path.Combine(runtime,"gm-access.json");
        File.WriteAllText(Path.Combine(assets,"index.html"),"GM-PRIVATE");
        File.WriteAllText(Path.Combine(assets,"app.js"),"GM-ASSET");
        string pvf=GmItemCatalogTests.Write("gm-access-items");
        using var resources=new PvfResourceProvider(pvf);
        using var operators=new LocalGmOperatorService(root,new(["local"]),NullLogger<LocalGmOperatorService>.Instance);
        var web=new GmWebService(root,pvf,null,Path.Combine(runtime,"unused.db"),operators,new LocalPvfItemTemplates(resources),
            new LocalGameplayRulesTests.QuestCatalog(),new CashAccountCargoTests.Catalog(),NullLogger<GmWebService>.Instance);
        string? url=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_URL");
        string? exposed=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC");
        string Change(bool pending=false)
        {
            string password="登录"+Guid.NewGuid().ToString("N");
            File.WriteAllText(file,JsonSerializer.Serialize(new {password,pending}));
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(password));
        }
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL","http://127.0.0.1:0");
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC","0");
            await web.StartAsync(timeout.Token);
            var ready=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(runtime,"gm-web.json")));
            var uri=new Uri(ready.GetProperty("url").GetString()!);
            Check.True(uri.IsLoopback);
            using var http=new HttpClient(new HttpClientHandler {UseProxy=false,AllowAutoRedirect=false})
                {BaseAddress=uri,Timeout=TimeSpan.FromSeconds(5)};
            async Task Expect(string path,HttpStatusCode expected,string? password=null,bool origin=true)
            {
                bool post=path is "/api/gm/login" or "/api/gm/logout" or "/api/setup";
                using var request=new HttpRequestMessage(post?HttpMethod.Post:HttpMethod.Get,path);
                if(post&&origin)
                {
                    request.Headers.Add("Origin",uri.GetLeftPart(UriPartial.Authority));
                    request.Headers.Add("X-GM-Request","1");
                }
                if(password!=null)request.Headers.Add("X-GM-Password",password);
                using var response=await http.SendAsync(request,timeout.Token);
                Check.Equal(expected,response.StatusCode);
                if(path=="/api/gm/login"&&expected==HttpStatusCode.NoContent)
                {
                    var header=response.Headers.GetValues("Set-Cookie").Single();
                    Check.True(header.Contains("httponly",StringComparison.OrdinalIgnoreCase)
                        &&header.Contains("samesite=strict",StringComparison.OrdinalIgnoreCase));
                }
            }
            const string status="/api/status",login="/api/gm/login";
            await Expect(status,HttpStatusCode.OK);
            Check.Equal("GM-PRIVATE",await http.GetStringAsync("/",timeout.Token));
            await Expect("/api/setup",HttpStatusCode.Forbidden,origin:false);
            File.WriteAllText(file,"{\"password\":\"\"}");
            await Expect(status,HttpStatusCode.OK);
            await Expect(status,HttpStatusCode.Unauthorized,"invalid");
            string pending=Change(true);
            await Expect(status,HttpStatusCode.OK);
            await Expect("/app.js",HttpStatusCode.OK);
            var remote=new Microsoft.AspNetCore.Http.DefaultHttpContext();
            remote.Request.Path=status;
            Check.True(!await new GmWebAccess(file).AuthorizeAsync(remote,local:false));
            Check.Equal(403,remote.Response.StatusCode);
            await Expect(status,HttpStatusCode.Unauthorized,"invalid");
            await Expect(status,HttpStatusCode.OK,pending);
            await Expect(login,HttpStatusCode.Unauthorized,pending);
            string password=Change();
            foreach(var path in new[]{"/","/index.html"})
            {
                string page=await http.GetStringAsync(path,timeout.Token);
                Check.True(page.Contains("访问密码")&&!page.Contains("GM-PRIVATE"));
            }
            await Expect(status,HttpStatusCode.Unauthorized);
            await Expect("/api/setup",HttpStatusCode.Unauthorized);
            await Expect("/app.js",HttpStatusCode.Unauthorized);
            await Expect(login,HttpStatusCode.Forbidden,password,false);
            await Expect(login,HttpStatusCode.Unauthorized,pending);
            await Expect(login,HttpStatusCode.NoContent,password);
            Check.Equal("GM-PRIVATE",await http.GetStringAsync("/",timeout.Token));
            await Expect(status,HttpStatusCode.OK);
            await Expect("/app.js",HttpStatusCode.OK);
            await Expect("/api/setup",HttpStatusCode.Forbidden,origin:false);
            string next=Change();
            await Expect(status,HttpStatusCode.Unauthorized);
            await Expect(status,HttpStatusCode.Unauthorized,password);
            await Expect(login,HttpStatusCode.NoContent,next);
            await Expect("/api/gm/logout",HttpStatusCode.NoContent);
            await Expect(status,HttpStatusCode.Unauthorized);
            Change(true);
            Check.Equal("GM-PRIVATE",await http.GetStringAsync("/",timeout.Token));
            await Expect(status,HttpStatusCode.OK);
            await Expect(status,HttpStatusCode.Unauthorized,next);
            File.WriteAllText(file,"{}");
            await Expect(status,HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL",url);
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC",exposed);
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await web.StopAsync(stop.Token);
        }
    }
}
