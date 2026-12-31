using System.IO;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private void MapMailRoutes(WebApplication web)
    {
        web.MapGet("/api/characters/{id:long}/mail",(long id)=>BuildSafeMail(id) is { } value?JsonResult(value):NotFound());
        web.MapGet("/api/mail-records",(HttpContext context)=>Guard(()=>MailRecords(context)));
        web.MapPost("/api/characters/{id:long}/delete-mail",(long id,HttpContext context,CancellationToken token)=>DeleteMail(id,context,token));
        web.MapPost("/api/characters/{id:long}/equipment-mail",(long id,HttpContext context,CancellationToken token)=>GrantMail(id,context,token));
        web.MapPost("/api/characters/{id:long}/stackable-mail",(long id,HttpContext context,CancellationToken token)=>GrantMail(id,context,token));
    }

    private async Task<IResult> GrantMail(long id,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        if(ParseMailGrant(body.Value,out var mail) is {} invalid)return Error(invalid);
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        if(id is <1 or >ushort.MaxValue||!Guid.TryParse(Text(body.Value,"requestId"),out var operation)||operation==Guid.Empty)
            return Error("角色或邮件请求编号无效，请刷新重试。");
        try
        {
            var reply=await operators.GrantWebMailAsync(new LocalGmMailGrantCommand(row.Account,(ushort)id,(uint)mail.ItemId,(uint)mail.Count,
                operation,"网页 GM 发放",mail.Reinforcement,mail.Forging,mail.Amplification,mail.EnchantLevel),token);
            if(reply.Status is "Granted" or "Replay")
            {
                if(!reply.ReadBack||reply.MailGrant is not {} grant)
                    return Error("邮件已提交，暂未确认回执。请用原请求重试或刷新邮箱核对。",503);
                return JsonResult(new {status=reply.Status,queued=false,mailId=grant.MailId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    message=reply.Status=="Replay"?"该请求已投递过，未重复发放。":"邮件已送达，请在游戏邮箱中领取。"});
            }
            if(reply.Status=="Queued"&&reply.ReadBack)
                return JsonResult(new {status=reply.Status,queued=true,message=reply.Reason??"投递请求已保存，服务端将自动重试。"});
            return Error(reply.Reason??"邮件发放失败。",reply.Status=="Forbidden"?403:409);
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebMailGrantFailed {Character} {Item} {Count}",id,mail.ItemId,mail.Count);
            return Error("邮件发放失败："+error.Message,503);
        }
    }
}
