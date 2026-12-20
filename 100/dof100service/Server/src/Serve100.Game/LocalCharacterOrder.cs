using System.Collections.Immutable;

namespace Serve100.Game;

// 选角界面拖动换位（C1/295）。名册下发的槽号就是列表下标，
// 换位只重排 storage_slot，不改角色其他事实。偏好角色栏（固定槽）尚未接入，按失败回复。
public sealed record LocalCharacterOrderCommand(ushort Sequence,bool Swap,bool Before,bool SourceFixed,uint Source,
    bool TargetFixed,uint Target):SessionCommand;
public interface ILocalCharacterOrderStore
{
    ValueTask<IPreparedLocalEntryWrite> PrepareCharacterOrderAsync(LocalAccountSnapshot expected,ImmutableArray<ushort> order,CancellationToken token);
}
public enum LocalCharacterOrderStatus { Changed,Unchanged,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalCharacterOrderReplay(Guid Owner,long Epoch,ushort Sequence,LocalCharacterOrderCommand Request,bool Success):IModuleState;
public sealed record LocalCharacterOrderOutcome(LocalCharacterOrderStatus Result,LocalAccountSnapshot Account,string? Reason=null,
    bool Apply=false):IModuleOutcome
{
    public string Status=>Result.ToString();
    public bool Success=>Result is LocalCharacterOrderStatus.Changed or LocalCharacterOrderStatus.Unchanged;
    public LocalCharacterOrderReplay? Replay {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Replay is null?(Apply?[Account]:[]):Apply?[Account,Replay]:[Replay];
}
public static class LocalCharacterOrderRules
{
    // 与 115 相同：互换、插到目标前、插到目标后。目标下标指移动前的列表。
    public static ImmutableArray<ushort>? Plan(LocalAccountSnapshot account,LocalCharacterOrderCommand request)
    {
        var ids=account.Characters.Select(c=>c.Id).ToList();
        if(request.SourceFixed||request.TargetFixed)return null;
        if(request.Source>=ids.Count||request.Target>=ids.Count)return null;
        int source=(int)request.Source,target=(int)request.Target;
        if(request.Swap)(ids[source],ids[target])=(ids[target],ids[source]);
        else if(source!=target)
        {
            if(!request.Before)target++;
            if(source<target)target--;
            ushort moved=ids[source];ids.RemoveAt(source);ids.Insert(target,moved);
        }
        return ids.ToImmutableArray();
    }
}
public sealed class LocalCharacterOrderExecutor(ILocalCharacterOrderStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCharacterOrderCommand order)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Done(LocalCharacterOrderStatus status,string? reason=null)=>new("LocalCharacterOrder",
            new LocalCharacterOrderOutcome(status,account,reason)
            {Replay=status is LocalCharacterOrderStatus.LeaseLost or LocalCharacterOrderStatus.PersistenceFailure?null
                :new(account.OwnerGuid,account.Epoch,order.Sequence,order,status is LocalCharacterOrderStatus.Changed or LocalCharacterOrderStatus.Unchanged)});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Done(LocalCharacterOrderStatus.LeaseLost);
        if(!LocalEntryRules.CanManageRoster(account)||account.Selected is not null)
            return Done(LocalCharacterOrderStatus.Rejected,"Character order requires the roster screen");
        // 客户端会重发同一序号的请求，按首次结果原样回复。
        if(context.Snapshot.Get<LocalCharacterOrderReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
            &&replay.Sequence==order.Sequence&&replay.Request==order)
            return new("LocalCharacterOrder",new LocalCharacterOrderOutcome(replay.Success?LocalCharacterOrderStatus.Unchanged:LocalCharacterOrderStatus.Rejected,account,"Replayed"));
        if(LocalCharacterOrderRules.Plan(account,order) is not {} planned)
            return Done(LocalCharacterOrderStatus.Rejected,order.SourceFixed||order.TargetFixed?"Favorite slots are not supported":"Character order position is out of range");
        if(planned.SequenceEqual(account.Characters.Select(c=>c.Id)))return Done(LocalCharacterOrderStatus.Unchanged);
        IPreparedLocalEntryWrite write;
        try{write=await store.PrepareCharacterOrderAsync(account,planned,token);}
        catch(LocalEntryLeaseException){return Done(LocalCharacterOrderStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Done(LocalCharacterOrderStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Done(LocalCharacterOrderStatus.Rejected,ex.Message);}
        try
        {
            if(!write.Proposed.Characters.Select(c=>c.Id).SequenceEqual(planned))
                throw new InvalidDataException("Character order writer returned a different roster order");
            var success=new CommandEffect("LocalCharacterOrder",new LocalCharacterOrderOutcome(LocalCharacterOrderStatus.Changed,write.Proposed,Apply:true)
                {Replay=new(account.OwnerGuid,account.Epoch,order.Sequence,order,true)});
            var failure=new CommandEffect("LocalCharacterOrder",new LocalCharacterOrderOutcome(LocalCharacterOrderStatus.PersistenceFailure,account,"Commit rolled back"));
            return new("LocalCharacterOrder",Prepared:new Prepared(write,success,failure));
        }
        catch{write.Dispose();throw;}
    }
    private sealed class Prepared(IPreparedLocalEntryWrite write,CommandEffect success,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return failure;}}
        public void Dispose()=>write.Dispose();
    }
}
