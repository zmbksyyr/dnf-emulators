using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>网页 GM「全服管理 / 频道管理」：选择对外开放的频道，保存后目录与连接准入立即生效。</summary>
public sealed partial class GmWebService
{
    internal LocalChannelCatalog? ChannelCatalog {get;init;}
    internal LocalChannelSettings? ChannelSettings {get;init;}
    internal Func<int,int>? ChannelPort {get;init;}

    private void MapChannels(WebApplication web)
    {
        web.MapGet("/api/channels",()=>Guard(ChannelOverview));
        web.MapPost("/api/channels",(HttpContext context,CancellationToken token)=>GuardAsync(()=>SaveChannels(context,token)));
    }

    private (LocalChannelCatalog Catalog,LocalChannelSettings Settings) ChannelServices()
        =>(ChannelCatalog??throw new InvalidDataException("当前服务未启用频道目录。"),
            ChannelSettings??throw new InvalidDataException("当前服务未启用频道管理。"));

    private int? ChannelPortOf(int id)
    {
        try{return ChannelPort?.Invoke(id);}
        catch(Exception error) when(error is InvalidOperationException or KeyNotFoundException or NullReferenceException){return null;}
    }

    private object ChannelState(LocalChannelCatalog catalog,LocalChannelSettings settings,string? message=null)
    {
        var rows=catalog.Rows.Select(row=>new
        {
            id=(int)row.Id,name=row.Name,type=(int)row.Type,category=row.Category.Trim('[',']'),
            port=ChannelPortOf(row.Id),enabled=settings.IsEnabled(row.Id),required=row.Id==LocalChannelSettings.RequiredChannel
        }).OrderBy(row=>row.id).ToArray();
        int enabled=rows.Count(row=>row.enabled);
        return new {channels=rows,enabled,total=rows.Length,message};
    }

    private IResult ChannelOverview()
    {
        var (catalog,settings)=ChannelServices();
        return JsonResult(ChannelState(catalog,settings));
    }

    private async Task<IResult> SaveChannels(HttpContext context,CancellationToken token)
    {
        var (catalog,settings)=ChannelServices();
        var body=await ReadJsonAsync(context,token);
        if(body is null||body.Value.ValueKind!=JsonValueKind.Object
            ||!TryGet(body.Value,"enabled",out var list)||list.ValueKind!=JsonValueKind.Array)
            return Error("请提交要开放的频道编号列表。");
        var ids=new List<ushort>();
        foreach(var item in list.EnumerateArray())
        {
            if(item.ValueKind!=JsonValueKind.Number||!item.TryGetUInt16(out ushort id)||id==0)
                return Error("频道编号无效。");
            ids.Add(id);
        }
        var (count,total)=settings.Save(ids);
        string message=$"已保存：开放 {count} 个频道，停用 {total-count} 个。";
        log.LogInformation("GmChannelsSaved {Enabled} {Total}",count,total);
        return JsonResult(ChannelState(catalog,settings,message));
    }
}
