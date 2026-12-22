using System.Collections.Immutable;

namespace Serve100.Game;

// 选角界面拖动换位（C1/295）。名册下发的槽号就是列表下标，
// 换位重排 storage_slot；偏好角色栏存 native_character_order.fixed_slot，不改角色其他事实。
public sealed record LocalCharacterOrderCommand(ushort Sequence,bool Swap,bool Before,bool SourceFixed,uint Source,
    bool TargetFixed,uint Target):SessionCommand;
/// <summary>Order 为完整名册顺序，Favorites 为角色到偏好栏 1–5 的对应。</summary>
public sealed record LocalCharacterOrderPlan(ImmutableArray<ushort> Order,ImmutableDictionary<ushort,byte> Favorites);
public interface ILocalCharacterOrderStore
{
    ValueTask<IPreparedLocalEntryWrite> PrepareCharacterOrderAsync(LocalAccountSnapshot expected,LocalCharacterOrderPlan plan,CancellationToken token);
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
    public const byte FavoriteSlots=5;
    // 普通下标是完整名册下标（偏好角色也占位），偏好栏下标 1–5。互换、插到目标前、插到目标后。
    // 客户端拖到有人的偏好格时发互换：两人连同所在位置一起对调；拖到空格只记偏好位置，名册顺序不变。
    public static LocalCharacterOrderPlan? Plan(LocalAccountSnapshot account,LocalCharacterOrderCommand request)
    {
        var ids=account.Characters.Select(c=>c.Id).ToList();
        var favorites=account.Characters.Where(c=>c.FavoriteSlot!=0).ToImmutableDictionary(c=>c.Id,c=>c.FavoriteSlot);
        int Find(bool favorite,uint index)
        {
            if(!favorite)return index<ids.Count?(int)index:-1;
            for(int i=0;i<ids.Count;i++)if(index!=0&&favorites.GetValueOrDefault(ids[i])==index)return i;
            return -1;
        }
        if(request.TargetFixed&&(request.Target is 0 or >FavoriteSlots))return null;
        int source=Find(request.SourceFixed,request.Source),target=Find(request.TargetFixed,request.Target);
        if(source<0||target<0&&!request.TargetFixed)return null;
        ushort moved=ids[source];
        if(target<0)return new(ids.ToImmutableArray(),favorites.SetItem(moved,(byte)request.Target));
        if(request.Swap||request.TargetFixed)
        {
            ushort other=ids[target];
            byte left=favorites.GetValueOrDefault(moved),right=favorites.GetValueOrDefault(other);
            (ids[source],ids[target])=(other,moved);
            favorites=favorites.Remove(moved).Remove(other);
            if(right!=0)favorites=favorites.SetItem(moved,right);
            if(left!=0&&other!=moved)favorites=favorites.SetItem(other,left);
        }
        else
        {
            if(request.SourceFixed)favorites=favorites.Remove(moved);
            if(source!=target)
            {
                if(!request.Before)target++;
                if(source<target)target--;
                ids.RemoveAt(source);ids.Insert(target,moved);
            }
        }
        return new(ids.ToImmutableArray(),favorites);
    }
    public static bool Matches(LocalAccountSnapshot account,LocalCharacterOrderPlan plan)=>
        plan.Order.SequenceEqual(account.Characters.Select(c=>c.Id))
        &&account.Characters.All(c=>c.FavoriteSlot==plan.Favorites.GetValueOrDefault(c.Id));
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
            return Done(LocalCharacterOrderStatus.Rejected,"Character order position is out of range");
        if(LocalCharacterOrderRules.Matches(account,planned))return Done(LocalCharacterOrderStatus.Unchanged);
        IPreparedLocalEntryWrite write;
        try{write=await store.PrepareCharacterOrderAsync(account,planned,token);}
        catch(LocalEntryLeaseException){return Done(LocalCharacterOrderStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Done(LocalCharacterOrderStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Done(LocalCharacterOrderStatus.Rejected,ex.Message);}
        try
        {
            if(!LocalCharacterOrderRules.Matches(write.Proposed,planned))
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
