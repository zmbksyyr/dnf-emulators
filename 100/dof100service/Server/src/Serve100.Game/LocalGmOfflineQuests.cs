using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmOfflineQuestCommand(string Account,ushort Character,LocalGmWebQuestAction Action,
    ImmutableArray<ushort> Ids,Guid OperationId):SessionCommand;

// 未选中的角色复用网页 GM 的目标视图和提交事务。整批只保存一次，不改变真实选角。
internal static class LocalGmOfflineQuests
{
    private sealed record Receipt(uint Count,string? Error);

    internal static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,ILocalQuestCatalog quests,LocalGmOfflineQuestCommand command,CancellationToken token)
    {
        CommandEffect Result(LocalGmStatus status,string? reason=null,uint count=0)=>new("LocalGmOfflineQuests",
            new LocalGmOutcome(status,account,assets,LocalGmOperation.Quest,Count:count,Reason:reason));
        if(account.Selected is not {Gameplay.Initialized:true} character)
            return Result(LocalGmStatus.Rejected,"请先进入该角色完成初始化。");
        string key=$"gm-web-quests:{command.OperationId:N}";
        string input=JsonSerializer.Serialize(command);
        if(assets.Receipts.TryGetValue(key,out var prior))
        {
            if(prior.Input!=input)return Result(LocalGmStatus.Rejected,"请求编号已用于其他任务操作。");
            var saved=JsonSerializer.Deserialize<Receipt>(prior.Result)!;
            return Result(LocalGmStatus.Replay,saved.Error,saved.Count);
        }
        uint count=0;
        string? error=null;
        var next=character;
        foreach(ushort id in command.Ids)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if(quests.Get(id) is not {} quest||quest.Id!=id)throw new InvalidDataException("未找到任务定义。");
                var state=next.Gameplay.Quests;
                next=command.Action switch
                {
                    LocalGmWebQuestAction.Accept=>LocalGmQuestRules.Accept(next,quest,quests),
                    LocalGmWebQuestAction.Ready=>LocalGmQuestRules.Ready(next,quest,assets),
                    LocalGmWebQuestAction.Complete=>LocalGmQuestRules.Clear(next,quest),
                    LocalGmWebQuestAction.Uncomplete=>LocalGmQuestUncompleteExecution.Remove(next,quest),
                    LocalGmWebQuestAction.Abandon when !state.Active.ContainsKey(id)&&!state.Cleared.ContainsKey(id)=>next,
                    LocalGmWebQuestAction.Abandon=>LocalQuestsRules.Abandon(next,id,quests),
                    _=>throw new InvalidDataException("未知的 GM 任务操作。")
                };
                count++;
            }
            catch(InvalidDataException ex){error??=$"#{id}：{ex.Message}";}
        }
        if(count==0)return Result(LocalGmStatus.Rejected,error);
        if(ReferenceEquals(next,character))return Result(LocalGmStatus.Unchanged,error,count);
        var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
            new(key,input,JsonSerializer.Serialize(new Receipt(count,error))),next);
        var write=await store.PrepareGameplayChangeAsync(account,assets,next,planned,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,next,planned);
            var success=new CommandEffect("LocalGmOfflineQuests",new LocalGmOutcome(LocalGmStatus.Granted,
                write.ProposedAccount,write.ProposedAssets,LocalGmOperation.Quest,Count:count,Reason:error));
            return new("LocalGmOfflineQuests",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure)));
        }
        catch{write.Dispose();throw;}
    }
}
