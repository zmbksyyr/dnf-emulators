using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmMainQuestCommand(string Account,ushort Character,long Revision,Guid OperationId) : SessionCommand,ILocalGmTarget;

public static class LocalGmMainQuests
{
    // 地区及攻坚入口的支线、剧情和决战准备（使命）不在往事目录。
    // 只扩展满级 GM 预览和确认共用的临时树，不影响正常接交、往事跳过或登录。
    private static IEnumerable<LocalPastQuestDefinition> AreaQuests(ILocalQuestCatalog quests,byte level)
    {
        ushort[] ids=[8927,10100,6069,6070,6071,8672,8681,8682,8925,8935,8717,8718,8719,8720,8721,12185,
            12196,12168,12169,12170,12171,12172,12173,12174,12175,12176,12177];
        foreach(ushort id in ids)
        {
            if(quests.Get(id) is not {Parent:0,Children.IsEmpty:true,UnsupportedReason:null,
                AwakeningAward:null,AdvancementChain:0,SkillEffects.IsEmpty:true,Kind:not (LocalQuestKind.Unsupported or LocalQuestKind.Question)} q
                ||(id==8925?q.Grade!="mission":q.Grade is not ("side" or "episode"))||level>q.MaximumLevel)continue;
            yield return new(id,q.MinimumLevel,q.Job,q.Grow,q.GrowNumber,true,0,[],q.Required,q.Answers,q.Collisions,
                q.Targets,q.NonTargets,q.Hash);
        }
    }

    // Both preview and commit use the same frozen PVF tree. No task IDs or
    // reward parameters are supplied by the browser.
    public static (LocalQuestState State,ushort[] Ids) Plan(ILocalQuestCatalog quests,byte job,byte level,
        LocalGameplayProfile profile,CancellationToken token=default)
    {
        if(quests is not ILocalPastQuestCatalog {PastQuests.IsDefaultOrEmpty:false} catalog)
            throw new InvalidDataException("本服没有加载主线任务资料。");
        var definitions=catalog.PastQuests;
        int branch=profile.Progression.GrowType&15,stage=profile.Progression.GrowType>>4;
        // As in StoryContinuationTargets for the other jobs, retain a prior
        // awakening's qualification for the non-award branch of 3356 -> 3427.
        // Change only the GM view of the pinned Gun Blader row, never growth.
        if(job==15&&branch is >=1 and <=4&&stage is 2 or 3)
        {
            var story=definitions.FirstOrDefault(q=>q.Id==6875);
            if(story is {Epic:true,Level:50,Parent:0,Hash:"DA171365763CEFA70A3E7318B3E1A32A487525A3501BCDD23CB0FD994D77A78C"}
                &&story.Targets.Contains(new(15,branch,1)))
                definitions=definitions.Replace(story,story with {Targets=story.Targets.Add(new(15,branch,stage))});
        }
        if(level==100)definitions=definitions.AddRange(AreaQuests(quests,level));
        var state=LocalPastQuestsRules.CompleteForGm(job,level,profile,definitions,token);
        var ids=state.Cleared.Where(pair=>pair.Value!=0&&profile.Quests.Cleared.GetValueOrDefault(pair.Key)==0)
            .Select(pair=>pair.Key).Order().ToArray();
        return (state,ids);
    }

    internal static async ValueTask<CommandEffect> ExecuteAsync(ILocalGmWebValueStore store,LocalGmWebTarget? target,
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,ILocalQuestCatalog quests,LocalGmMainQuestCommand request,
        CancellationToken token)
    {
        CommandEffect Result(LocalGmStatus status,string? reason=null,uint count=0)=>new("LocalGmMainQuests",
            new LocalGmOutcome(status,account,assets,LocalGmOperation.QuestClear2,Count:count,Reason:reason));
        if(account.Selected is not {} character||character.Id!=request.Character||account.Account!=request.Account
            ||request.OperationId==Guid.Empty||request.Revision<0)
            return Result(LocalGmStatus.Rejected,"角色状态已变化，请刷新角色资料。");
        try
        {
            string key=$"gm-main-quests:{request.OperationId:N}";
            string input=JsonSerializer.Serialize(new {Version="WebMainQuests/v1",Intent=request});
            if(assets.Receipts.TryGetValue(key,out var receipt))
            {
                if(receipt.Key!=key||receipt.Input!=input||receipt.Revision<=0||receipt.Revision>assets.Revision)
                    return Result(LocalGmStatus.Rejected,"请求编号已用于其他主线操作，请刷新核对。");
                var ids=JsonSerializer.Deserialize<ushort[]>(receipt.Result);
                if(ids is not {Length:>0})return Result(LocalGmStatus.PersistenceFailure);
                return Result(LocalGmStatus.Replay,count:(uint)ids.Length);
            }
            if(character.Revision!=request.Revision)
                return Result(LocalGmStatus.Rejected,"角色资料已变化，请刷新后重新确认任务。");
            var plan=Plan(quests,character.Job,character.Level,character.Gameplay,token);
            if(plan.Ids.Length==0)return Result(LocalGmStatus.Unchanged);
            var next=character with {Gameplay=character.Gameplay with {Quests=plan.State}};
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                new(key,input,JsonSerializer.Serialize(plan.Ids)),next);
            var write=await store.PrepareWebTargetAsync(target,account,assets,next,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,next,planned);
                var success=new CommandEffect("LocalGmMainQuests",new LocalGmOutcome(LocalGmStatus.Granted,
                    write.ProposedAccount,write.ProposedAssets,LocalGmOperation.QuestClear2,Count:(uint)plan.Ids.Length,Apply:target==null));
                return new("LocalGmMainQuests",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException error){return Result(LocalGmStatus.Rejected,error.Message);}
        catch(JsonException){return Result(LocalGmStatus.PersistenceFailure);}
    }
}
