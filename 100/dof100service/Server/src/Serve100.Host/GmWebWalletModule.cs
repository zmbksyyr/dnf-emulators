using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private void MapWalletRoutes(WebApplication web)
    {
        web.MapPost("/api/characters/{id:long}/gold",(long id,HttpContext context,CancellationToken token)=>AdjustWallet(id,"gold",context,token));
        web.MapPost("/api/characters/{id:long}/cera",(long id,HttpContext context,CancellationToken token)=>AdjustWallet(id,"cera",context,token));
    }

    internal static LocalGmWalletGrantCommand? CeraIncrement(JsonElement body,string account,ushort character)
    {
        long amount=Number(body,"amount");
        if(TryGet(body,"value",out _)||amount is <1 or >int.MaxValue
            ||!Guid.TryParse(Text(body,"requestId"),out var request)||request==Guid.Empty)return null;
        // The original amount must reach the owner unchanged, even after purchases or a previous successful attempt.
        return new(account,character,amount,0,WalletOperation(request,character),"网页 GM 增加点券");
    }

    private async Task<IResult> AdjustWallet(long id,string kind,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        bool increment=TryGet(body.Value,"amount",out _);
        long desired=Number(body.Value,"value",-1);
        if(increment&&kind!="cera")return Error("仅点券支持增量发放。");
        if(!increment&&desired is <0 or >int.MaxValue)return Error("目标数值无效。");
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        try
        {
            if(increment)
            {
                var intent=CeraIncrement(body.Value,row.Account,(ushort)id);
                if(intent is null)return Error("新增点券须为 1–2147483647 的整数，需提供非空请求 UUID，且不能同时指定目标余额。");
                return WalletResult(kind,await operators.ChangeWalletAsync(intent,token));
            }
            long current=kind=="gold"?row.Gold:row.Cera;
            long delta=desired-current;
            if(delta==0)return JsonResult(new {message="数值未变化。"});
            Guid request=Guid.TryParse(Text(body.Value,"requestId"),out var parsed)?parsed:Guid.NewGuid();
            Guid operation=WalletOperation(request,(ushort)id);
            string reason=kind=="gold"?"网页 GM 调整金币":"网页 GM 调整点券";
            LocalGmWalletCommand change=delta>0
                ?new LocalGmWalletGrantCommand(row.Account,(ushort)id,kind=="cera"?delta:0,kind=="gold"?delta:0,operation,reason)
                :new LocalGmWalletDecreaseCommand(row.Account,(ushort)id,kind=="cera"?-delta:0,kind=="gold"?-delta:0,operation,reason);
            var reply=await operators.ChangeWalletAsync(change with {ExpectedBalance=current},token);
            return WalletResult(kind,reply);
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebWalletGrantFailed {Character} {Kind}",id,kind);
            return Error("金币/点券调整失败："+error.Message,503);
        }
    }

    internal static IResult WalletResult(string kind,LocalGmOperatorReply reply)
    {
        if(reply.Status is not ("Granted" or "Replay"))
            return AdjustmentError(reply.Status,reply.Reason,"金币/点券调整失败。");
        if(!reply.ReadBack)return Error("未能确认钱包余额，请刷新核对，重试时请使用原请求。",503);
        return JsonResult(new {message=kind=="gold"?$"金币已调整为 {reply.CurrentGold}。":$"点券已调整为 {reply.CurrentCera}。"});
    }

    private static Guid WalletOperation(Guid requestId,ushort character)
    {
        Span<byte> input=stackalloc byte[16];
        requestId.TryWriteBytes(input);
        Span<byte> hash=stackalloc byte[32];
        SHA256.HashData(input,hash);
        Span<byte> result=stackalloc byte[16];
        hash[..16].CopyTo(result);
        BinaryPrimitives.WriteUInt16LittleEndian(result,character);
        result[2]=0x57;
        result[3]=0x31;
        return new Guid(result);
    }
}
