using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmQuestBatchCommand(string Account,ushort Character,LocalGmWebQuestAction Action,
    ImmutableArray<ushort> Ids,Guid OperationId):SessionCommand,ILocalGmTarget;

// 所有网页任务操作共用同一批处理和回执，整批只提交一次。
internal static class LocalGmQuestBatch
{
    private sealed record Receipt(uint Count,string? Error);

    internal static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,ILocalQuestCatalog quests,LocalGmQuestBatchCommand command,CancellationToken token,LocalQuestAcceptReplay? previous=null)
    {
        CommandEffect Result(LocalGmStatus status,string? reason=null,uint count=0)=>new("LocalGmQuestBatch",
            new LocalGmOutcome(status,account,assets,LocalGmOperation.Quest,Count:count,Reason:reason));
        if(account.Selected is not {Gameplay.Initialized:true} character)
            return Result(LocalGmStatus.Rejected,"请先进入该角色完成初始化。");
        if(command.OperationId==Guid.Empty)return Result(LocalGmStatus.Rejected,"操作缺少请求编号。");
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
        var replay=LocalQuestAcceptReplay.For(account,previous);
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
                    LocalGmWebQuestAction.Uncomplete=>Remove(next,quest),
                    LocalGmWebQuestAction.Abandon when !state.Active.ContainsKey(id)&&!state.Cleared.ContainsKey(id)=>next,
                    LocalGmWebQuestAction.Abandon=>LocalQuestsRules.Abandon(next,id,quests),
                    _=>throw new InvalidDataException("未知的 GM 任务操作。")
                };
                replay=replay.Forget(id);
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
            var success=new CommandEffect("LocalGmQuestBatch",new LocalGmOutcome(LocalGmStatus.Granted,
                write.ProposedAccount,write.ProposedAssets,LocalGmOperation.Quest,Count:count,Reason:error,Apply:true){QuestReplay=replay});
            return new("LocalGmQuestBatch",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure)));
        }
        catch{write.Dispose();throw;}
    }

    private static LocalCharacter Remove(LocalCharacter character,LocalQuestDefinition quest)
    {
        LocalGmQuestRules.RequireBranch(character,quest);
        var state=character.Gameplay.Quests;
        if(state.Active.ContainsKey(quest.Id))throw new InvalidDataException("Quest is still active");
        if(state.Cleared.GetValueOrDefault(quest.Id)==0)return character;
        return character with {Gameplay=character.Gameplay with {Quests=state with {Cleared=state.Cleared.Remove(quest.Id)}}};
    }
}
