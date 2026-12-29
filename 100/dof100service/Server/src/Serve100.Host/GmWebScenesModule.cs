using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private void MapScenesRoutes(WebApplication web)
    {
        web.MapPost("/api/characters/{id:long}/ozma-guide",(long id,HttpContext context,CancellationToken token)=>OzmaGuide(id,context,token,start:false));
        web.MapPost("/api/characters/{id:long}/ozma-guide/start",(long id,HttpContext context,CancellationToken token)=>OzmaGuide(id,context,token,start:true));
        web.MapPost("/api/characters/{id:long}/weiyang-lobby",(long id,HttpContext context,CancellationToken token)=>WeiyangLobby(id,context,token));
        web.MapPost("/api/characters/{id:long}/solo-room",(long id,HttpContext context,CancellationToken token)=>SoloRoom(id,context,token));
    }

    private async Task<IResult> OzmaGuide(long id,HttpContext context,CancellationToken token,bool start)
    {
        if(id is <=0 or >ushort.MaxValue)return Error("角色编号无效。");
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object})return Error("请求正文无效。");
        try
        {
            var row=ReadCharacter(id);
            if(row is null)return Error("角色不存在，请刷新角色列表。",404);
            if(row.Account!=LocalAccountSnapshot.LocalAccount)return Error("仅限单机 local 账号操作奥兹玛引导队。",403);
            if(start)
            {
                var started=await operators.StartOzmaGuideAsync((ushort)id,token);
                if(started.Status!="Starting")
                    return Error(started.Reason??"请先使用目标角色在 CH.78 创建奥兹玛单人引导队。",started.Status=="Forbidden"?403:409);
                return JsonResult(new {message="奥兹玛引导已进入倒计时，请等待 3 秒后查看游戏画面。",replay=false,status=started.Status});
            }
            var reply=await operators.CreateOzmaGuideAsync((ushort)id,token);
            if(reply.Status is not ("Created" or "Replayed"))
                return Error(reply.Reason??"建团失败，请先使用目标角色切换到 CH.78。",reply.Status=="Forbidden"?403:409);
            bool replay=reply.Status=="Replayed";
            string message=(replay?"已在奥兹玛单人引导队中。":"已创建奥兹玛单人引导队。")+"请留在 CH.78，准备好后点击网页上的“开始奥兹玛引导”。";
            return JsonResult(new {message,replay,status=reply.Status});
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebOzmaGuideFailed {Character} {Start}",id,start);
            return Error("未能确认操作结果，请在 CH.78 查看攻坚队状态。",503);
        }
    }
}
