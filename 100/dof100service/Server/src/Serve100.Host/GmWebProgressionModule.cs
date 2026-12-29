using System.Buffers.Binary;
using System.Globalization;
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
    private void MapProgressionRoutes(WebApplication web)
    {
        web.MapGet("/api/characters/{id:long}/progress",(long id)=>BuildProgress(id) is { } value?JsonResult(value):NotFound());
        foreach(string route in new[]{"level","exp","set-sp","set-tp","reset-fatigue"})
            web.MapPost("/api/characters/{id:long}/"+route,(long id,HttpContext context,CancellationToken token)=>AdjustProgression(id,route,context,token));
        web.MapPost("/api/characters/{id:long}/reset-skills",(long id,HttpContext context,CancellationToken token)=>ResetSkills(id,context,token));
    }

    private object? BuildProgress(long id)
    {
        var row=ReadCharacter(id);
        if(row is null)return null;
        int fatigue=0,limit=156,growType=0,sp=0,tp=0,activeSkillPage=0;
        try
        {
            using var document=JsonDocument.Parse(row.Gameplay);
            if(TryGet(document.RootElement,"SkillStyles",out var styles)&&Number(styles,"Active")==1)
                activeSkillPage=1;
            if(TryGet(document.RootElement,"Progression",out var progression))
            {
                fatigue=checked((int)Number(progression,"Fatigue"));
                limit=Math.Max(1,checked((int)Number(progression,"FatigueLimit",156)));
                growType=checked((int)Number(progression,"GrowType"));
                sp=checked((int)Number(progression,"Sp"));
                tp=checked((int)Number(progression,"Tp"));
            }
        }
        catch(JsonException) { }
        string jobName=row.Job>=0&&row.Job<JobNames.Length?JobNames[row.Job]:$"职业 {row.Job}";
        var (questIds,mainQuestIssue)=MainQuestPreview(row);
        int used=Math.Max(0,limit-fatigue);
        string revision=row.Revision.ToString(CultureInfo.InvariantCulture);
        var result=new
        {
            id=row.Id,level=row.Level,levelLimit=100,experience=row.Experience,gold=row.Gold,cera=row.Cera,job=row.Job,
            growType,branches=new[] {new {id=growType,name=jobName}},
            jobs=new[] {new {id=row.Job,name=jobName,maximumLevel=100}},
            fatigue,fatigueLimit=limit,fatigueUsed=used,sp,remainingSp=sp,maximumRemainingSp=65535,minimumRemainingSp=0,
            activeSkillPage,tp,remainingTp=tp,maximumRemainingTp=65535,minimumRemainingTp=0,
            totalTp=tp,bonusTp=tp,maximumBonusTp=65535,minimumBonusTp=0,
            customizationUnlocked=true,revision,questCount=questIds.Length,questIds,mainQuestIssue
        };
        return NativeEditing?NativeProgress(row,result):result;
    }

    internal static IResult LevelResult(LocalGmProgressionReply reply)
        =>ProgressionResult(reply,"角色等级",$"角色等级已调整为 {reply.Level}。");

    internal static IResult ProgressionResult(LocalGmProgressionReply reply,string field,string message)
    {
        if(reply.Status is not ("Granted" or "Replay" or "Unchanged"))
            return AdjustmentError(reply.Status,reply.Reason,$"{field}调整失败。");
        if(reply.Status!="Unchanged"&&!reply.ReadBack)return Error($"未能确认{field}，请刷新核对，重试时请使用原请求。",503);
        return JsonResult(new {message});
    }

    private async Task<IResult> AdjustProgression(long id,string kind,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        long desired=0;
        if(kind!="reset-fatigue"&&(!TryGet(body.Value,"value",out var value)||value.ValueKind!=JsonValueKind.Number
            ||!value.TryGetInt64(out desired)||desired<0))return Error("目标数值无效。");
        if(kind=="level"&&desired is <1 or >LocalProgressionRules.MaximumLevel)return Error("目标等级超出当前版本范围。");
        if(kind=="exp"&&desired>9_007_199_254_740_991L)return Error("目标经验超过网页可精确表示的整数范围。");
        if(kind is "set-sp" or "set-tp"&&desired>ushort.MaxValue)return Error("技能点数不能超过 65535。");
        if(id is <1 or >ushort.MaxValue||ReadCharacter(id) is not {} row)return Error("角色不存在，请刷新角色列表。",404);
        // 新版网页的 SP 和加成 TP 共享两页总额。旧版请求没有存档版本，按原协议只修改当前页。
        if(NativeEditing&&(kind=="set-sp"&&TryGet(body.Value,"revision",out _)
            ||kind=="set-tp"&&TryGet(body.Value,"bonus",out var bonus)&&bonus.ValueKind==JsonValueKind.True))
            return await DispatchNative(context,token,body);
        Guid request=Guid.TryParse(Text(body.Value,"requestId"),out var parsed)?parsed:Guid.NewGuid();
        var operation=ProgressionOperation(request,kind);
        ushort character=(ushort)id;
        LocalGmProgressionCommand command=kind switch
        {
            "level"=>new LocalGmLevelGrantCommand(row.Account,character,(byte)desired,operation,"网页 GM 调整等级"),
            "exp"=>new LocalGmExperienceGrantCommand(row.Account,character,(ulong)desired,operation,"网页 GM 调整经验"),
            "set-sp"=>new LocalGmSetSpCommand(row.Account,character,(ushort)desired,operation,"网页 GM 调整 SP"),
            "set-tp"=>new LocalGmSetTpCommand(row.Account,character,(ushort)desired,operation,"网页 GM 调整 TP"),
            "reset-fatigue"=>new LocalGmResetFatigueCommand(row.Account,character,operation,"网页 GM 重置疲劳"),
            _=>throw new NotSupportedException()
        };
        try
        {
            var reply=await operators.ChangeProgressionAsync(command,token);
            if(reply.Reason=="Experience target is below the current level minimum")
                return Error("目标经验低于当前等级所需的最低累计经验。若要降级，请使用调整等级。",409);
            return command switch
            {
                LocalGmLevelGrantCommand=>LevelResult(reply),
                LocalGmExperienceGrantCommand=>ProgressionResult(reply,"角色经验",$"角色经验已调整为 {reply.Experience}（Lv.{reply.Level}）。"),
                LocalGmSetSpCommand=>ProgressionResult(reply,"可用 SP",$"可用 SP 已调整为 {reply.Sp}。"),
                LocalGmSetTpCommand=>ProgressionResult(reply,"可用 TP",$"可用 TP 已调整为 {reply.Tp}。"),
                LocalGmResetFatigueCommand=>ProgressionResult(reply,"疲劳值",$"今日疲劳已重置为 {reply.CurrentFatigue}。"),
                _=>throw new NotSupportedException()
            };
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebProgressionFailed {Character} {Kind}",id,kind);
            return Error("角色成长调整失败："+error.Message,503);
        }
    }

    private static Guid ProgressionOperation(Guid requestId,string kind)
    {
        Span<byte> input=stackalloc byte[20];
        requestId.TryWriteBytes(input);
        BinaryPrimitives.WriteUInt32LittleEndian(input[16..],kind switch {"level"=>0u,"exp"=>1u,"set-tp"=>3u,"reset-fatigue"=>4u,_=>2u});
        Span<byte> hash=stackalloc byte[32];
        SHA256.HashData(input,hash);
        Span<byte> result=stackalloc byte[16];
        hash[..16].CopyTo(result);
        return new Guid(result);
    }

    private async Task<IResult> ResetSkills(long id,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        try
        {
            if(Text(body.Value,"revision")!=row.Revision.ToString(CultureInfo.InvariantCulture))
                return Error("角色数据已变化，请关闭弹窗并重新查看当前技能页。",409);
            ushort character=checked((ushort)id);
            var reply=await operators.ResetSkillsAsync(row.Account,character,row.Revision,token);
            if(reply.Status=="Unchanged")return JsonResult(new {message="当前技能页没有可返还的点数，技能未变化。"});
            if(reply.Status=="SkillsReset")
                return JsonResult(new {message="当前启用技能页已重置，返还对应 SP/TP；另一技能页保留。"});
            return AdjustmentError(reply.Status,reply.Reason,"技能重置失败。");
        }
        catch(Exception error) when(error is InvalidDataException or IOException or OverflowException or InvalidOperationException)
        {
            log.LogWarning(error,"GmWebSkillResetFailed {Character}",id);
            return Error("技能重置失败："+error.Message,503);
        }
    }
}
