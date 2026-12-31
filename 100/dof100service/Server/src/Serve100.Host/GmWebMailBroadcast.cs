using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

/// <summary>GM「物品发送」按在线角色、全部角色或账号首个角色位群发邮件。</summary>
public sealed partial class GmWebService
{
    internal sealed record MailGrantRequest(long ItemId,long Count,byte Reinforcement,byte Forging,byte Amplification,
        byte? EnchantLevel=null);
    internal sealed record BroadcastTarget(long Id,string Account,string Name,int Slot,bool Online);

    internal static string? ParseMailGrant(JsonElement body,out MailGrantRequest request)
    {
        request=default!;
        long itemId=Number(body,"itemId");
        long count=Number(body,"count",1);
        if(itemId<=0||itemId>uint.MaxValue||count<=0||count>1_000_000)return "物品编号或数量无效。";
        long reinforcement=0,forging=0,amplification=0;
        if(TryGet(body,"equipment",out var equipment)&&equipment.ValueKind==JsonValueKind.Object)
        {
            reinforcement=Number(equipment,"upgradeLevel");
            forging=Number(equipment,"forgingLevel");
            if(TryGet(equipment,"amplifyType",out _))amplification=Number(equipment,"amplifyType",-1);
            if(amplification is <0 or >4)return "增幅属性须为 0–4 的整数。";
            if(reinforcement is <0 or >31||forging is <0 or >8)return "强化或增幅等级须为 0–31，锻造须为 0–8。";
        }
        byte? enchantLevel=null;
        if(TryGet(body,"enchantLevel",out var level))
        {
            if(level.ValueKind!=JsonValueKind.Number||!level.TryGetInt64(out var parsed)||parsed is <0 or >255)
                return "宝珠等级须为 0–255 的整数。";
            enchantLevel=(byte)parsed;
        }
        request=new(itemId,count,(byte)reinforcement,(byte)forging,(byte)amplification,enchantLevel);
        return null;
    }

    internal static string BroadcastScopeName(string scope)=>scope switch
    {
        "online"=>"在线角色","all"=>"全部角色","accounts"=>"按账号首个角色位",_=>scope
    };

    // all/accounts 返回按角色位、角色号排序的目标；accounts 取每个账号角色位最小的角色。
    internal static BroadcastTarget[] SelectBroadcastTargets(IEnumerable<BroadcastTarget> candidates,string scope)
    {
        var ordered=candidates.OrderBy(c=>c.Slot).ThenBy(c=>c.Id).ToArray();
        return scope switch
        {
            "online"=>ordered.Where(c=>c.Online).ToArray(),
            "all"=>ordered,
            "accounts"=>ordered.GroupBy(c=>c.Account,StringComparer.Ordinal).Select(group=>group.First()).ToArray(),
            _=>[]
        };
    }

    // 同一请求号对同一角色总是得到同一个操作号，重试只重放而不重复投递。
    internal static Guid BroadcastOperation(Guid request,long character)
    {
        Span<byte> buffer=stackalloc byte[24];
        request.TryWriteBytes(buffer);
        BinaryPrimitives.WriteInt64LittleEndian(buffer[16..],character);
        Span<byte> hash=stackalloc byte[32];
        SHA256.HashData(buffer,hash);
        return new Guid(hash[..16]);
    }

    private void MapMailBroadcast(WebApplication web)
    {
        web.MapPost("/api/mail-broadcast",(HttpContext context,CancellationToken token)=>BroadcastMail(context,token));
    }

    private List<BroadcastTarget> ReadBroadcastTargets()
    {
        using var db=Open();
        string prefix=LocalTablePrefix(db);
        string slot=Scalar(db,null!,"SELECT 1 FROM pragma_table_info(@p0) WHERE name='storage_slot'",prefix+"local_entry_characters") is not null
            ? "c.storage_slot" : "0";
        using var command=db.CreateCommand();
        command.CommandText=$"""
            SELECT c.id,c.account,c.name,{slot} FROM {prefix}local_entry_characters c
            WHERE c.id BETWEEN 1 AND 65535 AND c.account<>@p0
            """;
        command.Parameters.AddWithValue("@p0",SqliteStateStore.AuctionBotAccount);
        Func<string,ushort,bool> online=operators.OnlineRoster().Online;
        using var reader=command.ExecuteReader();
        var result=new List<BroadcastTarget>();
        while(reader.Read())
        {
            long id=reader.GetInt64(0);string account=reader.GetString(1);
            result.Add(new(id,account,reader.GetString(2),reader.GetInt32(3),online(account,checked((ushort)id))));
        }
        return result;
    }

    private async Task<IResult> BroadcastMail(HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        string? scope=Text(body.Value,"scope");
        if(scope is not ("online" or "all" or "accounts"))return Error("发送对象无效，请选择在线角色、全部角色或按账号。");
        if(ParseMailGrant(body.Value,out var grant) is {} invalid)return Error(invalid);
        if(!Guid.TryParse(Text(body.Value,"requestId"),out var request)||request==Guid.Empty)
            return Error("请求编号无效，请刷新重试。");
        var targets=SelectBroadcastTargets(ReadBroadcastTargets(),scope);
        if(targets.Length==0)return Error(scope=="online"?"当前没有在线角色。":"当前没有可发送的角色。",409);
        var results=new List<object>(targets.Length);
        int delivered=0,queued=0,failed=0;
        foreach(var target in targets)
        {
            token.ThrowIfCancellationRequested();
            var intent=new LocalGmMailGrantCommand(target.Account,(ushort)target.Id,(uint)grant.ItemId,(uint)grant.Count,
                BroadcastOperation(request,target.Id),"网页 GM 群发",grant.Reinforcement,grant.Forging,grant.Amplification,
                grant.EnchantLevel);
            try
            {
                var reply=await operators.GrantWebMailAsync(intent,token);
                if(reply.Status is "Granted" or "Replay"&&reply.ReadBack&&reply.MailGrant is {} mail)
                {
                    delivered++;
                    results.Add(new
                    {
                        id=target.Id,name=target.Name,account=target.Account,online=target.Online,slot=target.Slot,
                        status=reply.Status,queued=false,mailId=mail.MailId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        message=reply.Status=="Replay"?"该请求已投递过，未重复发放。":"邮件已送达，请在游戏邮箱中领取。"
                    });
                }
                else if(reply.Status=="Queued"&&reply.ReadBack)
                {
                    queued++;
                    results.Add(new
                    {
                        id=target.Id,name=target.Name,account=target.Account,online=target.Online,slot=target.Slot,
                        status="Queued",queued=true,mailId=(string?)null,
                        message=reply.Reason??"投递请求已保存，服务端将自动重试。"
                    });
                }
                else
                {
                    failed++;
                    results.Add(new
                    {
                        id=target.Id,name=target.Name,account=target.Account,online=target.Online,slot=target.Slot,
                        status="Failed",queued=false,mailId=(string?)null,
                        message=reply.Status is "Granted" or "Replay"
                            ? "邮件已提交，暂未确认回执。请刷新邮箱核对，重试将复用原请求。"
                            : reply.Reason??"邮件发放失败。"
                    });
                }
            }
            catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
            {
                failed++;
                log.LogWarning(error,"GmWebMailBroadcastFailed {Character} {Item} {Count}",target.Id,grant.ItemId,grant.Count);
                results.Add(new
                {
                    id=target.Id,name=target.Name,account=target.Account,online=target.Online,slot=target.Slot,
                    status="Failed",queued=false,mailId=(string?)null,message="邮件发放失败："+error.Message
                });
            }
        }
        log.LogInformation("GmWebMailBroadcast {Scope} {Item} {Count} {Total} {Delivered} {Queued} {Failed}",
            scope,grant.ItemId,grant.Count,targets.Length,delivered,queued,failed);
        return JsonResult(new
        {
            scope,scopeName=BroadcastScopeName(scope),total=targets.Length,delivered,queued,failed,
            message=$"已向 {targets.Length} 个角色各发送一份：送达 {delivered}，排队 {queued}，失败 {failed}。",
            results
        });
    }
}
