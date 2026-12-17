using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmMainQuestCommand(string Account,ushort Character,long Revision,Guid OperationId) : SessionCommand;

public static class LocalGmMainQuests
{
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
        var state=LocalPastQuestsRules.CompleteForGm(job,level,profile,definitions,token);
        var ids=state.Cleared.Where(pair=>pair.Value!=0&&profile.Quests.Cleared.GetValueOrDefault(pair.Key)==0)
            .Select(pair=>pair.Key).Order().ToArray();
        return (state,ids);
    }

    internal static async ValueTask<CommandEffect> ExecuteAsync(ILocalGmWebValueStore store,LocalGmWebTarget target,
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,ILocalQuestCatalog quests,LocalGmMainQuestCommand request,
        CancellationToken token)
    {
        CommandEffect Result(LocalGmStatus status,string? reason=null,uint count=0)=>new("LocalGmMainQuests",
            new LocalGmOutcome(status,account,assets,LocalGmOperation.QuestClear2,Count:count,Reason:reason));
        if(account.Selected is not {} character||character.Id!=request.Character||account.Account!=request.Account
            ||request.OperationId==Guid.Empty||request.Revision<0||target.Live?.Selected!=null)
            return Result(LocalGmStatus.Rejected,"请先返回选角界面，再刷新角色资料。");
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
                    write.ProposedAccount,write.ProposedAssets,LocalGmOperation.QuestClear2,Count:(uint)plan.Ids.Length));
                return new("LocalGmMainQuests",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException error){return Result(LocalGmStatus.Rejected,error.Message);}
        catch(JsonException){return Result(LocalGmStatus.PersistenceFailure);}
    }
}
