using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private async Task<IResult> WeiyangLobby(long id,HttpContext context,CancellationToken token)
    {
        if(!NativeEditing||!operators.LocalGmEnabled)return Error(AuthorizationMessage,403);
        if(id is <=0 or >=ushort.MaxValue)return Error("角色编号无效。");
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body||body.EnumerateObject().Any())
            return Error("传送到未央幻境不接受额外参数。");
        try
        {
            var row=ReadCharacter(id);
            if(row is null)return Error("角色不存在，请刷新角色列表。",404);
            if(row.Account!=LocalAccountSnapshot.LocalAccount)return Error("仅限本机 local 账号测试未央幻境。",403);
            var reply=await operators.WeiyangLobbyAsync((ushort)id,token);
            if(reply.Status!="Moved")return Error(reply.Reason??"角色当前无法传送。",409);
            return JsonResult(new {message="已传送到未央幻境云珂附近。",status=reply.Status});
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWeiyangLobbyFailed {Character}",id);
            return Error("未能确认传送结果，请检查角色所在位置。",503);
        }
    }
}

public sealed partial class LocalGmOperatorService
{
    public LocalPartyWorld? TownWorld {get;init;}

    internal async Task<LocalGmOperatorReply> WeiyangLobbyAsync(ushort character,CancellationToken token)
    {
        static LocalGmOperatorReply Reject(string reason)=>new("Rejected",Guid.Empty,reason);
        if(!LocalGmEnabled||route is null||character is 0 or ushort.MaxValue)return Reject("需要本机 GM 权限和有效角色。");
        var candidates=_sessions.Values.Select(s=>(Session:s,Snapshot:s.Snapshot))
            .Where(p=>p.Snapshot.Active&&p.Snapshot.Get<LocalAccountSnapshot>() is
                {Account:LocalAccountSnapshot.LocalAccount,Phase:LocalEntryPhase.TownReady,Selected:{} c}&&c.Id==character).ToArray();
        if(candidates.Length!=1)return Reject("请让目标角色在 CH.69 进入城镇。");
        var (owner,snapshot)=candidates[0];
        if(route(owner) is not {ChannelId:LocalChannelCatalog.WeiyangId} connection||!ReferenceEquals(connection.Session,owner))
            return Reject("请先切换到 CH.69 云上长安。");
        var account=snapshot.Get<LocalAccountSnapshot>()!;
        var target=new LocalGmSelection(owner.Id,account.Account,character,account.Epoch,snapshot.Get<LocalChannelState>()?.SelectionGeneration);
        await LocalRevivalModule.ProjectionGate(owner).WaitAsync(token);
        try
        {
            var result=await owner.SubmitAsync(new LocalWeiyangLobbyCommand(target),token);
            if(result.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.TownAreaChanged or LocalEntryStatus.TownAreaReplay,
                State.Selected:{Town:126,Area:2,X:356,Y:335,Direction:5} arrived} moved)
                return Reject("传送失败。请确认角色已达 100 级，已完成 8721，且未组队、未进入副本。");
            var sent=await NotifyCommittedAsync(moved.State,async (context,ct)=>
            {
                if(context.ChannelId!=LocalChannelCatalog.WeiyangId||!target.Matches(owner.Id,owner.Snapshot))throw new LocalEntryLeaseException();
                var actor=LocalEntryModule.View(arrived);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,23,0,LocalEntryPackets.Area(actor)),ct);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,24,0,LocalEntryPackets.Town(actor)),ct);
                if(TownWorld!=null)await TownWorld.UpdateTownAsync(owner,actor,ct);
            },CancellationToken.None);
            return sent?new("Moved",Guid.Empty):Reject("位置已保存，场景通知未完成。请停止移动后重试。");
        }
        finally{LocalRevivalModule.ProjectionGate(owner).Release();}
    }
}
