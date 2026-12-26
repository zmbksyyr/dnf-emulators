using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

/// <summary>GM 页面“自循环商店”：货架、兑换流水、冻结账号。数据全在 self-loop.db。</summary>
public sealed partial class GmWebService
{
    internal SelfLoopStore? SelfLoop {get;init;}
    private SelfLoopStore Shop=>SelfLoop??throw new InvalidDataException("服务端没有启用自循环商店。");

    private void MapSelfLoop(WebApplication web)
    {
        web.MapGet("/api/self-loop",()=>GuardAsync(SelfLoopShelf));
        web.MapPost("/api/self-loop",(HttpContext context,CancellationToken token)=>GuardAsync(()=>SaveSelfLoopOffer(context,token)));
        web.MapPost("/api/self-loop/{id:long}/delete",(long id)=>Guard(()=>{Shop.DeleteOffer(id);return JsonResult(new {message="商品已删除，以前的兑换流水还在。"});}));
        web.MapPost("/api/self-loop/order",(HttpContext context,CancellationToken token)=>GuardAsync(async()=>
        {
            if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body||!TryGet(body,"ids",out var ids)||ids.ValueKind!=JsonValueKind.Array)return Error("请求正文无效。");
            Shop.SaveOrder(ids.EnumerateArray().Select(row=>row.GetInt64()).ToArray());return JsonResult(new {message="顺序已保存。"});
        }));
        web.MapPost("/api/self-loop/enabled",(HttpContext context,CancellationToken token)=>GuardAsync(async()=>
        {
            if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body)return Error("请求正文无效。");
            bool enabled=Flag(body,"enabled");Shop.SaveEnabled(enabled);
            return JsonResult(new {enabled,message=enabled?"自循环商店已开放。":"自循环商店已关闭，所有玩家都不能兑换。"});
        }));
        web.MapGet("/api/self-loop/exchanges",(HttpContext context)=>Guard(()=>
        {
            string state=context.Request.Query["state"].FirstOrDefault()??"";
            var (total,rows)=Shop.Exchanges(context.Request.Query["q"].FirstOrDefault()??"",
                int.TryParse(state,out int known)&&Enum.IsDefined((LocalSelfLoopState)known)?(LocalSelfLoopState)known:null,Offset(context),Limit(context));
            return JsonResult(new {total,items=rows.Select(row=>new {id=row.Id.ToString("N"),row.Uid,row.Account,row.Character,row.Offer,row.Times,
                cost=SelfLoopLine(row.Cost),reward=SelfLoopLine(row.Reward),state=(int)row.State,row.Reason,row.Created})});
        }));
        web.MapPost("/api/self-loop/exchanges/{id}/handle",(string id)=>Guard(()=>
            Guid.TryParseExact(id,"N",out var exchange)&&Shop.Handle(exchange)?JsonResult(new {message="已标记处理，这一笔不能再标第二次。"})
                :throw new InvalidDataException("不能标记：这一笔已经处理过，或者发生还不到 5 分钟。")));
        web.MapPost("/api/self-loop/managers",(HttpContext context,CancellationToken token)=>GuardAsync(async()=>
        {
            if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body||!TryGet(body,"account",out var name)||name.ValueKind!=JsonValueKind.String
                ||name.GetString()!.Trim() is not {Length:>0} account)return Error("请填写账号。");
            Shop.AddManager(account);return JsonResult(new {message=$"{account} 可以在游戏里上架和下架了。"});
        }));
        web.MapPost("/api/self-loop/managers/{uid:long}/delete",(long uid)=>Guard(()=>{Shop.RemoveManager(uid);return JsonResult(new {message="已取消这个账号的上架权限。"});}));
        web.MapPost("/api/self-loop/freezes/{uid:long}/delete",(long uid)=>Guard(()=>
            Shop.Unfreeze(uid)?JsonResult(new {message="已解冻，这个账号可以继续兑换。"}):throw new InvalidDataException("这个账号没有被冻结，请刷新。")));
    }
    private static object SelfLoopLine(LocalSelfLoopLine line)=>new {kind=(int)line.Kind,id=line.Item,line.Name,line.Count};
    private async Task<IResult> SelfLoopShelf()
    {
        async Task<object> Line(LocalSelfLoopLine line)
            =>new {kind=(int)line.Kind,id=line.Item,line.Name,line.Count,rarity=line is {Kind:LocalSelfLoopKind.Gear,Item:<8}?(int)line.Item
                :line.Kind is LocalSelfLoopKind.Item or LocalSelfLoopKind.Gear?(await CatalogItemAsync(line.Item))?.Rarity??0:0};
        var offers=new List<object>();
        foreach(var row in Shop.Offers())
            offers.Add(new {row.Id,row.Version,row.OnSale,row.Sort,cost=await Line(row.Cost),reward=await Line(row.Reward),limit=(int)row.Limit,row.LimitCount});
        return JsonResult(new {enabled=Shop.Enabled(),offers,managers=Shop.Managers(),freezes=Shop.Freezes(),pending=Shop.Exchanges("",LocalSelfLoopState.Pending,0,1).Total});
    }
    private async Task<LocalSelfLoopLine> SelfLoopLine(JsonElement body,string name,string label)
    {
        if(!TryGet(body,name,out var value)||value.ValueKind!=JsonValueKind.Object)throw new InvalidDataException(label+"没有填写。");
        long kind=Number(value,"kind",-1),count=Number(value,"count"),id=Number(value,"id");
        if(count is <1 or >int.MaxValue)throw new InvalidDataException(label+$"数量须为 1–{int.MaxValue}。");
        switch((LocalSelfLoopKind)kind)
        {
            case LocalSelfLoopKind.Gold:return new(LocalSelfLoopKind.Gold,0,"金币",(uint)count);
            case LocalSelfLoopKind.Cera:return new(LocalSelfLoopKind.Cera,0,"点券",(uint)count);
            case LocalSelfLoopKind.Gear when kind==3&&name=="cost":
                if(id is >=0 and <8)return new(LocalSelfLoopKind.Gear,(uint)id,LocalSelfLoopRules.Grades[(int)id]+"装备",1);
                if(id is <0 or >=uint.MaxValue||PrepareTemplate((uint)id) is null or {Kind:LocalItemKind.Stackable})throw new InvalidDataException("回收只能选装备，时装和宠物不行。");
                return new(LocalSelfLoopKind.Gear,(uint)id,await CatalogItemAsync(id) is {} gear?DisplayName(gear):$"物品 #{id}",1);
            case LocalSelfLoopKind.Item when kind==0:break;
            default:throw new InvalidDataException(label+"类型无效。");
        }
        if(id is <=0 or >=uint.MaxValue)throw new InvalidDataException(label+"没有选择物品。");
        var template=PrepareTemplate((uint)id);
        if(name=="cost")
        {if(template is not {Kind:LocalItemKind.Stackable})throw new InvalidDataException("玩家交的只能是可以叠加的材料或消耗品、金币、点券。");}
        else if(template is not {Kind:LocalItemKind.Stackable}&&count>LocalSelfLoopRules.MaximumPieces)
            throw new InvalidDataException($"装备、时装和宠物一次最多给 {LocalSelfLoopRules.MaximumPieces} 件。");
        else if(template is null&&!SelfLoopSpecial((uint)id))throw new InvalidDataException($"物品 {id} 暂时不能直接发到背包，请换一件。");
        var known=await CatalogItemAsync(id);
        return new(LocalSelfLoopKind.Item,(uint)id,known is null?$"物品 #{id}":DisplayName(known),(uint)count);
    }
    // 时装、宠物和宠物装备走另一份资料。
    private bool SelfLoopSpecial(uint id)
    {
        if(commerce is not LocalCommerceCatalog catalog)return false;
        try{catalog.PrepareGmSpecialItem(id);return catalog.FindGmSpecialItem(id) is not null;}
        catch(Exception error) when(error is InvalidDataException or KeyNotFoundException or FileNotFoundException or OverflowException or JsonException){return false;}
    }
    private async Task<IResult> SaveSelfLoopOffer(HttpContext context,CancellationToken token)
    {
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body)return Error("请求正文无效。");
        var limit=(LocalSelfLoopLimit)Math.Clamp(Number(body,"limit"),0,255);long count=Number(body,"limitCount");
        if(!Enum.IsDefined(limit))throw new InvalidDataException("限购方式无效。");
        if(limit!=LocalSelfLoopLimit.None&&count is <1 or >int.MaxValue)throw new InvalidDataException("限购次数至少为 1。");
        var row=new LocalSelfLoopOffer(Number(body,"id"),(uint)Math.Clamp(Number(body,"version"),0,uint.MaxValue),Flag(body,"onSale"),
            (int)Math.Clamp(Number(body,"sort"),-9999,9999),await SelfLoopLine(body,"cost","玩家交"),await SelfLoopLine(body,"reward","玩家得到"),
            limit,limit==LocalSelfLoopLimit.None?0:(uint)count);
        if(row.Cost.Kind==LocalSelfLoopKind.Gear&&Shop.Offers().Any(old=>old.Id!=row.Id&&old.Cost.Kind==LocalSelfLoopKind.Gear&&old.Cost.Item==row.Cost.Item))
            throw new InvalidDataException($"“{row.Cost.Name}”已经有回收规则，请直接改那一条。");
        long id=Shop.SaveOffer(row);
        return JsonResult(new {id,message=row.OnSale?"已保存，立即生效。":"已保存，商品未上架。"});
    }
}
