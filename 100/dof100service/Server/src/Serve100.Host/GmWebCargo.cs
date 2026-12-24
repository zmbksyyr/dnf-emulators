using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private int CargoMaximum()=>commerce.AccountCargo is {Stages.IsDefaultOrEmpty:false} cargo?cargo.Stages[^1].Capacity:0;

    private void MapCargo(WebApplication web)
    {
        web.MapPost("/api/characters/{id:long}/manage-items",
            (long id,HttpContext context,CancellationToken token)=>ManageItems(id,context,token));
        foreach(var action in Enum.GetValues<LocalGmCargoAction>())
            web.MapPost("/api/characters/{id:long}/cargo/"+action.ToString().ToLowerInvariant(),
                (long id,HttpContext context,CancellationToken token)=>EditCargo(id,action,context,token));
    }

    internal static LocalGmCargoCommand? ParseCargo(string account,ushort character,LocalGmCargoAction action,JsonElement body)
    {
        static long Version(JsonElement json,string field)
            =>long.TryParse(Text(json,field),NumberStyles.None,CultureInfo.InvariantCulture,out long value)
                ?value:Number(json,field,-1);
        long revision=Version(body,"revision");
        if(character==0||revision<0||!Guid.TryParseExact(Text(body,"requestId"),"D",out var id)||id==Guid.Empty)return null;
        if(action is LocalGmCargoAction.Capacity or LocalGmCargoAction.Sort)
        {
            long space=Number(body,"space");
            if(space is not (2 or 12))return null;
            if(action==LocalGmCargoAction.Sort)return new(account,character,id,action,revision,(byte)space);
            long capacity=Number(body,"capacity");
            return capacity is >0 and <=264?new(account,character,id,action,revision,(byte)space,Capacity:(ushort)capacity):null;
        }
        long characterRevision=Version(body,"characterRevision");
        if(characterRevision<0)return null;
        if(action==LocalGmCargoAction.Gold)
        {
            long amount=Number(body,"amount");
            if(amount is <1 or >int.MaxValue||!TryGet(body,"deposit",out var deposit)
                ||deposit.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return null;
            return new(account,character,id,action,revision,CharacterRevision:characterRevision,
                Amount:(uint)amount,Deposit:deposit.GetBoolean());
        }
        if(action!=LocalGmCargoAction.Move||!TryGet(body,"move",out var move))return null;
        long bag=Number(move,"bag",-1),other=Number(move,"otherBag",-1),slot=Number(move,"slot",-1),
            destination=Number(move,"otherSlot",-2),item=Number(move,"item"),count=Number(move,"count",-1),
            otherItem=Number(move,"otherItem",-1);
        if(bag is not (0 or 2 or 12)||other is not (0 or 2 or 12)||slot is <0 or >=ushort.MaxValue
            ||destination is <-1 or >=ushort.MaxValue||item is <1 or >uint.MaxValue||count is <0 or >uint.MaxValue
            ||otherItem is <0 or >uint.MaxValue)return null;
        return new(account,character,id,action,revision,CharacterRevision:characterRevision,
            Move:new(0,(byte)bag,(ushort)slot,(uint)item,(uint)count,(byte)other,
                destination<0?ushort.MaxValue:(ushort)destination,(uint)otherItem,0,uint.MaxValue,0,0));
    }

    private static IResult CargoError(string? reason)
    {
        var (code,message)=reason switch
        {
            "gm_account_online"=>("gm_account_online","此账号有角色在游戏中，请先返回选角或退出游戏。"),
            "gm_revision_changed"=>("gm_revision_changed","仓库或角色状态已变化，请刷新后重试。"),
            "vault_request_changed"=>("vault_request_changed","请求号已用于其他仓库操作，请刷新核对。"),
            "Account cargo deposit gold is insufficient"=>("insufficient_gold","角色钱包金币不足。"),
            "Account cargo withdrawal gold is insufficient"=>("insufficient_gold","账号金库金币不足。"),
            "Account cargo gold limit exceeded"=>("vault_limit","存入后将超过该档金库金币上限。"),
            "Carried gold would exceed the prepared level limit"=>("wallet_limit","取出后将超过角色金币携带上限。"),
            "Carried inventory weight would exceed the character limit"=>("weight_limit","取出后将超过角色负重上限。"),
            "Move source is locked or expired"=>("item_locked","物品已锁定或过期。"),
            "Account cargo is not open"=>("vault_closed","请先开通账号金库。"),
            "Destination container is full"=>("cargo_full","目标容器没有足够的空间。"),
            _=>("cargo_rejected",reason is {Length:>0}&&reason[0]>127?reason:"操作未通过仓库规则校验，请核对物品、数量和容量。")
        };
        return JsonResult(new {reason=code,error=message},409);
    }

    private async Task<IResult> EditCargo(long id,LocalGmCargoAction action,HttpContext context,CancellationToken token)
    {
        try
        {
            if(id is <1 or >ushort.MaxValue||ReadCharacter(id) is not {} row)return NotFound();
            if(await ReadJsonAsync(context,token) is not {} body||ParseCargo(row.Account,(ushort)id,action,body) is not {} request)
                return Error("请核对仓库操作参数、版本和请求号。");
            var operation=request with {Definition=commerce.AccountCargo};
            var (first,read)=await operators.RunWebCargoAsync(operation,token);
            if(first.Result==LocalGmStatus.Forbidden)return Error(AuthorizationMessage,403);
            if(first.Result==LocalGmStatus.LeaseLost)return CargoError("gm_revision_changed");
            if(first.Result==LocalGmStatus.Rejected)return CargoError(first.Reason);
            if(first.Result==LocalGmStatus.Unchanged)return JsonResult(new {message="仓库已整理，无需改动。"});
            if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay)||read?.Assets is not {} confirmed)
                return Error("未能确认仓库操作，请刷新核对。",503);
            var result=LocalGmCargoRules.ReadResult(operation,confirmed);
            object detail=action switch
            {
                LocalGmCargoAction.Gold=>new
                {
                    characterGold=new {before=result.WalletBefore,after=result.WalletAfter},
                    accountGold=new {before=result.VaultBefore,after=result.VaultAfter,limit=result.Limit}
                },
                LocalGmCargoAction.Capacity=>new {before=result.CapacityBefore,after=result.CapacityAfter,
                    created=result.CapacityBefore==0,moneyLimit=result.Limit},
                _=>new {}
            };
            string message=action switch
            {
                LocalGmCargoAction.Gold=>"金币已存取。",
                LocalGmCargoAction.Capacity=>"仓库已扩容。",
                LocalGmCargoAction.Sort=>"仓库已整理。",
                _=>"物品已转移。"
            };
            if(first.Result==LocalGmStatus.Granted&&!await operators.RefreshLiveAsync(row.Account,null))
                message+="存档已更新，游戏画面未确认刷新，请切换一次场景。";
            return JsonResult(new {message,detail,replay=first.Result==LocalGmStatus.Replay});
        }
        catch(Exception error) when(error is IOException or InvalidDataException or InvalidOperationException
            or JsonException or SqliteException or OverflowException)
        {
            log.LogWarning(error,"GmWebCargoWriteFailed {Action} {Character}",action,id);
            return Error("未能确认仓库操作，请刷新核对。",503);
        }
    }
}
