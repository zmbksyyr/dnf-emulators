using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

internal static class CdkApi
{
    public static IResult Fail(string message,int status=400)=>Results.Json(new {ok=false,message,error=message},statusCode:status);
    public static bool Transient(Exception error)=>error is SqliteException or IOException or InvalidOperationException or OverflowException;
}

public sealed partial class GmWebService
{
    private void MapCdks(WebApplication web)
    {
        web.MapPost("/api/cdk/create",(HttpContext context,CancellationToken token)=>CdkAdmin(context,true,token));
        web.MapGet("/api/cdk/list",(HttpContext context,CancellationToken token)=>CdkAdmin(context,false,token));
    }
    private async Task<IResult> CdkAdmin(HttpContext context,bool create,CancellationToken token)
    {
        context.Response.Headers.CacheControl="no-store";
        if(!NativeEditing||!operators.LocalGmEnabled||context.Connection.RemoteIpAddress is not {} ip||!IPAddress.IsLoopback(ip)
            ||context.Request.Host.Host is not ("localhost" or "127.0.0.1"))
            return CdkApi.Fail("请通过已授权的本机 GM 管理兑换码。",403);
        try
        {
            if(!create)return JsonResult(new {ok=true,items=Operations.ListCdks()});
            if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body)
                return CdkApi.Fail("请输入物品编号与数量。");
            long itemId=Number(body,"itemId"),count=Number(body,"count");
            if(itemId is <1 or >uint.MaxValue||count is <1 or >uint.MaxValue||PrepareTemplate((uint)itemId) is not {} template)
                return CdkApi.Fail("物品不存在、不支持邮件投递或数量无效。");
            uint max=LocalMailboxRules.GmMailMaximumCount(template);
            if(count>max)return CdkApi.Fail($"每封邮件最多发放 {max} 个该物品。");
            string itemName=await CatalogItemAsync(itemId) is {} catalog?DisplayName(catalog):$"物品 #{itemId}";
            string code=Operations.CreateCdk((uint)itemId,(uint)count,itemName);
            return JsonResult(new {ok=true,code,itemId,count,itemName,message="兑换码已生成。"});
        }
        catch(Exception error) when(Known(error))
        {
            log.LogWarning("CdkAdminFailed {Error}",error.GetType().Name);
            return CdkApi.Fail("兑换码操作未完成，请核对物品或稍后重试。",503);
        }
    }
}

public sealed partial class RemoteLoginHttpService
{
    internal LocalGmOperatorService? CdkOperators {get;init;}
    private sealed record CdkRequest(string? Ticket,ushort CharacterId=0,string? Code=null);
    private void MapPlayerCdks(WebApplication app)
    {
        app.MapPost("/api/cdk/roles", (Func<HttpContext,Task<IResult>>)(context=>PlayerCdk(context,false)));
        app.MapPost("/api/cdk/redeem", (Func<HttpContext,Task<IResult>>)(context=>PlayerCdk(context,true)));
    }
    private async Task<IResult> PlayerCdk(HttpContext context,bool redeem)
    {
        context.Response.Headers.CacheControl="no-store";
        if(context.Request.ContentLength>4096)return CdkApi.Fail("请求过长。");
        var request=await Read<CdkRequest>(context);
        if(request?.Ticket is not {Length:RemoteAccounts.TicketHexLength} ticket||accounts.Resolve(ticket) is not {} account)
            return CdkApi.Fail("登录已失效，请重新登录。",401);
        if(CdkOperators is not {LocalGmEnabled:true,Operations:{} operations} service)
            return CdkApi.Fail("服务器未启用兑换功能。",503);
        try
        {
            if(!redeem)return Results.Json(new {ok=true,roles=operations.CdkRoles(account)});
            string code=request.Code?.Trim().ToUpperInvariant()??"";
            if(request.CharacterId==0||code.Length!=24||!code.All(Uri.IsHexDigit))
                return CdkApi.Fail("请选择角色并输入完整的兑换码。");
            var (reward,message)=await service.RedeemCdkAsync(account,request.CharacterId,code,context.RequestAborted);
            return Results.Json(new {ok=true,message,itemId=reward.ItemId,count=reward.Count});
        }
        catch(InvalidDataException){return CdkApi.Fail("兑换码无效、已被使用或角色无法收取邮件。请核对角色及邮箱。",409);}
        catch(Exception error) when(CdkApi.Transient(error))
        {
            log.LogWarning("CdkRequestFailed {Error}",error.GetType().Name);
            return CdkApi.Fail("暂时无法确认结果，请用原角色和原兑换码重试。",503);
        }
    }
}

public sealed partial class LocalGmOperatorService
{
    private readonly SemaphoreSlim cdkGate=new(1,1);
    internal async Task<(GmCdk Reward,string Message)> RedeemCdkAsync(string account,ushort character,string code,CancellationToken token)
    {
        await cdkGate.WaitAsync(token);
        try
        {
            var reward=Operations!.ReserveCdk(account,character,code);
            if(reward.State=="used")return (reward,"该角色已兑换过，奖励不会重复发放。");
            // 登陆器发起的请求即使中途断开，也不能取消已提交的邮件及其播报。
            bool delivered=await DeliverCdkAsync(reward,CancellationToken.None);
            return (reward,delivered?"兑换成功，请查收游戏内邮件。":"已为该角色保留奖励，进入城镇后自动投递邮件。");
        }
        finally{cdkGate.Release();}
    }
    internal async Task DeliverPendingCdksAsync(CancellationToken token)
    {
        if(!LocalGmEnabled||!_sessions.Values.Any(s=>MailReady(s.Snapshot)))return;
        await cdkGate.WaitAsync(token);
        try
        {
            foreach(var reward in Operations!.PendingCdks())
            {
                token.ThrowIfCancellationRequested();
                if(!IsCharacterOnline(reward.Account!,reward.CharacterId!.Value))continue;
                try{await DeliverCdkAsync(reward,token);}
                catch(Exception e) when(e is not OperationCanceledException){log.LogWarning("CdkMailDeferred {Error}",e.GetType().Name);}
            }
        }
        finally{cdkGate.Release();}
    }
    private async Task<bool> DeliverCdkAsync(GmCdk reward,CancellationToken token)
    {
        string account=reward.Account!;
        ushort character=reward.CharacterId!.Value;
        try
        {
            items!.PrepareGm(reward.ItemId);
            if(items.GetGm(reward.ItemId) is not {} template||reward.Count>LocalMailboxRules.GmMailMaximumCount(template))
                throw new InvalidDataException("物品无法通过邮件投递。");
        }
        catch(Exception error) when(error is InvalidDataException or IOException or KeyNotFoundException or OverflowException)
        {
            Operations!.ReleaseCdk(reward);
            throw new InvalidDataException("兑换物品不可用。");
        }
        var session=_sessions.Values.FirstOrDefault(s=>MailReady(s.Snapshot)
            &&s.Snapshot.Get<LocalAccountSnapshot>() is {} current&&current.Account==account
            &&current.Selected?.Id==character&&LocalEntryRules.Owns(current,s.Id,account));
        if(session==null)return false;
        var mail=new LocalGiftMailCommand(account,character,reward.Scope,"兑换奖励","感谢支持，请查收兑换奖励。",0,[new(reward.ItemId,reward.Count)]);
        if((await session.SubmitAsync(mail,token)).Outcome is not LocalGmOutcome result)return false;
        if(result.Result is LocalGmStatus.LeaseLost or LocalGmStatus.PersistenceFailure)return false;
        if(result.Result==LocalGmStatus.Replay)return true;
        if(result.Result!=LocalGmStatus.Granted)
        {
            Operations!.ReleaseCdk(reward);
            throw new InvalidDataException("投递失败，兑换码未使用。");
        }
        // 仅首次成功提交的角色命令可播报。重试返回已有回执，不走此分支。
        string name=result.Account.Selected!.Name;
        string label=reward.ItemName.Length>60?reward.ItemName[..60]:reward.ItemName;
        try
        {
            await BroadcastAsync($"{name} 兑换了 {label} ×{reward.Count}",CancellationToken.None);
            await NotifyCommittedAsync(result.Account,(ctx,ct)=>LocalCommerceModule.ProjectMailboxAsync(ctx,0,result.Account,ct),CancellationToken.None);
        }
        catch(Exception error){log.LogWarning("CdkNotificationSkipped {Error}",error.GetType().Name);}
        return true;
    }
}
