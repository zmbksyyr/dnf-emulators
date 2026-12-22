using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private bool CanCompleteMainQuests=>quests is ILocalPastQuestCatalog {PastQuests.IsDefaultOrEmpty:false};

    private (ushort[] Ids,string? Issue) MainQuestPreview(CharacterRow row)
    {
        if(!CanCompleteMainQuests)return ([],"本服没有加载主线任务资料。");
        try
        {
            if(row.Gameplay=="{}"||JsonSerializer.Deserialize<LocalGameplayProfile>(row.Gameplay) is not {Initialized:true} profile)
                return ([],"请先进入角色完成初始化，再返回选角界面。");
            if(profile.Tutorial is {Completed:false}||row.Level<=1)
                return ([],"请先完成新手引导并达到 Lv.2。");
            var plan=LocalGmMainQuests.Plan(quests,checked((byte)row.Job),checked((byte)row.Level),profile);
            return (plan.Ids,null);
        }
        catch(Exception error) when(error is JsonException or InvalidDataException or OverflowException or ArgumentException)
        {
            log.LogWarning(error,"GmWebMainQuestPreviewFailed {Character}",row.Id);
            return ([],"主线任务资料校验失败，请刷新后重试。");
        }
    }

    private async Task<IResult> CompleteMainQuests(long id,HttpContext context,CancellationToken token)
    {
        if(!operators.LocalGmEnabled)return Error(AuthorizationMessage,403);
        if(!CanCompleteMainQuests)return Error("本服没有加载主线任务资料。",409);
        try
        {
            if(id is <1 or >ushort.MaxValue||ReadCharacter(id) is not {} row)return NotFound();
            if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} input
                ||input.EnumerateObject().Count()!=2
                ||!long.TryParse(Text(input,"revision"),NumberStyles.None,CultureInfo.InvariantCulture,out long revision)
                ||!Guid.TryParseExact(Text(input,"requestId"),"D",out var request)||request==Guid.Empty)
                return Error("请通过主线任务预览确认操作，检查角色版本和请求编号。");
            var (first,read)=await operators.RunWebMainQuestsAsync(new(row.Account,(ushort)id,revision,request),token);
            if(first.Result==LocalGmStatus.Unchanged)return Error("暂无待完成的主线任务，请刷新后核对。",409);
            if(first.Result==LocalGmStatus.Forbidden)return Error(AuthorizationMessage,403);
            if(first.Result==LocalGmStatus.LeaseLost)
                return Error("角色状态已变化，请刷新角色资料后重试。",409);
            if(first.Result==LocalGmStatus.Rejected)
                return Error(first.Reason is {Length:>0} reason&&reason[0]>127?reason:"主线任务校验失败，请刷新后重试。",409);
            if(read is not {Result:LocalGmStatus.Replay,Count:>0}||first.Count!=read.Count)
                return Error("未能确认主线任务处理结果，请刷新后核对。",503);
            if(first.Result==LocalGmStatus.Granted)await operators.RefreshLiveAsync(row.Account,quests);
            return JsonResult(new {success=true,message=$"已完成 {read.Count} 个主线任务，未发放经验、金币或物品。",
                questCount=read.Count,replay=first.Result==LocalGmStatus.Replay});
        }
        catch(Exception error) when(error is IOException or InvalidDataException or InvalidOperationException
            or JsonException or SqliteException or OverflowException)
        {
            log.LogWarning(error,"GmWebMainQuestWriteFailed {Character}",id);
            return Error("未能确认主线任务处理结果，请刷新后核对。",503);
        }
    }
}
