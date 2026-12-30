using System;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using DNF115CN.Server.Hosting;

namespace DNF115CN.Server.Api;

/// <summary>Local GuideFairy compatibility routes; no identity forwarding or upstream assistant calls.</summary>
public static class GuideFairyApi
{
    // 客户端会尝试的路径（与角色列表端点同一套兜底思路，不赌单一 URL）
    private static readonly string[] JsonPaths =
    {
        "/guide",
        "/api/guide",
        "/guidefairy",
        "/api/guidefairy",
        "/guide/info",
        "/api/guide/info",
    };

    // 面板实际承载页（客户端窗口 1160 打开的就是这个地址）

    public static void Map(IEndpointRouteBuilder app, ServerComposition composition)
    {
        var page=new Lazy<string>(()=>GuideFairyPage.Render(composition.Content?.Source, offerPublicHelp: true));
        app.MapGet(GuideFairyPage.Path,(HttpContext http)=>
        {
            http.Response.Headers["Referrer-Policy"]="no-referrer";
            http.Response.Headers["Content-Security-Policy"]="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'none'; base-uri 'none'; form-action 'none'";
            http.Response.Headers["Cache-Control"]="no-store";
            return Results.Content(page.Value,"text/html; charset=utf-8");
        });
        foreach(string path in JsonPaths)
        {
            Func<HttpContext,System.Threading.Tasks.Task<IResult>> handler=http=>HandleAsync(http,composition.Config.HttpPort);
            app.MapGet(path,handler);
            app.MapPost(path,handler);
        }
    }

    private static async System.Threading.Tasks.Task<IResult> HandleAsync(HttpContext http,int port)
    {
        string mode=http.Request.Query["mode"].ToString();
        bool bubble=string.Equals(mode,"bubble",StringComparison.OrdinalIgnoreCase);
        if(!bubble && !string.Equals(mode,"panel",StringComparison.OrdinalIgnoreCase) && HttpMethods.IsPost(http.Request.Method))
        {
            // Inspect a bounded prefix solely for the existing mode discriminator. Never log or retain the question.
            using var reader=new System.IO.StreamReader(http.Request.Body,Encoding.UTF8,false,1024,true);
            char[] prefix=new char[4096];
            int size=await reader.ReadBlockAsync(prefix.AsMemory(),http.RequestAborted);
            bubble=prefix.AsSpan(0,size).IndexOf("\"question\"".AsSpan(),StringComparison.OrdinalIgnoreCase)>=0;
        }
        http.Response.Headers["Cache-Control"]="no-store";
        http.Response.Headers["X-Guide-Mode"]=bubble?"bubble":"panel";
        string json=bubble?System.Text.Json.JsonSerializer.Serialize(new{content="需要帮助时，可以打开本地冒险指南。",question=""}):GuideFairyPage.PanelJson(port);
        return Results.Content(json,"application/json; charset=utf-8");
    }
}
