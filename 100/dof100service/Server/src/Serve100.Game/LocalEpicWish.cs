using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>玩家在祈愿窗口保存的两张清单，按客户端原顺序保留。只是偏好，不授予任何物品。</summary>
public sealed record LocalEpicWishes(ImmutableArray<uint> First,ImmutableArray<uint> Second)
{
    public static readonly LocalEpicWishes Empty=new([],[]);
    public LocalEpicWishes With(byte list,ImmutableArray<uint> items)=>list==0?this with {First=items}:this with {Second=items};
    public ImmutableArray<uint> Items(byte list)=>list==0?Rows(First):Rows(Second);
    private static ImmutableArray<uint> Rows(ImmutableArray<uint> rows)=>rows.IsDefault?[]:rows;
}
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalEpicWishes? EpicWishes {get;init;}
}
public sealed record LocalEpicWishCommand(byte List,ImmutableArray<uint> Items):SessionCommand;

public sealed class LocalEpicWishExecutor(ILocalAssetsStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEpicWishCommand wish)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string? reason=null)=>new("LocalEpicWish",new LocalGameplayOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost);
        // 祈愿 NPC 就站在智慧的引导地图里，所以副本内也能保存。
        if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {Gameplay.Initialized:true} character)
            return Reject(LocalGameplayStatus.Rejected,"Epic wishes require a ready character");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            var saved=character.Gameplay.EpicWishes??LocalEpicWishes.Empty;
            if(saved.Items(wish.List).AsSpan().SequenceEqual(wish.Items.AsSpan()))return Reject(LocalGameplayStatus.Unchanged);
            var next=character with {Gameplay=character.Gameplay with {EpicWishes=saved.With(wish.List,wish.Items)}};
            var write=await store.PrepareGameplayChangeAsync(account,assets,next,assets,token);
            try{return new("LocalEpicWish",Prepared:new LocalGameplayPrepared(write,account,assets,next,assets,
                (committed,items)=>new(LocalGameplayStatus.Accepted,committed,items,Apply:true)));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException e){return Reject(LocalGameplayStatus.PersistenceFailure,e.Phase);}
        catch(InvalidDataException e){return Reject(LocalGameplayStatus.Rejected,e.Message);}
    }
}
